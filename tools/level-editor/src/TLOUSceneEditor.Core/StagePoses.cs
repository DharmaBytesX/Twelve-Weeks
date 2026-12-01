using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

/// <summary>
/// CUSTOMIZE stage pose browser data (baked by a local folder, format reference read_poses.py there):
/// index.json            "looks": look -> {sex, parts, skin}; "clips": [{clip, sex m|f, pack, fps, frames, loop, file, menu loaded|unknown}]
/// looks/&lt;look&gt;.skin    "T2RS" u32 ver, vcount, icount, jointCount; vcount*3 f32 bind pos, vcount*2 f32 uv, icount u32 indices,
/// vcount*4 u16 joints, vcount*4 f32 weights; u32 partCount + per part u32 firstIndex, u32 indexCount, u8 len, name
/// clips/&lt;m|f&gt;/&lt;clip&gt;.anim "T2RA" u32 ver, frames, jointCount, f32 fps, u32 loop; frames*jointCount*12 f32 row-major 3x4 skinning matrices
/// posed = sum_i w_i * (M[j_i] * bindPos); model space metres, +Y up, facing +Z, the clip's ap at the origin (= the stand marker).
/// </summary>
public sealed class StagePoses
{
	public const string DefaultRoot = "";

	public sealed class LookInfo
	{
		public string Name = "";
		public int Sex;
		public List<string> Parts = new List<string>();
		public string SkinFile = "";
	}

	public sealed class ClipInfo
	{
		public string Clip = "";
		public int Sex;
		public string Pack = "";
		public float Fps = 30f;
		public int Frames;
		public bool Loop;
		public string File = "";
		public string Menu = "";

		public bool MenuLoaded => string.Equals(Menu, "loaded", StringComparison.OrdinalIgnoreCase);
	}

	public sealed class Skin
	{
		public int VCount, ICount, JointCount;
		public float[] Pos = Array.Empty<float>();
		public float[] Uv = Array.Empty<float>();
		public int[] Idx = Array.Empty<int>();
		public ushort[] Joints = Array.Empty<ushort>();
		public float[] Weights = Array.Empty<float>();
		public List<(int First, int Count, string Name)> Parts = new List<(int, int, string)>();
	}

	public sealed class Anim
	{
		public int Frames, JointCount;
		public float Fps;
		public bool Loop;
		public float[] M = Array.Empty<float>();
	}

