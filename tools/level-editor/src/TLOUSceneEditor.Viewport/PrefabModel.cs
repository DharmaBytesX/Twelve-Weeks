using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

public enum PrefabElement
{
	Vertex,
	Edge,
	Face
}

/// <summary>
/// The objects of a prefab as ONE editable mesh (Prefab editor): every face of every submesh the scene shows, vertices joined where they touch
/// (1 mm), edges, neighbours. The topology never changes; what is picked, cut off or hidden lives in <see cref="PrefabState"/>.
/// </summary>
public sealed class PrefabModel
{
	public sealed class Range
	{
		public MapItem Item = null!;
		public MeshData Mesh = null!;
		public int ItemIndex;
		public int First, Count;
	}

	public readonly List<MapItem> Items;
	public readonly List<Range> Ranges = new List<Range>();
	public int Faces, Verts, Edges;
	public int[] A = Array.Empty<int>(), B = Array.Empty<int>(), C = Array.Empty<int>();   // face -> joined vertices
	public Vector3[] P = Array.Empty<Vector3>();                                            // world positions as the scene shows them
	public Vector3[] N = Array.Empty<Vector3>();
	public int[] RangeOf = Array.Empty<int>();
	public bool[] Dead = Array.Empty<bool>();                                               // degenerate in the file: nothing to see
	public int[] E0 = Array.Empty<int>(), E1 = Array.Empty<int>(), E2 = Array.Empty<int>(); // face -> edges
	public int[] EdgeA = Array.Empty<int>(), EdgeB = Array.Empty<int>();
	private int[] _vs = Array.Empty<int>(), _vf = Array.Empty<int>();                       // vertex -> faces (start offsets, faces)
	private int[] _es = Array.Empty<int>(), _ef = Array.Empty<int>();                       // edge -> faces

	public PrefabModel(IEnumerable<MapItem> items)
	{
		Items = items.ToList();
		Build();
	}

	public static bool Usable(MeshData m) => !(m.Name ?? "").Contains("shadowproxy", StringComparison.OrdinalIgnoreCase) && m.Indices.Count >= 3;

