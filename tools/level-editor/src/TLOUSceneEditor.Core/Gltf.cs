using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

/// <summary>
/// DCC bridge: a small glTF 2.0 model (only what the editor exchanges with Blender / 3ds Max / Cinema 4D: nodes with names, matrices,
/// extras; triangle meshes with POSITION + TEXCOORD_0; base colour materials with one PNG texture). Game space = glTF space (metres, +Y up,
/// right-handed), so nothing is converted here. Writer: .glb, or .gltf + .bin + PNG files. Reader: .glb / .gltf (external or data: buffers).
/// </summary>
public sealed class GltfDoc
{
	public sealed class Node
	{
		public string Name = "";
		/// <summary>Local matrix in System.Numerics row-vector form (v * M); null = identity / TRS below.</summary>
		public Matrix4x4? Matrix;
		public Vector3? T;
		public Quaternion? R;
		public Vector3? S;
		public int Mesh = -1;
		public List<int> Children = new List<int>();
		public JObject? Extras;

		public Matrix4x4 Local
		{
			get
			{
				if (Matrix.HasValue)
				{
					return Matrix.Value;
				}
				return Matrix4x4.CreateScale(S ?? Vector3.One) * Matrix4x4.CreateFromQuaternion(R ?? Quaternion.Identity) * Matrix4x4.CreateTranslation(T ?? Vector3.Zero);
			}
		}
	}

	public sealed class Prim
	{
		/// <summary>xyz per vertex.</summary>
		public float[] Pos = Array.Empty<float>();
		/// <summary>uv per vertex (glTF convention: v down from the image top), null = none.</summary>
		public float[]? Uv;
		/// <summary>Second texture coordinates; normals (xyz per vertex), null = none in the file.</summary>
		public float[]? Uv1, Normal;
		public int[] Idx = Array.Empty<int>();
		public int Material = -1;
	}

	public sealed class Mesh
	{
		public string Name = "";
		public List<Prim> Prims = new List<Prim>();
	}

	/// <summary>A picture of a material: which image, which texture coordinates, how they are shifted / turned / scaled (KHR_texture_transform).</summary>
	public sealed class TexRef
	{
		public int Image = -1, Uv;
		public Vector2 Offset, Scale = Vector2.One;
		public float Rotation;

		/// <summary>u' = a u + b v + c, v' = d u + e v + f.</summary>
		public float[] Matrix()
		{
			float s = MathF.Sin(Rotation), k = MathF.Cos(Rotation);
			return new[] { k * Scale.X, s * Scale.Y, Offset.X, -s * Scale.X, k * Scale.Y, Offset.Y };
		}
	}

	public sealed class Mat
	{
		public string Name = "";
		public Vector4 BaseColor = Vector4.One;
		public int Image = -1;
		/// <summary>"OPAQUE", "MASK" or "BLEND".</summary>
		public string AlphaMode = "OPAQUE";
		public bool DoubleSided;
		public float Rough = 1f, Metal = 1f, Cutoff = 0.5f, NormalScale = 1f, Occlusion = 1f;
		public Vector3 Emissive;
		public TexRef? Base, NormalTex, MetalRough, Glow, OcclusionTex;
	}

	public sealed class Image
	{
		public string Name = "";
		public byte[] Png = Array.Empty<byte>();
	}

	public readonly List<Node> Nodes = new List<Node>();
	public readonly List<Mesh> Meshes = new List<Mesh>();
	public readonly List<Mat> Materials = new List<Mat>();
	public readonly List<Image> Images = new List<Image>();
	public readonly List<int> Roots = new List<int>();
	public JObject? SceneExtras;
	public string Generator = "Twelve Weeks level editor";

	public int AddNode(Node n, int parent = -1)
	{
		Nodes.Add(n);
		int i = Nodes.Count - 1;
		if (parent < 0)
		{
			Roots.Add(i);
		}
		else
		{
			Nodes[parent].Children.Add(i);
		}
		return i;
	}