	public string Root { get; private set; } = "";
	public readonly Dictionary<string, LookInfo> Looks = new Dictionary<string, LookInfo>(StringComparer.OrdinalIgnoreCase);
	public readonly List<ClipInfo> Clips = new List<ClipInfo>();
	private readonly Dictionary<string, Skin?> _skins = new Dictionary<string, Skin?>(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, Anim?> _anims = new Dictionary<string, Anim?>(StringComparer.OrdinalIgnoreCase);
	private readonly LinkedList<string> _animOrder = new LinkedList<string>();
	private const int AnimCacheSize = 8;

	private static int SexOf(string? s) => (s ?? "").Trim().StartsWith("f", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

	/// <summary>Reads index.json of `root`; null + error when it is missing / unreadable.</summary>
	public static StagePoses? Load(string root, out string error)
	{
		error = "";
		string ip = Path.Combine(root, "index.json");
		if (!System.IO.File.Exists(ip))
		{
			error = ip + " not found (the pose bake has not run yet)";
			return null;
		}
		try
		{
			JObject o = JObject.Parse(System.IO.File.ReadAllText(ip));
			StagePoses p = new StagePoses { Root = root };
			if (o["looks"] is JObject lo)
			{
				foreach (var kv in lo)
				{
					JToken v = kv.Value!;
					LookInfo li = new LookInfo { Name = kv.Key, Sex = SexOf((string?)v["sex"]), SkinFile = (string?)v["skin"] ?? "" };
					if (v["parts"] is JArray pa)
					{
						li.Parts = pa.Select(x => (string)x!).Where(x => !string.IsNullOrEmpty(x)).ToList();
					}
					p.Looks[kv.Key] = li;
				}
			}
			if (o["clips"] is JArray ca)
			{
				foreach (JToken c in ca)
				{
					ClipInfo ci = new ClipInfo
					{
						Clip = (string?)c["clip"] ?? "",
						Sex = SexOf((string?)c["sex"]),
						Pack = (string?)c["pack"] ?? "",
						Fps = (float?)c["fps"] ?? 30f,
						Frames = (int?)c["frames"] ?? 0,
						Loop = ((bool?)TryBool(c["loop"])) ?? false,
						File = (string?)c["file"] ?? "",
						Menu = (string?)c["menu"] ?? ""
					};
					if (ci.Clip.Length > 0)
					{
						p.Clips.Add(ci);
					}
				}
			}
			return p;
		}
		catch (Exception ex)
		{
			error = "index.json: " + ex.Message;
			return null;
		}
	}

	private static bool? TryBool(JToken? t)
	{
		if (t == null)
		{
			return null;
		}
		return t.Type switch
		{
			JTokenType.Boolean => (bool)t,
			JTokenType.Integer => (long)t != 0,
			JTokenType.Float => (double)t != 0,
			JTokenType.String => ((string?)t ?? "") is "1" or "true" or "True" or "yes",
			_ => null
		};
	}

	private string Resolve(string file, string fallback) => file.Length > 0 ? (Path.IsPathRooted(file) ? file : Path.Combine(Root, file.Replace('/', Path.DirectorySeparatorChar))) : Path.Combine(Root, fallback);

	public ClipInfo? FindClip(int sex, string clip) => Clips.FirstOrDefault(c => c.Sex == sex && c.Clip == clip) ?? Clips.FirstOrDefault(c => c.Clip == clip);

	/// <summary>The look's skin (cached); null when the look is not baked or the file is bad (logged).</summary>
	public Skin? GetSkin(string look)
	{
		if (_skins.TryGetValue(look, out Skin? s))
		{
			return s;
		}
		s = null;
		try
		{
			string f = Resolve(Looks.TryGetValue(look, out LookInfo? li) ? li.SkinFile : "", Path.Combine("looks", look + ".skin"));
			if (System.IO.File.Exists(f))
			{
				s = ReadSkin(f);
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"stage poses: skin of {look}: {ex.Message}");
		}
		_skins[look] = s;
		return s;
	}

	public Anim? GetAnim(int sex, string clip)
	{
		string key = sex + "/" + clip;
		if (_anims.TryGetValue(key, out Anim? a))
		{
			_animOrder.Remove(key);
			_animOrder.AddFirst(key);
			return a;
		}
		a = null;
		try
		{
			ClipInfo? ci = FindClip(sex, clip);
			string f = Resolve(ci?.File ?? "", Path.Combine("clips", sex == 1 ? "f" : "m", clip + ".anim"));
			if (System.IO.File.Exists(f))
			{
				a = ReadAnim(f);
			}
			else
			{
				Log.Warn($"stage poses: {f} not found");
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"stage poses: clip {clip}: {ex.Message}");
		}
		_anims[key] = a;
		_animOrder.AddFirst(key);
		while (_animOrder.Count > AnimCacheSize)
		{
			_anims.Remove(_animOrder.Last!.Value);
			_animOrder.RemoveLast();
		}
		return a;
	}

	public static Skin ReadSkin(string path)
	{
		using BinaryReader r = new BinaryReader(System.IO.File.OpenRead(path));
		if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "T2RS")
		{
			throw new InvalidDataException("not a T2RS skin");
		}
		uint ver = r.ReadUInt32();
		if (ver != 1)
		{
			throw new InvalidDataException($"skin version {ver}");
		}
		Skin s = new Skin { VCount = checked((int)r.ReadUInt32()), ICount = checked((int)r.ReadUInt32()), JointCount = checked((int)r.ReadUInt32()) };
		if (s.VCount <= 0 || s.VCount > 4_000_000 || s.ICount <= 0 || s.ICount > 30_000_000 || s.ICount % 3 != 0)
		{
			throw new InvalidDataException($"skin counts v {s.VCount} i {s.ICount}");
		}
		s.Pos = ReadFloats(r, s.VCount * 3);
		s.Uv = ReadFloats(r, s.VCount * 2);
		s.Idx = new int[s.ICount];
		byte[] ib = r.ReadBytes(s.ICount * 4);
		Buffer.BlockCopy(ib, 0, s.Idx, 0, ib.Length);
		s.Joints = new ushort[s.VCount * 4];
		byte[] jb = r.ReadBytes(s.VCount * 8);
		Buffer.BlockCopy(jb, 0, s.Joints, 0, jb.Length);
		s.Weights = ReadFloats(r, s.VCount * 4);
		if (r.BaseStream.Position + 4 <= r.BaseStream.Length)
		{
			uint pc = r.ReadUInt32();
			for (uint i = 0; i < pc && r.BaseStream.Position + 9 <= r.BaseStream.Length; i++)
			{
				int first = (int)r.ReadUInt32(), count = (int)r.ReadUInt32();
				int n = r.ReadByte();
				s.Parts.Add((first, count, Encoding.UTF8.GetString(r.ReadBytes(n))));
			}
		}
		for (int i = 0; i < s.ICount; i++)
		{
			if ((uint)s.Idx[i] >= (uint)s.VCount)
			{
				throw new InvalidDataException($"index {i} = {s.Idx[i]} out of range");
			}
		}
		return s;
	}

	public static Anim ReadAnim(string path)
	{
		using BinaryReader r = new BinaryReader(System.IO.File.OpenRead(path));
		if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "T2RA")
		{
			throw new InvalidDataException("not a T2RA clip");
		}
		uint ver = r.ReadUInt32();
		if (ver != 1)
		{
			throw new InvalidDataException($"clip version {ver}");
		}
		Anim a = new Anim { Frames = checked((int)r.ReadUInt32()), JointCount = checked((int)r.ReadUInt32()), Fps = r.ReadSingle(), Loop = r.ReadUInt32() != 0 };
		if (a.Frames <= 0 || a.JointCount <= 0 || (long)a.Frames * a.JointCount * 12 > 200_000_000)
		{
			throw new InvalidDataException($"clip counts frames {a.Frames} joints {a.JointCount}");
		}
		if (!(a.Fps > 0f && a.Fps < 1000f))
		{
			a.Fps = 30f;
		}
		a.M = ReadFloats(r, a.Frames * a.JointCount * 12);
		return a;
	}

