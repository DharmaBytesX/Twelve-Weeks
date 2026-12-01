using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Windows.Media.Imaging;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;

namespace TLOUSceneEditor;

/// <summary>
/// Headless check of the CUSTOMIZE stage kit (no window, no GPU device):
/// <c>TLOUSceneEditor.exe --selftest-stage maps-edit\menu-wlf\menu-wlf.pak [more.pak] [--repo checkout] [--poses dir] [--tmp dir]</c>.
/// Per pak: the 9 markers + stage looks, the editor's lines vs the sidecar's seed lines (editor_menu_stage.py), an edit -> PackageWriter + sidecar
/// -> re-read round trip, the python import of the editor-written pak (same lines, fpose included); then the guide geometry, the overlay image
/// and the pose browser data (skins + clips CPU-skinned). Report: logs\selftest-stage.txt, exit code 0 = all passed.
/// </summary>
public static class StageSelfTest
{
	public static int Run(string[] args)
	{
		StringBuilder rep = new StringBuilder();
		int fail = 0, pass = 0;
		void Say(string s)
		{
			rep.AppendLine(s);
			try { Console.WriteLine(s); } catch { }
		}
		void Check(bool ok, string what)
		{
			if (ok) pass++; else fail++;
			Say((ok ? "PASS " : "FAIL ") + what);
		}
		string? Opt(string n)
		{
			int i = Array.IndexOf(args, n);
			return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
		}
		string? repo = Opt("--repo");
		string poses = Opt("--poses") ?? StagePoses.DefaultRoot;
		string tmpRoot = Opt("--tmp") ?? Path.Combine(Path.GetTempPath(), "t2r-stage-selftest");
		List<string> paks = new List<string>();
		for (int i = 0; i < args.Length; i++)
		{
			if (args[i].StartsWith("--", StringComparison.Ordinal))
			{
				i++;
				continue;
			}
			paks.Add(args[i]);
		}
		try
		{
			MenuStage.RegisterLooks();
			foreach (string pak in paks)
			{
				Say("== " + pak);
				CheckPak(pak, repo, tmpRoot, Check, Say);
			}
			CheckMath(Check);
			CheckOverlay(new EditorSettings().StageOverlayImage, Check);
			CheckPoses(poses, Check, Say);
		}
		catch (Exception ex)
		{
			Check(false, "exception: " + ex);
		}
		Say($"== {pass} passed, {fail} failed");
		try
		{
			Directory.CreateDirectory(AppPaths.LogDirectory);
			File.WriteAllText(Path.Combine(AppPaths.LogDirectory, "selftest-stage.txt"), rep.ToString());
		}
		catch
		{
		}
		return fail == 0 ? 0 : 1;
	}

	private static List<Spawner> Read(string pak) => PackageReader.ParsePackage(File.ReadAllBytes(pak))?.Spawners ?? new List<Spawner>();

