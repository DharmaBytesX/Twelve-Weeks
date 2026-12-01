using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows.Threading;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor;

/// <summary>
/// T2R_EDITOR_SELFTEST=dccui T2R_DCC_FILE=&lt;glb / gltf / fbx&gt; (with T2R_EDITOR_QUIET=1): empty scene, live link on a copy of the file
/// (logs\dccui\live.&lt;ext&gt;), checks the preview + spawners, then rewrites the live file with the first collision box moved 5 m (temp file +
/// rename, as the DCC helpers do) and checks the live re-import moved the preview and made no new spawners. Frames the preview and waits
/// T2R_DCC_HOLD seconds (default 6) for a window capture, writes logs\dccui\summary.txt (first line PASS / FAIL), closes the editor.
/// Started from AddDccMenu (no extra hook).
/// </summary>
public partial class MainWindow
{
	private void DccMaybeUiTest()
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") != "dccui")
		{
			return;
		}
		string src = Environment.GetEnvironmentVariable("T2R_DCC_FILE") ?? "";
		string dir = Path.Combine(AppPaths.LogDirectory, "dccui");
		List<string> rep = new List<string>();
		List<string> fails = new List<string>();
		void Check(bool ok, string what)
		{
			rep.Add((ok ? "  ok   " : "  FAIL ") + what);
			if (!ok) fails.Add(what);
		}
		int hold = int.TryParse(Environment.GetEnvironmentVariable("T2R_DCC_HOLD"), out int h) ? h : 6;
		string live = Path.Combine(dir, "live" + Path.GetExtension(src));
		int step = 0, waited = 0, spawnersAfter1 = 0;
		Vector3 box1 = default;
		DispatcherTimer t = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
		void Finish()
		{
			t.Stop();
			rep.Insert(0, fails.Count == 0 ? "PASS" : $"FAIL ({fails.Count}): " + string.Join(" | ", fails));
			try { File.WriteAllLines(Path.Combine(dir, "summary.txt"), rep); } catch { }
			DccLiveStop();
			Environment.Exit(fails.Count == 0 ? 0 : 1);   // Close would ask to save the test scene
		}
		t.Tick += (_, _) =>
		{
			try
			{
				waited++;
				switch (step)
				{
				case 0:
					if (_viewport == null)
					{
						if (waited > 120) { Check(false, "viewport ready"); Finish(); }
						return;
					}
					Directory.CreateDirectory(dir);
					foreach (string f in Directory.GetFiles(dir, "live*").Concat(Directory.GetFiles(dir, "ready.txt")).Concat(Directory.GetFiles(dir, "summary.txt"))) File.Delete(f);
					File.Copy(src, live, true);
					rep.Add("file " + src);
					DccLiveStart(live);
					step = 1; waited = 0;
					return;
				case 1:
					if (_dccApplied < 1)
					{
						if (waited > 40) { Check(false, "first live import"); Finish(); }
						return;
					}
					rep.Add("import 1: " + _dccLast);
					Check(_dccLast != null && _dccLast.Parts.Count > 0, "parts imported");
					Check((_viewport?.DccPreviewParts ?? 0) > 0, $"preview drawn ({_viewport?.DccPreviewParts} parts, {_viewport?.DccPreviewTriangles} tris)");
					spawnersAfter1 = _document.Spawners.Count;
					Check(spawnersAfter1 == _dccLast!.Markers.Count, $"markers -> spawners ({spawnersAfter1} for {_dccLast.Markers.Count} markers)");
					DccImportResult.Part? b = _dccLast.Parts.FirstOrDefault(p => p.Box.HasValue);
					box1 = b?.Box?.Center ?? default;
					// live edit: move the first collision box 5 m in x, written like an exporter (temp + rename)
					GltfDoc d = GltfDoc.Load(live.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) ? throw new NotSupportedException("use a glb / gltf for the UI test") : live);
					GltfDoc.Node? n = b == null ? null : d.Nodes.FirstOrDefault(x => x.Name == b.Name);
					if (n != null)
					{
						if (n.Matrix.HasValue) n.Matrix = n.Matrix.Value * Matrix4x4.CreateTranslation(5, 0, 0);
						else n.T = (n.T ?? Vector3.Zero) + new Vector3(5, 0, 0);
					}
					d.Save(live);
					step = 2; waited = 0;
					return;
				case 2:
					if (_dccApplied < 2)
					{
						if (waited > 40) { Check(false, "live re-import after the file changed"); Finish(); }
						return;
					}
					rep.Add("import 2: " + _dccLast);
					Vector3 box2 = _dccLast!.Parts.FirstOrDefault(p => p.Box.HasValue)?.Box?.Center ?? default;
					Check(MathF.Abs(box2.X - box1.X - 5f) < 0.01f, $"live link picked up the moved box ({box1} -> {box2})");
					Check(_document.Spawners.Count == spawnersAfter1, $"re-import made no new spawners ({_document.Spawners.Count})");
					Vector3 mn = _dccLast.Parts.Select(p => p.Min).Aggregate(Vector3.Min), mx = _dccLast.Parts.Select(p => p.Max).Aggregate(Vector3.Max);
					_viewport!.FrameBox(mn, mx);
					File.WriteAllText(Path.Combine(dir, "ready.txt"), DateTime.Now.ToString("HH:mm:ss"));   // capture now
					step = 3; waited = 0;
					return;
				case 3:
					if (waited >= hold * 2) Finish();
					return;
				}
			}
			catch (Exception ex)
			{
				Check(false, "exception " + ex.Message);
				Finish();
			}
		};
		t.Start();
	}
}