	private static float[] ReadFloats(BinaryReader r, int n)
	{
		byte[] b = r.ReadBytes(n * 4);
		if (b.Length != n * 4)
		{
			throw new EndOfStreamException($"wanted {n} floats");
		}
		float[] f = new float[n];
		Buffer.BlockCopy(b, 0, f, 0, b.Length);
		return f;
	}

	/// <summary>Linear blend skinning of frame `frame` (clamped) into `outPos` (vcount); a null clip = the bind pose. Joints the clip lacks stay in bind.</summary>
	public static void Pose(Skin s, Anim? a, int frame, Vector3[] outPos)
	{
		float[] bp = s.Pos;
		if (a == null)
		{
			for (int v = 0; v < s.VCount; v++)
			{
				outPos[v] = new Vector3(bp[v * 3], bp[v * 3 + 1], bp[v * 3 + 2]);
			}
			return;
		}
		int f = Math.Clamp(frame, 0, a.Frames - 1);
		int baseM = f * a.JointCount * 12;
		float[] m = a.M;
		int jc = a.JointCount;
		Parallel.For(0, (s.VCount + 4095) / 4096, chunk =>
		{
			int end = Math.Min(s.VCount, (chunk + 1) * 4096);
			for (int v = chunk * 4096; v < end; v++)
			{
				float x = bp[v * 3], y = bp[v * 3 + 1], z = bp[v * 3 + 2];
				float ox = 0f, oy = 0f, oz = 0f, ws = 0f;
				for (int k = 0; k < 4; k++)
				{
					float w = s.Weights[v * 4 + k];
					if (w <= 0f)
					{
						continue;
					}
					int j = s.Joints[v * 4 + k];
					ws += w;
					if (j >= jc)
					{
						ox += w * x;
						oy += w * y;
						oz += w * z;
						continue;
					}
					int o = baseM + j * 12;
					ox += w * (m[o] * x + m[o + 1] * y + m[o + 2] * z + m[o + 3]);
					oy += w * (m[o + 4] * x + m[o + 5] * y + m[o + 6] * z + m[o + 7]);
					oz += w * (m[o + 8] * x + m[o + 9] * y + m[o + 10] * z + m[o + 11]);
				}
				outPos[v] = ws > 1e-6f ? new Vector3(ox / ws, oy / ws, oz / ws) : new Vector3(x, y, z);
			}
		});
	}

	/// <summary>Bounds of a posed vertex set (for the self-test and the proxy fallback).</summary>
	public static (Vector3 Min, Vector3 Max) Bounds(Vector3[] p, int n)
	{
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		for (int i = 0; i < n; i++)
		{
			lo = Vector3.Min(lo, p[i]);
			hi = Vector3.Max(hi, p[i]);
		}
		return (lo, hi);
	}
}
