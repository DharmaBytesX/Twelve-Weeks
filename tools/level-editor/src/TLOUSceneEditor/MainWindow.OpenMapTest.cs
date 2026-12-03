using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>T2R_EDITOR_SELFTEST=openmap (with T2R_EDITOR_QUIET=1): renders both Open Map tabs to PNG, then opens the SP parts named in T2R_EDITOR_SPPARTS
/// (level set names, comma separated) and logs what each one loaded. "openmaptest: shot" marks the moment for a window capture.</summary>
public partial class MainWindow
{

	private bool MaybeRunOpenMapTest()
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") != "openmap")
		{
			return false;
		}
		string outDir = Environment.GetEnvironmentVariable("T2R_EDITOR_UITEST_OUT") is { Length: > 0 } o ? o : AppPaths.LogDirectory;
		Directory.CreateDirectory(outDir);
		Queue<string> sets = new Queue<string>((Environment.GetEnvironmentVariable("T2R_EDITOR_SPPARTS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Where(x => x != "none"));
		int fails = 0;
		void Check(bool ok, string what)
		{
			fails += ok ? 0 : 1;
			Log.Info("openmaptest: " + (ok ? "ok   " : "FAIL ") + what);
		}
		void End()
		{
			Log.Info("openmaptest: done " + (fails == 0 ? "PASS" : "FAIL " + fails));
			Environment.Exit(fails == 0 ? 0 : 1);
		}
		// the real window, shown off screen without taking the focus
		void Dialog(Action done)
		{
			Window w = new Window { Width = 1040, Height = 780, Left = -4000, Top = 100, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
			WindowStyling.Apply(w);
			OmDarkTitle(w);
			w.Title = "Open Map";
			w.WindowStartupLocation = WindowStartupLocation.Manual;
			w.Content = BuildOpenMap(w, _ => { }, out Action<bool> tab);
			w.Show();
			void Picture(string name)
			{
				System.Windows.Media.Imaging.RenderTargetBitmap r = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
				r.Render(w);
				System.Windows.Media.Imaging.PngBitmapEncoder e = new System.Windows.Media.Imaging.PngBitmapEncoder();
				e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(r));
				using FileStream f = File.Create(Path.Combine(outDir, name + ".png"));
				e.Save(f);
				Log.Info("openmaptest: picture " + name);
			}
			int n = 0;
			DispatcherTimer d = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
			d.Tick += (_, _) =>
			{
				switch (n++)
				{
					case 0:
						Picture("window-mp");
						break;
					case 2:
						tab(true);
						break;
					case 3:
						Picture("window-sp");
						break;
					case 5:
						d.Stop();
						w.Close();
						_openMapSpTab = false;
						Check(SpCampaign.Chapters.Count > 40 && SpCampaign.MpMaps().Count > 20, $"{SpCampaign.Chapters.Count} chapters, {SpCampaign.Chapters.Sum(x => x.Parts.Count)} parts, {SpCampaign.MpMaps().Count} MP maps");
						Check(SpCampaign.Chapters.SelectMany(x => x.Parts).All(p => SpCampaign.Paks(p).Geo.Count > 0), "every part has geometry");
						done();
						break;
				}
			};
			d.Start();
		}
		string data = Path.Combine(_settings.ToolsRepo ?? "", "tools", "maps", "data");
		int dataFiles = Directory.Exists(data) ? Directory.GetFiles(data).Length : 0;
		SpCampaign.Part? part = null;
		DateTime t0 = DateTime.UtcNow;
		int settle = 0;
		DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
		async void Next()
		{
			if (sets.Count == 0)
			{
				Check((Directory.Exists(data) ? Directory.GetFiles(data).Length : 0) == dataFiles, "no file was added to the build's tools/maps/data");
				End();
				return;
			}
			string set = sets.Dequeue();
			part = SpCampaign.Chapters.SelectMany(x => x.Parts).FirstOrDefault(p => p.Set == set);
			Check(part != null, "part " + set);
			if (part == null)
			{
				Next();
				return;
			}
			try
			{
				t0 = DateTime.UtcNow;
				SpContent c = await PrepareSpPart(part, true, false, (_, _) => { }, default);
				Log.Info($"openmaptest: {set}: files ready after {(DateTime.UtcNow - t0).TotalSeconds:0.0} s");
				ShowSpPart(part, c, false);
				settle = 0;
				t.Start();
			}
			catch (Exception ex)
			{
				Check(false, set + ": " + ex);
				Next();
			}
		}
		t.Tick += (_, _) =>
		{
			if (_freshOpen || _importQueue.Count > 0 || _viewport == null || (_viewport.MapItems.Count == 0 && (DateTime.UtcNow - t0).TotalSeconds < 240) || ++settle < 8)
			{
				return;
			}
			if (settle == 8)
			{
				var k = SpCampaign.Paks(part!);
				int lv = _viewport.MapItems.Select(i => i.Source).Distinct().Count();
				Check(lv > 0, $"{part!.Set}: {lv} of {k.Geo.Count} levels drawn, {_viewport.MapItems.Count} objects, {_viewport.MapTrianglesLoaded:N0} triangles after {(DateTime.UtcNow - t0).TotalSeconds:0} s");
				Check(_spRows.Count > 0, $"{_spRows.Count} campaign spawners ({string.Join(", ", _spRows.GroupBy(r => r.Cat).Select(g => g.Key + " " + g.Count()))}), {_spBy.Count} shown");
				Check(_navDoc.HasMeshes, $"{_navDoc.Meshes.Count} walk areas, {_featureDoc.Features?.Edges.Count ?? 0} climb edges, {_regionDoc.Regions.Count} regions");
				Check(!IsDirty, "scene is clean after the load");
				Check(_sceneKey == part.Key && _savePath == Path.Combine(MapsEditRoot, part.Key, part.Key + ".pak") && !File.Exists(_savePath), "scene key " + _sceneKey);
				Check(FindApplyRepo()!.Contains(part.Key), "edit lists go to " + FindApplyRepo());
				Log.Info("openmaptest: start at " + _spStart + ", view " + _viewport.CameraController.ViewPose());
				string? phys = TLOUSceneEditor.Unity.CollisionCache.FindPhysPak(k.Phys[0].Name.Replace("-phys", ""), Path.Combine(MapsEditRoot, part.Key, "geometry", k.Phys[0].Name.Replace("-phys", "") + ".pak"));
				Check(phys != null && phys.Contains(Path.Combine(part.Key, "phys")), "collision from " + phys);
				return;
			}
			if (settle == 14)
			{
				Log.Info("openmaptest: shot " + part!.Set);
				return;
			}
			if (settle < 22)
			{
				return;
			}
			t.Stop();
			Next();
		};
		DispatcherTimer first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
		first.Tick += (_, _) =>
		{
			first.Stop();
			try
			{
				Dialog(Next);
			}
			catch (Exception ex)
			{
				Check(false, "dialog: " + ex);
				Next();
			}
		};
		first.Start();
		return true;
	}
}
