using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Egodystonic.TinyFFR.Assets.Materials;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>Textured draw mode with full-size textures. The level paks only carry 64x64 stubs, so once the level is drawn in Textured
/// mode a worker reads every albedo / opacity texture from the game's texture dicts (TextureDictionary, box-downsampled to TexCap), then the
/// level meshes are rebuilt once with the full-size copies (MaterialFor prefers MapTexture.Full). The old materials / textures are freed when
/// that rebuild ends. The copies are uncompressed RGBA on the GPU, so the largest side is picked to fit a VRAM budget (dedicated VRAM / 8,
/// 192..768 MB): at 1024 the houses set (493 textures) needed ~2.7 GB and the editor died in VulkanTexture ("Unable to allocate image memory")
/// while the game was running. T2R_EDITOR_TEXCAP = fixed largest side in pixels (0 = stubs only).</summary>
public sealed partial class ViewportHost
{
	private Task<int>? _fullTexPrep;
	private bool _fullTexApplied;
	private readonly List<Material> _retiredMats = new List<Material>();
	private readonly List<Texture> _retiredTex = new List<Texture>();
	/// <summary>Material swap in progress: stub material -> full-size one, a time slice per frame (no mesh rebuild).</summary>
	private Queue<(MapMaterial Mat, List<(ModelInstance Inst, MapItem Item)> Users)>? _swapQueue;
	private int _retireIn;

	/// <summary>-1 = pick from the VRAM budget, 0 = stubs only, else the fixed largest side.</summary>
	private static readonly int TexCap = int.TryParse(Environment.GetEnvironmentVariable("T2R_EDITOR_TEXCAP"), out int v) && v >= 0 ? v : -1;

	/// <summary>GPU bytes of one texture box-halved until both sides fit `cap` (RGBA8 + mip chain).</summary>
	private static long FullBytes(int w, int h, int cap)
	{
		while ((w > cap || h > cap) && w >= 2 && h >= 2)
		{
			w /= 2;
			h /= 2;
		}
		return (long)w * h * 4 * 4 / 3;
	}

	/// <summary>Largest side (2048 .. 128) whose total fits the budget; 0 = not even 128 fits.</summary>
	private static int PickTexCap(List<MapTexture> texs, out long bytes, out long budget)
	{
		// free VRAM on the GPU (all processes: the game often runs beside the editor) minus 2 GB headroom, half of that, at most 512 MB;
		// the DXGI process budget and registry VRAM / 8 are fallbacks
		long ded0 = VramInfo.DedicatedBytes;
		if (ded0 > 0 && VramInfo.TryAdapterDedicatedUsage(out long inUse))
		{
			budget = Math.Clamp((ded0 - inUse - (2L << 30)) / 2, 0, 512L << 20);   // 640 MB with 2.9 GB free still failed (AMD, game running)
			Log.Info($"Textured: GPU {ded0 >> 20} MB, in use by all processes {inUse >> 20} MB");
		}
		else if (VramInfo.TryQueryLocal(out long osBudget, out long used))
		{
			budget = Math.Clamp((osBudget - used) / 4, 0, 512L << 20);
			Log.Info($"Textured: VRAM budget for this process {osBudget >> 20} MB, in use {used >> 20} MB");
		}
		else
		{
			long ded = VramInfo.DedicatedBytes;
			budget = Math.Clamp(ded > 0 ? ded / 8 : 256L << 20, 128L << 20, 384L << 20);
		}
		List<(int W, int H)> sizes = new List<(int, int)>();
		foreach (MapTexture t in texs)
		{
			TextureDictionary.Entry? e = TextureDictionary.Lookup(t.Hash);
			if (e != null && e.Width > t.Width)
			{
				sizes.Add((e.Width, e.Height));
			}
		}
		foreach (int cap in new[] { 2048, 1024, 512, 256, 128 })
		{
			bytes = sizes.Sum(s => FullBytes(s.W, s.H, cap));
			if (bytes <= budget)
			{
				return cap;
			}
		}
		bytes = 0;
		return 0;
	}