	private void Build()
	{
		int n = 0;
		for (int i = 0; i < Items.Count; i++)
		{
			foreach (MeshData m in Items[i].Meshes)
			{
				if (!Usable(m))
				{
					continue;
				}
				Ranges.Add(new Range { Item = Items[i], Mesh = m, ItemIndex = i, First = n, Count = m.Indices.Count / 3 });
				n += m.Indices.Count / 3;
			}
		}
		Faces = n;
		A = new int[n];
		B = new int[n];
		C = new int[n];
		N = new Vector3[n];
		Dead = new bool[n];
		RangeOf = new int[n];
		Dictionary<(int, int, int), int> weld = new Dictionary<(int, int, int), int>();
		List<Vector3> pos = new List<Vector3>();
		for (int r = 0; r < Ranges.Count; r++)
		{
			Range g = Ranges[r];
			MeshData m = g.Mesh;
			Matrix4x4 w = g.Item.Transform;
			int[] id = new int[m.Vertices.Count];
			for (int i = 0; i < id.Length; i++)
			{
				Vector3 p = Vector3.Transform(m.Vertices[i], w);
				(int, int, int) k = ((int)MathF.Round(p.X * 1000f), (int)MathF.Round(p.Y * 1000f), (int)MathF.Round(p.Z * 1000f));
				if (!weld.TryGetValue(k, out int v))
				{
					weld[k] = v = pos.Count;
					pos.Add(p);
				}
				id[i] = v;
			}
			for (int t = 0; t < g.Count; t++)
			{
				int f = g.First + t, a = m.Indices[3 * t], b = m.Indices[3 * t + 1], c = m.Indices[3 * t + 2];
				RangeOf[f] = r;
				if ((uint)a >= (uint)id.Length || (uint)b >= (uint)id.Length || (uint)c >= (uint)id.Length || a == b || b == c || a == c)
				{
					Dead[f] = true;
					continue;
				}
				A[f] = id[a];
				B[f] = id[b];
				C[f] = id[c];
				if (A[f] == B[f] || B[f] == C[f] || A[f] == C[f])
				{
					Dead[f] = true;
					continue;
				}
				Vector3 nn = Vector3.Cross(pos[B[f]] - pos[A[f]], pos[C[f]] - pos[A[f]]);
				float len = nn.Length();
				N[f] = len > 1E-12f ? nn / len : Vector3.Zero;
			}
		}
		P = pos.ToArray();
		Verts = P.Length;
		Dictionary<(int, int), int> em = new Dictionary<(int, int), int>(n * 2);      // (a long of two nearby numbers hashes badly)
		List<int> ea = new List<int>(n * 2), eb = new List<int>(n * 2);
		E0 = new int[n];
		E1 = new int[n];
		E2 = new int[n];
		int Edge(int a, int b)
		{
			if (a > b)
			{
				(a, b) = (b, a);
			}
			(int, int) k = (a, b);
			if (!em.TryGetValue(k, out int e))
			{
				em[k] = e = ea.Count;
				ea.Add(a);
				eb.Add(b);
			}
			return e;
		}
		_vs = new int[Verts + 1];
		for (int f = 0; f < n; f++)
		{
			if (Dead[f])
			{
				continue;
			}
			E0[f] = Edge(A[f], B[f]);
			E1[f] = Edge(B[f], C[f]);
			E2[f] = Edge(C[f], A[f]);
			_vs[A[f] + 1]++;
			_vs[B[f] + 1]++;
			_vs[C[f] + 1]++;
		}
		EdgeA = ea.ToArray();
		EdgeB = eb.ToArray();
		Edges = EdgeA.Length;
		_es = new int[Edges + 1];
		for (int f = 0; f < n; f++)
		{
			if (!Dead[f])
			{
				_es[E0[f] + 1]++;
				_es[E1[f] + 1]++;
				_es[E2[f] + 1]++;
			}
		}
		for (int i = 0; i < Verts; i++)
		{
			_vs[i + 1] += _vs[i];
		}
		for (int i = 0; i < Edges; i++)
		{
			_es[i + 1] += _es[i];
		}
		_vf = new int[_vs[Verts]];
		_ef = new int[_es[Edges]];
		int[] vp = (int[])_vs.Clone(), ep = (int[])_es.Clone();
		for (int f = 0; f < n; f++)
		{
			if (Dead[f])
			{
				continue;
			}
			_vf[vp[A[f]]++] = f;
			_vf[vp[B[f]]++] = f;
			_vf[vp[C[f]]++] = f;
			_ef[ep[E0[f]]++] = f;
			_ef[ep[E1[f]]++] = f;
			_ef[ep[E2[f]]++] = f;
		}
	}

	public ReadOnlySpan<int> FacesOfVertex(int v) => new ReadOnlySpan<int>(_vf, _vs[v], _vs[v + 1] - _vs[v]);

	public ReadOnlySpan<int> FacesOfEdge(int e) => new ReadOnlySpan<int>(_ef, _es[e], _es[e + 1] - _es[e]);

	public Vector3 Mid(int f) => (P[A[f]] + P[B[f]] + P[C[f]]) / 3f;
}

/// <summary>What is picked, cut off and hidden in a <see cref="PrefabModel"/>, with Blender's selection operators. Faces follow vertices and
/// edges: a face counts as picked when all of its vertices (edges) are.</summary>
public sealed class PrefabState
{
	public readonly PrefabModel M;
	public PrefabElement Mode = PrefabElement.Face;
	public bool[] Sel;          // faces
	public bool[] VSel;
	public bool[] ESel;
	public bool[] Cut;          // faces taken out of the prefab
	public bool[] Hide;         // faces hidden while working (still in the prefab)

	public PrefabState(PrefabModel m)
	{
		M = m;
		Sel = new bool[m.Faces];
		VSel = new bool[m.Verts];
		ESel = new bool[m.Edges];
		Cut = new bool[m.Faces];
		Hide = new bool[m.Faces];
	}

