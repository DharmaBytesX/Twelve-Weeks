using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace TLOUSceneEditor.Core;

/// <summary>layered (physical-blend.fx) materials drawn the way the game blends them.
///
/// A physical-blend material has up to 8 colour layers (g_tNdFetchBaseColor01Map .. 08). Its compiled pixel shader computes a weight per
/// layer from the vertex colour streams (and height masks) and blends them in order: colour = lerp(colour, layer, w), or for a "-tint"
/// colour swatch layer colour = lerp(colour, colour * swatch, w). sdk/layer_blend.py reads those weight formulas out of each material's
/// shader (resources/layer-blend.tsv). The editor's renderer has one UV set, no vertex colours and no custom shaders, so the blend is
/// approximated per triangle: every vertex evaluates the weights, the triangle draws the layer that contributes most (with that layer's
/// UV set / tiling, and the swatch tint multiplied into its texture).
///
/// Vertex shader input slots (measured on the vertex shaders): 1 = UV0, 2 = UV (stream semantic 0x0c), 4 = UV (0x0b), 7 = colour set 0
/// (semantic 4), 8 = colour set 1 (semantic 6). Height / mask texture samples count as 0.5; a layer whose weight needs per-draw constants
/// is left out by the extractor.</summary>
public static class LayerBlend
{
	public sealed class Layer
	{
		public string Slot = "";        // g_tNdFetchBaseColorNNMap
		public bool Multiply;
		public int UvSlot = 1, CompU, CompV = 1;
		public float ScaleU = 1, ScaleV = 1;
		public Node Weight = new Node { Op = "c", Value = 1 };
	}

	public sealed class Node
	{
		public string Op = "c";
		public float Value;
		public int Slot, Comp;
		public Node[] Args = Array.Empty<Node>();
	}

	private static Dictionary<ulong, Layer[]>? _table;
	private static readonly object _lock = new object();

	public static int SlotOfSemantic(int sem) => sem switch
	{
		4 => 7,
		6 => 8,
		0x0C => 2,
		0x0B => 4,
		_ => -1
	};

	public static Dictionary<ulong, Layer[]> Table
	{
		get
		{
			lock (_lock)
			{
				if (_table != null)
				{
					return _table;
				}
				_table = new Dictionary<ulong, Layer[]>();
				string f = Path.Combine(AppPaths.ResourcesDirectory, "layer-blend.tsv");
				if (Environment.GetEnvironmentVariable("T2R_EDITOR_NOLAYERS") == "1" || !File.Exists(f))
				{
					Log.Info("Layered materials: resources/layer-blend.tsv not used, physical-blend materials draw their first layer only.");
					return _table;
				}
				int bad = 0;
				foreach (string line in File.ReadLines(f))
				{
					string[] c = line.Split('\t');
					if (c.Length < 3 || !ulong.TryParse(c[0], NumberStyles.HexNumber, null, out ulong id))
					{
						continue;
					}
					try
					{
						_table[id] = c[2].Split(';').Select(ParseLayer).ToArray();
					}
					catch (Exception)
					{
						bad++;
					}
				}
				Log.Info($"Layered materials: {_table.Count} physical-blend material(s) in resources/layer-blend.tsv" + (bad > 0 ? $", {bad} unreadable" : ""));
				return _table;
			}
		}
	}

	/// <summary>Should the parser keep a submesh's colour / extra UV streams? 0 = material not known yet (placeholder resolution).</summary>
	public static bool Wants(ulong materialId) => Table.Count > 0 && (materialId == 0 || Table.ContainsKey(materialId));

	private static Layer ParseLayer(string s)
	{
		string[] p = s.Split('|');
		string[] uv = p[2].Split(',');
		int pos = 0;
		return new Layer
		{
			Slot = "g_tNdFetchBaseColor" + p[0] + "Map",
			Multiply = p[1] == "mul",
			UvSlot = int.Parse(uv[0], CultureInfo.InvariantCulture),
			CompU = int.Parse(uv[1], CultureInfo.InvariantCulture),
			CompV = int.Parse(uv[2], CultureInfo.InvariantCulture),
			ScaleU = float.Parse(uv[3], CultureInfo.InvariantCulture),
			ScaleV = float.Parse(uv[4], CultureInfo.InvariantCulture),
			Weight = ParseNode(p[3], ref pos)
		};
	}