	/// <summary>From the tick: starts the worker when the level is fully drawn in a textured mode, applies its result when it is done.</summary>
	private void TickFullTex()
	{
		if (_swapQueue != null)
		{
			ProcessMaterialSwap();
			return;
		}
		if (_retireIn > 0 && --_retireIn == 0)
		{
			DisposeRetiredTex();   // a few frames after the last swap: nothing in flight uses the stub materials any more
		}
		// once every pak of the map is in: placeholder ("MATERIAL MISSING") submeshes take their real material by id, as the game does
		if (!_remapsDone && DrawMode >= SceneDrawMode.Textured && _mapItems.Count > 0 && _pendingMapGroups.Count == 0 && _drawQueue.Count == 0)
		{
			_remapsDone = true;
			int swapped = ResolveMaterialRemaps();
			if (_remapMissing.Count > 0)
			{
				// the rest live in other levels' paks: read those (resources/material-paks.tsv) on a worker, then resolve again
				List<ulong> ids = _remapMissing.ToList();
				string gm = _settings.GameDirectoryMain ?? "";
				_remapLoad = Task.Run(() => MaterialIndex.LoadPaksFor(ids, gm));
			}
			if (swapped > 0)
			{
				RequeueDrawMode();
				return;
			}
		}
		if (_remapLoad != null)
		{
			if (!_remapLoad.IsCompleted || _pendingMapGroups.Count > 0 || _drawQueue.Count > 0)
			{
				return;   // full-size textures wait too: they collect the materials after the swap
			}
			bool ok = _remapLoad.IsCompletedSuccessfully && _remapLoad.Result > 0;
			_remapLoad = null;
			if (ok && ResolveMaterialRemaps() > 0)
			{
				RequeueDrawMode();
				return;
			}
		}
		if (TexCap == 0 || DrawMode != SceneDrawMode.Textured || _fullTexApplied || _mapItems.Count == 0)
		{
			return;
		}
		if (_fullTexPrep == null)
		{
			if (_pendingMapGroups.Count > 0 || _drawQueue.Count > 0)
			{
				return;
			}
			// plus the layer materials of layered (physical-blend) submeshes (LayerBlend): they draw other textures of the material
			List<MapMaterial> mats = _mapItems.SelectMany(i => i.Meshes).Select(m => m.Material).Where(m => m != null).Select(m => m!).Concat(LayerBlend.LayerMaterials).Distinct().ToList();
			List<MapTexture> texs = mats.SelectMany(m => new[] { m.Albedo, m.AlphaTested ? m.Opacity : null }).Where(t => t != null).Select(t => t!).Distinct().ToList();
			string main = _settings.GameDirectoryMain;
			_fullTexPrep = Task.Run(() => LoadFullTextures(texs, mats, main));
			return;
		}
		if (!_fullTexPrep.IsCompleted || _pendingMapGroups.Count > 0 || _drawQueue.Count > 0)
		{
			return;
		}
		_fullTexApplied = true;
		int got = _fullTexPrep.IsCompletedSuccessfully ? _fullTexPrep.Result : 0;
		if (got == 0)
		{
			LogMaterialDiag();
			return;
		}
		// swap materials in place (a rebuild re-created every mesh while the old ones were still alive: twice the mesh memory). The stub
		// materials / textures stay alive until every instance has its full-size material.
		Dictionary<Material, MapMaterial> rev = new Dictionary<Material, MapMaterial>();
		foreach (KeyValuePair<MapMaterial, Material> kv in _matCache)
		{
			rev[kv.Value] = kv.Key;
		}
		Dictionary<MapMaterial, List<(ModelInstance, MapItem)>> users = new Dictionary<MapMaterial, List<(ModelInstance, MapItem)>>();
		foreach (MapItem it in _mapItems)
		{
			foreach (ModelInstance inst in it.Instances)
			{
				if (_instMat.TryGetValue(inst, out Material m) && rev.TryGetValue(m, out MapMaterial? mm))
				{
					if (!users.TryGetValue(mm, out var l))
					{
						users[mm] = l = new List<(ModelInstance, MapItem)>();
					}
					l.Add((inst, it));
				}
			}
		}
		_retiredMats.AddRange(_matCache.Values);
		_matCache.Clear();
		_retiredTex.AddRange(_texCache.Values);
		_texCache.Clear();
		_retiredTex.AddRange(_alphaTex);
		_alphaTex.Clear();
		_tintedTextures = 0;
		_swapQueue = new Queue<(MapMaterial, List<(ModelInstance, MapItem)>)>(users.Select(kv => (kv.Key, kv.Value)));
		Log.Phase($"draw mode {DrawMode}: full-size textures ready ({got}), swapping {users.Count} material(s)");
	}