	/// <summary>World matrix of every node (row-vector form), roots first.</summary>
	public Matrix4x4[] WorldMatrices()
	{
		Matrix4x4[] w = new Matrix4x4[Nodes.Count];
		bool[] seen = new bool[Nodes.Count];
		void Walk(int i, Matrix4x4 parent)
		{
			if (i < 0 || i >= Nodes.Count || seen[i])
			{
				return;
			}
			seen[i] = true;
			w[i] = Nodes[i].Local * parent;
			foreach (int c in Nodes[i].Children)
			{
				Walk(c, w[i]);
			}
		}
		foreach (int r in Roots)
		{
			Walk(r, Matrix4x4.Identity);
		}
		for (int i = 0; i < Nodes.Count; i++)
		{
			if (!seen[i])
			{
				Walk(i, Matrix4x4.Identity);
			}
		}
		return w;
	}

	/// <summary>Parent index per node (-1 = root).</summary>
	public int[] Parents()
	{
		int[] p = Enumerable.Repeat(-1, Nodes.Count).ToArray();
		for (int i = 0; i < Nodes.Count; i++)
		{
			foreach (int c in Nodes[i].Children)
			{
				if (c >= 0 && c < p.Length)
				{
					p[c] = i;
				}
			}
		}
		return p;
	}

	// ------------------------------------------------------------------ writer

	/// <summary>Writes .glb (binary, everything embedded) or .gltf (+ name.bin + PNG files in name_textures\).</summary>
	public void Save(string path)
	{
		bool glb = !path.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase);
		MemoryStream bin = new MemoryStream();
		JArray bufferViews = new JArray(), accessors = new JArray();
		int View(byte[] data, int? target)
		{
			while (bin.Length % 4 != 0)
			{
				bin.WriteByte(0);
			}
			JObject v = new JObject { ["buffer"] = 0, ["byteOffset"] = bin.Length, ["byteLength"] = data.Length };
			if (target.HasValue)
			{
				v["target"] = target.Value;
			}
			bin.Write(data, 0, data.Length);
			bufferViews.Add(v);
			return bufferViews.Count - 1;
		}
		int FloatAccessor(float[] f, int comps, bool minMax)
		{
			byte[] b = new byte[f.Length * 4];
			Buffer.BlockCopy(f, 0, b, 0, b.Length);
			JObject a = new JObject { ["bufferView"] = View(b, 34962), ["componentType"] = 5126, ["count"] = f.Length / comps, ["type"] = comps == 3 ? "VEC3" : "VEC2" };
			if (minMax && f.Length >= comps)
			{
				float[] mn = new float[comps], mx = new float[comps];
				for (int c = 0; c < comps; c++)
				{
					mn[c] = float.MaxValue;
					mx[c] = float.MinValue;
				}
				for (int i = 0; i < f.Length; i++)
				{
					int c = i % comps;
					mn[c] = Math.Min(mn[c], f[i]);
					mx[c] = Math.Max(mx[c], f[i]);
				}
				a["min"] = new JArray(mn.Select(x => (double)x));
				a["max"] = new JArray(mx.Select(x => (double)x));
			}
			accessors.Add(a);
			return accessors.Count - 1;
		}
		int IndexAccessor(int[] idx, int vcount)
		{
			byte[] b;
			int ct;
			if (vcount <= 65535)
			{
				b = new byte[idx.Length * 2];
				for (int i = 0; i < idx.Length; i++)
				{
					b[i * 2] = (byte)idx[i];
					b[i * 2 + 1] = (byte)(idx[i] >> 8);
				}
				ct = 5123;
			}
			else
			{
				b = new byte[idx.Length * 4];
				Buffer.BlockCopy(idx, 0, b, 0, b.Length);
				ct = 5125;
			}
			accessors.Add(new JObject { ["bufferView"] = View(b, 34963), ["componentType"] = ct, ["count"] = idx.Length, ["type"] = "SCALAR" });
			return accessors.Count - 1;
		}