	public PrefabState Clone()
	{
		return new PrefabState(M) { Mode = Mode, Sel = (bool[])Sel.Clone(), VSel = (bool[])VSel.Clone(), ESel = (bool[])ESel.Clone(), Cut = (bool[])Cut.Clone(), Hide = (bool[])Hide.Clone() };
	}

	/// <summary>Can be seen and picked now.</summary>
	public bool Live(int f) => !M.Dead[f] && !Cut[f] && !Hide[f];

	public int SelectedFaces => Enumerable.Range(0, M.Faces).Count(f => Sel[f] && Live(f));

	public int KeptFaces => Enumerable.Range(0, M.Faces).Count(f => !M.Dead[f] && !Cut[f]);

	private bool[] LiveVerts()
	{
		bool[] r = new bool[M.Verts];
		for (int f = 0; f < M.Faces; f++)
		{
			if (Live(f))
			{
				r[M.A[f]] = r[M.B[f]] = r[M.C[f]] = true;
			}
		}
		return r;
	}

	private bool[] LiveEdges()
	{
		bool[] r = new bool[M.Edges];
		for (int f = 0; f < M.Faces; f++)
		{
			if (Live(f))
			{
				r[M.E0[f]] = r[M.E1[f]] = r[M.E2[f]] = true;
			}
		}
		return r;
	}

	/// <summary>Takes the picked elements of the current mode as the truth and brings the other two in line; hidden and cut faces are never picked.</summary>
	public void Flush()
	{
		if (Mode == PrefabElement.Vertex)
		{
			bool[] live = LiveVerts();
			for (int v = 0; v < M.Verts; v++)
			{
				VSel[v] &= live[v];
			}
			for (int f = 0; f < M.Faces; f++)
			{
				Sel[f] = Live(f) && VSel[M.A[f]] && VSel[M.B[f]] && VSel[M.C[f]];
			}
			for (int e = 0; e < M.Edges; e++)
			{
				ESel[e] = VSel[M.EdgeA[e]] && VSel[M.EdgeB[e]];
			}
		}
		else if (Mode == PrefabElement.Edge)
		{
			bool[] live = LiveEdges();
			Array.Clear(VSel);
			for (int e = 0; e < M.Edges; e++)
			{
				ESel[e] &= live[e];
				if (ESel[e])
				{
					VSel[M.EdgeA[e]] = VSel[M.EdgeB[e]] = true;
				}
			}
			for (int f = 0; f < M.Faces; f++)
			{
				Sel[f] = Live(f) && ESel[M.E0[f]] && ESel[M.E1[f]] && ESel[M.E2[f]];
			}
		}
		else
		{
			Array.Clear(VSel);
			Array.Clear(ESel);
			for (int f = 0; f < M.Faces; f++)
			{
				Sel[f] &= Live(f);
				if (Sel[f])
				{
					VSel[M.A[f]] = VSel[M.B[f]] = VSel[M.C[f]] = true;
					ESel[M.E0[f]] = ESel[M.E1[f]] = ESel[M.E2[f]] = true;
				}
			}
		}
	}

	public void SetMode(PrefabElement mode)
	{
		Mode = mode;
		Flush();
	}

	public void All(bool on)
	{
		for (int f = 0; f < M.Faces; f++)
		{
			Sel[f] = on && Live(f);
		}
		FromFaces();
	}

	/// <summary>Faces were set directly: bring vertices and edges along.</summary>
	public void FromFaces()
	{
		PrefabElement m = Mode;
		Mode = PrefabElement.Face;
		Flush();
		Mode = m;
	}

	public void Invert()
	{
		if (Mode == PrefabElement.Vertex)
		{
			for (int v = 0; v < M.Verts; v++)
			{
				VSel[v] = !VSel[v];
			}
		}
		else if (Mode == PrefabElement.Edge)
		{
			for (int e = 0; e < M.Edges; e++)
			{
				ESel[e] = !ESel[e];
			}
		}
		else
		{
			for (int f = 0; f < M.Faces; f++)
			{
				Sel[f] = !Sel[f];
			}
		}
		Flush();
	}