	/// <summary>One time slice of the swap: new full-size material per stub material, set on the instances that show their own material
	/// (selected / filtered ones show the colour material and get theirs back on deselect through _instMat).</summary>
	private void ProcessMaterialSwap()
	{
		long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
		while (_swapQueue != null && _swapQueue.Count > 0)
		{
			if ((System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency > 25.0)
			{
				return;
			}
			var (mm, users) = _swapQueue.Dequeue();
			Material? nm = MaterialFor(mm);
			if (nm == null)
			{
				continue;
			}
			foreach (var (inst, item) in users)
			{
				if (!item.Instances.Contains(inst))
				{
					continue;   // replaced since (geometry edit)
				}
				try
				{
					_instMat[inst] = nm.Value;
					if ((_mapSel.Contains(item) ? MapSelectedColor : MapItemBase(item)).Equals(MapDefaultColor))
					{
						inst.SetMaterial(nm.Value);
					}
				}
				catch (Exception ex)
				{
					Log.Warn("Textured: material swap failed: " + ex.Message);
				}
			}
		}
		_swapQueue = null;
		RemakeSkinMaterials();
		_retireIn = 4;
		Log.Phase($"draw mode {DrawMode}: full-size textures applied, {_texCache.Count + _alphaTex.Count} texture(s), {_matCache.Count} material(s)");
		LogMaterialDiag();
	}

	/// <summary>A draw mode rebuild started: the rebuild makes its own (full-size) materials, the rest of the swap is not needed.</summary>
	private void CancelMaterialSwap()
	{
		if (_swapQueue != null)
		{
			_swapQueue = null;
		}
	}

	private static int LoadFullTextures(List<MapTexture> texs, List<MapMaterial> mats, string gameMain)
	{
		System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
		try
		{
			TextureDictionary.GameMainDir = gameMain;
			if (!TextureDictionary.EnsureIndex())
			{
				Log.Info("Textured: game texture dicts not found, staying on the level's 64x64 previews (Tools > Set Game Directory)");
				return 0;
			}
			// materials whose albedo / opacity texture has no stub in the level pak (shared textures) drew their base colour: house walls,
			// tree trunks and cars came out near-black. The game dicts hold those textures by the same hash.
			int fromDict = 0;
			foreach (MapMaterial m in mats)
			{
				if (m.Slots == null)
				{
					continue;
				}
				if (m.Albedo == null && DictSlot(m.Slots, s => s.Contains("BaseColor") && s.EndsWith("Map"), "g_tNdFetchBaseColor01Map") is MapTexture a)
				{
					m.Albedo = a;
					texs.Add(a);
					fromDict++;
				}
				if (m.AlphaTested && m.Opacity == null && DictSlot(m.Slots, s => s.Contains("Transparency") || s.Contains("Opacity") || s.Contains("Alpha"), null) is MapTexture o)
				{
					m.Opacity = o;
					texs.Add(o);
					fromDict++;
				}
			}
			if (fromDict > 0)
			{
				Log.Info($"Textured: {fromDict} albedo / opacity texture(s) not in the level paks, taken from the game dicts");
			}
			long bytes = 0, budget = 0;
			int cap = TexCap > 0 ? TexCap : PickTexCap(texs, out bytes, out budget);
			if (cap == 0)
			{
				Log.Info($"Textured: full-size textures would not fit the VRAM budget ({budget >> 20} MB), staying on the 64x64 previews");
				return 0;
			}
			int got = 0;
			Parallel.ForEach(texs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, t =>
			{
				if (t.LoadFull(cap))
				{
					System.Threading.Interlocked.Increment(ref got);
				}
			});
			Log.Info($"Textured: full-size textures {got}/{texs.Count} from the game dicts (largest side {cap}" + (TexCap > 0 ? ", T2R_EDITOR_TEXCAP" : $", ~{bytes >> 20} MB of a {budget >> 20} MB VRAM budget") + $"), {sw.Elapsed.TotalSeconds:0.0} s");
			return got;
		}
		catch (Exception ex)
		{
			Log.Warn("Textured: full-size texture load failed: " + ex.Message);
			return 0;
		}
	}

	private static readonly Dictionary<ulong, MapTexture> _dictOnly = new Dictionary<ulong, MapTexture>();

	/// <summary>A texture known only to the game dicts (no stub in the level pak): first slot matching `want` (the preferred slot first).</summary>
	private static MapTexture? DictSlot(Dictionary<string, ulong> slots, Func<string, bool> want, string? first)
	{
		IEnumerable<string> order = first != null && slots.ContainsKey(first) ? new[] { first }.Concat(slots.Keys) : slots.Keys;
		foreach (string s in order)
		{
			if (!want(s))
			{
				continue;
			}
			ulong h = slots[s];
			lock (_dictOnly)
			{
				if (_dictOnly.TryGetValue(h, out MapTexture? known))
				{
					return known;
				}
				if (TextureDictionary.Lookup(h) != null)
				{
					MapTexture t = new MapTexture { Hash = h, Path = "(game dict) " + s + " " + h.ToString("x16") };
					_dictOnly[h] = t;
					return t;
				}
			}
		}
		return null;
	}

	/// <summary>one log block after the full-size swap: materials that still draw a flat colour or a near-black texture (level designers
	/// compare the editor to the game: every such material is a visible difference).</summary>
	private void LogMaterialDiag()
	{
		try
		{
			Dictionary<MapMaterial, int> use = new Dictionary<MapMaterial, int>();
			Dictionary<MapMaterial, string> where = new Dictionary<MapMaterial, string>();
			Dictionary<string, int> noUv = new Dictionary<string, int>();
			foreach (MapItem it in _mapItems)
			{
				foreach (MeshData md in it.Meshes)
				{
					if (md.Material != null)
					{
						use[md.Material] = use.GetValueOrDefault(md.Material) + 1;
						where.TryAdd(md.Material, it.Name);
						if (md.UVs == null)
						{
							string k = md.Material.Name + " | " + it.Name + " | " + md.SourcePath;
							noUv[k] = noUv.GetValueOrDefault(k) + 1;
						}
					}
				}
			}
			Log.Info($"Textured diag: {noUv.Values.Sum()} textured mesh(es) without UVs (drawn with one texel)");
			foreach (var kv in noUv.OrderByDescending(kv => kv.Value).Take(25))
			{
				Log.Info($"  no UV x{kv.Value}: {kv.Key}");
			}
			// flat textures (one colour): a detail / mask map picked as albedo draws a plain grey surface
			foreach (var (m, n) in use.OrderByDescending(kv => kv.Value))
			{
				byte[]? fp = m.Albedo?.Full ?? m.Albedo?.Rgba();
				if (fp == null)
				{
					continue;
				}
				double s = 0, s2 = 0;
				int c = 0;
				for (int i = 0; i + 3 < fp.Length; i += 4 * 13)
				{
					double l = (0.2126 * fp[i] + 0.7152 * fp[i + 1] + 0.0722 * fp[i + 2]) / 255.0;
					s += l;
					s2 += l * l;
					c++;
				}
				double mean = s / Math.Max(1, c), sd = Math.Sqrt(Math.Max(0, s2 / Math.Max(1, c) - mean * mean));
				double sat = 0;
				for (int i = 0; i + 3 < fp.Length; i += 4 * 13)
				{
					sat += Math.Max(fp[i], Math.Max(fp[i + 1], fp[i + 2])) - Math.Min(fp[i], Math.Min(fp[i + 1], fp[i + 2]));
				}
				sat /= Math.Max(1, c) * 255.0;
				if (sd < 0.05 || (mean > 0.45 && sat < 0.06))
				{
					string slots = m.Slots == null ? "-" : string.Join(",", m.Slots.Keys.Select(k => k.Replace("g_tNdFetch", "")));
					Log.Info($"  flat/grey albedo mean {mean:0.00} sd {sd:0.000} sat {sat:0.00}: {m.Name} x{n} (e.g. {where.GetValueOrDefault(m)}) albedo {m.Albedo?.Path} slots {slots}");
				}
			}
			List<(MapMaterial M, int N, string Why, float Lum)> bad = new List<(MapMaterial, int, string, float)>();
			foreach (var (m, n) in use)
			{
				byte[]? px = m.Albedo?.Full ?? m.Albedo?.Rgba();
				if (m.Albedo == null)
				{
					bad.Add((m, n, "no albedo", -1));
					continue;
				}
				if (px == null)
				{
					bad.Add((m, n, $"albedo not decoded (fmt {m.Albedo.Format}, {m.Albedo.Width}x{m.Albedo.Height})", -1));
					continue;
				}
				double sum = 0;
				int cnt = 0;
				for (int i = 0; i + 3 < px.Length; i += 4 * 17)
				{
					sum += 0.2126 * px[i] + 0.7152 * px[i + 1] + 0.0722 * px[i + 2];
					cnt++;
				}
				float lum = cnt == 0 ? 0 : (float)(sum / cnt / 255.0);
				if (lum < 0.08f)
				{
					bad.Add((m, n, "dark albedo", lum));
				}
			}
			Log.Info($"Textured diag: {use.Count} material(s), {bad.Count(b => b.Why == "no albedo")} without albedo, {bad.Count(b => b.Why.StartsWith("albedo not"))} not decoded, {bad.Count(b => b.Why == "dark albedo")} near-black");
			foreach (var b in bad.OrderByDescending(b => b.N).Take(30))
			{
				string slots = b.M.Slots == null ? "-" : string.Join(",", b.M.Slots.Keys.Select(k => k.Replace("g_tNdFetch", "")));
				Log.Info($"  {b.Why}{(b.Lum >= 0 ? $" {b.Lum:0.000}" : "")}: {b.M.Name} x{b.N} (e.g. {where.GetValueOrDefault(b.M)}) base {b.M.BaseColor.X:0.00},{b.M.BaseColor.Y:0.00},{b.M.BaseColor.Z:0.00} albedo {b.M.Albedo?.Path} slots {slots}");
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Textured diag: " + ex.Message);
		}
	}

	/// <summary>After a rebuild: the stub materials / textures no instance uses any more.</summary>
	private void DisposeRetiredTex()
	{
		if (_retiredMats.Count > 0)
		{
			RemakeSkinMaterials();
		}
		foreach (Material m in _retiredMats)
		{
			try { m.Dispose(); } catch { }
		}
		_retiredMats.Clear();
		foreach (Texture t in _retiredTex)
		{
			try { t.Dispose(); } catch { }
		}
		_retiredTex.Clear();
	}

	private bool _remapsDone;
	private Task<int>? _remapLoad;
	private readonly HashSet<ulong> _remapMissing = new HashSet<ulong>();

	/// <summary>game logic for the "MATERIAL MISSING" placeholder: a level pak stores shared/utilities/rainbow at submesh +0x48 when the
	/// real material lives in another pak, and keeps the real material's StringId64 at +0xB0 (MeshData.MaterialId). The game looks that id up
	/// in every loaded pak; the editor looks it up in MapMaterial.ById (every material read so far). Returns how many submeshes changed.
	/// Unresolved ones stay on the placeholder (drawn plain grey).</summary>
	private int ResolveMaterialRemaps()
	{
		int changed = 0, missing = 0;
		_remapMissing.Clear();
		Dictionary<string, int> missed = new Dictionary<string, int>();
		HashSet<MeshData> seen = new HashSet<MeshData>(ReferenceEqualityComparer.Instance);
		foreach (MapItem it in _mapItems)
		{
			foreach (MeshData md in it.Meshes)
			{
				if (!seen.Add(md) || md.Material == null || !md.Material.IsPlaceholder || md.MaterialId == 0)
				{
					continue;
				}
				if (MapMaterial.ById.TryGetValue(md.MaterialId, out MapMaterial? real) && real != md.Material)
				{
					md.PakMaterial ??= md.Material;
					md.Material = real;
					changed++;
				}
				else
				{
					missing++;
					_remapMissing.Add(md.MaterialId);
					string k = $"{md.MaterialId:x16} ({it.BaseName})";
					missed[k] = missed.GetValueOrDefault(k) + 1;
				}
			}
		}
		if (changed + missing > 0)
		{
			Log.Info($"Textured: {changed} placeholder submesh(es) took their real material by id, {missing} not found in the loaded paks" + (missed.Count > 0 ? ": " + string.Join(", ", missed.OrderByDescending(kv => kv.Value).Take(12).Select(kv => kv.Key + " x" + kv.Value)) : ""));
		}
		return changed;
	}

	/// <summary>Map closed: the next level loads its own full-size textures.</summary>
	private void ResetFullTex()
	{
		_remapsDone = false;
		_remapLoad = null;
		_remapMissing.Clear();
		_swapQueue = null;
		_retireIn = 0;
		DisposeRetiredTex();
		_fullTexPrep = null;
		_fullTexApplied = false;
	}
}