	private static Node ParseNode(string s, ref int pos)
	{
		int st = pos;
		while (pos < s.Length && s[pos] != '(' && s[pos] != ',' && s[pos] != ')')
		{
			pos++;
		}
		string tok = s.Substring(st, pos - st);
		if (pos >= s.Length || s[pos] != '(')
		{
			return new Node { Op = "c", Value = float.Parse(tok, NumberStyles.Float, CultureInfo.InvariantCulture) };
		}
		pos++;   // (
		List<Node> args = new List<Node>();
		if (tok == "v")
		{
			int c1 = s.IndexOf(',', pos), c2 = s.IndexOf(')', pos);
			Node v = new Node { Op = "v", Slot = int.Parse(s.Substring(pos, c1 - pos), CultureInfo.InvariantCulture), Comp = int.Parse(s.Substring(c1 + 1, c2 - c1 - 1), CultureInfo.InvariantCulture) };
			pos = c2 + 1;
			return v;
		}
		while (true)
		{
			args.Add(ParseNode(s, ref pos));
			if (pos >= s.Length)
			{
				throw new FormatException("unterminated");
			}
			if (s[pos] == ',')
			{
				pos++;
				continue;
			}
			pos++;   // )
			break;
		}
		return new Node { Op = tok, Args = args.ToArray() };
	}

	private static float Eval(Node n, Func<int, int, float> v)
	{
		switch (n.Op)
		{
		case "c":
			return n.Value;
		case "v":
			return v(n.Slot, n.Comp);
		}
		float a = Eval(n.Args[0], v);
		switch (n.Op)
		{
		case "sat":
			return Math.Clamp(a, 0f, 1f);
		case "abs":
			return Math.Abs(a);
		case "sel":
			return a != 0f ? Eval(n.Args[1], v) : Eval(n.Args[2], v);
		}
		float b = n.Args.Length > 1 ? Eval(n.Args[1], v) : 0f;
		return n.Op switch
		{
			"add" => a + b,
			"sub" => a - b,
			"mul" => a * b,
			"div" => b != 0f ? a / b : 0f,
			"min" => Math.Min(a, b),
			"max" => Math.Max(a, b),
			"lt" => a < b ? 1f : 0f,
			"gt" => a > b ? 1f : 0f,
			"le" => a <= b ? 1f : 0f,
			"ge" => a >= b ? 1f : 0f,
			"eq" => a == b ? 1f : 0f,
			"ne" => a != b ? 1f : 0f,
			_ => 0f
		};
	}

	// ------------------------------------------------------------------ split

	private sealed class SplitResult
	{
		public MapMaterial? For;
		public List<MeshData>? Parts;
	}

	private static readonly ConditionalWeakTable<MeshData, SplitResult> _splits = new ConditionalWeakTable<MeshData, SplitResult>();
	private static readonly ConcurrentDictionary<(MapMaterial, string, int), MapMaterial> _layerMats = new ConcurrentDictionary<(MapMaterial, string, int), MapMaterial>();

	/// <summary>Every layer material made so far (the Textured full-size texture pass loads their textures too).</summary>
	public static IEnumerable<MapMaterial> LayerMaterials => _layerMats.Values;

	public static int SplitMeshes, SplitParts, TintedParts;

	/// <summary>Map closed: forget the layer materials (their textures belong to the old level).</summary>
	public static void Reset()
	{
		_layerMats.Clear();
		SplitMeshes = SplitParts = TintedParts = 0;
	}

	/// <summary>The submesh as per-layer parts, or null when it draws as it is (not layered, or one layer on UV0 everywhere).</summary>
	public static List<MeshData>? Parts(MeshData md)
	{
		MapMaterial? mat = md.Material;
		if (mat == null || mat.LayerOf != null || md.Indices.Count < 3 || md.Vertices.Count == 0)
		{
			return null;
		}
		if (_splits.TryGetValue(md, out SplitResult? known) && ReferenceEquals(known.For, mat))
		{
			return known.Parts;
		}
		List<MeshData>? parts = null;
		try
		{
			parts = Split(md, mat);
		}
		catch (Exception ex)
		{
			Log.Warn($"Layered material {mat.Name}: {ex.Message}");
		}
		_splits.AddOrUpdate(md, new SplitResult { For = mat, Parts = parts });
		return parts;
	}

