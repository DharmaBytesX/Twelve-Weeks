using System;
using System.Collections.Generic;
using System.Numerics;

namespace TLOUSceneEditor.Core;

/// <summary>Triangles with a box tree: nearest ray hit and "which triangles touch this box". Built once, read from any thread.</summary>
public sealed class TriBvh
{
	private struct Node
	{
		public Vector3 Lo, Hi;
		public int Left, Count, First;   // Count > 0: a leaf with First..First+Count
	}

	private readonly Vector3[] _p;       // three per triangle
	private readonly int[] _tag;
	private readonly int[] _order;
	private readonly List<Node> _n = new List<Node>();

	public int Count => _order.Length;

	public TriBvh(List<Vector3> corners, List<int> tags)
	{
		_p = corners.ToArray();
		_tag = tags.ToArray();
		_order = new int[_p.Length / 3];
		Vector3[] c = new Vector3[_order.Length];
		for (int i = 0; i < _order.Length; i++)
		{
			_order[i] = i;
			c[i] = (_p[3 * i] + _p[3 * i + 1] + _p[3 * i + 2]) / 3f;
		}
		if (_order.Length > 0)
		{
			Build(c, 0, _order.Length);
		}
	}

	private int Build(Vector3[] c, int first, int count)
	{
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue), cl = lo, ch = hi;
		for (int i = first; i < first + count; i++)
		{
			int t = _order[i];
			for (int k = 0; k < 3; k++)
			{
				lo = Vector3.Min(lo, _p[3 * t + k]);
				hi = Vector3.Max(hi, _p[3 * t + k]);
			}
			cl = Vector3.Min(cl, c[t]);
			ch = Vector3.Max(ch, c[t]);
		}
		int at = _n.Count;
		_n.Add(new Node { Lo = lo, Hi = hi, First = first, Count = count });
		Vector3 e = ch - cl;
		float most = MathF.Max(e.X, MathF.Max(e.Y, e.Z));
		if (count <= 4 || most < 1e-6f)
		{
			return at;
		}
		int axis = e.X >= most ? 0 : e.Y >= most ? 1 : 2;
		float mid = (A(cl, axis) + A(ch, axis)) * 0.5f;
		int l = first, r = first + count - 1;
		while (l <= r)
		{
			if (A(c[_order[l]], axis) < mid)
			{
				l++;
			}
			else
			{
				(_order[l], _order[r]) = (_order[r], _order[l]);
				r--;
			}
		}
		int nl = l - first;
		if (nl == 0 || nl == count)
		{
			Array.Sort(_order, first, count, Comparer<int>.Create((x, y) => A(c[x], axis).CompareTo(A(c[y], axis))));
			nl = count / 2;
		}
		Build(c, first, nl);
		int right = Build(c, first + nl, count - nl);
		Node n = _n[at];
		n.Count = 0;
		n.Left = right;   // the left child is at + 1
		_n[at] = n;
		return at;
	}

	private static float A(Vector3 v, int a) => a == 0 ? v.X : a == 1 ? v.Y : v.Z;

	/// <summary>Nearest hit up to max: distance, its normal (as the triangle winds) and its tag. Distance &lt; 0 = none.</summary>
	public (float T, Vector3 N, int Tag) Ray(Vector3 o, Vector3 d, float max)
	{
		float best = max;
		int hit = -1;
		if (_n.Count == 0)
		{
			return (-1f, default, -1);
		}
		Vector3 inv = new Vector3(1f / (d.X == 0f ? 1e-12f : d.X), 1f / (d.Y == 0f ? 1e-12f : d.Y), 1f / (d.Z == 0f ? 1e-12f : d.Z));
		Span<int> st = stackalloc int[96];
		int sp = 0;
		st[sp++] = 0;
		while (sp > 0)
		{
			int i = st[--sp];
			Node n = _n[i];
			Vector3 a = (n.Lo - o) * inv, b = (n.Hi - o) * inv, mn = Vector3.Min(a, b), mx = Vector3.Max(a, b);
			float t0 = MathF.Max(MathF.Max(mn.X, mn.Y), MathF.Max(mn.Z, 0f)), t1 = MathF.Min(MathF.Min(mx.X, mx.Y), MathF.Min(mx.Z, best));
			if (t0 > t1)
			{
				continue;
			}
			if (n.Count == 0)
			{
				if (sp < 94)
				{
					st[sp++] = n.Left;
					st[sp++] = i + 1;
				}
				continue;
			}
			for (int k = n.First; k < n.First + n.Count; k++)
			{
				int t = _order[k];
				if (Tri(o, d, _p[3 * t], _p[3 * t + 1], _p[3 * t + 2], out float q) && q < best)
				{
					best = q;
					hit = t;
				}
			}
		}
		return hit < 0 ? (-1f, default, -1) : (best, Normal(hit), _tag[hit]);
	}

	/// <summary>Is the straight line free (a little short of both ends)?</summary>
	public bool Free(Vector3 a, Vector3 b, float skip = 0.004f)
	{
		Vector3 d = b - a;
		float l = d.Length();
		return l < 2f * skip || Ray(a + d / l * skip, d / l, l - 2f * skip).T < 0f;
	}

	public Vector3 Normal(int t)
	{
		Vector3 n = Vector3.Cross(_p[3 * t + 1] - _p[3 * t], _p[3 * t + 2] - _p[3 * t]);
		float l = n.Length();
		return l > 1e-12f ? n / l : Vector3.UnitY;
	}

	public (Vector3 A, Vector3 B, Vector3 C, int Tag) At(int t) => (_p[3 * t], _p[3 * t + 1], _p[3 * t + 2], _tag[t]);

	public void Touching(Vector3 lo, Vector3 hi, List<int> o)
	{
		o.Clear();
		if (_n.Count == 0)
		{
			return;
		}
		Span<int> st = stackalloc int[96];
		int sp = 0;
		st[sp++] = 0;
		while (sp > 0)
		{
			int i = st[--sp];
			Node n = _n[i];
			if (n.Lo.X > hi.X || n.Lo.Y > hi.Y || n.Lo.Z > hi.Z || n.Hi.X < lo.X || n.Hi.Y < lo.Y || n.Hi.Z < lo.Z)
			{
				continue;
			}
			if (n.Count == 0)
			{
				if (sp < 94)
				{
					st[sp++] = n.Left;
					st[sp++] = i + 1;
				}
				continue;
			}
			for (int k = n.First; k < n.First + n.Count; k++)
			{
				int t = _order[k];
				Vector3 a = Vector3.Min(_p[3 * t], Vector3.Min(_p[3 * t + 1], _p[3 * t + 2])), b = Vector3.Max(_p[3 * t], Vector3.Max(_p[3 * t + 1], _p[3 * t + 2]));
				if (!(a.X > hi.X || a.Y > hi.Y || a.Z > hi.Z || b.X < lo.X || b.Y < lo.Y || b.Z < lo.Z))
				{
					o.Add(t);
				}
			}
		}
	}

	public static bool Tri(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
	{
		Vector3 e1 = b - a, e2 = c - a, h = Vector3.Cross(d, e2);
		float det = Vector3.Dot(e1, h);
		t = 0f;
		if (MathF.Abs(det) < 1e-12f)
		{
			return false;
		}
		float f = 1f / det;
		Vector3 s = o - a;
		float u = f * Vector3.Dot(s, h);
		if (u < -1e-5f || u > 1f + 1e-5f)
		{
			return false;
		}
		Vector3 q = Vector3.Cross(s, e1);
		float v = f * Vector3.Dot(d, q);
		if (v < -1e-5f || u + v > 1f + 1e-5f)
		{
			return false;
		}
		t = f * Vector3.Dot(e2, q);
		return t > 1e-6f;
	}
}
