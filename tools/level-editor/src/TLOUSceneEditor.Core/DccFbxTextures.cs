using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

/// <summary>
/// What assimp drops on the way from FBX to glTF: size, rotation and shift of a texture (the FBX texture's Scaling / Rotation / Translation) and, for files
/// out of Blender, the roughness. Read from the binary FBX itself and written into the converted glb by material name. Text FBX files stay as assimp gives them.
/// Blender writes 1 / size and the rotation in radians with the sign turned (its own importer undoes exactly that); other programs write the size as it is and degrees.
/// </summary>
internal static class DccFbxTextures
{
	private sealed class Node
	{
		public string Name = "";
		public List<object> P = new List<object>();
		public List<Node> Kids = new List<Node>();
		public string Str(int i) => i < P.Count && P[i] is string s ? s : "";
		public long Num(int i) => i < P.Count && P[i] is long n ? n : 0;
		public Node? Kid(string n) => Kids.FirstOrDefault(k => k.Name == n);

		public double[]? Prop(string n)
		{
			Node? p = Kid("Properties70")?.Kids.FirstOrDefault(k => k.Str(0) == n);
			return p?.P.Skip(4).Select(x => x is double d ? d : x is long l ? l : 0.0).ToArray();
		}
	}

	private static Node? Read(BinaryReader r, bool big)
	{
		long Len() => big ? r.ReadInt64() : r.ReadUInt32();
		long end = Len(), count = Len();
		Len();
		string name = Encoding.UTF8.GetString(r.ReadBytes(r.ReadByte()));
		if (end == 0)
		{
			return null;
		}
		Node n = new Node { Name = name };
		for (long i = 0; i < count; i++)
		{
			switch ((char)r.ReadByte())
			{
				case 'Y': n.P.Add((long)r.ReadInt16()); break;
				case 'C': case 'B': n.P.Add((long)r.ReadByte()); break;
				case 'I': n.P.Add((long)r.ReadInt32()); break;
				case 'F': n.P.Add((double)r.ReadSingle()); break;
				case 'D': n.P.Add(r.ReadDouble()); break;
				case 'L': n.P.Add(r.ReadInt64()); break;
				case 'S': n.P.Add(Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()))); break;
				case 'R': uint raw = r.ReadUInt32(); r.BaseStream.Position += raw; n.P.Add(""); break;
				default:   // arrays: count, encoding, bytes
					r.ReadInt32();
					r.ReadInt32();
					uint bytes = r.ReadUInt32();
					r.BaseStream.Position += bytes;
					n.P.Add("");
					break;
			}
		}
		while (r.BaseStream.Position < end)
		{
			Node? k = Read(r, big);
			if (k == null)
			{
				break;
			}
			n.Kids.Add(k);
		}
		r.BaseStream.Position = end;
		return n;
	}

	/// <summary>Writes the texture transforms (and Blender's roughness) into the glb; returns how many materials changed.</summary>
	public static int Patch(string fbx, string glb)
	{
		try
		{
			return PatchFile(fbx, glb);
		}
		catch (Exception e) when (e is IOException or ArgumentException or Newtonsoft.Json.JsonException or OverflowException)
		{
			Log.Warn("FBX texture settings not read from " + Path.GetFileName(fbx) + ": " + e.Message);   // the model itself still imports
			return 0;
		}
	}

	private static int PatchFile(string fbx, string glb)
	{
		List<Node> top = new List<Node>();
		using (BinaryReader r = new BinaryReader(new MemoryStream(File.ReadAllBytes(fbx))))
		{
			if (Encoding.ASCII.GetString(r.ReadBytes(18)) != "Kaydara FBX Binary")
			{
				return 0;
			}
			r.BaseStream.Position = 23;
			bool big = r.ReadUInt32() >= 7500;
			while (r.BaseStream.Position < r.BaseStream.Length)
			{
				Node? n = Read(r, big);
				if (n == null)
				{
					break;
				}
				top.Add(n);
			}
		}
		Node? objects = top.FirstOrDefault(n => n.Name == "Objects"), links = top.FirstOrDefault(n => n.Name == "Connections");
		if (objects == null || links == null)
		{
			return 0;
		}
		bool blender = top.Any(n => n.Name == "Creator" && n.Str(0).Contains("Blender")) ||
			top.FirstOrDefault(n => n.Name == "FBXHeaderExtension")?.Kid("Creator")?.Str(0).Contains("Blender") == true;
		Dictionary<long, Node> textures = objects.Kids.Where(k => k.Name == "Texture").GroupBy(k => k.Num(0)).ToDictionary(g => g.Key, g => g.First());
		Dictionary<string, (Node Mat, Dictionary<string, JObject> Slots)> mats = new Dictionary<string, (Node, Dictionary<string, JObject>)>();
		Dictionary<long, string> names = new Dictionary<long, string>();
		foreach (Node m in objects.Kids.Where(k => k.Name == "Material"))
		{
			string nm = m.Str(1).Split('\0')[0];
			names[m.Num(0)] = nm;
			mats.TryAdd(nm, (m, new Dictionary<string, JObject>()));
		}
		foreach (Node c in links.Kids.Where(k => k.Str(0) == "OP"))
		{
			if (!names.TryGetValue(c.Num(2), out string? nm) || !textures.TryGetValue(c.Num(1), out Node? t))
			{
				continue;
			}
			string slot = c.Str(3) switch
			{
				"DiffuseColor" or "DiffuseFactor" => "base",
				"EmissiveColor" or "EmissiveFactor" => "glow",
				"NormalMap" or "Bump" or "BumpFactor" => "bump",
				_ => ""
			};
			if (slot == "" || Transform(t, blender) is not JObject x)
			{
				continue;
			}
			mats[nm].Slots[slot] = x;
		}
		byte[] d = File.ReadAllBytes(glb);
		int jl = BitConverter.ToInt32(d, 12);
		JObject root = JObject.Parse(Encoding.UTF8.GetString(d, 20, jl));
		int changed = 0;
		bool used = false;
		foreach (JObject jm in root["materials"] as JArray ?? new JArray())
		{
			if (!mats.TryGetValue((string?)jm["name"] ?? "", out var m))
			{
				continue;
			}
			bool ch = false;
			foreach ((string slot, JObject x) in m.Slots)
			{
				JToken? tex = slot == "base" ? jm["pbrMetallicRoughness"]?["baseColorTexture"] : slot == "glow" ? jm["emissiveTexture"] : jm["normalTexture"];
				if (tex is JObject jt)
				{
					JObject ext = jt["extensions"] as JObject ?? new JObject();
					ext["KHR_texture_transform"] = x.DeepClone();
					jt["extensions"] = ext;
					ch = used = true;
				}
			}
			if (blender && jm["pbrMetallicRoughness"]?["metallicRoughnessTexture"] == null && m.Mat.Prop("Shininess") is { Length: > 0 } sh)
			{
				JObject pbr = jm["pbrMetallicRoughness"] as JObject ?? new JObject();   // Blender: Shininess = ((1 - roughness) x 10)^2
				pbr["roughnessFactor"] = Math.Clamp(1.0 - Math.Sqrt(Math.Max(sh[0], 0.0)) / 10.0, 0.0, 1.0);
				jm["pbrMetallicRoughness"] = pbr;
				ch = true;
			}
			changed += ch ? 1 : 0;
		}
		if (changed == 0)
		{
			return 0;
		}
		if (used)
		{
			JArray list = root["extensionsUsed"] as JArray ?? new JArray();
			if (!list.Any(v => (string?)v == "KHR_texture_transform"))
			{
				list.Add("KHR_texture_transform");
			}
			root["extensionsUsed"] = list;
		}
		byte[] j = Encoding.UTF8.GetBytes(root.ToString(Newtonsoft.Json.Formatting.None));
		int pad = (4 - j.Length % 4) % 4;
		using MemoryStream o = new MemoryStream();
		using BinaryWriter w = new BinaryWriter(o);
		w.Write(d, 0, 8);
		w.Write(d.Length - jl + j.Length + pad);
		w.Write(j.Length + pad);
		w.Write(d, 16, 4);
		w.Write(j);
		for (int i = 0; i < pad; i++)
		{
			w.Write((byte)' ');
		}
		w.Write(d, 20 + jl, d.Length - 20 - jl);
		w.Flush();
		File.WriteAllBytes(glb, o.ToArray());
		return changed;
	}

	/// <summary>KHR_texture_transform of an FBX texture, null when it changes nothing. FBX counts v from the bottom, glTF from the top.</summary>
	private static JObject? Transform(Node t, bool blender)
	{
		double[] s = t.Prop("Scaling") ?? new[] { 1.0, 1.0, 1.0 }, l = t.Prop("Translation") ?? new[] { 0.0, 0.0, 0.0 }, q = t.Prop("Rotation") ?? new[] { 0.0, 0.0, 0.0 };
		if (s.Length < 3 || l.Length < 3 || q.Length < 3)
		{
			return null;
		}
		double sx = s[0], sy = s[1], a = q[2];
		if (blender)
		{
			sx = sx != 0 ? 1 / sx : 1;
			sy = sy != 0 ? 1 / sy : 1;
			a = -a;
		}
		else
		{
			a *= Math.PI / 180;
		}
		if (Math.Abs(sx - 1) + Math.Abs(sy - 1) + Math.Abs(a) + Math.Abs(l[0]) + Math.Abs(l[1]) < 1e-5)
		{
			return null;
		}
		return new JObject
		{
			["offset"] = new JArray(l[0] - Math.Sin(a) * sy, 1 - Math.Cos(a) * sy - l[1]),
			["rotation"] = a,
			["scale"] = new JArray(sx, sy)
		};
	}
}