	private static List<MeshData>? Split(MeshData md, MapMaterial mat)
	{
		if (mat.Id == 0 || !Table.TryGetValue(mat.Id, out Layer[]? layers) || mat.LayerTextures == null)
		{
			return null;
		}
		int nv = md.Vertices.Count;
		Dictionary<int, float[]> st = md.Streams ?? new Dictionary<int, float[]>();
		float In(int i, int slot, int comp)
		{
			if (slot == 1)
			{
				return md.UVs != null && i < md.UVs.Count ? (comp == 0 ? md.UVs[i].X : comp == 1 ? md.UVs[i].Y : 0f) : 0f;
			}
			return st.TryGetValue(slot, out float[]? a) && i * 4 + comp < a.Length ? a[i * 4 + comp] : 0f;   // a missing stream reads 0 (the VS writes 0)
		}
		// layers the editor can draw: a colour texture in the pak (the multiply layers only tint)
		int nl = layers.Length;
		bool[] drawable = new bool[nl];
		for (int k = 0; k < nl; k++)
		{
			drawable[k] = !layers[k].Multiply && mat.LayerTextures.ContainsKey(layers[k].Slot);
		}
		if (!drawable.Any(x => x))
		{
			return null;
		}
		// per vertex: contribution of every lerp layer, tint (sRGB multiplier) under each layer
		float[] contrib = new float[nv * nl];
		Vector3[] tint = new Vector3[nv * nl];
		float[] w = new float[nl];
		bool anyTint = false;
		for (int i = 0; i < nv; i++)
		{
			int vi = i;
			for (int k = 0; k < nl; k++)
			{
				w[k] = Math.Clamp(Eval(layers[k].Weight, (s, c) => In(vi, s, c)), 0f, 1f);
			}
			for (int k = 0; k < nl; k++)
			{
				tint[i * nl + k] = Vector3.One;
			}
			for (int k = 0; k < nl; k++)
			{
				if (layers[k].Multiply)
				{
					if (w[k] <= 0f || !mat.LayerTextures.TryGetValue(layers[k].Slot, out MapTexture? sw))
					{
						continue;
					}
					Vector3 s = SampleSrgb(sw, LayerUv(layers[k], vi, In));
					Vector3 f = Vector3.Lerp(Vector3.One, s, w[k]);
					for (int j = 0; j < k; j++)
					{
						tint[i * nl + j] *= f;   // tints what is drawn so far
					}
					anyTint = true;
					continue;
				}
				for (int j = 0; j < k; j++)
				{
					contrib[i * nl + j] *= 1f - w[k];
				}
				contrib[i * nl + k] = w[k];
			}
		}
		// per triangle: the drawable layer that contributes most (the first drawable one when none does)
		int first = Array.IndexOf(drawable, true);
		Dictionary<(int, int), List<int>> groups = new Dictionary<(int, int), List<int>>();
		Dictionary<int, Vector3> tintOf = new Dictionary<int, Vector3>();
		for (int t = 0; t + 2 < md.Indices.Count; t += 3)
		{
			int a = md.Indices[t], b = md.Indices[t + 1], c = md.Indices[t + 2];
			if (a >= nv || b >= nv || c >= nv)
			{
				continue;
			}
			int best = first;
			float bw = 1e-4f;
			for (int k = 0; k < nl; k++)
			{
				if (!drawable[k])
				{
					continue;
				}
				float s = contrib[a * nl + k] + contrib[b * nl + k] + contrib[c * nl + k];
				if (s > bw)
				{
					bw = s;
					best = k;
				}
			}
			int tk = 0;
			if (anyTint)
			{
				Vector3 tv = (tint[a * nl + best] + tint[b * nl + best] + tint[c * nl + best]) / 3f;
				tk = TintKey(tv);
				if (tk != TintKey(Vector3.One))
				{
					tintOf[tk] = tv;
				}
				else
				{
					tk = 0;
				}
			}
			if (!groups.TryGetValue((best, tk), out List<int>? l))
			{
				groups[(best, tk)] = l = new List<int>();
			}
			l.Add(a);
			l.Add(b);
			l.Add(c);
		}
		if (groups.Count == 0)
		{
			return null;
		}
		if (groups.Count == 1)
		{
			(int k0, int t0) = groups.Keys.First();
			Layer L0 = layers[k0];
			bool sameAsBefore = t0 == 0 && L0.UvSlot == 1 && L0.CompU == 0 && L0.CompV == 1 && L0.ScaleU == 1 && L0.ScaleV == 1
				&& mat.Albedo != null && mat.LayerTextures.TryGetValue(L0.Slot, out MapTexture? t0x) && ReferenceEquals(t0x, mat.Albedo);
			if (sameAsBefore)
			{
				return null;
			}
		}
		Dictionary<int, List<Vector2>> uvOf = new Dictionary<int, List<Vector2>>();
		List<MeshData> parts = new List<MeshData>();
		foreach (KeyValuePair<(int, int), List<int>> g in groups.OrderBy(x => x.Key.Item1))
		{
			int k = g.Key.Item1;
			Layer L = layers[k];
			if (!uvOf.TryGetValue(k, out List<Vector2>? uvs))
			{
				uvs = new List<Vector2>(nv);
				for (int i = 0; i < nv; i++)
				{
					uvs.Add(LayerUv(L, i, In));
				}
				uvOf[k] = uvs;
			}
			Vector3? tv = g.Key.Item2 != 0 ? tintOf[g.Key.Item2] : null;
			MapMaterial lm = _layerMats.GetOrAdd((mat, L.Slot, g.Key.Item2), _ => new MapMaterial
			{
				Name = mat.Name + " [layer " + L.Slot.Substring(19, 2) + (tv.HasValue ? " tint" : "") + "]",
				Albedo = mat.LayerTextures[L.Slot],
				Opacity = mat.Opacity,
				AlphaTested = mat.AlphaTested,
				BaseColor = mat.BaseColor,
				Slots = mat.Slots,
				Id = mat.Id,
				LayerOf = mat,
				Tint = tv
			});
			parts.Add(new MeshData { Name = md.Name, SourcePath = md.SourcePath, FileOffset = md.FileOffset, HdrMin = md.HdrMin, HdrMax = md.HdrMax, Vertices = md.Vertices, Indices = g.Value, UVs = uvs, Material = lm, MaterialId = md.MaterialId });
			if (tv.HasValue)
			{
				TintedParts++;
			}
		}
		SplitMeshes++;
		SplitParts += parts.Count;
		return parts;
	}

