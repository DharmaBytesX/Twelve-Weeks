using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>
/// Workbench placer (Stage &gt; Workbench placer...): the gun bench of CUSTOMIZE | WEAPONS in the open menu scene. Bench, gun and lamps are things in the
/// scene that can be moved and turned; the player's picture shows what the page's camera sees with the page drawn over it; a list tells what is wrong.
/// Core/BenchPlaces.cs = the file and the page's layout math, Core/BenchCheck.cs = the checks, MainWindow.BenchPanel.cs = the window and the drawing.
/// </summary>
public partial class MainWindow
{
	private const string BenchPrefix = "__bench";

	private BenchPlaces? _benchDoc;
	private BenchPlaces.Place? _bench, _benchSaved;
	private List<BenchPlaces.Gun> _benchGuns = new List<BenchPlaces.Gun>();
	private List<BenchPlaces.Model> _benchModels = new List<BenchPlaces.Model>();
	private BenchPlaces.Model? _benchModel;
	private BenchPlaces.Gun? _benchGun;
	private int _benchFlip;
	private float _benchZoom;
	private bool _benchPicture, _benchLampsOn = true, _benchUi = true;
	private readonly Dictionary<string, Spawner> _benchMark = new Dictionary<string, Spawner>();
	private readonly Dictionary<string, (Vector3 P, Quaternion Q)> _benchAt = new Dictionary<string, (Vector3, Quaternion)>();
	private readonly Dictionary<string, BenchCheck.Mesh> _benchMesh = new Dictionary<string, BenchCheck.Mesh>(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _benchAsked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	private readonly List<Spawner> _benchHidden = new List<Spawner>();
	private readonly List<BenchPlaces.Place> _benchUndo = new List<BenchPlaces.Place>();
	private TriBvh? _benchLevel;
	private List<string> _benchLevelNames = new List<string>();
	private int _benchLevelCount = -1;
	private bool _benchLevelFirst, _benchLevelRunning, _benchCheckRunning, _benchDragging;
	private string _benchSig = "", _benchChecked = "";
	private DateTime _benchChangedAt;
	private (float X0, float Y0, float X1, float Y1) _benchBox;
	private List<BenchCheck.Finding> _benchFound = new List<BenchCheck.Finding>();
	private CancellationTokenSource? _benchAllStop;
	internal bool BenchAllDone;

	internal static bool IsBenchMarker(Spawner s) => s.SpawnerName.StartsWith(BenchPrefix, StringComparison.Ordinal);

	private static string BenchScene(string? key) => MenuStage.SceneOf(key) switch { 1 => "wlf", 2 => "ser", _ => "" };

	private static string BenchFolder => new[] { Environment.GetEnvironmentVariable("T2R_BENCH_GUNS") ?? "", Path.Combine(AppContext.BaseDirectory, "bench-guns"), Path.Combine(AppContext.BaseDirectory, "..", "bench-guns"), Path.Combine(AppContext.BaseDirectory, "..", "..", "bench-guns") }
		.FirstOrDefault(d => d.Length > 0 && File.Exists(Path.Combine(d, "guns.json"))) ?? "";

	/// <summary>bench_places.json: the one the page's own tools read.</summary>
	private static string? BenchFile() => new[]
	{
		Environment.GetEnvironmentVariable("T2R_BENCH_PLACES") ?? "", "",
		Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "features", "bench_places.json"), Path.Combine(AppContext.BaseDirectory, "bench_places.json")
	}.FirstOrDefault(f => f.Length > 0 && File.Exists(f));

	// ------------------------------------------------------------------ on / off

	private void ShowBench()
	{
		if (_benchWin != null)
		{
			_benchWin.Activate();
			return;
		}
		string? f = BenchFile();
		string dir = BenchFolder;
		if (f == null || dir.Length == 0)
		{
			NoticeKit(f == null ? "Workbench placer: bench_places.json not found." : "Workbench placer: the gun models are missing (folder bench-guns next to the editor; sdk/bench_guns.py makes it).");
			return;
		}
		try
		{
			_benchDoc = BenchPlaces.Load(f);
			_benchGuns = BenchPlaces.LoadGuns(dir);
			_benchModels = BenchPlaces.LoadModels(dir);
		}
		catch (Exception ex)
		{
			NoticeKit("Workbench placer: " + ex.Message);
			return;
		}
		if (_benchModels.All(m => !string.Equals(m.Actor, "t2r-hub-workbench", StringComparison.OrdinalIgnoreCase)))
		{
			_benchModels.Insert(0, new BenchPlaces.Model { Actor = "t2r-hub-workbench", Art = "wb-bench", Label = "No Return workbench", Where = "No Return hub" });
		}
		BuildBenchWindow();
		BenchEnterScene();
	}

	private BenchPlaces.Model? BenchModelOf(string actor) => _benchModels.FirstOrDefault(m => string.Equals(m.Actor, actor, StringComparison.OrdinalIgnoreCase)) ?? (actor.Length > 0 ? new BenchPlaces.Model { Actor = actor, Art = actor, Label = actor } : null);

	/// <summary>The open scene is a menu scene: its bench comes in. Else the window asks for one.</summary>
	private void BenchEnterScene()
	{
		string sc = BenchScene(_sceneKey);
		if (_benchDoc == null || _viewport == null || sc.Length == 0 || !_benchDoc.Scenes.TryGetValue(sc, out BenchPlaces.Place? p))
		{
			BenchLeaveScene();
			RefreshBenchPanel();
			return;
		}
		if (_stagePreview)
		{
			SetStagePreview(false);
		}
		_bench = p;
		_benchSaved = p.Copy();
		_benchUndo.Clear();
		_benchModel = BenchModelOf(p.Actor);
		_benchGun ??= _benchGuns.FirstOrDefault(g => g.Weapon.StartsWith("rifle", StringComparison.Ordinal)) ?? _benchGuns.FirstOrDefault();
		_benchLevelCount = -1;
		_benchLevelFirst = true;
		_benchLevel = null;
		_benchChecked = _benchSig = "";
		while (BenchTakeMoves())   // it was moved while the placer was closed
		{
		}
		BenchPlaceMarkers(null);
		if (_overlay != null)
		{
			_overlay.Surface.StageDraw = DrawStage;
		}
		_benchSpots = null;
		_benchSpotAt = -1;
		if (!_viewport.GameViewOn)
		{
			ToggleGameView();
		}
		RefreshBenchPanel();
	}