	/// <summary>0 = replace, 1 = add, 2 = take away.</summary>
	public void Apply(IEnumerable<int> elements, int how)
	{
		bool[] s = Mode == PrefabElement.Vertex ? VSel : Mode == PrefabElement.Edge ? ESel : Sel;
		if (how == 0)
		{
			Array.Clear(s);
		}
		foreach (int i in elements)
		{
			if ((uint)i < (uint)s.Length)
			{
				s[i] = how != 2;
			}
		}
		Flush();
	}

	public void Toggle(int element)
	{
		bool[] s = Mode == PrefabElement.Vertex ? VSel : Mode == PrefabElement.Edge ? ESel : Sel;
		if ((uint)element < (uint)s.Length)
		{
			s[element] = !s[element];
			Flush();
		}
	}

	public void Grow()
	{
		if (Mode == PrefabElement.Face)
		{
			bool[] r = (bool[])Sel.Clone();
			for (int f = 0; f < M.Faces; f++)
			{
				if (Live(f) && (VSel[M.A[f]] || VSel[M.B[f]] || VSel[M.C[f]]))
				{
					r[f] = true;
				}
			}
			Sel = r;
		}
		else
		{
			bool[] v = (bool[])VSel.Clone();
			bool[] e = (bool[])ESel.Clone();
			for (int f = 0; f < M.Faces; f++)
			{
				if (Live(f) && (VSel[M.A[f]] || VSel[M.B[f]] || VSel[M.C[f]]))
				{
					v[M.A[f]] = v[M.B[f]] = v[M.C[f]] = true;
					e[M.E0[f]] = e[M.E1[f]] = e[M.E2[f]] = true;
				}
			}
			VSel = v;
			ESel = e;
		}
		Flush();
	}

	public void Shrink()
	{
		bool[] border = new bool[M.Verts];
		for (int f = 0; f < M.Faces; f++)
		{
			if (Live(f) && !Sel[f])
			{
				border[M.A[f]] = border[M.B[f]] = border[M.C[f]] = true;
			}
		}
		if (Mode == PrefabElement.Vertex)
		{
			for (int v = 0; v < M.Verts; v++)
			{
				VSel[v] &= !border[v];
			}
		}
		else if (Mode == PrefabElement.Edge)
		{
			for (int e = 0; e < M.Edges; e++)
			{
				ESel[e] &= !border[M.EdgeA[e]] && !border[M.EdgeB[e]];
			}
		}
		else
		{
			for (int f = 0; f < M.Faces; f++)
			{
				Sel[f] &= !border[M.A[f]] && !border[M.B[f]] && !border[M.C[f]];
			}
		}
		Flush();
	}

	/// <summary>Every live face joined to the start faces (through shared vertices), limited by `ok`.</summary>
	public bool[] Flood(IEnumerable<int> start, Func<int, int, bool>? ok = null)
	{
		bool[] r = new bool[M.Faces];
		Queue<int> q = new Queue<int>();
		foreach (int f in start)
		{
			if (Live(f) && !r[f])
			{
				r[f] = true;
				q.Enqueue(f);
			}
		}
		bool[]? seen = ok == null ? new bool[M.Verts] : null;
		while (q.Count > 0)
		{
			int f = q.Dequeue();
			for (int k = 0; k < 3; k++)
			{
				int v = k == 0 ? M.A[f] : k == 1 ? M.B[f] : M.C[f];
				if (seen != null)
				{
					if (seen[v])
					{
						continue;
					}
					seen[v] = true;
				}
				foreach (int o in M.FacesOfVertex(v))
				{
					if (!r[o] && Live(o) && (ok == null || ok(f, o)))
					{
						r[o] = true;
						q.Enqueue(o);
					}
				}
			}
		}
		return r;
	}

	private IEnumerable<int> Seeds()
	{
		if (Mode == PrefabElement.Face)
		{
			return Enumerable.Range(0, M.Faces).Where(f => Sel[f]);
		}
		return Enumerable.Range(0, M.Faces).Where(f => Live(f) && (VSel[M.A[f]] || VSel[M.B[f]] || VSel[M.C[f]]));
	}

