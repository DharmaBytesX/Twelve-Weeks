using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Egodystonic.TinyFFR.Assets.Meshes;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>What the Game view gets besides the game's own objects: imported models with their pictures, Project materials, detached pieces.</summary>
public sealed partial class ViewportHost
{
	private sealed record LitPart(GameView.LitMesh Mesh, DccImportResult.Sub Sub, uint Rgba, int Style)
	{
		public GameView.LitLook? Look;
		public DccTexture?[] Pics => new[] { Sub.Tex, Sub.Normal, Sub.MetalRough, Sub.Glow, Sub.Occlusion };
	}

	private readonly Dictionary<DccImportResult.Part, List<LitPart>> _dccLit = new Dictionary<DccImportResult.Part, List<LitPart>>();
	private readonly List<DccImportResult.Part> _dccArt = new List<DccImportResult.Part>();
	private readonly Dictionary<ModelInstance, DccImportResult.Part> _dccPart = new Dictionary<ModelInstance, DccImportResult.Part>();
	private readonly ConditionalWeakTable<DccTexture, GameView.LitTexture> _dccTex = new ConditionalWeakTable<DccTexture, GameView.LitTexture>();
	private readonly ConditionalWeakTable<ProjectMaterial, GameView.LitTexture> _matTex = new ConditionalWeakTable<ProjectMaterial, GameView.LitTexture>();
	private readonly Dictionary<MeshData, (object Verts, object Idx, GameView.LitMesh? Mesh)> _itemLit = new Dictionary<MeshData, (object, object, GameView.LitMesh?)>();
	private readonly Dictionary<ModelInstance, (MapItem Item, MeshData Mesh, int[] Tris, Vector3 Pivot)> _livePieces = new Dictionary<ModelInstance, (MapItem, MeshData, int[], Vector3)>();

	private static uint Rgb(int rgb) => (uint)(rgb >> 16 & 255 | rgb & 0xff00 | (rgb & 255) << 16) | 0xff000000u;

	/// <summary>Imported parts as the Game view draws them: per material, cut into 6 m cells so that light fits every place.</summary>
	private static List<LitPart> LitParts(DccImportResult.Part p)
	{
		List<LitPart> r = new List<LitPart>();
		foreach (DccImportResult.Sub s in p.Subs)
		{
			foreach (IGrouping<(int, int, int), int> cell in Enumerable.Range(s.Start / 3, s.Count / 3).GroupBy(t =>
			{
				Vector3 c = (p.Verts[p.Idx[3 * t]] + p.Verts[p.Idx[3 * t + 1]] + p.Verts[p.Idx[3 * t + 2]]) / 18f;
				return ((int)MathF.Floor(c.X), (int)MathF.Floor(c.Y), (int)MathF.Floor(c.Z));
			}))
			{
				Dictionary<int, int> map = new Dictionary<int, int>();
				List<Vector3> v = new List<Vector3>();
				List<Vector2> uv = new List<Vector2>(), uv1 = new List<Vector2>();
				List<Vector3> nrm = new List<Vector3>();
				List<int> x = new List<int>();
				foreach (int t in cell)
				{
					for (int k = 0; k < 3; k++)
					{
						int i = p.Idx[3 * t + k];
						if (!map.TryGetValue(i, out int j))
						{
							map[i] = j = v.Count;
							v.Add(p.Verts[i]);
							uv.Add(i < p.Uvs.Count ? p.Uvs[i] : Vector2.Zero);
							uv1.Add(i < p.Uvs1.Count ? p.Uvs1[i] : Vector2.Zero);
							nrm.Add(i < p.Normals.Count ? p.Normals[i] : Vector3.Zero);
						}
						x.Add(j);
					}
				}
				if (GameView.LitMesh.From(v, uv, x, nrm, uv1) is not GameView.LitMesh m)
				{
					continue;
				}
				Vector4 c = s.Color;
				if (s.Tex == null && c.X > 0.97f && c.Y > 0.97f && c.Z > 0.97f)
				{
					c = new Vector4(0.48f, 0.53f, 0.6f, 1f);   // no material: the same light grey as the normal view
				}
				static uint B(float l) => (uint)(255f * (l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(Math.Clamp(l, 0f, 1f), 1f / 2.4f) - 0.055f) + 0.5f);
				r.Add(new LitPart(m, s, B(c.X) | B(c.Y) << 8 | B(c.Z) << 16 | (uint)(Math.Clamp(c.W, 0f, 1f) * 255f) << 24, GameView.Style(s.Rough, s.Metal, s.Cut ? GameView.StyleCut : 0)));
			}
		}
		return r;
	}

