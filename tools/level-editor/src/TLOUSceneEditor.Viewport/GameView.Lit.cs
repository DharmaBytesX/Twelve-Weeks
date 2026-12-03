using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>Game view: surfaces that are not the game's own (imported models, Project materials) and pieces cut out of level meshes.</summary>
public sealed partial class GameView
{
	/// <summary>A mesh with texture coordinates. Verts = position, normal, uv, second uv (10 numbers each).</summary>
	internal sealed class LitMesh
	{
		private static int _next = 1;
		public readonly int Id = _next++;
		public readonly float[] Verts;
		public readonly int[] Idx;
		public readonly Vector3 Center;
		public readonly float Radius;

		public LitMesh(float[] verts, int[] idx)
		{
			Verts = verts;
			Idx = idx;
			Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
			for (int i = 0; i + 2 < verts.Length; i += 10)
			{
				Vector3 p = new Vector3(verts[i], verts[i + 1], verts[i + 2]);
				lo = Vector3.Min(lo, p);
				hi = Vector3.Max(hi, p);
			}
			Center = (lo + hi) * 0.5f;
			Radius = (hi - lo).Length() * 0.5f;
		}

		/// <summary>Null = nothing to draw.</summary>
		public static LitMesh? From(IReadOnlyList<Vector3> pos, IReadOnlyList<Vector2>? uv, IReadOnlyList<int> idx, IReadOnlyList<Vector3>? normals = null, IReadOnlyList<Vector2>? uv1 = null)
		{
			if (pos.Count == 0 || idx.Count < 3)
			{
				return null;
			}
			float[] v = new float[pos.Count * 10];
			for (int i = 0; i < pos.Count; i++)
			{
				v[10 * i] = pos[i].X;
				v[10 * i + 1] = pos[i].Y;
				v[10 * i + 2] = pos[i].Z;
				if (uv != null && i < uv.Count)
				{
					v[10 * i + 6] = uv[i].X;
					v[10 * i + 7] = uv[i].Y;
				}
				if (uv1 != null && i < uv1.Count)
				{
					v[10 * i + 8] = uv1[i].X;
					v[10 * i + 9] = uv1[i].Y;
				}
			}
			int[] x = idx.Count % 3 == 0 ? idx.ToArray() : idx.Take(idx.Count / 3 * 3).ToArray();
			for (int i = 0; i + 2 < x.Length; i += 3)
			{
				Vector3 a = pos[x[i]], n = Vector3.Cross(pos[x[i + 1]] - a, pos[x[i + 2]] - a);
				for (int k = 0; k < 3; k++)
				{
					int o = 10 * x[i + k] + 3;
					v[o] += n.X;
					v[o + 1] += n.Y;
					v[o + 2] += n.Z;
				}
			}
			for (int i = 3; i < v.Length; i += 10)
			{
				Vector3 n = new Vector3(v[i], v[i + 1], v[i + 2]);
				if (normals != null && normals[i / 10].LengthSquared() > 0.25f)
				{
					n = normals[i / 10];
				}
				n = n.LengthSquared() > 1e-18f ? Vector3.Normalize(n) : Vector3.UnitY;
				v[i] = n.X;
				v[i + 1] = n.Y;
				v[i + 2] = n.Z;
			}
			return new LitMesh(v, x);
		}
	}

	/// <summary>A picture of a surface: RGBA rows from the top.</summary>
	internal sealed class LitTexture
	{
		private static int _next = 1;
		public readonly int Id = _next++;
		public readonly byte[] Rgba;
		public readonly int Width, Height;

		public LitTexture(byte[] rgba, int width, int height)
		{
			Rgba = rgba;
			Width = width;
			Height = height;
		}
	}

	/// <summary>The pictures of a surface (colour, normal, roughness + metal, glow, occlusion) and how they lie on it.</summary>
	internal sealed class LitLook
	{
		public readonly LitTexture?[] Tex = new LitTexture?[5];
		public readonly float[] Xf = new float[30];
		public int UvSet;
		public float Cutoff = 0.5f, Occlusion = 1f, NormalScale = 1f;
		public Vector3 Emissive;

		public LitLook(LitTexture? colour = null)
		{
			Tex[0] = colour;
			for (int k = 0; k < 5; k++)
			{
				Xf[6 * k] = Xf[6 * k + 4] = 1f;
			}
		}
	}

	internal const int StylePaint = 1, StyleCut = 2;

	internal static int Style(float rough, float metal, int flags) => flags | (int)(Math.Clamp(rough, 0f, 1f) * 255f) << 8 | (int)(Math.Clamp(metal, 0f, 1f) * 255f) << 16;