	public void Take(bool[] faces, int how)
	{
		if (Mode == PrefabElement.Face || how == 0)
		{
			for (int f = 0; f < M.Faces; f++)
			{
				Sel[f] = how == 0 ? faces[f] : how == 1 ? Sel[f] || faces[f] : Sel[f] && !faces[f];
			}
			FromFaces();
			return;
		}
		for (int f = 0; f < M.Faces; f++)
		{
			if (faces[f])
			{
				VSel[M.A[f]] = VSel[M.B[f]] = VSel[M.C[f]] = how == 1;
				ESel[M.E0[f]] = ESel[M.E1[f]] = ESel[M.E2[f]] = how == 1;
			}
		}
		Flush();
	}

	public void Linked() => Take(Flood(Seeds().ToList()), 1);

	public void LinkedAt(int face, int how) => Take(Flood(new[] { face }), how);

	/// <summary>The flat area around the picked faces (neighbours within `degrees`).</summary>
	public void Flat(float degrees = 5f)
	{
		float cos = MathF.Cos(degrees * MathF.PI / 180f);
		Take(Flood(Seeds().ToList(), (a, b) => Vector3.Dot(M.N[a], M.N[b]) >= cos), 1);
	}

	/// <summary>Every face that points the same way as a picked one.</summary>
	public void SameDirection(float degrees = 5f)
	{
		float cos = MathF.Cos(degrees * MathF.PI / 180f);
		List<Vector3> dirs = new List<Vector3>();
		foreach (int f in Seeds())
		{
			if (!dirs.Any(d => Vector3.Dot(d, M.N[f]) >= 0.9999f) && dirs.Count < 64)
			{
				dirs.Add(M.N[f]);
			}
		}
		bool[] r = new bool[M.Faces];
		for (int f = 0; f < M.Faces; f++)
		{
			r[f] = Live(f) && dirs.Any(d => Vector3.Dot(d, M.N[f]) >= cos);
		}
		Take(r, 1);
	}

	private static string MaterialKey(MeshData m) => m.MaterialId != 0 ? m.MaterialId.ToString("x") : m.Material?.Name ?? m.Name;

	public void SameMaterial()
	{
		HashSet<string> keys = Seeds().Select(f => M.RangeOf[f]).Distinct().Select(r => MaterialKey(M.Ranges[r].Mesh)).ToHashSet();
		Take(FacesOf(g => keys.Contains(MaterialKey(g.Mesh))), 1);
	}

	public void SameObject()
	{
		HashSet<int> keys = Seeds().Select(f => M.Ranges[M.RangeOf[f]].ItemIndex).ToHashSet();
		Take(FacesOf(g => keys.Contains(g.ItemIndex)), 1);
	}

	public bool[] FacesOf(Func<PrefabModel.Range, bool> pick)
	{
		bool[] r = new bool[M.Faces];
		foreach (PrefabModel.Range g in M.Ranges)
		{
			if (pick(g))
			{
				for (int f = g.First; f < g.First + g.Count; f++)
				{
					r[f] = Live(f);
				}
			}
		}
		return r;
	}

	/// <summary>Shortest way between two faces over shared edges (Ctrl + click).</summary>
	public List<int> Path(int from, int to)
	{
		Dictionary<int, int> prev = new Dictionary<int, int> { [from] = -1 };
		Dictionary<int, float> cost = new Dictionary<int, float> { [from] = 0f };
		PriorityQueue<int, float> q = new PriorityQueue<int, float>();
		q.Enqueue(from, 0f);
		Vector3 goal = M.Mid(to);
		while (q.Count > 0)
		{
			int f = q.Dequeue();
			if (f == to)
			{
				break;
			}
			for (int k = 0; k < 3; k++)
			{
				int e = k == 0 ? M.E0[f] : k == 1 ? M.E1[f] : M.E2[f];
				foreach (int o in M.FacesOfEdge(e))
				{
					if (!Live(o))
					{
						continue;
					}
					float c = cost[f] + Vector3.Distance(M.Mid(f), M.Mid(o));
					if (!cost.TryGetValue(o, out float old) || c < old)
					{
						cost[o] = c;
						prev[o] = f;
						q.Enqueue(o, c + Vector3.Distance(M.Mid(o), goal));
					}
				}
			}
		}
		List<int> r = new List<int>();
		for (int f = to; f >= 0 && prev.ContainsKey(f); f = prev[f])
		{
			r.Add(f);
		}
		return r.Count > 0 && r[^1] == from ? r : new List<int> { to };
	}