	private void BenchLeaveScene()
	{
		if (_bench == null)
		{
			return;
		}
		SetBenchPicture(false);
		_bench = null;
		RunWithTicksSuspended(() =>
		{
			foreach (Spawner s in _document.Spawners.Where(IsBenchMarker).ToList())
			{
				_document.RemoveSpawner(s, recordUndo: false);
			}
		});
		_benchMark.Clear();
		_benchAt.Clear();
		_viewport?.SetGameLamps(null);
		_viewport?.SetStageOverlay(null);
		_stageGuidesDirty = true;
		_overlay?.Surface.Invalidate();
	}

	/// <summary>The scene goes away (StageOff).</summary>
	private void BenchOff()
	{
		if (_bench == null)
		{
			_benchMark.Clear();
			_benchAt.Clear();
			return;
		}
		SetBenchPicture(false);
		_bench = null;
		_benchMark.Clear();
		_benchAt.Clear();
		_viewport?.SetGameLamps(null);
		RefreshBenchPanel();
	}

	// ------------------------------------------------------------------ the things in the scene

	private IEnumerable<(string Name, string Art, Vector3 P, Quaternion Q)> BenchThings()
	{
		BenchPlaces.Place p = _bench!;
		yield return (BenchPrefix, _benchModel?.Art ?? "", p.ModelPos, p.ModelTurn);
		float u = 0f;
		if (_benchGun != null)
		{
			(Vector3 gp, Quaternion gq) = p.GunPose(_benchGun, _benchFlip);
			u = p.U(_benchGun);
			yield return (BenchPrefix + "-gun", _benchGun.Art, gp, gq);
			(Vector3 ce, Vector3 cf, float _) = p.Camera(_benchGun, 0f);
			yield return (BenchPrefix + "-camera", "", ce, MenuStage.FromYawPitch(MathF.Atan2(cf.X, cf.Z) / BenchPlaces.Rad, MathF.Asin(Math.Clamp(-cf.Y, -1f, 1f)) / BenchPlaces.Rad));
		}
		for (int i = 0; i < 3; i++)
		{
			(Vector3 lp, Vector3 la, float _) = p.LampFor(i, u);
			yield return ($"{BenchPrefix}-lamp-{i + 1}", "", lp, Quaternion.Identity);
			yield return ($"{BenchPrefix}-lamp-{i + 1}-aim", "", la, Quaternion.Identity);
		}
	}

	/// <summary>Every thing stands where the numbers say (except the one being dragged).</summary>
	private void BenchPlaceMarkers(Spawner? except)
	{
		if (_bench == null || _viewport == null)
		{
			return;
		}
		foreach ((string name, string art, Vector3 pos, Quaternion q) in BenchThings())
		{
			bool have = _benchMark.TryGetValue(name, out Spawner? s) && _document.Spawners.Contains(s);
			if (have && s!.ArtGroup != art)
			{
				bool sel = _document.Selected == s;
				_document.RemoveSpawner(s, recordUndo: false);
				have = false;
				if (sel)
				{
					except = null;
				}
			}
			if (!have)
			{
				s = new Spawner { SpawnerName = name, ProcessType = T2RProcessTypes.None, ArtGroup = art, AutoSpawn = true, Position = pos, RotationEuler = EulerMath.QuaternionToEulerDegrees(q), SourceRotationQuaternion = q };
				if (art.Length == 0 && name != BenchPrefix)
				{
					s.Scale = new Vector3(0.12f);
				}
				_benchMark[name] = s;
				_document.AddSpawner(s, recordUndo: false);
				if (_benchPicture && art.Length == 0 && name != BenchPrefix)
				{
					BenchHide(s);
				}
			}
			else if (s != except && ((s!.Position - pos).LengthSquared() > 1e-10f || MathF.Abs(Quaternion.Dot(s.EffectiveRotationQuaternion, q)) < 0.9999999f))
			{
				s.Position = pos;
				s.RotationEuler = EulerMath.QuaternionToEulerDegrees(q);
				s.SourceRotationQuaternion = q;
				_document.NotifyChanged(s);
			}
			_benchAt[name] = (s!.Position, s.EffectiveRotationQuaternion);
		}
	}