	private const int MaxLit = 1024, MaxLitTextures = 1024, MaxLitMeshes = 4096, MaxPieces = 512;
	private readonly List<(LitMesh Mesh, LitLook Look, uint Rgba, int Style, Matrix4x4 World)> _lit = new List<(LitMesh, LitLook, uint, int, Matrix4x4)>();
	private readonly SlotTable _litMeshes = new SlotTable(MaxLitMeshes), _litTex = new SlotTable(MaxLitTextures);
	private readonly Dictionary<object, (int Id, Model M, long Seen)> _pieces = new Dictionary<object, (int, Model, long)>();
	private readonly Stack<int> _freePieces = new Stack<int>();
	private int _nextPiece, _litHash;

	/// <summary>Imported / re-materialed surfaces and cut-out pieces drawn now.</summary>
	public int LiveLit { get; private set; }

	public int LivePieces => _pieces.Count;

	private sealed class SlotTable
	{
		private readonly int _max;
		private readonly Dictionary<int, (int Slot, long Seen)> _of = new Dictionary<int, (int, long)>();
		private readonly Stack<int> _free = new Stack<int>();
		private int _next;

		public SlotTable(int max) => _max = max;

		/// <summary>Slot of an id; fresh = its data has to be sent. -1 = no room.</summary>
		public int Get(int id, out bool fresh)
		{
			long now = Environment.TickCount64;
			fresh = false;
			if (_of.TryGetValue(id, out (int Slot, long Seen) s))
			{
				_of[id] = (s.Slot, now);
				return s.Slot;
			}
			if (_free.Count == 0 && _next >= _max)
			{
				return -1;
			}
			int slot = _free.Count > 0 ? _free.Pop() : _next++;
			_of[id] = (slot, now);
			fresh = true;
			return slot;
		}

		public List<int> DropUnseen()
		{
			long before = Environment.TickCount64 - 10000;
			List<int> r = new List<int>();
			foreach (KeyValuePair<int, (int Slot, long Seen)> k in _of.Where(k => k.Value.Seen < before).ToList())
			{
				_of.Remove(k.Key);
				_free.Push(k.Value.Slot);
				r.Add(k.Value.Slot);
			}
			return r;
		}
	}

	internal void PlaceLit(LitMesh mesh, LitTexture? tex, uint rgba, int style, Matrix4x4 world) => PlaceLit(mesh, new LitLook(tex), rgba, style, world);

	internal void PlaceLit(LitMesh mesh, LitLook look, uint rgba, int style, Matrix4x4 world)
	{
		if (_lit.Count < MaxLit)
		{
			_lit.Add((mesh, look, rgba, style, world));
		}
	}

	/// <summary>The level pieces an item is drawn with, where it stood when the map was read.</summary>
	private IEnumerable<int> PiecesOf(MapItem it, MeshData mesh)
	{
		if (_draws == null || _counts == null || it.PlacementOffset <= 0 || !_draws.TryGetValue((System.IO.Path.GetFileNameWithoutExtension(it.Source), (uint)it.PlacementOffset), out List<int>? list))
		{
			yield break;
		}
		foreach (int i in list)
		{
			if (_counts[i] == (mesh.Vertices.Count, mesh.Indices.Count) && Vector3.DistanceSquared(_base![i].Translation, it.BaseTransform.Translation) < 1e-4f && MathF.Abs(_base[i].M11 - it.BaseTransform.M11) + MathF.Abs(_base[i].M33 - it.BaseTransform.M33) < 1e-2f)
			{
				yield return i;
			}
		}
	}

	/// <summary>Some triangles of a level mesh at another place, with the level's own shader and light. False = that mesh is not in the picture.</summary>
	internal bool PlacePiece(object key, MapItem it, MeshData mesh, int[] tris, Matrix4x4 world)
	{
		if (!_pieces.TryGetValue(key, out (int Id, Model M, long Seen) p))
		{
			int src = PiecesOf(it, mesh).DefaultIfEmpty(-1).First();
			if (src < 0 || (_freePieces.Count == 0 && _nextPiece >= MaxPieces))
			{
				return false;
			}
			int id = _freePieces.Count > 0 ? _freePieces.Pop() : _nextPiece++;
			_later.Enqueue(Message(8, w =>
			{
				w.Write(id);
				w.Write(src);
				w.Write(tris.Length * 3);
				foreach (int t in tris)
				{
					for (int k = 0; k < 3; k++)
					{
						w.Write((ushort)mesh.Indices[3 * t + k]);
					}
				}
			}));
			p = (id, new Model { First = int.MinValue | id, Count = 1, M = new[] { Matrix4x4.Identity } }, 0);
		}
		_pieces[key] = (p.Id, p.M, Environment.TickCount64);
		_want.Add((key, p.M, world));
		return true;
	}