	// ------------------------------------------------------------------ cutting

	/// <summary>Copies of one mesh share their faces in the file: what is cut in one is cut in the others.</summary>
	public int Mirror()
	{
		int n = 0;
		foreach (IGrouping<(string, long), PrefabModel.Range> g in M.Ranges.Where(r => r.Mesh.FileOffset >= 0).GroupBy(r => (r.Item.Source, r.Mesh.FileOffset)).Where(g => g.Count() > 1))
		{
			List<PrefabModel.Range> l = g.ToList();
			List<PrefabModel.Range> whole = l.Where(r => Enumerable.Range(r.First, r.Count).All(f => Cut[f] || M.Dead[f])).ToList();   // a copy that is gone completely does not touch the others
			List<PrefabModel.Range> rest = l.Except(whole).ToList();
			for (int t = 0; t < l[0].Count; t++)
			{
				if (rest.Any(r => t < r.Count && Cut[r.First + t]))
				{
					foreach (PrefabModel.Range r in rest)
					{
						if (t < r.Count && !Cut[r.First + t])
						{
							Cut[r.First + t] = true;
							n++;
						}
					}
				}
			}
		}
		return n;
	}

	public int CutSelected(bool selected)
	{
		int n = 0;
		for (int f = 0; f < M.Faces; f++)
		{
			if (Live(f) && Sel[f] == selected)
			{
				Cut[f] = true;
				n++;
			}
		}
		Mirror();
		Flush();
		return n;
	}

	public (Vector3 Lo, Vector3 Hi)? Bounds(bool onlySelected = false)
	{
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		bool any = false;
		for (int f = 0; f < M.Faces; f++)
		{
			if (M.Dead[f] || Cut[f] || (onlySelected && !Sel[f]))
			{
				continue;
			}
			any = true;
			foreach (int v in new[] { M.A[f], M.B[f], M.C[f] })
			{
				lo = Vector3.Min(lo, M.P[v]);
				hi = Vector3.Max(hi, M.P[v]);
			}
		}
		return any ? (lo, hi) : null;
	}
}

/// <summary>
/// Software picture of face numbers: for every pixel which face is in front and how near it is. The Prefab editor picks with it (box, lasso,
/// brush see exactly what the eye sees) and draws its selection overlay from it.
/// </summary>
public sealed class PrefabRaster
{
	public int W, H;
	public int[] Id = Array.Empty<int>();          // face number, -1 = nothing, -2 = something that is not part of the prefab
	public float[] Near = Array.Empty<float>();    // bigger = nearer
	private ViewportHost.FastProjector? _p;

	public sealed class Batch
	{
		public Vector3[] V = Array.Empty<Vector3>();
		public int[] I = Array.Empty<int>();
		public int Base;                            // face number of the first triangle, -2 = all of them are only in the way
		public Func<int, bool>? Show;               // face number -> drawn
	}

	private struct Tri
	{
		public float X0, Y0, Z0, X1, Y1, Z1, X2, Y2, Z2;
		public int Id;
	}

	/// <summary>Screen position in raster pixels and nearness; false = behind the camera.</summary>
	public bool Project(Vector3 p, out float x, out float y, out float near)
	{
		ViewportHost.FastProjector c = _p!;
		Vector3 d = p - c.Cam;
		float z = Vector3.Dot(d, c.Fwd);
		if (c.Ortho)
		{
			x = (0.5f + 0.5f * Vector3.Dot(d, c.Right) * c.OrthoX * c.Sign) * W;
			y = (0.5f - 0.5f * Vector3.Dot(d, c.Up) * c.OrthoY) * H;
			near = -z;
			return true;
		}
		if (z < 0.05f)
		{
			x = y = near = 0;
			return false;
		}
		float iz = 1f / z;
		x = (0.5f + 0.5f * Vector3.Dot(d, c.Right) * iz * c.InvX * c.Sign) * W;
		y = (0.5f - 0.5f * Vector3.Dot(d, c.Up) * iz * c.InvY) * H;
		near = iz;
		return true;
	}