	private static void CheckPak(string pak, string? repo, string tmpRoot, Action<bool, string> Check, Action<string> Say)
	{
		string key = Path.GetFileNameWithoutExtension(pak);
		int sc = MenuStage.SceneOf(key);
		Check(MenuStage.IsStageKey(key) && sc > 0, $"{key}: a stage key (scene {sc})");
		List<Spawner> sp = Read(pak);
		Check(MenuStage.AllNames.All(n => sp.Any(s => s.SpawnerName == n)), $"{key}: all 9 markers ({string.Join(", ", sp.Select(s => s.SpawnerName))})");
		for (int k = 0; k < 2; k++)
		{
			Spawner? m = sp.FirstOrDefault(s => s.SpawnerName == (k == 0 ? MenuStage.Model0 : MenuStage.Model1));
			bool ok = m != null && MenuStage.ParseLook(m.ArtGroup, out int fac, out int sex) && fac == MenuStage.DefaultFac(sc, k) && sex == 0;
			Check(ok, $"{key}: model {k} art {m?.ArtGroup} = the {(MenuStage.DefaultFac(sc, k) == 1 ? "Seraphite" : "WLF")} male stage look");
			Check(m != null && LookDictionaries.GetLookParts(m.ArtGroup ?? "")?.Count >= 10, $"{key}: model {k} look resolves to its kit parts");
		}
		string side = MenuStage.SidecarPath(pak);
		Check(File.Exists(side), $"{key}: sidecar {side}");
		MenuStage.Params p = MenuStage.Load(side, key);
		List<string>? lines = MenuStage.Lines(p, sp, out string miss);
		Check(lines != null, $"{key}: editor lines ({miss})");
		if (lines == null)
		{
			return;
		}
		foreach (string l in lines)
		{
			Say("   " + l);
		}
		List<string> seed = p.Raw["seed_lines"]?.Select(x => (string)x!).ToList() ?? new List<string>();
		Check(seed.Count == 6 && lines.Count == 6 && seed.Zip(lines).All(z => MenuStage.SameLine(z.First, z.Second)), $"{key}: editor lines = editor_menu_stage.py seed lines ({seed.Count})");

		// edit -> save -> re-read
		string dir = Path.Combine(tmpRoot, key);
		Directory.CreateDirectory(dir);
		string outPak = Path.Combine(dir, key + ".pak");
		Spawner m0 = sp.First(s => s.SpawnerName == MenuStage.Model0);
		float yaw0 = MenuStage.YawPitch(m0.EffectiveRotationQuaternion).Yaw;
		Quaternion q = MenuStage.FromYawPitch(yaw0 + 12.5f, 0f);
		m0.RotationEuler = EulerMath.QuaternionToEulerDegrees(q);
		m0.SourceRotationQuaternion = q;
		m0.Position += new Vector3(0.25f, 0f, -0.4f);
		m0.ArtGroup = MenuStage.LookName(MenuStage.DefaultFac(sc, 0), 1);
		Spawner cam = sp.First(s => s.SpawnerName == MenuStage.CameraName);
		var (cy, cpch) = MenuStage.YawPitch(cam.EffectiveRotationQuaternion);
		Quaternion cq = MenuStage.FromYawPitch(cy - 7f, cpch + 3f);
		cam.RotationEuler = EulerMath.QuaternionToEulerDegrees(cq);
		cam.SourceRotationQuaternion = cq;
		sp.First(s => s.SpawnerName == MenuStage.AimName(1)).Position += new Vector3(0.5f, 0.1f, 0.2f);
		p.Fov = 33.5f;
		p.Lights[2].R = 0.25f;
		p.Lights[2].Intensity = 11f;
		p.Lights[0].Shadow = false;
		p.Models[0].Fac = MenuStage.DefaultFac(sc, 0);
		p.Models[0].Sex = 1;
		p.Models[0].Clip = "selftest-clip-f";
		p.Models[1].Clip = "selftest-clip-m";
		List<string> want = MenuStage.Lines(p, sp, out _)!;
		PackageWriter.BuildPackage(outPak, sp);
		MenuStage.Save(p, MenuStage.SidecarPath(outPak));
		List<Spawner> sp2 = Read(outPak);
		MenuStage.Params p2 = MenuStage.Load(MenuStage.SidecarPath(outPak), key);
		List<string>? got = MenuStage.Lines(p2, sp2, out _);
		Check(got != null && got.Count == want.Count && got.Zip(want).All(z => MenuStage.SameLine(z.First, z.Second)), $"{key}: edit -> pak + sidecar -> re-read gives the same {want.Count} lines");
		Check(want.Count(l => l.StartsWith("spose ")) == 2 && want.Contains($"spose {sc} 0 selftest-clip-f"), $"{key}: spose lines ({string.Join(" | ", want.Where(l => l.StartsWith("spose ")))})");
		Check(p2.Raw["seed_lines"] != null && p2.Raw["fov_note"] != null, $"{key}: the sidecar keeps the fields the editor does not own");
		Spawner? r0 = sp2.FirstOrDefault(s => s.SpawnerName == MenuStage.Model0);
		Check(r0 != null && r0.ArtGroup == m0.ArtGroup, $"{key}: the model look survives the pak ({r0?.ArtGroup})");

		// the python import of the editor-written pak
		if (repo != null && File.Exists(Path.Combine(repo, "tools", "maps", "editor_menu_stage.py")))
		{
			string txt = Path.Combine(dir, "py-lines.txt");
			ProcessStartInfo psi = new ProcessStartInfo("python") { WorkingDirectory = repo, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
			foreach (string a in new[] { Path.Combine(repo, "tools", "maps", "editor_menu_stage.py"), "import", key.Substring(5), outPak, "--out", tmpRoot, "--no-header", "--txt", txt })
			{
				psi.ArgumentList.Add(a);
			}
			using Process? pr = Process.Start(psi);
			string o = pr!.StandardOutput.ReadToEnd() + pr.StandardError.ReadToEnd();
			pr.WaitForExit(120000);
			List<string> py = File.Exists(txt) ? File.ReadAllLines(txt).Where(l => l.Length > 0 && !l.StartsWith("#")).ToList() : new List<string>();
			bool same = pr.ExitCode == 0 && py.Count == want.Count && py.Zip(want).All(z => MenuStage.SameLine(z.First, z.Second));
			Check(same, $"{key}: python import of the editor's pak = the editor's lines (exit {pr.ExitCode}, {py.Count} lines)");
			if (!same)
			{
				Say(o);
				foreach (string l in py)
				{
					Say("   py " + l);
				}
			}
		}
		else
		{
			Say($"SKIP {key}: python import (no --repo with tools/maps/editor_menu_stage.py)");
		}
	}

	private static void CheckMath(Action<bool, string> Check)
	{
		bool rt = true;
		foreach (float y in new[] { -170f, -99.95f, 0f, 45f, 87.92f, 179f })
		{
			foreach (float pt in new[] { -20f, 0f, 2f, 35f })
			{
				var (yy, pp) = MenuStage.YawPitch(MenuStage.FromYawPitch(y, pt));
				rt &= MathF.Abs(((yy - y + 540f) % 360f) - 180f) < 0.01f && MathF.Abs(pp - pt) < 0.01f;
			}
		}
		Check(rt, "yaw / pitch -> quaternion -> yaw / pitch");
		float v = MenuStage.GameVerticalFov(40f, false);
		Check(MathF.Abs(v - 23.0f) < 0.6f, $"16:9 horizontal 40 = {v:0.00} vertical");
		var f = MenuStage.Frame169(1600, 1000, 30f);
		Check(Math.Abs(f.W - 1600) < 0.01 && Math.Abs(f.H - 900) < 0.01 && Math.Abs(f.Y - 50) < 0.01 && f.ViewVFov > 30f, $"letterbox 1600x1000: frame {f.W}x{f.H} at y {f.Y}, view vfov {f.ViewVFov:0.00}");
		var g = MenuStage.Frame169(1000, 1000, 30f);
		Check(Math.Abs(g.H - 562.5) < 0.01 && g.ViewVFov > 45f, $"letterbox 1000x1000: frame height {g.H}, view vfov {g.ViewVFov:0.00}");
		List<(Vector3, Vector3, int)> cone = new List<(Vector3, Vector3, int)>();
		MenuStage.Cone(cone, new Vector3(1, 2, 3), new Vector3(1, 0, 3), 40f, 6f, 0xFFFFFF);
		Vector3 apex = new Vector3(1, 2, 3);
		bool angle = cone.Where(s => s.Item1 == apex).All(s => { Vector3 d = Vector3.Normalize(s.Item2 - apex); return Vector3.Dot(d, -Vector3.UnitY) > MathF.Cos(20.01f * MathF.PI / 180f); });
		Check(cone.Count > 60 && angle, $"spot cone: {cone.Count} segments, spokes inside the 40 degree cone");
		List<(Vector3, Vector3, int)> fr = new List<(Vector3, Vector3, int)>();
		MenuStage.Frustum(fr, Vector3.Zero, MenuStage.FromYawPitch(0f, 0f), 30f, 1f, 0xFFFFFF);
		Check(fr.Count == 11 && fr.All(s => float.IsFinite(s.Item2.X)), "camera frustum: 11 segments");
	}

	private static void CheckOverlay(string path, Action<bool, string> Check)
	{
		try
		{
			BitmapDecoder d = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
			BitmapFrame fr = d.Frames[0];
			Check(fr.PixelWidth == 1920 && fr.PixelHeight == 1080, $"overlay image {path}: {fr.PixelWidth}x{fr.PixelHeight} {fr.Format}");
		}
		catch (Exception ex)
		{
			Check(false, "overlay image " + path + ": " + ex.Message);
		}
	}

	private static void CheckPoses(string root, Action<bool, string> Check, Action<string> Say)
	{
		StagePoses? ps = StagePoses.Load(root, out string err);
		if (ps == null)
		{
			Say("SKIP poses: " + err);
			return;
		}
		Check(ps.Clips.Count > 0 && ps.Looks.Count > 0, $"poses index: {ps.Looks.Count} looks, {ps.Clips.Count} clips ({ps.Clips.Count(c => c.MenuLoaded)} menu-loaded)");
		foreach (StagePoses.LookInfo li in ps.Looks.Values)
		{
			Stopwatch sw = Stopwatch.StartNew();
			StagePoses.Skin? sk = ps.GetSkin(li.Name);
			Check(sk != null, $"skin {li.Name}: {sk?.VCount} verts, {sk?.ICount / 3} tris, {sk?.JointCount} joints, {sk?.Parts.Count} parts ({sw.ElapsedMilliseconds} ms)");
			if (sk == null)
			{
				continue;
			}
			Vector3[] buf = new Vector3[sk.VCount];
			StagePoses.Pose(sk, null, 0, buf);
			var (lo, hi) = StagePoses.Bounds(buf, sk.VCount);
			Check(hi.Y - lo.Y > 1.3f && hi.Y - lo.Y < 2.2f && MathF.Abs(lo.Y) < 0.2f, $"  bind: height {hi.Y - lo.Y:0.00} m, feet y {lo.Y:0.000}");
			float wsum = 0f;
			int bad = 0;
			for (int v = 0; v < sk.VCount; v++)
			{
				float s = sk.Weights[v * 4] + sk.Weights[v * 4 + 1] + sk.Weights[v * 4 + 2] + sk.Weights[v * 4 + 3];
				wsum += s;
				if (MathF.Abs(s - 1f) > 0.02f)
				{
					bad++;
				}
			}
			Check(bad < sk.VCount / 100 + 1, $"  weights: mean sum {wsum / sk.VCount:0.000}, {bad} vertices off 1");
			List<StagePoses.ClipInfo> mine = ps.Clips.Where(c => c.Sex == li.Sex).ToList();
			foreach (StagePoses.ClipInfo ci in new[] { mine.FirstOrDefault(c => c.MenuLoaded), mine.FirstOrDefault(c => !c.MenuLoaded), mine.LastOrDefault() }.Where(c => c != null).Distinct().Cast<StagePoses.ClipInfo>())
			{
				sw.Restart();
				StagePoses.Anim? an = ps.GetAnim(ci.Sex, ci.Clip);
				long readMs = sw.ElapsedMilliseconds;
				if (an == null)
				{
					Check(false, $"  clip {ci.Clip}: not readable");
					continue;
				}
				sw.Restart();
				StagePoses.Pose(sk, an, an.Frames / 2, buf);
				long poseMs = sw.ElapsedMilliseconds;
				var (a, b) = StagePoses.Bounds(buf, sk.VCount);
				Vector3 c = (a + b) * 0.5f;
				bool fin = float.IsFinite(a.X) && float.IsFinite(b.Y);
				Check(fin && b.Y - a.Y > 0.5f && b.Y - a.Y < 2.4f && MathF.Abs(c.X) < 1.2f && MathF.Abs(c.Z) < 1.2f && an.JointCount >= sk.JointCount,
					$"  clip {ci.Clip} ({ci.Menu}): {an.Frames} f @ {an.Fps:0.#}, joints {an.JointCount}/{sk.JointCount}; mid frame height {b.Y - a.Y:0.00}, centre {c.X:0.00} {c.Z:0.00}; read {readMs} ms, pose {poseMs} ms");
			}
		}
	}
}
