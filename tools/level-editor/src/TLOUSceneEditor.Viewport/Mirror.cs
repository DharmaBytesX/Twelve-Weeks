using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.Assets.Meshes;
using Egodystonic.TinyFFR.World;

namespace TLOUSceneEditor.Viewport;

/// <summary>What the Game view needs to draw the editor's own things (markers, overlays, lines) over the game picture: the CPU copy of
/// every mesh that is not level geometry, the colour / style / matrix of every instance, and the lines. Filled whether or not the Game view is on.</summary>
internal static class Mirror
{
	internal sealed class CpuMesh
	{
		public int Id;
		public float[] Verts = Array.Empty<float>();   // position, normal
		public int[] Idx = Array.Empty<int>();
		public float[]? Uv;
		public GameView.LitMesh? Lit;

		public GameView.LitMesh ToLit()
		{
			int n = Verts.Length / 6;
			float[] v = new float[n * 10];
			for (int i = 0; i < n; i++)
			{
				Array.Copy(Verts, 6 * i, v, 10 * i, 6);
				if (Uv != null)
				{
					v[10 * i + 6] = Uv[2 * i];
					v[10 * i + 7] = Uv[2 * i + 1];
				}
			}
			return new GameView.LitMesh(v, Idx);
		}
		public bool Short;                             // made again all the time (drag previews)
		public long Seen;
	}

	internal record struct Look(uint Rgba, int Style, Matrix4x4? World);

	internal static readonly Dictionary<Mesh, CpuMesh> Meshes = new Dictionary<Mesh, CpuMesh>();
	internal static readonly Dictionary<ModelInstance, Look> Looks = new Dictionary<ModelInstance, Look>();
	internal static readonly HashSet<ScenePrimitive> Lines = new HashSet<ScenePrimitive>();
	internal static int LineVersion;
	private static int _nextId = 1;

	internal static Mesh Keep(Mesh mesh, ReadOnlySpan<MeshVertex> v, ReadOnlySpan<VertexTriangle> t, string name = "")
	{
		float[] f = new float[v.Length * 6], uv = new float[v.Length * 2];
		for (int i = 0; i < v.Length; i++)
		{
			Location p = v[i].Location;
			Vector3 n = Vector3.Transform(Vector3.UnitZ, v[i].TangentRotation);
			uv[2 * i] = v[i].TextureCoords.X;
			uv[2 * i + 1] = v[i].TextureCoords.Y;
			f[6 * i] = p.X;
			f[6 * i + 1] = p.Y;
			f[6 * i + 2] = p.Z;
			f[6 * i + 3] = n.X;
			f[6 * i + 4] = n.Y;
			f[6 * i + 5] = n.Z;
		}
		int[] x = new int[t.Length * 3];
		for (int i = 0; i < t.Length; i++)
		{
			x[3 * i] = t[i].IndexA;
			x[3 * i + 1] = t[i].IndexB;
			x[3 * i + 2] = t[i].IndexC;
		}
		Normals(f, x);
		Put(mesh, f, x, name);
		Meshes[mesh].Uv = uv;
		return mesh;
	}

	private static Mesh Put(Mesh mesh, float[] f, int[] x, string name)
	{
		if (Meshes.Count > 3000)
		{
			Purge(Environment.TickCount64 - 60000, true);
		}
		else if ((Meshes.Count & 63) == 63)
		{
			Purge(Environment.TickCount64 - 15000, false);
		}
		Meshes[mesh] = new CpuMesh { Id = _nextId++, Verts = f, Idx = x, Seen = Environment.TickCount64, Short = name.StartsWith("geo-", StringComparison.Ordinal) || name.StartsWith("stage-pose", StringComparison.Ordinal) || name.StartsWith("col-proxy", StringComparison.Ordinal) };
		return mesh;
	}

	/// <summary>Meshes nobody drew for a while are dropped (short-lived ones, or all of them when there are far too many).</summary>
	private static void Purge(long before, bool all)
	{
		List<Mesh> dead = new List<Mesh>();
		foreach (KeyValuePair<Mesh, CpuMesh> m in Meshes)
		{
			if (m.Value.Seen < before && (all || m.Value.Short))
			{
				dead.Add(m.Key);
			}
		}
		foreach (Mesh m in dead)
		{
			Meshes.Remove(m);
		}
	}

