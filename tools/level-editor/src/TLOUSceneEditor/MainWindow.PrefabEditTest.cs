using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;
using NVec = System.Numerics.Vector3;

namespace TLOUSceneEditor;

/// <summary>
/// T2R_EDITOR_SELFTEST=prefabedit (with T2R_EDITOR_QUIET=1 and T2R_EDITOR_OPENMAP): opens the Prefab editor on the biggest level object whose
/// name holds T2R_PREFABEDIT_OBJ, drives its picks, cuts, undo and save, and writes logs\selftest-prefabedit.txt. T2R_PREFABEDIT_EXTRACT=1 also cuts the level out.
/// </summary>
public partial class MainWindow
{
	private bool MaybeRunPrefabEditTest()
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") != "prefabedit" || _viewport == null)
		{
			return false;
		}
		string want = Environment.GetEnvironmentVariable("T2R_PREFABEDIT_OBJ") ?? "house";
		string outDir = Environment.GetEnvironmentVariable("T2R_PREFABEDIT_OUT") ?? AppPaths.LogDirectory;
		bool extract = Environment.GetEnvironmentVariable("T2R_PREFABEDIT_EXTRACT") == "1";
		const string Name = "selftest-prefab-editor";
		List<string> rep = new List<string>();
		int fails = 0, step = 0, hold = 0;
		bool started = false;
		Stopwatch sw = new Stopwatch();
		void Check(bool ok, string what)
		{
			rep.Add((ok ? "ok   " : "FAIL ") + what);
			fails += ok ? 0 : 1;
			Log.Info("prefab test: " + rep[^1]);
		}
		void End()
		{
			rep.Insert(0, fails == 0 ? "PASS" : $"FAIL {fails}");
			File.WriteAllLines(Path.Combine(AppPaths.LogDirectory, "selftest-prefabedit.txt"), rep);
			Environment.Exit(fails == 0 ? 0 : 1);
		}
		void Shot(string n)
		{
			Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
			Log.Info("prefab test: shot " + n + " ;");
			hold = 2;
			if (_pxWin?.Content is FrameworkElement e && e.ActualWidth > 10)
			{
				RenderTargetBitmap b = new RenderTargetBitmap((int)e.ActualWidth, (int)e.ActualHeight, 96, 96, PixelFormats.Pbgra32);
				b.Render(e);
				PngBitmapEncoder enc = new PngBitmapEncoder();
				enc.Frames.Add(BitmapFrame.Create(b));
				using FileStream f = File.Create(Path.Combine(outDir, "panel-" + n + ".png"));
				enc.Save(f);
			}
			if (_pxBmp != null)
			{
				PngBitmapEncoder enc = new PngBitmapEncoder();
				enc.Frames.Add(BitmapFrame.Create(_pxBmp));
				using FileStream f = File.Create(Path.Combine(outDir, "over-" + n + ".png"));
				enc.Save(f);
			}
		}
		Rect Screen()
		{
			ViewportHost.FastProjector c = _viewport!.GetFastProjector()!;
			return new Rect(0, 0, c.W, c.H);
		}
		Rect Left()
		{
			Rect r = Screen();
			return new Rect(r.X, r.Y, r.Width / 2, r.Height);
		}
		List<Point> Ring(double k)
		{
			Rect r = Screen();
			return Enumerable.Range(0, 24).Select(i => new Point(r.Width / 2 + Math.Cos(i * Math.PI / 12) * r.Height * k, r.Height / 2 + Math.Sin(i * Math.PI / 12) * r.Height * k)).ToList();
		}
		int nObj = 0, box = 0, all = 0, ring = 0;
		bool[] cutNow = Array.Empty<bool>();
		DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
		t.Tick += (_, _) =>
		{
			if (hold > 0)
			{
				hold--;
				return;
			}
			try
			{
				PrefabState? s = _px;
				switch (step++)
				{
				case 0:
				{
					MapItem? it = _viewport!.MapItems.Where(i => i.RecordOffset >= 0 && !i.Hidden && i.Name.Contains(want, StringComparison.OrdinalIgnoreCase)).OrderByDescending(i => i.Triangles).FirstOrDefault();
					Check(it != null, $"an object named *{want}*: {it?.Name}");
					if (it == null)
					{
						End();
						return;
					}
					sw.Restart();
					PxOpen(it);
					rep.Add($"     opened in {sw.ElapsedMilliseconds} ms: {_pxItems.Count} objects, {_pxItems.Sum(i => i.Triangles):N0} triangles, {_pxItems.Count(PxIsMerged)} shared meshes");
					Check(_pxMode && _pxWin != null && _pxItems.Contains(it), "the Prefab editor opens with the object");
					Check((_pxName?.Text.Length ?? 0) > 0, "name filled in: " + _pxName?.Text);
					nObj = _pxItems.Count;
					PxFrame();
					break;
				}
				case 1:
					_overlay?.Surface.Invalidate();
					break;
				case 2:
				{
					Shot("1-objects");
					Rect r = Screen();
					MapItem? mid = PxItemAt(new Point(r.Width / 2, r.Height / 2));
					rep.Add("     under the middle: " + mid?.Name);
					PxTool tool = _pxTool;
					PxBoxArea(Left(), 0);
					int byBox = _pxItems.Count;
					Check(byBox > 0, $"a box over the left half chooses {byBox} objects");
					PxUndoRedo(true);
					Check(_pxItems.Count == nObj, "undo brings the objects back");
					break;
				}
				case 3:
					sw.Restart();
					Check(PxKey(Key.Tab, ModifierKeys.None) && _pxEdit, "Tab starts face picking");
					rep.Add($"     faces ready in {sw.ElapsedMilliseconds} ms");
					s = _px!;
					all = Enumerable.Range(0, s.M.Faces).Count(s.Live);
					PxBoxArea(Screen(), 0);
					if (s.SelectedFaces < 1000)
					{
						int before = s.SelectedFaces;
						PxIsolate(true);      // behind a wall from here
						PxBoxArea(Screen(), 0);
						Check(s.SelectedFaces > before, $"behind a wall: {before:N0} faces, only the prefab shown: {s.SelectedFaces:N0}");
					}
					rep.Add($"     {s.M.Faces:N0} faces, {s.M.Verts:N0} points, {s.M.Edges:N0} edges, {all:N0} usable");
					sw.Restart();
					PxBoxArea(Left(), 0);
					rep.Add($"     box pick {sw.ElapsedMilliseconds} ms");
					box = s.SelectedFaces;
					Check(box > 0 && box < all, $"box over the left half: {box:N0} of {all:N0} faces (only what is seen)");
					Shot("2-box");
					break;
				case 4:
					s = _px!;
					PxKey(Key.Z, ModifierKeys.Alt);
					PxBoxArea(Left(), 0);
					Check(s.SelectedFaces > box, $"x-ray picks more: {s.SelectedFaces:N0}");
					PxKey(Key.I, ModifierKeys.Control);
					Check(s.SelectedFaces == all - Enumerable.Range(0, s.M.Faces).Count(f => s.Live(f) && !s.Sel[f]), "invert");
					PxKey(Key.Z, ModifierKeys.Alt);
					PxLassoArea(Ring(0.2), 0);
					ring = s.SelectedFaces;
					Check(ring > 0 && ring < all, $"lasso: {ring:N0} faces");
					PxKey(Key.OemPlus, ModifierKeys.Control);
					int big = s.SelectedFaces;
					PxKey(Key.OemMinus, ModifierKeys.Control);
					Check(big > ring && s.SelectedFaces < big, $"bigger {big:N0}, smaller {s.SelectedFaces:N0}");
					PxLassoArea(Ring(0.2), 2);
					Check(s.SelectedFaces < big - ring / 2, $"lasso takes away: {s.SelectedFaces:N0} left");
					PxLassoArea(Ring(0.2), 0);
					Shot("3-lasso");
					break;
				case 5:
				{
					s = _px!;
					PxSelectAll(0);
					PxSetTool(PxTool.Circle);
					Rect r = Screen();
					_pxCircleLast = null;
					PxPaint(new Point(r.Width * 0.45, r.Height / 2));
					int one = s.SelectedFaces;
					PxPaint(new Point(r.Width * 0.55, r.Height / 2));
					Check(one > 0 && s.SelectedFaces > one, $"brush: {one:N0}, dragged {s.SelectedFaces:N0}");
					PxSelectAll(0);
					PxSetTool(PxTool.Lasso);
					PxClick(new Point(r.Width / 2, r.Height / 2), ModifierKeys.None);
					Check(s.SelectedFaces == 1, "a click picks one face: " + s.SelectedFaces);
					int f0 = _pxLastFace;
					s.Flat();
					rep.Add($"     flat area from it: {s.SelectedFaces:N0}");
					PxSelectAll(0);
					s.Apply(new[] { f0 }, 0);
					s.Linked();
					int linked = s.SelectedFaces;
					Check(linked >= 1, $"attached: {linked:N0}");
					s.Apply(new[] { f0 }, 0);
					s.SameMaterial();
					rep.Add($"     same material: {s.SelectedFaces:N0}");
					s.Apply(new[] { f0 }, 0);
					PxClick(new Point(r.Width / 2 + 60, r.Height / 2), ModifierKeys.Control);
					rep.Add($"     Ctrl+click path: {s.SelectedFaces:N0} faces");
					PxKey(Key.D1, ModifierKeys.None);
					PxBoxArea(Left(), 0);
					Check(s.Mode == PrefabElement.Vertex && s.VSel.Any(v => v) && s.SelectedFaces > 0, $"points: {s.VSel.Count(v => v):N0} picked, {s.SelectedFaces:N0} whole faces");
					Shot("4-points");
					break;
				}
				case 6:
					s = _px!;
					PxKey(Key.D2, ModifierKeys.None);
					PxLassoArea(Ring(0.25), 0);
					Check(s.Mode == PrefabElement.Edge && s.ESel.Any(v => v), $"edges: {s.ESel.Count(v => v):N0} picked");
					Shot("5-edges");
					break;
				case 7:
					s = _px!;
					PxKey(Key.D3, ModifierKeys.None);
					PxKey(Key.Z, ModifierKeys.Alt);
					PxBoxArea(Left(), 0);
					PxKey(Key.Z, ModifierKeys.Alt);
					box = s.SelectedFaces;
					sw.Restart();
					PxKey(Key.X, ModifierKeys.None);
					rep.Add($"     cut off in {sw.ElapsedMilliseconds} ms");
					cutNow = (bool[])s.Cut.Clone();
					Check(Enumerable.Range(0, s.M.Faces).Count(s.Live) <= all - box, $"cut off {box:N0}: {Enumerable.Range(0, s.M.Faces).Count(s.Live):N0} left");
					PxIsolate(true);
					Shot("6-cut");
					break;
				case 8:
					s = _px!;
					PxUndoRedo(true);
					Check(Enumerable.Range(0, _px!.M.Faces).Count(_px.Live) == all, "undo brings the faces back");
					PxUndoRedo(false);
					Check(_px!.Cut.SequenceEqual(cutNow), "redo cuts them again");
					PxHide(2);
					PxHide(0);
					PxFrame();
					hold = 1;
					break;
				case 9:
					Shot("7-result");
					break;
				case 10:
				{
					JObject? spec = PxSpec(Name, out string why);
					Check(spec != null, "spec: " + why);
					int n = ((JArray)spec!["items"]!).Sum(x => (x["cut"] as JObject)?.Properties().Sum(p => ((JArray)p.Value).Sum(r => (int)r[1]! - (int)r[0]!)) ?? 0);
					rep.Add($"     spec: {((JArray)spec["items"]!).Count} objects, {n:N0} faces cut, pivot {spec["pivot"]!.ToString(Newtonsoft.Json.Formatting.None)}");
					File.WriteAllText(Path.Combine(outDir, "spec.json"), spec.ToString());
					List<MapItem> before = _pxItems.ToList();
					int kept = _px!.KeptFaces;
					PxLoadSpec(spec, Name);
					Check(_px != null && _px.KeptFaces == kept && _pxItems.Count <= before.Count, $"the spec opens again with the same faces: {_px?.KeptFaces:N0} / {kept:N0}, {_pxItems.Count} / {before.Count} objects");
					JObject? again = PxSpec(Name, out _);
					Check(again != null && JToken.DeepEquals(again["items"], spec["items"]), "saved again it says the same");
					if (extract)
					{
						_pxName!.Text = Name;
						PxSave((code, lines) =>
						{
							rep.AddRange(lines.Select(l => "     " + l));
							Check(code == 0, "cut out of the level");
							List<MeshData> m = LevelPrefabs.LoadMeshes(Name);
							int f = m.Sum(x => x.Indices.Count / 3);
							Check(code == 0 && Math.Abs(f - kept) <= kept / 50, $"the prefab shows {f:N0} faces, picked {kept:N0}");
							step = 12;
						});
						step = 100;
					}
					break;
				}
				case 11:
					break;
				case 12:
					_pxWin?.Close();
					Check(!_pxMode && _pxTouched.Count == 0 && _pxHiddenByIsolate.Count == 0 && _kit?.Extra == null, "closing puts the level back");
					Shot("8-closed");
					break;
				case 13:
					End();
					break;
				default:
					step = 100;
					break;
				}
			}
			catch (Exception ex)
			{
				Check(false, "step " + step + ": " + ex);
				End();
			}
		};
		_viewport.MapGeometryCompleted += () =>
		{
			if (!started)
			{
				started = true;
				hold = 4;      // (the map frames itself first)
				t.Start();
			}
		};
		return true;
	}
}