	/// <summary>A point is seen when nothing in the picture is clearly nearer there.</summary>
	public bool Seen(float x, float y, float near)
	{
		int px = (int)x, py = (int)y;
		for (int dy = -1; dy <= 1; dy++)
		{
			for (int dx = -1; dx <= 1; dx++)
			{
				int qx = px + dx, qy = py + dy;
				if ((uint)qx < (uint)W && (uint)qy < (uint)H && Near[qy * W + qx] <= near + Math.Abs(near) * 0.004f)
				{
					return true;
				}
			}
		}
		return false;
	}

	public void Render(ViewportHost.FastProjector cam, int w, int h, IReadOnlyList<Batch> batches)
	{
		_p = cam;
		if (w != W || h != H)
		{
			W = w;
			H = h;
			Id = new int[w * h];
			Near = new float[w * h];
		}
		Array.Fill(Id, -1);
		Array.Fill(Near, float.MinValue);
		List<Tri>[] lists = new List<Tri>[batches.Count];
		Parallel.For(0, batches.Count, b => lists[b] = Set(batches[b]));
		int bands = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
		Parallel.For(0, bands, k =>
		{
			int y0 = H * k / bands, y1 = H * (k + 1) / bands;
			foreach (List<Tri> l in lists)
			{
				foreach (ref readonly Tri t in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(l))
				{
					Fill(in t, y0, y1);
				}
			}
		});
	}

	private List<Tri> Set(Batch b)
	{
		List<Tri> r = new List<Tri>(Math.Min(b.I.Length / 3, 65536));
		ViewportHost.FastProjector c = _p!;
		const float znear = 0.05f;
		Vector3[] cv = new Vector3[b.V.Length];      // camera space: right, up, forward
		for (int i = 0; i < cv.Length; i++)
		{
			Vector3 d = b.V[i] - c.Cam;
			cv[i] = new Vector3(Vector3.Dot(d, c.Right), Vector3.Dot(d, c.Up), Vector3.Dot(d, c.Fwd));
		}
		Span<Vector3> poly = stackalloc Vector3[4];
		Span<Vector3> src = stackalloc Vector3[3];
		for (int t = 0; t + 2 < b.I.Length; t += 3)
		{
			int id = b.Base >= 0 ? b.Base + t / 3 : b.Base;
			if (b.Show != null && !b.Show(id))
			{
				continue;
			}
			int ia = b.I[t], ib = b.I[t + 1], ic = b.I[t + 2];
			if ((uint)ia >= (uint)cv.Length || (uint)ib >= (uint)cv.Length || (uint)ic >= (uint)cv.Length || ia == ib || ib == ic || ia == ic)
			{
				continue;
			}
			src[0] = cv[ia];
			src[1] = cv[ib];
			src[2] = cv[ic];
			int n = 0;
			if (c.Ortho || (src[0].Z >= znear && src[1].Z >= znear && src[2].Z >= znear))
			{
				poly[0] = src[0];
				poly[1] = src[1];
				poly[2] = src[2];
				n = 3;
			}
			else
			{
				for (int k = 0; k < 3; k++)
				{
					Vector3 p = src[k], q = src[(k + 1) % 3];
					if (p.Z >= znear)
					{
						poly[n++] = p;
					}
					if ((p.Z >= znear) != (q.Z >= znear))
					{
						poly[n++] = p + (q - p) * ((znear - p.Z) / (q.Z - p.Z));
					}
				}
			}
			for (int k = 1; k + 1 < n; k++)
			{
				Tri u = default;
				u.Id = id;
				To(poly[0], out u.X0, out u.Y0, out u.Z0);
				To(poly[k], out u.X1, out u.Y1, out u.Z1);
				To(poly[k + 1], out u.X2, out u.Y2, out u.Z2);
				float minx = MathF.Min(u.X0, MathF.Min(u.X1, u.X2)), maxx = MathF.Max(u.X0, MathF.Max(u.X1, u.X2));
				float miny = MathF.Min(u.Y0, MathF.Min(u.Y1, u.Y2)), maxy = MathF.Max(u.Y0, MathF.Max(u.Y1, u.Y2));
				if (maxx < 0 || minx > W || maxy < 0 || miny > H || MathF.Ceiling(minx - 0.5f) > MathF.Floor(maxx - 0.5f) || MathF.Ceiling(miny - 0.5f) > MathF.Floor(maxy - 0.5f))
				{
					continue;       // not on the picture / between the pixel centres
				}
				r.Add(u);
			}
		}
		return r;
	}