		JArray meshes = new JArray();
		foreach (Mesh m in Meshes)
		{
			JArray prims = new JArray();
			foreach (Prim p in m.Prims)
			{
				if (p.Pos.Length < 9 || p.Idx.Length < 3)
				{
					continue;
				}
				JObject attrs = new JObject { ["POSITION"] = FloatAccessor(p.Pos, 3, true) };
				if (p.Uv != null && p.Uv.Length == p.Pos.Length / 3 * 2)
				{
					attrs["TEXCOORD_0"] = FloatAccessor(p.Uv, 2, false);
				}
				if (p.Normal != null && p.Normal.Length == p.Pos.Length)
				{
					attrs["NORMAL"] = FloatAccessor(p.Normal, 3, false);
				}
				JObject jp = new JObject { ["attributes"] = attrs, ["indices"] = IndexAccessor(p.Idx, p.Pos.Length / 3), ["mode"] = 4 };
				if (p.Material >= 0)
				{
					jp["material"] = p.Material;
				}
				prims.Add(jp);
			}
			meshes.Add(new JObject { ["name"] = m.Name, ["primitives"] = prims });
		}

		JArray images = new JArray(), textures = new JArray();
		string baseName = Path.GetFileNameWithoutExtension(path);
		string texDirName = baseName + "_textures";
		for (int i = 0; i < Images.Count; i++)
		{
			Image im = Images[i];
			string safe = SafeFile(im.Name.Length > 0 ? im.Name : "tex" + i);
			if (glb)
			{
				images.Add(new JObject { ["name"] = safe, ["mimeType"] = "image/png", ["bufferView"] = View(im.Png, null) });
			}
			else
			{
				string dir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".", texDirName);
				Directory.CreateDirectory(dir);
				File.WriteAllBytes(Path.Combine(dir, safe + ".png"), im.Png);
				images.Add(new JObject { ["name"] = safe, ["uri"] = Uri.EscapeDataString(texDirName) + "/" + Uri.EscapeDataString(safe + ".png") });
			}
			textures.Add(new JObject { ["source"] = i, ["sampler"] = 0 });
		}

		bool transforms = false;
		JArray mats = new JArray();
		foreach (Mat m in Materials)
		{
			JObject pbr = new JObject
			{
				["baseColorFactor"] = new JArray(m.BaseColor.X, m.BaseColor.Y, m.BaseColor.Z, m.BaseColor.W),
				["metallicFactor"] = m.MetalRough != null ? m.Metal : 0.0,
				["roughnessFactor"] = m.MetalRough != null ? m.Rough : 0.9
			};
			JObject Ref(TexRef t)
			{
				JObject o = new JObject { ["index"] = t.Image };
				if (t.Uv != 0)
				{
					o["texCoord"] = t.Uv;
				}
				if (t.Offset != Vector2.Zero || t.Scale != Vector2.One || t.Rotation != 0f)
				{
					o["extensions"] = new JObject { ["KHR_texture_transform"] = new JObject { ["offset"] = new JArray(t.Offset.X, t.Offset.Y), ["scale"] = new JArray(t.Scale.X, t.Scale.Y), ["rotation"] = t.Rotation } };
					transforms = true;
				}
				return o;
			}
			if (m.Base != null || m.Image >= 0)
			{
				pbr["baseColorTexture"] = Ref(m.Base ?? new TexRef { Image = m.Image });
			}
			if (m.MetalRough != null)
			{
				pbr["metallicRoughnessTexture"] = Ref(m.MetalRough);
			}
			JObject jm = new JObject { ["name"] = m.Name, ["pbrMetallicRoughness"] = pbr };
			if (m.AlphaMode != "OPAQUE")
			{
				jm["alphaMode"] = m.AlphaMode;
				if (m.AlphaMode == "MASK")
				{
					jm["alphaCutoff"] = 0.5;
				}
			}
			if (m.DoubleSided)
			{
				jm["doubleSided"] = true;
			}
			if (m.NormalTex != null)
			{
				JObject o = Ref(m.NormalTex);
				o["scale"] = m.NormalScale;
				jm["normalTexture"] = o;
			}
			if (m.OcclusionTex != null)
			{
				JObject o = Ref(m.OcclusionTex);
				o["strength"] = m.Occlusion;
				jm["occlusionTexture"] = o;
			}
			if (m.Emissive != Vector3.Zero)
			{
				jm["emissiveFactor"] = new JArray(m.Emissive.X, m.Emissive.Y, m.Emissive.Z);
				if (m.Glow != null)
				{
					jm["emissiveTexture"] = Ref(m.Glow);
				}
			}
			mats.Add(jm);
		}

		JArray nodes = new JArray();
		foreach (Node n in Nodes)
		{
			JObject jn = new JObject { ["name"] = n.Name };
			if (n.Matrix.HasValue)
			{
				Matrix4x4 m = n.Matrix.Value;
				if (!m.IsIdentity)
				{
					// row-vector M stored row by row == glTF's column-major array of the column-vector matrix (= M transposed)
					jn["matrix"] = new JArray(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);
				}
			}
			else
			{
				if (n.T.HasValue && n.T.Value != Vector3.Zero)
				{
					jn["translation"] = new JArray(n.T.Value.X, n.T.Value.Y, n.T.Value.Z);
				}
				if (n.R.HasValue && !n.R.Value.IsIdentity)
				{
					Quaternion q = Quaternion.Normalize(n.R.Value);
					jn["rotation"] = new JArray(q.X, q.Y, q.Z, q.W);
				}
				if (n.S.HasValue && n.S.Value != Vector3.One)
				{
					jn["scale"] = new JArray(n.S.Value.X, n.S.Value.Y, n.S.Value.Z);
				}
			}
			if (n.Mesh >= 0)
			{
				jn["mesh"] = n.Mesh;
			}
			if (n.Children.Count > 0)
			{
				jn["children"] = new JArray(n.Children);
			}
			if (n.Extras != null)
			{
				jn["extras"] = n.Extras;
			}
			nodes.Add(jn);
		}

		while (bin.Length % 4 != 0)
		{
			bin.WriteByte(0);
		}
		JObject scene = new JObject { ["name"] = baseName, ["nodes"] = new JArray(Roots) };
		if (SceneExtras != null)
		{
			scene["extras"] = SceneExtras;
		}
		JObject root = new JObject
		{
			["asset"] = new JObject { ["version"] = "2.0", ["generator"] = Generator },
			["scene"] = 0,
			["scenes"] = new JArray(scene),
			["nodes"] = nodes
		};
		if (transforms) root["extensionsUsed"] = new JArray("KHR_texture_transform");
		if (meshes.Count > 0) root["meshes"] = meshes;
		if (mats.Count > 0) root["materials"] = mats;
		if (images.Count > 0)
		{
			root["images"] = images;
			root["textures"] = textures;
			root["samplers"] = new JArray(new JObject { ["magFilter"] = 9729, ["minFilter"] = 9987, ["wrapS"] = 10497, ["wrapT"] = 10497 });
		}
		if (accessors.Count > 0) root["accessors"] = accessors;
		if (bufferViews.Count > 0) root["bufferViews"] = bufferViews;
		string dirOut = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
		Directory.CreateDirectory(dirOut);
		string tmp = path + ".tmp";
		if (glb)
		{
			if (bin.Length > 0)
			{
				root["buffers"] = new JArray(new JObject { ["byteLength"] = bin.Length });
			}
			byte[] json = Encoding.UTF8.GetBytes(root.ToString(Formatting.None));
			int jsonPad = (4 - json.Length % 4) % 4;
			using (FileStream fs = File.Create(tmp))
			using (BinaryWriter w = new BinaryWriter(fs))
			{
				long total = 12 + 8 + json.Length + jsonPad + (bin.Length > 0 ? 8 + bin.Length : 0);
				w.Write(0x46546C67u);   // "glTF"
				w.Write(2u);
				w.Write((uint)total);
				w.Write((uint)(json.Length + jsonPad));
				w.Write(0x4E4F534Au);   // "JSON"
				w.Write(json);
				for (int i = 0; i < jsonPad; i++) w.Write((byte)0x20);
				if (bin.Length > 0)
				{
					w.Write((uint)bin.Length);
					w.Write(0x004E4942u);   // "BIN\0"
					bin.Position = 0;
					bin.CopyTo(fs);
				}
			}
		}
		else
		{
			string binName = baseName + ".bin";
			if (bin.Length > 0)
			{
				root["buffers"] = new JArray(new JObject { ["byteLength"] = bin.Length, ["uri"] = Uri.EscapeDataString(binName) });
				File.WriteAllBytes(Path.Combine(dirOut, binName), bin.ToArray());
			}
			File.WriteAllText(tmp, root.ToString(Formatting.Indented));
		}
		// replace in one step: the live link on the other side never reads a half-written file
		File.Move(tmp, path, overwrite: true);
	}

	private static string SafeFile(string s)
	{
		StringBuilder b = new StringBuilder();
		foreach (char c in s)
		{
			b.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_');
		}
		return b.Length > 80 ? b.ToString(0, 80) : b.ToString();
	}

	// ------------------------------------------------------------------ reader

	/// <summary>searchDir: where pictures named by file only are looked for as well (the folder of the FBX a temporary glb was made from).</summary>
	public static GltfDoc Load(string path, string? searchDir = null)
	{
		byte[] file = File.ReadAllBytes(path);
		string dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
		JObject root;
		byte[]? glbBin = null;
		if (file.Length >= 12 && BitConverter.ToUInt32(file, 0) == 0x46546C67u)
		{
			int off = 12;
			string? json = null;
			while (off + 8 <= file.Length)
			{
				int len = BitConverter.ToInt32(file, off);
				uint type = BitConverter.ToUInt32(file, off + 4);
				if (len < 0 || off + 8 + len > file.Length)
				{
					break;
				}
				if (type == 0x4E4F534Au)
				{
					json = Encoding.UTF8.GetString(file, off + 8, len);
				}
				else if (type == 0x004E4942u)
				{
					glbBin = new byte[len];
					Buffer.BlockCopy(file, off + 8, glbBin, 0, len);
				}
				off += 8 + len;
			}
			root = JObject.Parse(json ?? throw new InvalidDataException("glb without a JSON chunk"));
		}
		else
		{
			root = JObject.Parse(Encoding.UTF8.GetString(file).TrimStart('﻿'));
		}

		List<byte[]> buffers = new List<byte[]>();
		foreach (JToken b in root["buffers"] as JArray ?? new JArray())
		{
			string? uri = (string?)b["uri"];
			if (uri == null)
			{
				buffers.Add(glbBin ?? Array.Empty<byte>());
			}
			else if (uri.StartsWith("data:", StringComparison.Ordinal))
			{
				int comma = uri.IndexOf(',');
				buffers.Add(Convert.FromBase64String(uri.Substring(comma + 1)));
			}
			else
			{
				buffers.Add(File.ReadAllBytes(Path.Combine(dir, Uri.UnescapeDataString(uri))));
			}
		}
		JArray views = root["bufferViews"] as JArray ?? new JArray();
		JArray accs = root["accessors"] as JArray ?? new JArray();

		int Comps(string t) => t switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => 1 };
		int CSize(int ct) => ct switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
		double[] ReadAcc(int ai)
		{
			JObject a = (JObject)accs[ai];
			int count = (int)a["count"]!;
			int comps = Comps((string)a["type"]!);
			int ct = (int)a["componentType"]!;
			bool norm = (bool?)a["normalized"] ?? false;
			double[] o = new double[count * comps];
			if (a["bufferView"] == null)
			{
				return o;
			}
			JObject v = (JObject)views[(int)a["bufferView"]!];
			byte[] buf = buffers[(int?)v["buffer"] ?? 0];
			int start = ((int?)v["byteOffset"] ?? 0) + ((int?)a["byteOffset"] ?? 0);
			int cs = CSize(ct);
			int stride = (int?)v["byteStride"] ?? cs * comps;
			for (int i = 0; i < count; i++)
			{
				for (int c = 0; c < comps; c++)
				{
					int p = start + i * stride + c * cs;
					double x = ct switch
					{
						5126 => BitConverter.ToSingle(buf, p),
						5125 => BitConverter.ToUInt32(buf, p),
						5123 => BitConverter.ToUInt16(buf, p),
						5122 => BitConverter.ToInt16(buf, p),
						5121 => buf[p],
						5120 => (sbyte)buf[p],
						_ => 0
					};
					if (norm)
					{
						x = ct switch { 5121 => x / 255.0, 5123 => x / 65535.0, 5120 => Math.Max(x / 127.0, -1), 5122 => Math.Max(x / 32767.0, -1), _ => x };
					}
					o[i * comps + c] = x;
				}
			}
			return o;
		}

		GltfDoc d = new GltfDoc();
		foreach (JToken ji in root["images"] as JArray ?? new JArray())
		{
			Image im = new Image { Name = (string?)ji["name"] ?? (string?)ji["uri"] ?? "" };
			try
			{
				string? uri = (string?)ji["uri"];
				if (ji["bufferView"] != null)
				{
					JObject v = (JObject)views[(int)ji["bufferView"]!];
					im.Png = buffers[(int?)v["buffer"] ?? 0].AsSpan((int?)v["byteOffset"] ?? 0, (int)v["byteLength"]!).ToArray();
				}
				else if (uri != null && uri.StartsWith("data:", StringComparison.Ordinal))
				{
					im.Png = Convert.FromBase64String(uri.Substring(uri.IndexOf(',') + 1));
				}
				else if (uri != null)
				{
					string u = Uri.UnescapeDataString(uri), leaf = Path.GetFileName(u.Replace('\\', '/'));
					foreach (string f in new[] { dir, searchDir }.Where(x => x != null).SelectMany(x => new[] { Path.Combine(x!, u), Path.Combine(x!, leaf), Path.Combine(x!, "textures", leaf) }))
					{
						if (File.Exists(f))
						{
							im.Png = File.ReadAllBytes(f);
							break;
						}
					}
				}
			}
			catch (Exception ex)
			{
				Log.Warn($"picture '{im.Name}': {ex.Message}");
			}
			d.Images.Add(im);
		}
		foreach (JToken jm in root["materials"] as JArray ?? new JArray())
		{
			Mat m = new Mat { Name = (string?)jm["name"] ?? "" };
			if (jm["pbrMetallicRoughness"]?["baseColorFactor"] is JArray bc && bc.Count == 4)
			{
				m.BaseColor = new Vector4((float)bc[0], (float)bc[1], (float)bc[2], (float)bc[3]);
			}
			m.Rough = (float?)jm["pbrMetallicRoughness"]?["roughnessFactor"] ?? 1f;
			m.Metal = (float?)jm["pbrMetallicRoughness"]?["metallicFactor"] ?? 1f;
			TexRef? Tex(JToken? t)
			{
				if ((int?)t?["index"] is not int ti || root["textures"] is not JArray texs || ti < 0 || ti >= texs.Count)
				{
					return null;
				}
				TexRef r = new TexRef { Image = (int?)texs[ti]["source"] ?? (int?)texs[ti]["extensions"]?["EXT_texture_webp"]?["source"] ?? -1, Uv = (int?)t["texCoord"] ?? 0 };
				if (t["extensions"]?["KHR_texture_transform"] is JObject x)
				{
					r.Uv = (int?)x["texCoord"] ?? r.Uv;
					r.Rotation = (float?)x["rotation"] ?? 0f;
					r.Offset = x["offset"] is JArray f && f.Count == 2 ? new Vector2((float)f[0], (float)f[1]) : Vector2.Zero;
					r.Scale = x["scale"] is JArray s && s.Count == 2 ? new Vector2((float)s[0], (float)s[1]) : Vector2.One;
				}
				return r;
			}
			JToken? spec = jm["extensions"]?["KHR_materials_pbrSpecularGlossiness"];   // older exporters
			if (spec != null)
			{
				m.Base = Tex(spec["diffuseTexture"]);
				m.BaseColor = spec["diffuseFactor"] is JArray df && df.Count == 4 ? new Vector4((float)df[0], (float)df[1], (float)df[2], (float)df[3]) : m.BaseColor;
				m.Rough = 1f - ((float?)spec["glossinessFactor"] ?? 1f);
				m.Metal = 0f;
			}
			m.Base ??= Tex(jm["pbrMetallicRoughness"]?["baseColorTexture"]);
			m.MetalRough = Tex(jm["pbrMetallicRoughness"]?["metallicRoughnessTexture"]);
			m.NormalTex = Tex(jm["normalTexture"]);
			m.NormalScale = (float?)jm["normalTexture"]?["scale"] ?? 1f;
			m.OcclusionTex = Tex(jm["occlusionTexture"]);
			m.Occlusion = (float?)jm["occlusionTexture"]?["strength"] ?? 1f;
			m.Glow = Tex(jm["emissiveTexture"]);
			m.Cutoff = (float?)jm["alphaCutoff"] ?? 0.5f;
			if (jm["emissiveFactor"] is JArray ef && ef.Count == 3)
			{
				m.Emissive = new Vector3((float)ef[0], (float)ef[1], (float)ef[2]) * ((float?)jm["extensions"]?["KHR_materials_emissive_strength"]?["emissiveStrength"] ?? 1f);
			}
			m.Image = m.Base?.Image ?? -1;
			m.AlphaMode = (string?)jm["alphaMode"] ?? "OPAQUE";
			m.DoubleSided = (bool?)jm["doubleSided"] ?? false;
			d.Materials.Add(m);
		}
		foreach (JToken jm in root["meshes"] as JArray ?? new JArray())
		{
			Mesh m = new Mesh { Name = (string?)jm["name"] ?? "" };
			foreach (JToken jp in jm["primitives"] as JArray ?? new JArray())
			{
				int mode = (int?)jp["mode"] ?? 4;
				JObject? attrs = jp["attributes"] as JObject;
				if (attrs?["POSITION"] == null || (mode != 4 && mode != 5 && mode != 6))
				{
					continue;
				}
				double[] pos = ReadAcc((int)attrs["POSITION"]!);
				Prim p = new Prim { Pos = pos.Select(x => (float)x).ToArray(), Material = (int?)jp["material"] ?? -1 };
				if (attrs["TEXCOORD_0"] != null)
				{
					p.Uv = ReadAcc((int)attrs["TEXCOORD_0"]!).Select(x => (float)x).ToArray();
				}
				if (attrs["TEXCOORD_1"] != null)
				{
					p.Uv1 = ReadAcc((int)attrs["TEXCOORD_1"]!).Select(x => (float)x).ToArray();
				}
				if (attrs["NORMAL"] != null)
				{
					p.Normal = ReadAcc((int)attrs["NORMAL"]!).Select(x => (float)x).ToArray();
				}
				int n = pos.Length / 3;
				int[] idx = jp["indices"] != null ? ReadAcc((int)jp["indices"]!).Select(x => (int)x).ToArray() : Enumerable.Range(0, n).ToArray();
				if (mode == 5 || mode == 6)
				{
					List<int> t = new List<int>();
					for (int i = 2; i < idx.Length; i++)
					{
						if (mode == 5)
						{
							if (i % 2 == 0) t.AddRange(new[] { idx[i - 2], idx[i - 1], idx[i] });
							else t.AddRange(new[] { idx[i - 1], idx[i - 2], idx[i] });
						}
						else
						{
							t.AddRange(new[] { idx[0], idx[i - 1], idx[i] });
						}
					}
					idx = t.ToArray();
				}
				p.Idx = idx;
				m.Prims.Add(p);
			}
			d.Meshes.Add(m);
		}
		foreach (JToken jn in root["nodes"] as JArray ?? new JArray())
		{
			Node n = new Node { Name = (string?)jn["name"] ?? "", Mesh = (int?)jn["mesh"] ?? -1, Extras = jn["extras"] as JObject };
			if (jn["matrix"] is JArray mx && mx.Count == 16)
			{
				float[] f = mx.Select(x => (float)x).ToArray();
				n.Matrix = new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
			}
			else
			{
				if (jn["translation"] is JArray t && t.Count == 3) n.T = new Vector3((float)t[0], (float)t[1], (float)t[2]);
				if (jn["rotation"] is JArray r && r.Count == 4) n.R = new Quaternion((float)r[0], (float)r[1], (float)r[2], (float)r[3]);
				if (jn["scale"] is JArray s && s.Count == 3) n.S = new Vector3((float)s[0], (float)s[1], (float)s[2]);
			}
			foreach (JToken c in jn["children"] as JArray ?? new JArray())
			{
				n.Children.Add((int)c);
			}
			d.Nodes.Add(n);
		}
		int sceneIdx = (int?)root["scene"] ?? 0;
		JArray scenes = root["scenes"] as JArray ?? new JArray();
		if (sceneIdx < scenes.Count)
		{
			foreach (JToken r in scenes[sceneIdx]["nodes"] as JArray ?? new JArray())
			{
				d.Roots.Add((int)r);
			}
			d.SceneExtras = scenes[sceneIdx]["extras"] as JObject;
		}
		else
		{
			int[] par = d.Parents();
			d.Roots.AddRange(Enumerable.Range(0, d.Nodes.Count).Where(i => par[i] < 0));
		}
		d.Generator = (string?)root["asset"]?["generator"] ?? "";
		return d;
	}
}