	private static Vector2 LayerUv(Layer L, int i, Func<int, int, int, float> inp)
	{
		return new Vector2(inp(i, L.UvSlot, L.CompU) * L.ScaleU, inp(i, L.UvSlot, L.CompV) * L.ScaleV);
	}

	private static int TintKey(Vector3 v)
	{
		int q(float f) => Math.Clamp((int)MathF.Round(f * 31f), 0, 31);
		return 1 + (q(v.X) << 10 | q(v.Y) << 5 | q(v.Z));
	}

	/// <summary>sRGB 0..1 colour of a texture at a UV (nearest texel of the pak's stub, wrapped).</summary>
	private static Vector3 SampleSrgb(MapTexture t, Vector2 uv)
	{
		byte[]? rgba = t.Rgba();
		if (rgba == null || t.Width <= 0 || t.Height <= 0)
		{
			return Vector3.One;
		}
		float fu = uv.X - MathF.Floor(uv.X), fv = uv.Y - MathF.Floor(uv.Y);
		int x = Math.Clamp((int)(fu * t.Width), 0, t.Width - 1), y = Math.Clamp((int)(fv * t.Height), 0, t.Height - 1);
		int o = (y * t.Width + x) * 4;
		return o + 2 < rgba.Length ? new Vector3(rgba[o], rgba[o + 1], rgba[o + 2]) / 255f : Vector3.One;
	}
}