	private void To(Vector3 v, out float x, out float y, out float near)
	{
		ViewportHost.FastProjector c = _p!;
		if (c.Ortho)
		{
			x = (0.5f + 0.5f * v.X * c.OrthoX * c.Sign) * W;
			y = (0.5f - 0.5f * v.Y * c.OrthoY) * H;
			near = -v.Z;
			return;
		}
		float iz = 1f / v.Z;
		x = (0.5f + 0.5f * v.X * iz * c.InvX * c.Sign) * W;
		y = (0.5f - 0.5f * v.Y * iz * c.InvY) * H;
		near = iz;
	}

	private void Fill(in Tri t, int band0, int band1)
	{
		double area = (double)(t.X1 - t.X0) * (t.Y2 - t.Y0) - (double)(t.X2 - t.X0) * (t.Y1 - t.Y0);
		if (Math.Abs(area) < 1E-9)
		{
			return;
		}
		float miny = MathF.Min(t.Y0, MathF.Min(t.Y1, t.Y2)), maxy = MathF.Max(t.Y0, MathF.Max(t.Y1, t.Y2));
		int ya = Math.Max(band0, (int)MathF.Ceiling(MathF.Max(miny, -1f) - 0.5f)), yb = Math.Min(band1 - 1, (int)MathF.Floor(MathF.Min(maxy, H + 1f) - 0.5f));
		double ia = 1.0 / area;
		// nearness is linear on the screen: near = z0 + gx * (x - x0) + gy * (y - y0)
		double gx = ((t.Z1 - t.Z0) * (double)(t.Y2 - t.Y0) - (t.Z2 - t.Z0) * (double)(t.Y1 - t.Y0)) * ia;
		double gy = ((t.Z2 - t.Z0) * (double)(t.X1 - t.X0) - (t.Z1 - t.Z0) * (double)(t.X2 - t.X0)) * ia;
		for (int y = ya; y <= yb; y++)
		{
			float cy = y + 0.5f;
			float l = float.MaxValue, r = float.MinValue;
			Cross(t.X0, t.Y0, t.X1, t.Y1, cy, ref l, ref r);
			Cross(t.X1, t.Y1, t.X2, t.Y2, cy, ref l, ref r);
			Cross(t.X2, t.Y2, t.X0, t.Y0, cy, ref l, ref r);
			if (l > r)
			{
				continue;
			}
			int xa = Math.Max(0, (int)MathF.Ceiling(MathF.Max(l, -1f) - 0.5f)), xb = Math.Min(W - 1, (int)MathF.Floor(MathF.Min(r, W + 1f) - 0.5f));
			int o = y * W;
			double z = t.Z0 + gx * (xa + 0.5 - t.X0) + gy * (cy - t.Y0);
			for (int x = xa; x <= xb; x++, z += gx)
			{
				float zf = (float)z;
				if (zf > Near[o + x])
				{
					Near[o + x] = zf;
					Id[o + x] = t.Id;
				}
			}
		}
	}

	private static void Cross(float xa, float ya, float xb, float yb, float y, ref float l, ref float r)
	{
		if ((ya <= y) == (yb <= y))
		{
			return;
		}
		float x = xa + (xb - xa) * ((y - ya) / (yb - ya));
		l = MathF.Min(l, x);
		r = MathF.Max(r, x);
	}
}