	/// <summary>A thing was moved with the handle: the numbers follow. True = something changed.</summary>
	private bool BenchTakeMoves()
	{
		BenchPlaces.Place p = _bench!;
		float u = _benchGun != null ? p.U(_benchGun) : 0f;
		foreach ((string name, Spawner s) in _benchMark.ToList())
		{
			if (!_benchAt.TryGetValue(name, out (Vector3 P, Quaternion Q) was) || !_document.Spawners.Contains(s))
			{
				continue;
			}
			Vector3 d = s.Position - was.P;
			Quaternion q = s.EffectiveRotationQuaternion;
			bool turned = MathF.Abs(Quaternion.Dot(q, was.Q)) < 0.999999f;
			if (d.LengthSquared() < 1e-9f && !turned)
			{
				continue;
			}
			_benchAt[name] = (s.Position, q);
			if (name == BenchPrefix)
			{
				Vector3 f = Vector3.Transform(Vector3.UnitZ, q), f0 = Vector3.Transform(Vector3.UnitZ, was.Q);
				if (turned)
				{
					p.Yaw = BenchWrap(p.Yaw + (MathF.Atan2(f.X, f.Z) - MathF.Atan2(f0.X, f0.Z)) / BenchPlaces.Rad);
				}
				p.Pos += s.Position - p.ModelPos;   // the model's own origin stays under the handle
			}
			else if (name == BenchPrefix + "-gun")
			{
				if (_benchGun != null && _benchAllGuns && !turned)
				{
					p.Spot += p.Local(p.Pos + d);
				}
				else if (_benchGun != null)
				{
					_benchAllGuns = false;   // (only one gun can be turned)
					p.SetGunPose(_benchGun, _benchFlip, s.Position, q);
				}
			}
			else if (name == BenchPrefix + "-camera")
			{
				if (_benchGun != null)
				{
					_benchAllGuns = false;
					p.SetCamera(_benchGun, s.Position, Vector3.Transform(Vector3.UnitZ, q));
				}
			}
			else
			{
				int i = name[BenchPrefix.Length + 6] - '1';
				Vector3 l = p.Local(s.Position) - p.Move * u;
				if (name.EndsWith("-aim", StringComparison.Ordinal))
				{
					p.Lamps[i].Aim = l;
				}
				else
				{
					p.Lamps[i].Pos = l;
				}
			}
			return true;
		}
		return false;
	}

	private static float BenchWrap(float a)
	{
		while (a > 180f)
		{
			a -= 360f;
		}
		while (a < -180f)
		{
			a += 360f;
		}
		return a;
	}

	private void BenchEdit(Action<BenchPlaces.Place> a)
	{
		if (_bench == null)
		{
			return;
		}
		BenchRemember();
		a(_bench);
		BenchPlaceMarkers(null);
		RefreshBenchPanel();
	}

	private void BenchRemember()
	{
		if (_bench != null)
		{
			_benchUndo.Add(_bench.Copy());
			if (_benchUndo.Count > 60)
			{
				_benchUndo.RemoveAt(0);
			}
		}
	}

	private void BenchSet(BenchPlaces.Place p)
	{
		_benchDoc!.Scenes[p.Scene] = _bench = p;
		_benchModel = BenchModelOf(p.Actor);
		BenchPlaceMarkers(null);
		RefreshBenchPanel();
	}

	private void BenchUndoOne()
	{
		if (_bench == null || _benchUndo.Count == 0 || _benchDoc == null)
		{
			return;
		}
		BenchPlaces.Place p = _benchUndo[^1];
		_benchUndo.RemoveAt(_benchUndo.Count - 1);
		BenchSet(p);
	}

	private void BenchTick()
	{
		if (_bench == null || _viewport == null)
		{
			return;
		}
		bool drag = _viewport.IsDragging;
		if (drag && !_benchDragging)
		{
			BenchRemember();
		}
		_benchDragging = drag;
		if (BenchTakeMoves())
		{
			BenchPlaceMarkers(drag ? _document.Selected : null);
			RefreshBenchPanel();
		}
		else if (!drag && _benchMark.Values.Any(s => !_document.Spawners.Contains(s)))
		{
			BenchPlaceMarkers(null);   // one was deleted: it comes back
		}
		if (_benchPicture && _benchPlay == null && !_benchAtChars)
		{
			BenchCamera();
		}
		string sig = string.Join("\n", BenchPlaces.Lines(_bench)) + _benchGun?.Art + _benchFlip + _benchModel?.Art;
		string view = sig + _benchLampsOn + _benchPicture;
		if (view != _benchSig)
		{
			_benchSig = view;
			_benchChangedAt = DateTime.Now;
			BenchLamps();
			BenchGuides();
			_overlay?.Surface.Invalidate();
		}
		BenchMeshes();
		BenchLevel();
		if (!drag && sig != _benchChecked && !_benchCheckRunning && (DateTime.Now - _benchChangedAt).TotalMilliseconds > 350)
		{
			BenchRunChecks(sig);
		}
	}

	private void BenchLamps()
	{
		if (_bench == null || _viewport == null)
		{
			return;
		}
		float u = _benchGun != null ? _bench.U(_benchGun) : 0f;
		List<float[]> l = new List<float[]>();
		for (int i = 0; i < 3 && _benchLampsOn; i++)
		{
			(Vector3 p, Vector3 a, float k) = _bench.LampFor(i, u);
			if (k > 0f)
			{
				l.Add(BenchPlaces.GameLamp(p, a, _bench.Lamps[i].Color, k, _bench.Lamps[i].Cone, _bench.Lamps[i].Shadow));
			}
		}
		_viewport.SetGameLamps(l);
	}

	private void BenchGuides()
	{
		if (_bench == null || _viewport == null)
		{
			return;
		}
		if (_benchPicture)
		{
			_viewport.SetStageOverlay(null);
			return;
		}
		List<(Vector3, Vector3, int)> o = new List<(Vector3, Vector3, int)>();
		float u = _benchGun != null ? _bench.U(_benchGun) : 0f;
		for (int i = 0; i < 3; i++)
		{
			(Vector3 p, Vector3 a, float _) = _bench.LampFor(i, u);
			Vector3 c = _bench.Lamps[i].Color;
			c = Vector3.Max(c, Vector3.Zero) / MathF.Max(0.01f, MathF.Max(c.X, MathF.Max(c.Y, c.Z))) * 255f;
			MenuStage.Cone(o, p, a, _bench.Lamps[i].Cone, (a - p).Length(), ((int)c.X << 16) | ((int)c.Y << 8) | (int)c.Z, 16);
		}
		if (_benchGun != null)
		{
			(Vector3 e, Vector3 f, float fov) = _bench.Camera(_benchGun, 0f);
			Quaternion q = MenuStage.FromYawPitch(MathF.Atan2(f.X, f.Z) / BenchPlaces.Rad, MathF.Asin(-f.Y) / BenchPlaces.Rad);
			MenuStage.Frustum(o, e, q, MenuStage.GameVerticalFov(fov, false), 1.2f, 0x40D0FF);
		}
		_viewport.SetStageOverlay(o);
	}