	/// <summary>The pictures of an imported surface; made once all of them are unpacked (until then plain).</summary>
	private GameView.LitLook LookOf(LitPart l)
	{
		if (l.Look != null)
		{
			return l.Look;
		}
		DccTexture?[] pics = l.Pics;
		bool ready = true;
		foreach (DccTexture? t in pics)
		{
			ready &= t == null || t.Ready;
		}
		GameView.LitLook k = new GameView.LitLook();
		GltfDoc.Mat? m = l.Sub.Mat;
		if (m != null)
		{
			k.Cutoff = m.Cutoff;
			k.Occlusion = m.Occlusion;
			k.NormalScale = m.NormalScale;
			k.Emissive = m.Emissive;
		}
		if (ready)
		{
			GltfDoc.TexRef?[] refs = { m?.Base, m?.NormalTex, m?.MetalRough, m?.Glow, m?.OcclusionTex };
			for (int i = 0; i < 5; i++)
			{
				if (pics[i]?.Rgba == null)
				{
					continue;
				}
				k.Tex[i] = _dccTex.GetValue(pics[i]!, t => new GameView.LitTexture(t.Rgba!, t.Width, t.Height));
				if (refs[i] != null)
				{
					refs[i]!.Matrix().CopyTo(k.Xf, 6 * i);
					k.UvSet |= refs[i]!.Uv == 1 ? 1 << i : 0;
				}
			}
			l.Look = k;
		}
		return k;
	}

	private void SyncDcc(GameView g)
	{
		if (!_dccVisible)
		{
			return;
		}
		Dictionary<DccImportResult.Part, bool> ok = new Dictionary<DccImportResult.Part, bool>();
		foreach (DccImportResult.Part p in _dccArt)
		{
			ok[p] = g.Place(p, p.Art, p.World);   // a game model named by the file
		}
		foreach (KeyValuePair<ModelInstance, DccImportResult.Part> e in _dccPart)
		{
			DccImportResult.Part p = e.Value;
			if (!ok.TryGetValue(p, out bool drawn))
			{
				drawn = false;
				if (p.Role is DccNames.Role.Render or DccNames.Role.NoCol)
				{
					if (!_dccLit.TryGetValue(p, out List<LitPart>? parts))
					{
						_dccLit[p] = parts = LitParts(p);
					}
					drawn = parts.Count > 0;
					foreach (LitPart l in parts)
					{
						g.PlaceLit(l.Mesh, LookOf(l), l.Rgba, l.Style, Matrix4x4.Identity);
					}
				}
				ok[p] = drawn;
			}
			if (drawn)
			{
				_liveSkip.Add(e.Key);
			}
		}
	}

	private GameView.LitTexture? TextureOf(ProjectMaterial m) => m.Pixels == null ? null : _matTex.GetValue(m, k => new GameView.LitTexture(k.Pixels!, k.Width, k.Height));

	private static uint ColorOf(ProjectMaterial m) => m.Pixels != null ? 0xffffffffu : Rgb(m.Rgb);

	/// <summary>An object with a Project material: the game's shader with the new colours painted over, or the plain mesh when it has no game model. True = its marker need not be drawn.</summary>
	private bool SyncObjectMaterial(GameView g, Spawner s, MarkerEntry e, ProjectMaterial m, string art)
	{
		if (!Mirror.Meshes.TryGetValue(e.Instance.Mesh, out Mirror.CpuMesh? mesh) || mesh.Idx.Length == 0)
		{
			return false;
		}
		mesh.Seen = Environment.TickCount64;
		mesh.Lit ??= mesh.ToLit();
		Matrix4x4 w = e.Instance.Transform.ToMatrix();
		bool model = e.UsesArtGroupMesh && art.Length > 0 && g.Place(s, art, w);
		g.PlaceLit(mesh.Lit, TextureOf(m), ColorOf(m), GameView.Style(0.92f, 0f, model ? GameView.StylePaint : 0), w);
		return true;
	}

	private void SyncItemMaterials(GameView g)
	{
		foreach (KeyValuePair<MapItem, ProjectMaterial> e in _itemMat)
		{
			MapItem it = e.Key;
			if (it.Hidden)
			{
				continue;
			}
			foreach (MeshData md in it.Meshes)
			{
				(List<Vector3> V, List<int> I) q = _liveEdits.TryGetValue(it, out Dictionary<MeshData, (List<Vector3> V, List<int> I)>? ed) && ed.TryGetValue(md, out (List<Vector3> V, List<int> I) x) ? x : (md.Vertices, md.Indices);
				if (!_itemLit.TryGetValue(md, out (object Verts, object Idx, GameView.LitMesh? Mesh) l) || l.Verts != q.V || l.Idx != q.I)
				{
					_itemLit[md] = l = (q.V, q.I, GameView.LitMesh.From(q.V, md.UVs, q.I));
				}
				if (l.Mesh != null)
				{
					g.PlaceLit(l.Mesh, md.UVs != null ? TextureOf(e.Value) : null, md.UVs != null ? ColorOf(e.Value) : Rgb(e.Value.FlatRgb), GameView.Style(0.92f, 0f, GameView.StylePaint), it.Transform);
				}
			}
		}
	}

	private void SyncPieces(GameView g)
	{
		foreach (KeyValuePair<ModelInstance, (MapItem Item, MeshData Mesh, int[] Tris, Vector3 Pivot)> e in _livePieces)
		{
			if (g.PlacePiece(e.Key, e.Value.Item, e.Value.Mesh, e.Value.Tris, e.Value.Item.Transform * Matrix4x4.CreateTranslation(-e.Value.Pivot) * e.Key.Transform.ToMatrix()))
			{
				_liveSkip.Add(e.Key);
			}
		}
	}
}