	/// <summary>Face normals averaged per vertex (the instances only store a tangent frame).</summary>
	private static void Normals(float[] f, int[] x)
	{
		Span<int> abc = stackalloc int[3];
		for (int i = 0; i < f.Length; i += 6)
		{
			f[i + 3] = f[i + 4] = f[i + 5] = 0f;
		}
		for (int i = 0; i + 2 < x.Length; i += 3)
		{
			int a = 6 * x[i], b = 6 * x[i + 1], c = 6 * x[i + 2];
			Vector3 p = new Vector3(f[a], f[a + 1], f[a + 2]);
			Vector3 n = Vector3.Cross(new Vector3(f[b], f[b + 1], f[b + 2]) - p, new Vector3(f[c], f[c + 1], f[c + 2]) - p);
			abc[0] = a;
			abc[1] = b;
			abc[2] = c;
			foreach (int k in abc)
			{
				f[k + 3] += n.X;
				f[k + 4] += n.Y;
				f[k + 5] += n.Z;
			}
		}
		for (int i = 0; i < f.Length; i += 6)
		{
			Vector3 n = new Vector3(f[i + 3], f[i + 4], f[i + 5]);
			n = n.LengthSquared() > 1e-18f ? Vector3.Normalize(n) : Vector3.UnitY;
			f[i + 3] = n.X;
			f[i + 4] = n.Y;
			f[i + 5] = n.Z;
		}
	}

	internal static void KeepCube(Mesh mesh, float size)
	{
		List<float> f = new List<float>();
		List<int> x = new List<int>();
		float h = size * 0.5f;
		for (int axis = 0; axis < 3; axis++)
		{
			foreach (float s in new[] { -h, h })
			{
				int o = f.Count / 6;
				for (int k = 0; k < 4; k++)
				{
					float u = (k & 1) != 0 ? h : -h, w = (k & 2) != 0 ? h : -h;
					float[] p = new float[3];
					p[axis] = s;
					p[(axis + 1) % 3] = u;
					p[(axis + 2) % 3] = w;
					float[] n = new float[3];
					n[axis] = Math.Sign(s);
					f.AddRange(p);
					f.AddRange(n);
				}
				x.AddRange(new[] { o, o + 1, o + 2, o + 1, o + 3, o + 2 });
			}
		}
		Put(mesh, f.ToArray(), x.ToArray(), "");
	}

	internal static void KeepSphere(Mesh mesh, float radius)
	{
		const int R = 12, S = 20;
		List<float> f = new List<float>();
		List<int> x = new List<int>();
		for (int i = 0; i <= R; i++)
		{
			for (int j = 0; j <= S; j++)
			{
				float a = MathF.PI * i / R, b = 2f * MathF.PI * j / S;
				Vector3 n = new Vector3(MathF.Sin(a) * MathF.Cos(b), MathF.Cos(a), MathF.Sin(a) * MathF.Sin(b)), p = n * radius;
				f.AddRange(new[] { p.X, p.Y, p.Z, n.X, n.Y, n.Z });
				if (i < R && j < S)
				{
					int o = i * (S + 1) + j;
					x.AddRange(new[] { o, o + 1, o + S + 1, o + 1, o + S + 2, o + S + 1 });
				}
			}
		}
		Put(mesh, f.ToArray(), x.ToArray(), "");
	}

	/// <summary>The marker shapes of resources/process-placeholders.</summary>
	internal static void KeepObj(Mesh mesh, string file)
	{
		List<Vector3> v = new List<Vector3>();
		List<float> f = new List<float>();
		List<int> x = new List<int>();
		foreach (string line in File.ReadLines(file))
		{
			string[] p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
			if (p.Length >= 4 && p[0] == "v")
			{
				v.Add(new Vector3(float.Parse(p[1], CultureInfo.InvariantCulture), float.Parse(p[2], CultureInfo.InvariantCulture), float.Parse(p[3], CultureInfo.InvariantCulture)));
			}
			else if (p.Length >= 4 && p[0] == "f")
			{
				for (int k = 3; k < p.Length; k++)
				{
					foreach (string q in new[] { p[1], p[k - 1], p[k] })
					{
						int i = int.Parse(q.Split('/')[0], CultureInfo.InvariantCulture);
						Vector3 a = v[i < 0 ? v.Count + i : i - 1];
						x.Add(f.Count / 6);
						f.AddRange(new[] { a.X, a.Y, a.Z, 0f, 0f, 0f });
					}
				}
			}
		}
		float[] fa = f.ToArray();
		int[] xa = x.ToArray();
		Normals(fa, xa);
		Put(mesh, fa, xa, "");
	}

