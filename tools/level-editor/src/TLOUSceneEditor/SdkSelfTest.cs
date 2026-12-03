using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>
/// T2R_EDITOR_SELFTEST=sdk: no window, no GPU. Checks the SDK phase 1 Asset Viewer data paths and writes PNGs of what the viewer would show:
/// weapons    - sdk-weapons.json, then mesh + textures of a few multiplayer guns (T2R_SDK_WEAPONS=id,id to pick), each rendered at 2 angles
/// characters - the first stage look CPU-skinned in bind pose and at a frame of a baked clip (T2R_SDK_CLIP to pick)
/// sounds     - banks.txt, then one bank decoded with vgmstream (T2R_SDK_BANK, default wpn-rifle-vepr)
/// Report: logs\sdktest\summary.txt (first line PASS / FAIL), pictures in logs\sdktest. Exit code 0 = all passed.
/// </summary>
public static class SdkSelfTest
{
	public static int Run()
	{
		string dir = Path.Combine(AppPaths.LogDirectory, "sdktest");
		List<string> rep = new List<string>();
		bool ok = true;
		void Fail(string s)
		{
			ok = false;
			rep.Add("FAIL " + s);
		}
		try
		{
			Directory.CreateDirectory(dir);
			foreach (string f in Directory.GetFiles(dir, "*.png"))
			{
				File.Delete(f);
			}
			EditorSettings st = EditorSettings.Load();
			string gm = st.GameDirectoryMain;
			rep.Add($"game main {gm} ({(Directory.Exists(gm) ? "ok" : "MISSING")}), ndarc {(Ndarc.IsAvailable ? "ok" : "MISSING")}");
			LookDictionaries.InitActorDict(AppPaths.ActorDictPath);
			SpinPreview.GameMain = gm;
			Func<string, List<MeshData>> loader = art => TLOUSceneEditor.Viewport.ViewportHost.LoadArtMeshes(art, gm);
			bool ui = Environment.GetEnvironmentVariable("T2R_SDK_UIONLY") == "1";   // only the window's pictures
			SdkView view = new SdkView(480, 360);
			byte[] px = new byte[view.W * view.H * 4];

			// ---- weapons
			List<SdkAssetViewer.WeaponRow> weapons = SdkAssetViewer.LoadWeapons(out string ws);
			rep.Add("weapons: " + ws);
			if (weapons.Count == 0)
			{
				Fail("no weapon list");
			}
			string[] pick = (Environment.GetEnvironmentVariable("T2R_SDK_WEAPONS") ?? (ui ? "" : "rifle-vepr,pistol-revolver-taurus,shotgun-remington-pump,bow-ellie")).Split(',', StringSplitOptions.RemoveEmptyEntries);
			foreach (string id in pick)
			{
				SdkAssetViewer.WeaponRow? w = weapons.FirstOrDefault(x => x.Id == id);
				if (w == null)
				{
					Fail($"weapon {id}: not in the list");
					continue;
				}
				for (int lod = 0; lod < 3; lod += 2)
				{
					string art = lod == 0 ? w.Art : $"{w.Art}.lod{lod}";
					Stopwatch sw = Stopwatch.StartNew();
					List<MeshData> meshes = LookDictionaries.FindPackageByArtGroup(art) != null ? loader(art) : new List<MeshData>();
					if (meshes.Count == 0)
					{
						if (lod == 0)
						{
							Fail($"weapon {id} art {art}: no mesh");
						}
						else
						{
							rep.Add($"  {id} {art}: no LOD {lod}");
						}
						continue;
					}
					SdkView.Model m = SdkView.FromMeshes(art, meshes);
					int tex = m.Parts.Count(p => p.Tex != null);
					rep.Add($"  {id} {art}: {m.Parts.Count} submeshes, {m.Tris} tris, {tex} textured, size {m.Radius * 2:0.00} m, bank {(w.Bank.Length > 0 ? w.Bank : "-")}, {sw.ElapsedMilliseconds} ms");
					if (lod == 0 && tex == 0)
					{
						Fail($"weapon {id}: no texture");
					}
					view.DefaultYaw = 1.45f;
					view.DefaultPitch = 0.18f;
					view.DefaultZoom = 1.5f;
					view.ResetCamera();
					view.RenderFrame(m, px, false);
					int cov = Coverage(px);
					if (cov < 500)
					{
						Fail($"weapon {id} lod {lod}: picture nearly empty ({cov} px)");
					}
					Save(Path.Combine(dir, $"weapon-{id}-lod{lod}.png"), px, view.W, view.H);
					if (lod == 0)
					{
						view.Yaw = 1.57f;
						view.Pitch = 0f;
						view.Zoom = 1.3f;
						view.RenderFrame(m, px, false);
						Save(Path.Combine(dir, $"weapon-{id}-side.png"), px, view.W, view.H);
						// hide the first part: the toggle must change the picture
						int before = Coverage(px);
						m.Parts[0].Visible = false;
						view.RenderFrame(m, px, false);
						rep.Add($"    part toggle '{m.Parts[0].Name}': {before} -> {Coverage(px)} px");
						m.Parts[0].Visible = true;
					}
				}
			}

			// ---- characters
			string posesDir = string.IsNullOrWhiteSpace(st.StagePosesDir) ? StagePoses.DefaultRoot : st.StagePosesDir;
			if (ui)
			{
				goto window;
			}
			StagePoses? poses = StagePoses.Load(posesDir, out string perr);
			if (poses == null)
			{
				Fail("pose data: " + perr);
			}
			else
			{
				string look = poses.Looks.Keys.OrderBy(k => k).First();
				StagePoses.LookInfo li = poses.Looks[look];
				Stopwatch sw = Stopwatch.StartNew();
				StagePoses.Skin? skin = poses.GetSkin(look);
				if (skin == null)
				{
					Fail("skin " + look);
				}
				else
				{
					SdkView.Model m = SdkView.FromSkin(look, skin, loader);
					rep.Add($"characters: {poses.Looks.Count} looks, {poses.Clips.Count} clips; {look}: {m.Parts.Count} parts, {m.Tris} tris, {m.Parts.Count(p => p.Tex != null)} textured, height {m.Radius * 2:0.00} m (box diagonal), {sw.ElapsedMilliseconds} ms");
					rep.Add($"  split per submesh: {m.Parts.Count(p => p.Name.Contains(" / "))} of {m.Parts.Count} parts ({skin.Parts.Count} baked parts)");
					view.DefaultYaw = -0.45f;
					view.DefaultPitch = 0.12f;
					view.DefaultZoom = 1.25f;
					view.ResetCamera();
					view.RenderFrame(m, px, false);
					Save(Path.Combine(dir, $"char-{look}-bind.png"), px, view.W, view.H);
					string clipName = Environment.GetEnvironmentVariable("T2R_SDK_CLIP") ?? poses.Clips.Where(c => c.Sex == li.Sex && c.Frames > 30).Select(c => c.Clip).OrderBy(c => c).FirstOrDefault() ?? "";
					StagePoses.Anim? a = clipName.Length > 0 ? poses.GetAnim(li.Sex, clipName) : null;
					if (a == null)
					{
						Fail("clip " + clipName);
					}
					else
					{
						System.Numerics.Vector3[] bind = (System.Numerics.Vector3[])m.V.Clone();
						int f = Math.Min(a.Frames - 1, a.Frames / 2);
						StagePoses.Pose(skin, a, f, m.V);
						m.Normals();
						double moved = 0;
						for (int i = 0; i < bind.Length; i++)
						{
							moved = Math.Max(moved, (m.V[i] - bind[i]).Length());
						}
						rep.Add($"  clip {clipName}: {a.Frames} frames {a.Fps:0.#} fps, frame {f}: max vertex move from bind {moved:0.00} m");
						if (moved < 0.01)
						{
							Fail("clip does not move the mesh");
						}
						view.RenderFrame(m, px, false);
						Save(Path.Combine(dir, $"char-{look}-{clipName}-f{f}.png"), px, view.W, view.H);
					}
				}
			}

			// ---- composer (CUSTOMIZE outfits baked by sdk_compose.py)
			SdkCompose.Lists? outfits = SdkCompose.Load(out string ost);
			rep.Add("composer: " + ost + ", script " + (SdkCompose.Script() ?? "MISSING") + ", python " + SdkCompose.Python());
			if (outfits == null)
			{
				Fail("composer lists: " + ost);
			}
			else
			{
				// (faction, sex, category -> label): the defaults, then crown hat + gas mask, hood up + half mask, a ported Seraphite top
				var tests = new List<(string Fac, string Sex, Dictionary<string, string> Labels)>
				{
					("wlf", "m", new Dictionary<string, string>()),
					("wlf", "f", new Dictionary<string, string> { ["hat"] = "COWBOY HAT", ["mask"] = "ELLIE'S GAS MASK", ["torso"] = "FIELD JACKET", ["face"] = "FACE 05" }),
					("scar", "m", new Dictionary<string, string> { ["hat"] = "HOOD UP", ["mask"] = "HALF MASK I", ["torso"] = "ELDER'S HOODED COAT" }),
					("scar", "f", new Dictionary<string, string> { ["torso"] = "ISLANDER LONG COAT", ["mask"] = "BONG MASK", ["face"] = "FACE 03" }),
					// (rows whose part names the stage bake did not resolve: a -detach pak, a face and sleeves of a WLF kit, a hat cut out of a head)
					("wlf", "m", new Dictionary<string, string> { ["hat"] = "BALL CAP", ["torso"] = "ROLLED-SLEEVE JACKET", ["face"] = "FACE 04" }),
					("wlf", "f", new Dictionary<string, string> { ["hat"] = "BEANIE", ["mask"] = "LEV'S GAS MASK", ["torso"] = "PUFFER VEST" }),
					// (a dark palette face: the kit hands take the face's skin colour)
					("scar", "f", new Dictionary<string, string> { ["face"] = "FACE 05" }),
				};
				foreach (var (fac, sex, labels) in tests)
				{
					string key = fac + "-" + sex;
					Dictionary<string, int> opick = new Dictionary<string, int>(outfits.Defaults.TryGetValue(key, out var d) ? d : new Dictionary<string, int>());
					foreach (var (cat, label) in labels)
					{
						int i = outfits.ByKey[key].TryGetValue(cat, out var rows) ? rows.FindIndex(r => r.Label == label) : -1;
						if (i < 0)
						{
							Fail($"composer: no {key} {cat} row {label}");
							continue;
						}
						opick[cat] = i;
					}
					Stopwatch sw3 = Stopwatch.StartNew();
					SdkCompose.Result? cr = SdkCompose.Bake(fac, sex, opick, outfits.Source, out string cst);
					if (cr?.Skin == null)
					{
						Fail($"composer bake {key}: {cst}");
						continue;
					}
					SdkView.Model m = SdkView.FromSkin(key, cr.Skin, SdkCompose.Loader(cr, loader), 512, SdkCompose.Leaves(cr));
					int tinted = SdkCompose.ApplyColours(m, cr.Meta?["colours"] as Newtonsoft.Json.Linq.JObject);
					int skinned = SdkCompose.ApplySkin(m, cr.Meta?["skin"]);
					int offParts = SdkCompose.HideUndrawable(m);
					if (Environment.GetEnvironmentVariable("T2R_SDK_PARTS") == "1")
					{
						foreach (SdkView.Part p in m.Parts)
						{
							double ar = 0, ag = 0, ab = 0, n = 0;
							for (int i = 0; p.Tex != null && i + 3 < p.Tex.Length; i += 4 * 97)
							{
								ar += p.Tex[i]; ag += p.Tex[i + 1]; ab += p.Tex[i + 2]; n++;
							}
							rep.Add($"    part {p.Name} | mat {p.Material?.Name} | tex {(p.Tex != null ? $"{p.TW}x{p.TH} avg {ar / Math.Max(1, n):0} {ag / Math.Max(1, n):0} {ab / Math.Max(1, n):0}" : "none")} | op {(p.Op != null ? "yes" : p.Material?.AlphaTested == true ? "MISSING" : "-")} | visible {p.Visible}");
						}
					}
					string tag = key + "-" + string.Join("-", opick.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value));
					rep.Add($"  {key} [{string.Join(", ", opick.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + outfits.ByKey[key][p.Key][p.Value].Label))}]: " +
						$"{(cr.Cached ? "cache" : "baked")} {cr.Ms} ms, total {sw3.ElapsedMilliseconds} ms; {cr.Skin.Parts.Count} baked parts, {m.Parts.Count} drawn, {m.Parts.Count(p => p.Tex != null)} textured, {tinted} tinted, skin {cr.Meta?["skin"]?.ToString(Newtonsoft.Json.Formatting.None) ?? "none"} on {skinned}, {offParts} off (glass / blended), " +
						$"{m.Tris} tris, joints {cr.Skin.JointCount}; missing paks {cr.Meta?["missing_paks"]?.Count() ?? -1} parts {cr.Meta?["missing_parts"]?.Count() ?? -1}, hidden {cr.Meta?["hidden"]?.Count() ?? -1}, " +
						$"virtual near {cr.Meta?["virtual_near"]} anchor {cr.Meta?["virtual_anchor"]}");
					Newtonsoft.Json.Linq.JObject? cols = cr.Meta?["colours"] as Newtonsoft.Json.Linq.JObject;
					foreach (SdkView.Part p in m.Parts.Where(p => !p.Name.Contains(" / ") || cols?[p.Name.Substring(p.Name.IndexOf(" / ") + 3)] == null).Take(10))
					{
						rep.Add($"    not tinted: {p.Name}" + (p.Name.Contains(" / ") ? " (no colour params)" : " (no submesh match)"));
					}
					foreach (SdkView.Part p in m.Parts.Where(p => p.Tex == null).Take(6))
					{
						rep.Add($"    untextured: {p.Name}");
					}
					if ((cr.Meta?["missing_parts"]?.Count() ?? 0) + (cr.Meta?["missing_paks"]?.Count() ?? 0) > 0)
					{
						Fail($"composer {key}: missing {cr.Meta?["missing_paks"]} {cr.Meta?["missing_parts"]}");
					}
					view.DefaultYaw = -0.45f;
					view.DefaultPitch = 0.12f;
					view.DefaultZoom = 1.25f;
					view.ResetCamera();
					view.RenderFrame(m, px, false);
					Save(Path.Combine(dir, $"outfit-{tag}-bind.png"), px, view.W, view.H);
					int sx = sex == "f" ? 1 : 0;
					string oclip = poses?.Clips.Where(c => c.Sex == sx && c.Frames > 30).Select(c => c.Clip).OrderBy(c => c).FirstOrDefault() ?? "";
					StagePoses.Anim? oa = oclip.Length > 0 ? poses!.GetAnim(sx, oclip) : null;
					if (oa != null)
					{
						if (oa.JointCount < cr.Skin.JointCount)
						{
							Fail($"composer {key}: skin joints {cr.Skin.JointCount} > clip joints {oa.JointCount}");
						}
						int f = Math.Min(oa.Frames - 1, oa.Frames / 2);
						StagePoses.Pose(cr.Skin, oa, f, m.V);
						m.Normals();
						view.RenderFrame(m, px, false);
						Save(Path.Combine(dir, $"outfit-{tag}-{oclip}-f{f}.png"), px, view.W, view.H);
					}
				}
			}

			// ---- sounds
			List<string> banks = SdkSounds.BankNames(gm);
			rep.Add($"sounds: {banks.Count} banks in banks.txt, vgmstream {SdkSounds.Decoder() ?? "MISSING"}");
			string bank = Environment.GetEnvironmentVariable("T2R_SDK_BANK") ?? "wpn-rifle-vepr";
			Stopwatch sw2 = Stopwatch.StartNew();
			List<SdkSounds.Wave> waves = SdkSounds.Decode(gm, bank, out string sst);
			rep.Add($"  {bank}: {sst}, {sw2.ElapsedMilliseconds} ms");
			foreach (SdkSounds.Wave w in waves.Take(6))
			{
				rep.Add($"    {w.Name}: {w.Seconds:0.00} s, {w.Channels} ch, {w.Rate} Hz");
			}
			if (waves.Count == 0)
			{
				Fail("no waves decoded from " + bank);
			}
			// ---- the window itself (never shown): build it, drive each tab, render its content offscreen
			window:
			try
			{
				SdkAssetViewer win = new SdkAssetViewer(null, gm, posesDir, loader);
				win.SelectWeapon("rifle-vepr");
				Pump(6000);
				UiShot(win, Path.Combine(dir, "ui-weapons.png"));
				win.SelectCharacter("t2r-stage-wlf-male", Environment.GetEnvironmentVariable("T2R_SDK_CLIP") ?? "cap-npc-m-stand-talking-fw-a-loop");
				Pump(12000);
				UiShot(win, Path.Combine(dir, "ui-characters.png"));
				int cc = win.ComposeCount;
				win.SelectOutfit("scar", "f", new Dictionary<string, string> { ["hat"] = "HOOD UP", ["mask"] = "GAS MASK" });
				for (int w = 0; w < 120 && win.ComposeCount == cc; w++)
				{
					Pump(500);
				}
				Pump(3000);
				UiShot(win, Path.Combine(dir, "ui-composer.png"));
				rep.Add("window composer: " + (win.ComposeCount > cc ? "shown" : "NOT shown") + ", " + win.ComposeStatus);
				if (win.ComposeCount == cc)
				{
					Fail("composer window: outfit not shown: " + win.ComposeStatus);
				}
				win.OpenBank("wpn-rifle-vepr");
				Pump(4000);
				UiShot(win, Path.Combine(dir, "ui-sounds.png"));
				rep.Add("window: built, 3 tabs + composer rendered (ui-*.png)");
				win.Close();
			}
			catch (Exception ex)
			{
				Fail("window: " + ex);
			}
		}
		catch (Exception ex)
		{
			Fail("exception: " + ex);
		}
		rep.Insert(0, ok ? "PASS" : "FAIL");
		File.WriteAllLines(Path.Combine(dir, "summary.txt"), rep);
		return ok ? 0 : 1;
	}

	private static void Pump(int ms)
	{
		DateTime end = DateTime.Now.AddMilliseconds(ms);
		while (DateTime.Now < end)
		{
			System.Windows.Threading.DispatcherFrame f = new System.Windows.Threading.DispatcherFrame();
			System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => f.Continue = false));
			System.Windows.Threading.Dispatcher.PushFrame(f);
			System.Threading.Thread.Sleep(15);
		}
	}

	/// <summary>Renders the (not shown) window's content at 1180x760 to a PNG.</summary>
	private static void UiShot(System.Windows.Window w, string path)
	{
		if (w.Content is not System.Windows.FrameworkElement c)
		{
			return;
		}
		w.Content = null;
		System.Windows.Controls.Border host = new System.Windows.Controls.Border { Background = w.Background, Child = c };
		System.Windows.Size size = new System.Windows.Size(1440, 880);
		host.Measure(size);
		host.Arrange(new System.Windows.Rect(size));
		host.UpdateLayout();
		Pump(300);
		host.UpdateLayout();
		RenderTargetBitmap rtb = new RenderTargetBitmap(1440, 880, 96, 96, PixelFormats.Pbgra32);
		rtb.Render(host);
		PngBitmapEncoder enc = new PngBitmapEncoder();
		enc.Frames.Add(BitmapFrame.Create(rtb));
		using (FileStream fs = File.Create(path))
		{
			enc.Save(fs);
		}
		host.Child = null;
		w.Content = c;
	}

	private static int Coverage(byte[] px)
	{
		int n = 0;
		for (int i = 3; i < px.Length; i += 4)
		{
			if (px[i] > 0)
			{
				n++;
			}
		}
		return n;
	}

	private static void Save(string path, byte[] px, int w, int h)
	{
		// the viewer's dark backdrop under the premultiplied picture, as the window shows it
		byte[] o = new byte[px.Length];
		for (int i = 0; i < px.Length; i += 4)
		{
			float a = px[i + 3] / 255f;
			o[i] = (byte)Math.Min(255, px[i] + 0x2B * (1 - a));
			o[i + 1] = (byte)Math.Min(255, px[i + 1] + 0x2B * (1 - a));
			o[i + 2] = (byte)Math.Min(255, px[i + 2] + 0x2B * (1 - a));
			o[i + 3] = 255;
		}
		BitmapSource b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, o, w * 4);
		PngBitmapEncoder enc = new PngBitmapEncoder();
		enc.Frames.Add(BitmapFrame.Create(b));
		using FileStream fs = File.Create(path);
		enc.Save(fs);
	}
}