/// <summary>Minimal PNG writer (RGBA8, zlib via System.IO.Compression, filter "Sub" per row).</summary>
public static class PngWriter
{
	private static readonly uint[] Crc = Enumerable.Range(0, 256).Select(n =>
	{
		uint c = (uint)n;
		for (int k = 0; k < 8; k++)
		{
			c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
		}
		return c;
	}).ToArray();

	public static byte[] Encode(byte[] rgba, int w, int h, bool alpha = true)
	{
		int bpp = alpha ? 4 : 3;
		byte[] raw = new byte[(w * bpp + 1) * h];
		int o = 0;
		for (int y = 0; y < h; y++)
		{
			raw[o++] = 1;   // Sub
			int row = y * w * 4;
			for (int x = 0; x < w; x++)
			{
				for (int c = 0; c < bpp; c++)
				{
					int cur = rgba[row + x * 4 + c];
					int left = x > 0 ? rgba[row + (x - 1) * 4 + c] : 0;
					raw[o++] = (byte)(cur - left);
				}
			}
		}
		MemoryStream z = new MemoryStream();
		using (ZLibStream zs = new ZLibStream(z, CompressionLevel.Fastest, leaveOpen: true))
		{
			zs.Write(raw, 0, raw.Length);
		}
		MemoryStream png = new MemoryStream();
		png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
		byte[] ihdr = new byte[13];
		WriteBE(ihdr, 0, (uint)w);
		WriteBE(ihdr, 4, (uint)h);
		ihdr[8] = 8;
		ihdr[9] = (byte)(alpha ? 6 : 2);
		Chunk(png, "IHDR", ihdr);
		Chunk(png, "IDAT", z.ToArray());
		Chunk(png, "IEND", Array.Empty<byte>());
		return png.ToArray();
	}

	private static void WriteBE(byte[] b, int o, uint v)
	{
		b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
	}

	private static void Chunk(Stream s, string type, byte[] data)
	{
		byte[] len = new byte[4];
		WriteBE(len, 0, (uint)data.Length);
		s.Write(len);
		byte[] t = Encoding.ASCII.GetBytes(type);
		s.Write(t);
		s.Write(data);
		uint c = 0xFFFFFFFFu;
		foreach (byte b in t) c = Crc[(c ^ b) & 0xFF] ^ (c >> 8);
		foreach (byte b in data) c = Crc[(c ^ b) & 0xFF] ^ (c >> 8);
		byte[] cb = new byte[4];
		WriteBE(cb, 0, c ^ 0xFFFFFFFFu);
		s.Write(cb);
	}
}