	// ------------------------------------------------------------------ the player's picture

	private void BenchHide(Spawner s)
	{
		if (_viewport != null && !_viewport.IsSpawnerHidden(s))
		{
			_viewport.SetSpawnerHidden(s, true);
			_benchHidden.Add(s);
		}
	}

	private void SetBenchPicture(bool on)
	{
		if (_viewport == null || on == _benchPicture || (on && (_bench == null || _benchGun == null)))
		{
			return;
		}
		BenchPlayStop();
		_benchAtChars = false;
		_benchPicture = on;
		SceneOverlayPanel.PlayerPicture = on;
		if (on)
		{
			_document.Select(null);
			foreach (Spawner s in _document.Spawners.Where(s => (s.SpawnerName.StartsWith("cz-", StringComparison.Ordinal) && !s.SpawnerName.StartsWith("cz-model", StringComparison.Ordinal)) || (IsBenchMarker(s) && s.ArtGroup.Length == 0)).ToList())
			{
				BenchHide(s);   // markers are not in the game
			}
			BenchCamera();
		}
		else
		{
			foreach (Spawner s in _benchHidden)
			{
				_viewport.SetSpawnerHidden(s, false);
			}
			_benchHidden.Clear();
			_viewport.ClearStageCamera();
		}
		_benchSig = "";
		if (_overlay != null)
		{
			_overlay.Surface.StagePreview = on;
			_overlay.Surface.Invalidate();
		}
		RefreshBenchPanel();
	}

	// ------------------------------------------------------------------ the bench while the placer is closed

	private double _benchIdleWait;

	/// <summary>A menu scene always shows its bench and a gun on it, as the file says; only the placer moves them.</summary>
	private void BenchIdle()
	{
		string sc = BenchScene(_sceneKey), dir = BenchFolder;
		string? f = BenchFile();
		if (_bench != null || _viewport == null || sc.Length == 0 || f == null || dir.Length == 0)
		{
			return;
		}
		try
		{
			if (_benchGuns.Count == 0)
			{
				_benchGuns = BenchPlaces.LoadGuns(dir);
				_benchModels = BenchPlaces.LoadModels(dir);
			}
			if (!BenchPlaces.Load(f).Scenes.TryGetValue(sc, out BenchPlaces.Place? p))
			{
				return;
			}
			_benchGun ??= _benchGuns.FirstOrDefault(g => g.Weapon.StartsWith("rifle", StringComparison.Ordinal)) ?? _benchGuns.FirstOrDefault();
			_benchModel = string.Equals(p.Actor, "t2r-hub-workbench", StringComparison.OrdinalIgnoreCase) ? new BenchPlaces.Model { Actor = p.Actor, Art = BenchPlaces.BenchArt, Label = "No Return workbench" } : BenchModelOf(p.Actor);
			_bench = p;
			RunWithTicksSuspended(() => BenchPlaceMarkers(null));
			foreach (Spawner s in _benchMark.Where(k => k.Key != BenchPrefix && k.Key != BenchPrefix + "-gun").Select(k => k.Value).ToList())
			{
				_document.RemoveSpawner(s, recordUndo: false);
				_benchMark.Remove(s.SpawnerName);
				_benchAt.Remove(s.SpawnerName);
			}
		}
		catch (Exception ex)
		{
			Log.Warn("workbench: " + ex.Message);
		}
		finally
		{
			_bench = null;
		}
		_stageGuidesDirty = true;
	}

