using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>
/// Test hook: T2R_EDITOR_SELFTEST=bench with T2R_EDITOR_QUIET=1, T2R_EDITOR_OPENMAP (a menu scene) and T2R_BENCH_PLACES (a copy: the test saves it).
/// "bench test: shot NAME" log lines mark the moments to capture. T2R_BENCH_MODELS = how many bench models to try (default 4).
/// </summary>
public partial class MainWindow
{
	private bool MaybeRunBenchTest()
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") != "bench" || _viewport == null)
		{
			return false;
		}
		string file = Environment.GetEnvironmentVariable("T2R_BENCH_PLACES") ?? "";
		string outDir = Environment.GetEnvironmentVariable("T2R_BENCH_OUT") ?? AppPaths.LogDirectory;
		int tries = int.TryParse(Environment.GetEnvironmentVariable("T2R_BENCH_MODELS"), out int n0) ? n0 : 4;
		List<string> rep = new List<string>();
		int fails = 0, step = 0, wait = 0, model = 0, hold = 0;
		bool started = false;
		string text0 = "";
		List<BenchSpots.Spot> spots = new List<BenchSpots.Spot>();
		Vector3 was = default, gunWas = default, lampWas = default;
		void Check(bool ok, string what)
		{
			rep.Add((ok ? "ok   " : "FAIL ") + what);
			fails += ok ? 0 : 1;
		}
		void End()
		{
			rep.Insert(0, fails == 0 ? "PASS" : $"FAIL {fails}");
			File.WriteAllLines(Path.Combine(AppPaths.LogDirectory, "selftest-bench.txt"), rep);
			Log.Info("bench test: done " + rep[0]);
			Environment.Exit(fails == 0 ? 0 : 1);
		}
		void Shot(string n)
		{
			Log.Info("bench test: shot " + n + " ;");
			hold = 1;
		}
		void Findings(string head)
		{
			rep.Add("     " + head + ": " + _benchFound.Count(f => f.Bad) + " problems");
			rep.AddRange(_benchFound.Select(f => "       " + (f.Bad ? "! " : "  ") + f.Text));
		}
		void Picture(Window? w, string n)
		{
			if (w?.Content is FrameworkElement e && e.ActualWidth > 10)
			{
				RenderTargetBitmap b = new RenderTargetBitmap((int)e.ActualWidth, (int)e.ActualHeight, 96, 96, PixelFormats.Pbgra32);
				DrawingVisual v = new DrawingVisual();
				using (DrawingContext dc = v.RenderOpen())
				{
					dc.DrawRectangle(w.Background ?? Brushes.DimGray, null, new Rect(0, 0, e.ActualWidth, e.ActualHeight));
					dc.DrawRectangle(new VisualBrush(e), null, new Rect(0, 0, e.ActualWidth, e.ActualHeight));
				}
				b.Render(v);
				PngBitmapEncoder enc = new PngBitmapEncoder();
				enc.Frames.Add(BitmapFrame.Create(b));
				using FileStream f = File.Create(Path.Combine(outDir, n + ".png"));
				enc.Save(f);
			}
		}
		bool Settled() => GameView.ModelsWaiting == 0 && _benchLevel != null && !_benchCheckRunning && _benchChecked.Length > 0 && _benchChecked == _benchSig[..Math.Min(_benchSig.Length, _benchChecked.Length)];
		void Pick(Func<BenchPlaces.Gun, bool> w, int flip)
		{
			BenchShow(_benchGuns.FirstOrDefault(w) ?? _benchGun, flip);
			wait = 0;
		}
		DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
		t.Tick += (_, _) =>
		{
			if (hold > 0)
			{
				hold--;   // (time for the picture)
				return;
			}
			try
			{
				GameView? g = _viewport!.GameViewInstance;
				switch (step)
				{
				case 0:
					text0 = File.ReadAllText(file);
					Check(_document.Spawners.Count(IsBenchMarker) == 2, "the bench is in the scene before the placer opens");
					ShowBench();
					Check(_benchWin != null && _bench != null, "the placer opens on " + _sceneKey + ": " + _bench?.Scene);
					Check(_benchGuns.Count >= 30, $"guns: {_benchGuns.Count}");
					rep.Add($"     bench models: {_benchModels.Count}");
					Check(Newtonsoft.Json.Linq.JToken.DeepEquals(BenchNumbers(_benchDoc!.Text()), BenchNumbers(text0)), "the file says the same when nothing changed");
					step++;
					break;
				case 1:
					if ((g != null && g.Ready && Settled()) || ++wait > 60)
					{
						Check(g != null && g.Ready, "Game view ready: " + g?.Status);
						Check(Settled(), "models read, checks done");
						step++;
					}
					break;
				case 2:
					if (_benchSpotBusy && ++wait < 100)
					{
						break;
					}
					wait = 0;
					Check(BenchSpots.Gap(_benchLevel!, _bench!, BenchMiddle, 2f) >= 0f, $"it opens inside the scene ({_benchSpots?.Count ?? 0} free places)");
					if (_benchSpots == null)
					{
						BenchFindSpot();
						step = 102;
						break;
					}
					step = 102;
					break;
				case 102:
					if (_benchSpotBusy || !Settled())
					{
						if (++wait < 100)
						{
							break;
						}
					}
					spots = _benchSpots ?? spots;
					Check(spots.Count >= 3, $"free places: {spots.Count}");
					step = 2;
					Shot("scene");
					Picture(_benchWin, "panel");
					Findings("first gun " + _benchGun);
					Check(_benchMark.Count == 9, $"things in the scene: {_benchMark.Count}");
					step++;
					break;
				case 3:
					SetBenchPicture(true);
					Pick(x => x.Weapon.Contains("rifle", StringComparison.Ordinal), 0);
					step++;
					break;
				case 4:
				case 6:
				case 8:
				case 10:
				case 12:
					if (Settled() || ++wait > 20)
					{
						Findings($"{_benchGun} side {_benchFlip}");
						Shot("player" + step / 2);
						step++;
					}
					break;
				case 5:
					Pick(x => x == _benchGun, 1);
					step++;
					break;
				case 7:
					Pick(x => x.Len == _benchGuns.Where(q => !q.Bow).Min(q => q.Len), 0);
					step++;
					break;
				case 9:
					Pick(x => x.Len == _benchGuns.Where(q => !q.Bow).Max(q => q.Len), 1);
					step++;
					break;
				case 11:
					Pick(x => x.Bow, 0);
					step++;
					break;
				case 13:
					_benchUi = false;
					_benchZoom = 1f;
					Pick(x => x.Weapon.Contains("rifle", StringComparison.Ordinal), 0);
					step++;
					break;
				case 14:
					Shot("zoom");
					step++;
					break;
				case 15:
					_benchUi = true;
					_benchZoom = 0f;
					_benchLampsOn = false;
					step++;
					break;
				case 16:
					Shot("nolamps");
					step++;
					break;
				case 17:
				{
					// one gun: place, turn, camera; the others stay
					BenchPlaces.Gun a = _benchGun!, other = _benchGuns.First(x => x.Id != a.Id);
					(Vector3 op, Quaternion _) = _bench!.GunPose(other, 0);
					Vector3 oc = _bench.Camera(other, 0f).Pos;
					Spawner gs = _benchMark[BenchPrefix + "-gun"];
					gs.Position += new Vector3(0.02f, 0.01f, 0f);
					_document.NotifyChanged(gs);
					Spawner cs = _benchMark[BenchPrefix + "-camera"];
					Check(BenchTakeMoves(), "the handle moves one gun");
					Check((_bench.GunPose(a, _benchFlip).Pos - gs.Position).Length() < 1e-3f, "it lies where the handle is");
					cs.Position += new Vector3(0f, 0.3f, 0f);
					_document.NotifyChanged(cs);
					Check(BenchTakeMoves(), "the handle moves its camera");
					Check((_bench.Camera(a, 0f).Pos - cs.Position).Length() < 1e-3f, "its camera stands where the handle is");
					Check((_bench.GunPose(other, 0).Pos - op).Length() < 1e-5f && (_bench.Camera(other, 0f).Pos - oc).Length() < 1e-5f, "the other guns stay");
					BenchPlaceMarkers(null);
					BenchPlay(false);
					Check(_benchPlay != null && _viewport.StageCameraActive, "the glide runs");
					step = 117;
					break;
				}
				case 117:
					Check(_benchPlay == null && _benchPicture, "the glide ends at the gun");
					Shot("owncamera");
					BenchPlay(true);
					step = 119;
					break;
				case 119:
					Check(_benchPlay == null && _benchPicture && _viewport!.StageCameraActive && BenchAt() == 0f, "after the move back the character view and its page stay");
					Shot("characters");
					_bench!.Guns.Clear();
					BenchPlaceMarkers(null);
					step = 118;
					break;
				case 118:
					step = 17;
					_benchLampsOn = true;
					SetBenchPicture(false);
					BenchCheckAll();
					wait = 0;
					step++;
					break;
				case 18:
					if (BenchAllDone || ++wait > 45)
					{
						Check(BenchAllDone, "every gun checked");
						Findings("all guns, both sides");
						step++;
					}
					break;
				case 19:
				{
					// the handle moves the bench: gun and lamps come along
					was = _bench!.Pos;
					gunWas = _benchMark[BenchPrefix + "-gun"].Position;
					lampWas = _benchMark[BenchPrefix + "-lamp-1"].Position;
					Spawner s = _benchMark[BenchPrefix];
					s.Position += new Vector3(0.5f, 0f, 0.25f);
					_document.NotifyChanged(s);
					step++;
					break;
				}
				case 20:
				{
					Vector3 d = new Vector3(0.5f, 0f, 0.25f);
					Check((_bench!.Pos - was - d).Length() < 1e-3f, "the handle moves the bench");
					Check((_benchMark[BenchPrefix + "-gun"].Position - gunWas - d).Length() < 1e-3f && (_benchMark[BenchPrefix + "-lamp-1"].Position - lampWas - d).Length() < 1e-3f, "gun and lamps come along");
					Spawner s = _benchMark[BenchPrefix + "-lamp-2"];
					was = _bench.Lamps[1].Pos;
					s.Position += new Vector3(0f, 0.2f, 0f);
					_document.NotifyChanged(s);
					step++;
					break;
				}
				case 21:
				{
					Check(MathF.Abs(_bench!.Lamps[1].Pos.Y - was.Y - 0.2f) < 1e-3f, "the handle moves a lamp");
					float y = _bench.Yaw;
					gunWas = _bench.World(BenchMiddle);
					BenchTurnBy(90f);
					Check(MathF.Abs(BenchWrap(_bench.Yaw - y - 90f)) < 0.01f && (_bench.World(BenchMiddle) - gunWas).Length() < 1e-3f, "turns about its middle");
					BenchUndoOne();
					Check(MathF.Abs(BenchWrap(_bench.Yaw - y)) < 0.01f, "undo");
					_document.RemoveSpawner(_benchMark[BenchPrefix + "-lamp-3"], recordUndo: false);
					step++;
					break;
				}
				case 22:
					Check(_document.Spawners.Count(IsBenchMarker) == 9, "a deleted lamp comes back");
					BenchDrop();
					rep.Add($"     floor: {_bench!.Pos.Y:0.000} (file {_benchSaved!.Pos.Y:0.000})");
					BenchSave();
					Check(BenchPlaces.Load(file).Scenes[_bench.Scene].Same(_bench), "saved and read again");
					Check(File.ReadAllText(file + ".bak") == text0, "the old file is kept");
					Check(!_bench.Same(BenchScenes0(text0, _bench.Scene)), "the saved file differs");
					File.WriteAllText(file, text0);
					BenchSet(BenchScenes0(text0, _bench.Scene));
					BenchPick();
					step++;
					wait = 0;
					break;
				case 23:
					if (++wait > 6 && (!_benchPhotoBusy || wait > 200))
					{
						Check(_benchModels.All(m => ViewportModelPhoto(m)), "every bench has its picture");
						Picture(_benchPickWin, "pick");
						_benchPickWin?.Close();
						step++;
					}
					break;
				case 24:
					if (model >= Math.Min(tries, _benchModels.Count))
					{
						step = 27;
						break;
					}
					BenchSet(BenchScenes0(text0, _bench!.Scene));
					if (spots.Count > 0)
					{
						_bench!.Pos = spots[model % spots.Count].Pos;
						_bench.Yaw = spots[model % spots.Count].Yaw;
					}
					BenchUse(_benchModels[model]);
					BenchGoTo();
					wait = 0;
					step++;
					break;
				case 25:
					if (Settled() || ++wait > 20)
					{
						Findings($"{_benchModels[model].Label} ({_bench!.Actor}): offset {_bench.Offset.X:0.00} {_bench.Offset.Y:0.00} {_bench.Offset.Z:0.00} turn {_bench.Turn:0} table {_bench.Spot.Y:0.00}");
						Check(_bench.Actor == _benchModels[model].Actor, "model " + _bench.Actor);
						Shot("model" + model + "a");
						step++;
					}
					break;
				case 26:
					if (!_benchPicture)
					{
						SetBenchPicture(true);
						Shot("model" + model + "b");
					}
					else
					{
						SetBenchPicture(false);
						model++;
						step = 24;
					}
					break;
				case 27:
					BenchSet(BenchScenes0(text0, _bench!.Scene));
					_benchWin!.Close();
					step++;
					break;
				default:
					t.Stop();
					Check(_document.Spawners.Count(IsBenchMarker) == 2 && _bench == null, "closing it leaves the bench and the gun in the scene: " + _document.Spawners.Count(IsBenchMarker));
					End();
					break;
				}
			}
			catch (Exception ex)
			{
				t.Stop();
				rep.Add($"step {step}: {ex}");
				fails++;
				End();
			}
		};
		void Start()
		{
			if (!started)
			{
				started = true;
				t.Start();
			}
		}
		_viewport.MapGeometryCompleted += Start;
		return true;
	}

	private static BenchPlaces.Place BenchScenes0(string text, string scene)
	{
		string f = Path.Combine(Path.GetTempPath(), "bench-test-" + Environment.ProcessId + ".json");
		File.WriteAllText(f, text);
		BenchPlaces.Place p = BenchPlaces.Load(f).Scenes[scene];
		File.Delete(f);
		return p;
	}

	private static Newtonsoft.Json.Linq.JToken BenchNumbers(string t)
	{
		Newtonsoft.Json.Linq.JObject o = Newtonsoft.Json.Linq.JObject.Parse(t);
		foreach (Newtonsoft.Json.Linq.JValue v in o.Descendants().OfType<Newtonsoft.Json.Linq.JValue>().Where(v => v.Type is Newtonsoft.Json.Linq.JTokenType.Float or Newtonsoft.Json.Linq.JTokenType.Integer).ToList())
		{
			v.Replace(new Newtonsoft.Json.Linq.JValue(Math.Round(Convert.ToDouble(v.Value), 4)));
		}
		return o;
	}

	private static bool ViewportModelPhoto(BenchPlaces.Model m) => ModelPhotos.Fresh(m.Art, BenchPhotoFile(m.Art));
}
