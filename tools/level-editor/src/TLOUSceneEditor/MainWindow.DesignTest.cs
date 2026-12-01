using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>
/// T2R_EDITOR_SELFTEST=design (with T2R_EDITOR_QUIET=1 and T2R_EDITOR_OPENMAP): waits for the map, renders the scene tool strip, the
/// Geometry edit and Collision edit Tool Settings panels (and the new-panel helpers) to PNGs, logs the right-click menus of both modes,
/// then closes. Output folder: T2R_EDITOR_UITEST_OUT, else logs\. Never opens a menu or activates a window.
/// </summary>
public partial class MainWindow
{
	private static float Vector3Len(System.Numerics.Vector3 v) => v.Length();

	private bool MaybeRunDesignTest()
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") != "design")
		{
			return false;
		}
		string outDir = Environment.GetEnvironmentVariable("T2R_EDITOR_UITEST_OUT") is { Length: > 0 } o ? o : Path.Combine(AppContext.BaseDirectory, "logs");
		Directory.CreateDirectory(outDir);
		int step = 0;
		DateTime t0 = DateTime.UtcNow;
		DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
		void Shot(object? content, string name)
		{
			if (content is FrameworkElement fe)
			{
				Save(fe, Path.Combine(outDir, name));
			}
			else
			{
				Log.Warn("designtest: nothing to render for " + name);
			}
		}
		void LogMenu(string mode)
		{
			ContextMenu m = BuildModeContextMenu();
			string rows = string.Join(" | ", m.Items.OfType<MenuItem>().Select(i => i.Header + (string.IsNullOrEmpty(i.InputGestureText) ? "" : " [" + i.InputGestureText + "]")));
			Log.Info($"designtest: {mode} menu: {rows}");
			Log.Info($"designtest: {mode} right-click menu built ({m.Items.Count} rows)");
		}
		void LogSearch(string q)
		{
			List<SearchHit> h = RunSearch(q);
			Log.Info($"designtest: search '{q}': {h.Count} hit(s): " + string.Join(" | ", h.Take(6).Select(x => x.Provider + ": " + x.Title + (x.Detail.Length > 0 ? " [" + x.Detail + "]" : ""))));
		}
		t.Tick += (_, _) =>
		{
			try
			{
				switch (step)
				{
					case 0:
						bool loaded = _viewport != null && _viewport.MapItems.Count > 500;
						if (!loaded && (DateTime.UtcNow - t0).TotalSeconds < 150)
						{
							return;
						}
						Log.Info($"designtest: map items {_viewport?.MapItems.Count ?? 0} after {(DateTime.UtcNow - t0).TotalSeconds:0} s");
						Shot(_toolsOverlay?.Content, "design-toolstrip.png");
						SetGeoMode(true);
						step++;
						t.Interval = TimeSpan.FromSeconds(3);
						return;
					case 1:
						Log.Info($"designtest: geometry mode {_geoMode}, panel {_geoWin?.GetType().Name} visible={_geoWin?.IsVisible} at {_geoWin?.Left:0},{_geoWin?.Top:0} {_geoWin?.ActualWidth:0}x{_geoWin?.ActualHeight:0}, button active={_geoModeBtn?.Tag}");
						Shot(_geoWin?.Content, "design-geometry.png");
						Shot(_toolsOverlay?.Content, "design-toolstrip-geo.png");
						LogMenu("geometry");
						LogSearch("m: grow");
						LogSearch("m: rmtri");
						ShowPalette();
						Shot(_searchWin?.Content, "design-palette.png");
						LogSearch("m: ");
						_searchWin?.Close();
						_geoWin?.Close();
						SetColMode(true);
						step++;
						return;
					case 2:
						Log.Info($"designtest: collision mode {_colMode}, panel {_colWin?.GetType().Name} visible={_colWin?.IsVisible} {_colWin?.ActualWidth:0}x{_colWin?.ActualHeight:0}");
						Shot(_colWin?.Content, "design-collision.png");
						LogMenu("collision");
						LogSearch("m: addbox");
						LogSearch("geometry");
						SetColMode(false);
						step++;
						return;
					case 3:
						LoadCollisionSurfaces(false);
						if (_collLoading > 0 && (DateTime.UtcNow - t0).TotalSeconds < 220)
						{
							return;
						}
						ToggleSightlines();
						_measureMode = true;
						List<Spawner> intro = _document.Spawners.Where(x => MapKit.Classify(x) is SpotKind.Intro0 or SpotKind.Intro1).ToList();
						if (intro.Count >= 2)
						{
							_measureA = intro[0].Position;
							_measureB = intro[^1].Position;
							_document.Select(intro[0]);
							_viewport?.FrameSelected();
						}
						step++;
						return;
					case 4:
						Log.Info($"designtest: overlay sightlines {_sightLines?.Count ?? 0} ({_sightLines?.Count(l => l.Open) ?? 0} open), measure {(_measureA.HasValue && _measureB.HasValue ? Vector3Len(_measureB.Value - _measureA.Value) : 0):0.00} m");
						Shot(_overlay?.Surface, "design-overlay.png");
						_measureMode = false;
						ToggleSightlines();
						step++;
						return;
					default:
						t.Stop();
						foreach (ContextMenu c in Application.Current.Windows.OfType<Window>().SelectMany(w => FindAllVisualOrLogical<ContextMenu>(w)))
						{
							c.IsOpen = false;
						}
						try
						{
							LoadCollisionSurfaces(false);
							DateTime c0 = DateTime.UtcNow;
							bool surf = _viewport != null && _viewport.HasSurfaceData;
							List<MapKit.Issue> v = MapBalance.Check(_document.Spawners.ToList(), surf ? _viewport!.SurfaceProbe : null, surf ? _viewport!.SurfaceRay : null);
							Log.Info($"designtest: validation {v.Count} row(s) in {(DateTime.UtcNow - c0).TotalMilliseconds:0} ms (surface data {surf}, {_document.Spawners.Count} spawners)");
							foreach (MapKit.Issue i in v)
							{
								Log.Info("designtest: validation " + i);
							}
						}
						catch (Exception ex)
						{
							Log.Warn("designtest: validation failed: " + ex);
						}
						Log.Info("designtest: done");
						Close();
						return;
				}
			}
			catch (Exception ex)
			{
				t.Stop();
				Log.Warn("designtest failed: " + ex);
				Close();
			}
		};
		t.Start();
		return true;
	}
}