	/// <summary>A click on the bench or its gun opens the placer (once the button is up).</summary>
	private void BenchIdleTick()
	{
		if (_benchWin != null || _viewport == null || _stagePreview || _viewport.IsDragging || _document.Selected is not Spawner s || !IsBenchMarker(s) || System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
		{
			_benchIdleWait = 0;
			return;
		}
		if (++_benchIdleWait >= 2)
		{
			_benchIdleWait = 0;
			_benchStay = true;
			ShowBench();
		}
	}

	private bool _benchStay;

	// ------------------------------------------------------------------ the glide between the character camera and the bench

	/// <summary>Seconds; the weapon page uses the same.</summary>
	private const double BenchGlide = 0.9;

	private System.Diagnostics.Stopwatch? _benchPlay;
	private bool _benchPlayBack, _benchAtChars;

	/// <summary>Where the player's picture is: 0 = at the characters, 1 = at the gun, between = on the way.</summary>
	private float BenchAt()
	{
		if (_benchPlay == null)
		{
			return _benchAtChars ? 0f : 1f;
		}
		float t = Math.Clamp((float)(_benchPlay.Elapsed.TotalSeconds / BenchGlide), 0f, 1f);
		return _benchPlayBack ? 1f - t : t;
	}
	private EventHandler? _benchPlayTick;

	private (Vector3 Pos, Vector3 Fwd, float Fov)? BenchStageView()
	{
		Spawner? c = StageFind(MenuStage.CameraName);
		return c == null || _stage == null ? null : (c.Position, MenuStage.Forward(c.EffectiveRotationQuaternion), _stage.Fov);
	}

	private void BenchPlay(bool back)
	{
		if (_bench == null || _benchGun == null || _viewport == null || BenchStageView() == null)
		{
			NoticeKit("The character camera (cz-camera) is not in this scene.");
			return;
		}
		SetBenchPicture(true);
		BenchPlayStop();
		_benchPlayBack = back;
		_benchPlay = System.Diagnostics.Stopwatch.StartNew();
		_benchPlayTick = (_, _) => BenchPlayStep();
		System.Windows.Media.CompositionTarget.Rendering += _benchPlayTick;
		BenchPlayStep();
	}

	private void BenchPlayStop()
	{
		if (_benchPlayTick != null)
		{
			System.Windows.Media.CompositionTarget.Rendering -= _benchPlayTick;
		}
		_benchPlayTick = null;
		_benchPlay = null;
	}

	/// <summary>Where the camera is, t 0 = the characters, 1 = the gun.</summary>
	internal static (Vector3 Pos, Vector3 Fwd, float Fov) BenchGlideAt((Vector3 Pos, Vector3 Fwd, float Fov) a, (Vector3 Pos, Vector3 Fwd, float Fov) b, float t)
	{
		t = t * t * (3f - 2f * t);
		float ya = MathF.Atan2(a.Fwd.X, a.Fwd.Z), pa = MathF.Asin(Math.Clamp(a.Fwd.Y, -1f, 1f)), yb = MathF.Atan2(b.Fwd.X, b.Fwd.Z), pb = MathF.Asin(Math.Clamp(b.Fwd.Y, -1f, 1f));
		float y = ya + MathF.IEEERemainder(yb - ya, MathF.PI * 2f) * t, p = pa + (pb - pa) * t;
		return (Vector3.Lerp(a.Pos, b.Pos, t), new Vector3(MathF.Sin(y) * MathF.Cos(p), MathF.Sin(p), MathF.Cos(y) * MathF.Cos(p)), a.Fov + (b.Fov - a.Fov) * t);
	}

	private void BenchPlayStep()
	{
		if (_benchPlay == null || _bench == null || _benchGun == null || _viewport == null || BenchStageView() is not { } a)
		{
			BenchPlayStop();
			return;
		}
		float t = (float)(_benchPlay.Elapsed.TotalSeconds / BenchGlide);
		if (t >= 1f)
		{
			BenchPlayStop();
			_benchAtChars = _benchPlayBack;   // (the character camera and its page stay until the next move or P)
			if (_benchAtChars)
			{
				_viewport.SetStageCamera(a.Pos, a.Fwd, MenuStage.GameVerticalFov(a.Fov, false));
			}
			else
			{
				BenchCamera();
			}
			_overlay?.Surface.Invalidate();
			return;
		}
		(Vector3 e, Vector3 f, float fov) = BenchGlideAt(a, _bench.Camera(_benchGun, _benchZoom), _benchPlayBack ? 1f - t : t);
		_viewport.SetStageCamera(e, f, MenuStage.GameVerticalFov(fov, false));
		_overlay?.Surface.Invalidate();
	}

	private void BenchCamera()
	{
		if (_bench != null && _benchGun != null && _viewport != null)
		{
			(Vector3 e, Vector3 f, float fov) = _bench.Camera(_benchGun, _benchZoom);
			_viewport.SetStageCamera(e, f, MenuStage.GameVerticalFov(fov, false));
		}
	}

	private void BenchGoTo()
	{
		if (_bench == null || _viewport == null)
		{
			return;
		}
		SetBenchPicture(false);
		Vector3 c = _bench.World(new Vector3(0.95f, 1.0f, -0.4f)), e = default;
		float most = -1f;
		foreach (Vector3 from in new[] { new Vector3(2.4f, 2.5f, 2.6f), new Vector3(-0.5f, 2.5f, 2.6f), new Vector3(0.95f, 2.6f, 2.9f), new Vector3(1.6f, 1.9f, 1.4f), new Vector3(0.3f, 1.9f, 1.4f), new Vector3(0.95f, 2.5f, 1.0f) })
		{
			Vector3 at = _bench.World(from), d = at - c;   // the first spot with a free look at the gun's place
			float len = d.Length(), hit = BenchDown(c + d * (0.3f / len), d / len, len - 0.3f), free = hit < 0f ? 1f : hit / len;
			if (free > most + 0.001f)
			{
				(most, e) = (free, hit < 0f ? at : c + d * (0.3f + hit * 0.9f) / len);
			}
		}
		_viewport.CameraController.PlaceAt(new Egodystonic.TinyFFR.Location(e.X, e.Y, e.Z), c - e);
		_document.Select(_benchMark.GetValueOrDefault(BenchPrefix));
	}

	private static readonly Vector3 BenchMiddle = new Vector3(0.95f, 0f, -0.5f);

	private float BenchDown(Vector3 o, Vector3 d, float max)
	{
		if (_benchLevel != null)
		{
			float t = _benchLevel.Ray(o, d, max).T;
			return t >= 0f && t < max ? t : -1f;
		}
		return _viewport?.SurfaceRay(o, d, max)?.T ?? -1f;
	}

	/// <summary>The bench stands on what the view's middle points at, its front to the viewer.</summary>
	private void BenchHere()
	{
		if (_bench == null || _viewport == null)
		{
			return;
		}
		SetBenchPicture(false);
		(Vector3 e, Vector3 f) = _viewport.CameraController.ViewPose();
		f = Vector3.Normalize(f);
		float t = BenchDown(e, f, 300f);
		if (t < 0f)
		{
			NoticeKit("The middle of the view points at nothing: look at a floor and press it again.");
			return;
		}
		Vector3 at = e + f * t;
		BenchEdit(p =>
		{
			p.Yaw = BenchWrap(MathF.Round(MathF.Atan2(e.X - at.X, e.Z - at.Z) / BenchPlaces.Rad, 1));
			p.Pos += at - p.World(BenchMiddle);
		});
		BenchDrop();
	}

	/// <summary>The gun and camera numbers are for every gun / for the shown gun alone.</summary>
	private bool _benchAllGuns;

	private void BenchGun(Action<BenchPlaces.Place, BenchPlaces.Own> a)
	{
		if (_benchGun != null)
		{
			BenchEdit(p => a(p, p.OwnFor(_benchGun)));
		}
	}

	private void BenchGunView(Action<BenchPlaces.View> a)
	{
		if (_benchGun != null)
		{
			BenchEdit(p =>
			{
				_benchAtChars = false;   // (the change is seen at the gun)
				BenchPlaces.View v = p.ViewOf(_benchGun);
				a(v);
				p.OwnFor(_benchGun).Cam = v;
			});
		}
	}

	/// <summary>The shown gun's camera stands where the view is.</summary>
	private void BenchMyView()
	{
		if (_bench == null || _benchGun == null || _viewport == null)
		{
			return;
		}
		SetBenchPicture(false);
		(Vector3 e, Vector3 f) = _viewport.CameraController.ViewPose();
		_benchAllGuns = false;
		BenchEdit(p => p.SetCamera(_benchGun, e, f));
		SetBenchPicture(true);
	}

	/// <summary>The shown gun gets the same place, turn and camera in the other menu scene.</summary>
	private void BenchGunToOther()
	{
		if (_bench == null || _benchGun == null || _benchDoc == null)
		{
			return;
		}
		foreach (BenchPlaces.Place p in _benchDoc.Scenes.Values.Where(p => p != _bench))
		{
			p.Guns.Remove(_benchGun.Id);
			if (_bench.OwnOf(_benchGun) is BenchPlaces.Own o)
			{
				p.Guns[_benchGun.Id] = o.Copy();
			}
		}
		NoticeKit(_benchGun + ": the same in the other menu now. Save writes both.");
	}

	private List<BenchSpots.Spot>? _benchSpots;
	private int _benchSpotAt = -1;
	private bool _benchSpotBusy;

	/// <summary>The next free place in the scene, the nearest to the characters first.</summary>
	private void BenchFindSpot()
	{
		if (_bench == null || _viewport == null || _benchSpotBusy)
		{
			return;
		}
		SetBenchPicture(false);
		if (_benchSpots != null)
		{
			BenchNextSpot();
			return;
		}
		List<Vector3> feet = _document.Spawners.Where(s => s.SpawnerName is MenuStage.Model0 or MenuStage.Model1).OrderBy(s => s.SpawnerName, StringComparer.Ordinal).Select(s => s.Position).ToList();
		if (_benchLevel == null || feet.Count == 0)
		{
			NoticeKit(_benchLevel == null ? "The level is still loading." : "No characters in this scene.");
			return;
		}
		_benchSpotBusy = true;
		NoticeKit("Looking for a free place near the characters...");
		BenchPlaces.Place p = _bench.Copy();
		BenchPlaces.Model? model = _benchModel;
		string game = _settings.GameDirectoryMain ?? "";
		BenchCheck c = new BenchCheck { Level = _benchLevel, LevelNames = _benchLevelNames };
		List<BenchPlaces.Gun> guns = _benchGuns.Where(g => !g.Bow).OrderBy(g => g.Len).ToList();
		guns = guns.Count > 1 ? new List<BenchPlaces.Gun> { guns[0], guns[^1] } : guns;
		Task.Run(() =>
		{
			List<BenchSpots.Spot> f = new List<BenchSpots.Spot>();
			try
			{
				BenchCheck.Mesh bm = model == null || p.Actor.Length == 0 ? new BenchCheck.Mesh() : BenchCheck.Mesh.From(ViewportHost.LoadArtMeshes(model.Art, game));
				f = BenchSpots.Find(c, p, bm, guns.Select(g => (g, BenchCheck.Mesh.From(ViewportHost.LoadArtMeshes(g.Art, game)))).ToList(), feet, 12, () => !ReferenceEquals(c.Level, _benchLevel));
			}
			catch (Exception ex)
			{
				Log.Warn("workbench placer: free places: " + ex.Message);
			}
			Dispatcher.BeginInvoke(new Action(() =>
			{
				_benchSpotBusy = false;
				if (_bench == null || _bench.Scene != p.Scene || !ReferenceEquals(c.Level, _benchLevel))
				{
					return;
				}
				Log.Info($"workbench placer: {f.Count} free places: " + string.Join(" | ", f.Select(s => $"{s.Pos.X:0.00} {s.Pos.Y:0.00} {s.Pos.Z:0.00} turn {s.Yaw:0} {(s.Wall ? "wall" : "free")} {s.Far:0.0} m")));
				_benchSpots = f;
				BenchNextSpot();
			}));
		});
	}

	private void BenchNextSpot()
	{
		if (_benchSpots == null || _benchSpots.Count == 0)
		{
			NoticeKit("No free place found. Look at a floor and press \"Put it where I look\".");
			return;
		}
		_benchSpotAt = (_benchSpotAt + 1) % _benchSpots.Count;
		BenchSpots.Spot s = _benchSpots[_benchSpotAt];
		BenchEdit(p =>
		{
			p.Pos = s.Pos;
			p.Yaw = BenchWrap(s.Yaw);
		});
		BenchGoTo();
		NoticeKit($"Place {_benchSpotAt + 1} of {_benchSpots.Count}. Not saved yet.");
	}

	/// <summary>Down (or up) to the floor under the bench.</summary>
	private void BenchDrop()
	{
		if (_bench == null)
		{
			return;
		}
		List<float> lo = new List<float>();
		foreach (Vector2 c in new[] { new Vector2(0.1f, -0.1f), new Vector2(1.8f, -0.1f), new Vector2(0.1f, -0.9f), new Vector2(1.8f, -0.9f), new Vector2(0.95f, -0.5f) })
		{
			Vector3 o = _bench.World(new Vector3(c.X, 0.7f, c.Y));
			float t = BenchDown(o, -Vector3.UnitY, 60f);
			if (t >= 0f)
			{
				lo.Add(o.Y - t);
			}
		}
		if (lo.Count == 0)
		{
			NoticeKit("No floor under the bench.");
			return;
		}
		lo.Sort();
		BenchEdit(p => p.Pos.Y = MathF.Round(lo[lo.Count / 2], 3));
	}

	private void BenchTurnBy(float d) => BenchEdit(p =>
	{
		Vector3 c = p.World(BenchMiddle);
		p.Yaw = BenchWrap(p.Yaw + d);
		p.Pos += c - p.World(BenchMiddle);
	});

	// ------------------------------------------------------------------ meshes and checks (worker threads)

	private void BenchAsk(string art, Action? done = null)
	{
		if (art.Length == 0 || !_benchAsked.Add(art))
		{
			return;
		}
		string game = _settings.GameDirectoryMain ?? "";
		Task.Run(() =>
		{
			BenchCheck.Mesh m;
			try
			{
				m = BenchCheck.Mesh.From(ViewportHost.LoadArtMeshes(art, game));
			}
			catch (Exception ex)
			{
				Log.Warn("workbench placer: " + art + ": " + ex.Message);
				m = new BenchCheck.Mesh();
			}
			Dispatcher.BeginInvoke(new Action(() =>
			{
				_benchMesh[art] = m;
				done?.Invoke();
				_benchChecked = "";
			}));
		});
	}

	private void BenchMeshes()
	{
		if (_benchGun != null)
		{
			BenchAsk(_benchGun.Art);
		}
		BenchAsk(_benchModel?.Art ?? "");
	}

	private void BenchLevel()
	{
		if (_viewport == null || _benchLevelRunning || _benchLevelCount == _viewport.MapItems.Count || _viewport.MapItems.Count == 0)
		{
			return;
		}
		_benchLevelRunning = true;
		int count = _viewport.MapItems.Count;
		var src = _viewport.MapItems.Where(i => !i.Hidden && !i.VegCard && (i.BoundsMax - i.BoundsMin).Length() < 3000f && !i.Name.Contains("sky", StringComparison.OrdinalIgnoreCase)).Select(i => (i.Name, i.Transform, i.Meshes)).ToList();
		Task.Run(() =>
		{
			List<Vector3> v = new List<Vector3>();
			List<int> tag = new List<int>();
			List<string> names = new List<string>();
			foreach (var (n, m, meshes) in src)
			{
				foreach (var d in meshes)
				{
					Vector3[] w = new Vector3[d.Vertices.Count];
					for (int i = 0; i < w.Length; i++)
					{
						w[i] = Vector3.Transform(d.Vertices[i], m);
					}
					for (int i = 0; i + 2 < d.Indices.Count; i += 3)
					{
						int a = d.Indices[i], b = d.Indices[i + 1], c = d.Indices[i + 2];
						if (a < w.Length && b < w.Length && c < w.Length && a != b && b != c && a != c)
						{
							v.Add(w[a]);
							v.Add(w[b]);
							v.Add(w[c]);
							tag.Add(names.Count);
						}
					}
				}
				names.Add(n);
			}
			TriBvh t = new TriBvh(v, tag);
			Dispatcher.BeginInvoke(new Action(() =>
			{
				_benchLevel = t;
				_benchSpots = null;
				_benchSpotAt = -1;
				_benchLevelNames = names;
				_benchLevelCount = count;
				_benchLevelRunning = false;
				_benchChecked = "";
				if (_benchLevelFirst)
				{
					_benchLevelFirst = false;
					if (_bench != null && BenchSpots.Gap(t, _bench, BenchMiddle, 2f) < 0f)
					{
						BenchFindSpot();   // it stands in empty space: the view stays in the scene and the bench comes into it
					}
					else if (!_benchStay)
					{
						BenchGoTo();   // (the map has come to rest: its own view is set when it opens)
					}
				}
				_benchStay = false;
				Log.Info($"workbench placer: {t.Count:N0} level triangles ready");
			}));
		});
	}

	private BenchCheck BenchChecker(BenchPlaces.Place p)
	{
		BenchCheck c = new BenchCheck { Level = _benchLevel, LevelNames = _benchLevelNames };
		if (_benchModel != null && _benchMesh.TryGetValue(_benchModel.Art, out BenchCheck.Mesh? m) && m.I.Length > 0)
		{
			c.Bench = BenchCheck.Build(m, p.ModelPos, p.ModelTurn);
		}
		return c;
	}

	private void BenchRunChecks(string sig)
	{
		if (_bench == null || _benchGun == null || _benchLevel == null || !_benchMesh.TryGetValue(_benchGun.Art, out BenchCheck.Mesh? gm) || (_benchModel != null && !_benchMesh.ContainsKey(_benchModel.Art)))
		{
			return;
		}
		_benchCheckRunning = true;
		BenchPlaces.Place p = _bench.Copy();
		BenchPlaces.Gun g = _benchGun;
		int flip = _benchFlip;
		var stageView = BenchStageView();
		BenchCheck.Mesh bm = _benchMesh.GetValueOrDefault(_benchModel?.Art ?? "") ?? new BenchCheck.Mesh();
		Task.Run(() =>
		{
			List<BenchCheck.Finding> f = new List<BenchCheck.Finding>();
			(float, float, float, float) box = default;
			try
			{
				BenchCheck c = BenchChecker(p);
				f.AddRange(c.CheckBench(p, bm));
				f.AddRange(c.CheckGun(p, g, gm, flip, out box));
				if (stageView is { } from)
				{
					Vector3 at = from.Pos;
					for (int i = 1; i <= 24; i++)
					{
						Vector3 to = BenchGlideAt(from, p.Camera(g, 0f), i / 24f).Pos, d = to - at;
						(float T, Vector3 _, int Tag) h = d.Length() < 1e-4f ? (-1f, default, -1) : _benchLevel!.Ray(at, d / d.Length(), d.Length());
						if (h.T >= 0f && h.T < d.Length())
						{
							f.Add(new BenchCheck.Finding(true, $"The glide from the character camera goes through {(h.Tag >= 0 && h.Tag < c.LevelNames.Count ? c.LevelNames[h.Tag] : "the level")}."));
							break;
						}
						at = to;
					}
				}
				float e = c.Empty(p, g);
				if (e > 0.02f)
				{
					f.Add(new BenchCheck.Finding(e > 0.1f, $"{e * 100f:0} % of the picture shows nothing (no wall or floor behind the bench)."));
				}
			}
			catch (Exception ex)
			{
				f.Add(new BenchCheck.Finding(true, "check: " + ex.Message));
			}
			Dispatcher.BeginInvoke(new Action(() =>
			{
				_benchCheckRunning = false;
				_benchChecked = sig;
				_benchBox = box;
				BenchShowFindings(f, "");
				_overlay?.Surface.Invalidate();
			}));
		});
	}

	/// <summary>Every gun model on both sides.</summary>
	private void BenchCheckAll()
	{
		if (_bench == null || _benchLevel == null)
		{
			return;
		}
		_benchAllStop?.Cancel();
		CancellationTokenSource stop = _benchAllStop = new CancellationTokenSource();
		BenchAllDone = false;
		BenchPlaces.Place p = _bench.Copy();
		BenchCheck.Mesh bm = _benchMesh.GetValueOrDefault(_benchModel?.Art ?? "") ?? new BenchCheck.Mesh();
		BenchCheck c = BenchChecker(p);
		string game = _settings.GameDirectoryMain ?? "";
		List<BenchPlaces.Gun> guns = _benchGuns.ToList();
		Dictionary<string, BenchCheck.Mesh> have = new Dictionary<string, BenchCheck.Mesh>(_benchMesh, StringComparer.OrdinalIgnoreCase);
		BenchShowFindings(new List<BenchCheck.Finding>(), "Checking every gun on both sides...");
		Task.Run(() =>
		{
			List<BenchCheck.Finding> f = new List<BenchCheck.Finding>();
			try
			{
				f.AddRange(c.CheckBench(p, bm));
				foreach (BenchPlaces.Gun g in guns)
				{
					if (stop.IsCancellationRequested)
					{
						return;
					}
					if (!have.TryGetValue(g.Art, out BenchCheck.Mesh? m))
					{
						have[g.Art] = m = BenchCheck.Mesh.From(ViewportHost.LoadArtMeshes(g.Art, game));
					}
					for (int side = 0; side < 2; side++)
					{
						f.AddRange(c.CheckGun(p, g, m, side, out _));
					}
				}
			}
			catch (Exception ex)
			{
				f.Add(new BenchCheck.Finding(true, "check: " + ex.Message));
			}
			f = f.GroupBy(x => x.Text).Select(x => x.First()).OrderByDescending(x => x.Bad).ToList();
			Dispatcher.BeginInvoke(new Action(() =>
			{
				foreach (KeyValuePair<string, BenchCheck.Mesh> k in have)
				{
					_benchMesh[k.Key] = k.Value;
				}
				BenchAllDone = true;
				BenchShowFindings(f, $"All {guns.Count} guns, both sides: {f.Count(x => x.Bad)} problems.");
			}));
		});
	}

	// ------------------------------------------------------------------ bench models

	private void BenchUse(BenchPlaces.Model m)
	{
		if (_bench == null)
		{
			return;
		}
		_benchSpots = null;   // (another size)
		_benchSpotAt = -1;
		void Put()
		{
			if (_bench == null || !_benchMesh.TryGetValue(m.Art, out BenchCheck.Mesh? mesh))
			{
				return;
			}
			if (mesh.I.Length == 0)
			{
				NoticeKit($"{m.Label}: the model could not be read.");
				return;
			}
			BenchPlaces.Fit fit = BenchPlaces.Measure(mesh);
			BenchEdit(p =>
			{
				_benchModel = m;
				BenchPlaces.Use(p, m, fit);
				BenchCheck.ClearLamps(p, mesh, _benchGuns);
			});
			NoticeKit($"{m.Label} chosen.");
		}
		if (_benchMesh.ContainsKey(m.Art))
		{
			Put();
			return;
		}
		_benchAsked.Remove(m.Art);
		BenchAsk(m.Art, Put);
	}

	private void BenchNone() => BenchEdit(p =>
	{
		_benchModel = null;
		p.Actor = "";
		p.Offset = default;
		p.Turn = 0f;
	});

	/// <summary>bench_places.py beside the file makes the page's C header of it (and checks it).</summary>
	private static void BenchHeader(string file)
	{
		string py = Path.ChangeExtension(file, ".py");
		if (!File.Exists(py))
		{
			return;
		}
		ProcessStartInfo psi = new ProcessStartInfo("python") { WorkingDirectory = Path.GetDirectoryName(py)!, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
		psi.ArgumentList.Add(py);
		using Process p = Process.Start(psi) ?? throw new InvalidOperationException("python could not be started");
		System.Threading.Tasks.Task<string> o = p.StandardOutput.ReadToEndAsync();
		string err = p.StandardError.ReadToEnd();
		p.WaitForExit(20000);
		if (p.ExitCode != 0)
		{
			throw new InvalidOperationException("the file is saved, but bench_places.py says: " + (err.Trim().Split((char)10).LastOrDefault() ?? "") + o.Result.Trim());
		}
	}

	private void BenchSave()
	{
		if (_benchDoc == null || _bench == null)
		{
			return;
		}
		try
		{
			string f = _benchDoc.Save();
			_benchSaved = _bench.Copy();
			BenchHeader(f);
			NoticeKit("Workbench saved: " + f + " (the old file: .bak beside it)");
			RefreshBenchPanel();
		}
		catch (Exception ex)
		{
			NoticeKit("Workbench not saved: " + ex.Message);
		}
	}
}