	private void EndLit()
	{
		LiveLit = _lit.Count;
		HashCode h = default;
		List<(int Mesh, int[] Tex, LitLook Look, uint Rgba, int Style, Matrix4x4 World, Vector4 Ball)> o = new List<(int, int[], LitLook, uint, int, Matrix4x4, Vector4)>();
		foreach ((LitMesh mesh, LitLook look, uint rgba, int style, Matrix4x4 world) in _lit)
		{
			int ms = _litMeshes.Get(mesh.Id, out bool newMesh);
			int[] ts = { -1, -1, -1, -1, -1 };
			if (ms < 0)
			{
				continue;
			}
			if (newMesh)
			{
				_later.Enqueue(Message(9, w =>
				{
					w.Write(ms);
					w.Write(mesh.Verts.Length / 10);
					w.Write(mesh.Idx.Length);
					w.Write(MemoryMarshal.AsBytes(mesh.Verts.AsSpan()));
					w.Write(MemoryMarshal.AsBytes(mesh.Idx.AsSpan()));
				}));
			}
			for (int k = 0; k < 5; k++)
			{
				if (look.Tex[k] is not LitTexture tex)
				{
					continue;
				}
				int slot = ts[k] = _litTex.Get(tex.Id, out bool newTex);
				if (newTex && slot >= 0)
				{
					_later.Enqueue(Message(10, w =>
					{
						w.Write(slot);
						w.Write(tex.Width);
						w.Write(tex.Height);
						w.Write(tex.Rgba);
					}));
				}
			}
			float s = MathF.Sqrt(MathF.Max(world.M11 * world.M11 + world.M12 * world.M12 + world.M13 * world.M13, MathF.Max(world.M21 * world.M21 + world.M22 * world.M22 + world.M23 * world.M23, world.M31 * world.M31 + world.M32 * world.M32 + world.M33 * world.M33)));
			Vector4 ball = new Vector4(Vector3.Transform(mesh.Center, world), mesh.Radius * s);
			o.Add((ms, ts, look, rgba, style, world, ball));
			h.Add(mesh.Id);
			for (int k = 0; k < 5; k++)
			{
				h.Add(ts[k] < 0 ? 0 : look.Tex[k]!.Id);
			}
			foreach (float f in look.Xf)
			{
				h.Add(f);
			}
			h.Add(HashCode.Combine(look.UvSet, look.Cutoff, look.Occlusion, look.NormalScale, look.Emissive));
			h.Add(rgba);
			h.Add(style);
			h.Add(world);
		}
		_lit.Clear();
		int hc = o.Count == 0 ? 0 : h.ToHashCode();
		if (hc != _litHash)
		{
			_litHash = hc;
			_later.Enqueue(Message(11, w =>
			{
				w.Write(o.Count);
				foreach ((int mesh, int[] tex, LitLook look, uint rgba, int style, Matrix4x4 world, Vector4 ball) in o)
				{
					w.Write(mesh);
					w.Write(rgba);
					w.Write(style);
					w.Write((style & StyleCut) != 0 ? look.Cutoff : -1f);
					foreach (int t in tex)
					{
						w.Write(t);
					}
					w.Write(look.UvSet);
					w.Write(look.Occlusion);
					w.Write(look.NormalScale);
					w.Write(look.Emissive.X); w.Write(look.Emissive.Y); w.Write(look.Emissive.Z);
					w.Write(0);
					w.Write(MemoryMarshal.AsBytes(look.Xf.AsSpan()));
					w.Write(0L);
					Write(w, world);
					w.Write(ball.X); w.Write(ball.Y); w.Write(ball.Z); w.Write(ball.W);
				}
			}));
		}
		foreach (int slot in _litMeshes.DropUnseen())
		{
			_later.Enqueue(Message(9, w =>
			{
				w.Write(slot);
				w.Write(0);
				w.Write(0);
			}));
		}
		_litTex.DropUnseen();
		long old = Environment.TickCount64 - 1000;
		foreach (KeyValuePair<object, (int Id, Model M, long Seen)> p in _pieces.Where(p => p.Value.Seen < old).ToList())
		{
			_pieces.Remove(p.Key);
			_freePieces.Push(p.Value.Id);
			_later.Enqueue(Message(8, w =>
			{
				w.Write(p.Value.Id);
				w.Write(0);
				w.Write(0);
			}));
		}
	}
}