	internal static uint Pack(ColorVect c)
	{
		c.ToRgba32(out byte r, out byte g, out byte b, out byte a);
		return r | (uint)g << 8 | (uint)b << 16 | (uint)a << 24;
	}
}

/// <summary>Instance setters that also note the value for the Game view.</summary>
internal static class MirrorSetters
{
	public static void Paint(this ModelInstance m, ColorVect c)
	{
		m.NoteColor(c);
		m.SetDefaultMaterialBaseColor(c);
	}

	public static void NoteColor(this ModelInstance m, ColorVect c)
	{
		Mirror.Looks.TryGetValue(m, out Mirror.Look l);
		Mirror.Looks[m] = l with { Rgba = Mirror.Pack(c) };
	}

	public static void Shade(this ModelInstance m, DefaultMaterialShadingStyle s)
	{
		Mirror.Looks[m] = new Mirror.Look(0xffcccccc, s == DefaultMaterialShadingStyle.Wireframe ? 1 : s == DefaultMaterialShadingStyle.Plain ? 8 : 0, null);
		m.SetDefaultMaterialShadingStyle(s);
	}

	public static void PlaceAt(this ModelInstance m, in Matrix4x4 w)
	{
		Mirror.Looks.TryGetValue(m, out Mirror.Look l);
		Mirror.Looks[m] = l with { World = w };
		m.SetWorldMatrixWithoutUpdatingTransform(in w);
	}
}

/// <summary>A line or text in the scene (hides the library's type of the same name): the Game view draws the lines too.</summary>
internal sealed class ScenePrimitive : IDisposable
{
	private Egodystonic.TinyFFR.World.ScenePrimitive _inner;
	public Vector3 A, B;
	public uint Rgba;
	public float Width;
	private bool _dead;

	private ScenePrimitive(Egodystonic.TinyFFR.World.ScenePrimitive inner) => _inner = inner;

	internal static ScenePrimitive Line(Scene scene, BoundedRay ray, in PrimitivePaintbrush brush, float width, bool includeEndpoints, bool constantScreenSize)
	{
		ScenePrimitive p = new ScenePrimitive(scene.AddPrimitiveShape(ray, in brush, width, includeEndpoints, constantScreenSize)) { Rgba = Mirror.Pack(brush.PrimaryColor), Width = width };
		p.Set(ray);
		Mirror.Lines.Add(p);
		return p;
	}

	internal static ScenePrimitive Text(Scene scene, Location at, ReadOnlySpan<char> text, in PrimitivePaintbrush brush, float size, bool constantScreenSize) => new ScenePrimitive(scene.AddPrimitiveString(at, text, in brush, size, constantScreenSize));

	private void Set(BoundedRay r)
	{
		A = new Vector3(r.StartPoint.X, r.StartPoint.Y, r.StartPoint.Z);
		B = new Vector3(r.EndPoint.X, r.EndPoint.Y, r.EndPoint.Z);
		Mirror.LineVersion++;
	}

	public void SetGeometryShape(BoundedRay r, float width)
	{
		Width = width;
		Set(r);
		_inner.SetGeometryShape(r, width);
	}

	public void SetGeometryString(Location at, ReadOnlySpan<char> text, float size) => _inner.SetGeometryString(at, text, size);

	public void Dispose()
	{
		if (_dead)
		{
			return;
		}
		_dead = true;
		if (Mirror.Lines.Remove(this))
		{
			Mirror.LineVersion++;
		}
		_inner.Dispose();
	}
}

internal static class SceneLines
{
	public static ScenePrimitive MirrorLine(this Scene s, BoundedRay ray, in PrimitivePaintbrush brush, float width, bool includeEndpoints, bool constantScreenSize) => ScenePrimitive.Line(s, ray, in brush, width, includeEndpoints, constantScreenSize);

	public static ScenePrimitive MirrorText(this Scene s, Location at, ReadOnlySpan<char> text, in PrimitivePaintbrush brush, float size, bool constantScreenSize) => ScenePrimitive.Text(s, at, text, in brush, size, constantScreenSize);
}
