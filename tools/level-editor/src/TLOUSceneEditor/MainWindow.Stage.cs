using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>
/// CUSTOMIZE stage kit (
/// lighting too with a visualizer cone and then a camera + camera preview with the UI"; then "the pose browser i wanted to see in sceneeditor").
/// Active while the open scene is maps-edit/menu-wlf or menu-ser (tools/maps/editor_menu_stage.py prepare). Core/MenuStage.cs holds the logic,
/// Core/StagePoses.cs the baked poses, ViewportHost.Stage.cs the guide lines / camera lock / posed bodies.
/// </summary>
public partial class MainWindow
{
	private MenuStage.Params? _stage;
	private bool _stagePreview;
	private bool _stageGuidesDirty;
	private readonly List<Spawner> _stageHidden = new List<Spawner>();
	private ImageSource? _stageImg;
	private string _stageImgPath = "\u0001";
	private Action? _stageRefresh;
	private DateTime _stageGuideAt;
	private readonly Stopwatch _stageClock = Stopwatch.StartNew();
	private double _stageLastT;
	private StagePoses? _poses;
	private string _posesError = "";
	private readonly string[] _poseShown = { "", "" };
	private readonly Vector3[]?[] _poseBuf = new Vector3[]?[2];
	private bool _poseUi;   // the tick is writing the pose controls (their change events are ignored)

	private static readonly Brush StageBar = Freeze(new SolidColorBrush(Color.FromRgb(0, 0, 0)));
	private static readonly Brush StageText = Freeze(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)));
	private static readonly Brush StageDim = Freeze(new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA)));
	private static readonly Brush StageBack = Freeze(new SolidColorBrush(Color.FromArgb(0xB0, 0x10, 0x10, 0x10)));
	private static readonly Brush StageWarn = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x40)));

	private static Brush Freeze(Brush b)
	{
		b.Freeze();
		return b;
	}

	private static readonly string[] LightLabel = { "KEY light", "RIM light", "BACK KEY light" };

	private Spawner? StageFind(string name) => _document.Spawners.FirstOrDefault(s => s.SpawnerName == name);

	private Spawner? StageModel(int k) => StageFind(k == 0 ? MenuStage.Model0 : MenuStage.Model1);

	// ------------------------------------------------------------------ set-up / scene open

	private void AttachStage()
	{
		MenuStage.RegisterLooks();
		_document.SpawnerChanged += s => { if (_stage != null && MenuStage.IsStageMarker(s)) { _stageGuidesDirty = true; } };
		_document.SpawnerAdded += s => { if (_stage != null && MenuStage.IsStageMarker(s)) { _stageGuidesDirty = true; } };
		_document.SpawnerRemoved += s => { if (_stage != null && MenuStage.IsStageMarker(s)) { _stageGuidesDirty = true; } };
		_document.SelectionChanged += _ => { if (_stage != null) { _stageGuidesDirty = true; } };
		_document.SceneReset += StageOff;
		if (_viewport != null)
		{
			_viewport.ArtGroupLoadProgress += (n, _) => { if (n == 0 && _stage != null) { _stageGuidesDirty = true; } };
		}
	}

	/// <summary>Called by OpenSceneFile: a menu-* scene turns the stage kit on (sidecar loaded), anything else off.</summary>
	private void OnStageSceneOpened()
	{
		StageOff();
		if (_savePath == null || MenuStage.SceneOf(_sceneKey) == 0)
		{
			return;
		}
		try
		{
			_stage = MenuStage.Load(MenuStage.SidecarPath(_savePath), _sceneKey!);
		}
		catch (Exception ex)
		{
			Log.Warn("stage sidecar: " + ex.Message);
			_stage = MenuStage.Defaults(_sceneKey!);
		}
		LoadPoses();
		_stageGuidesDirty = true;
		if (_overlay != null)
		{
			_overlay.Surface.StageDraw = DrawStage;
		}
		BenchIdle();
		NoticeKit($"CUSTOMIZE stage {_sceneKey}: move the models / lights / camera (W / E), select one for its Inspector panel; P = camera preview with the page; Stage > Save + export.");
	}

	private void LoadPoses()
	{
		_poses = StagePoses.Load(string.IsNullOrWhiteSpace(_settings.StagePosesDir) ? StagePoses.DefaultRoot : _settings.StagePosesDir, out _posesError);
		_poseShown[0] = _poseShown[1] = "";
		if (_poses != null)
		{
			foreach (StagePoses.LookInfo li in _poses.Looks.Values)
			{
				if (li.Parts.Count > 0 && !MenuStage.Looks.ContainsKey(li.Name))
				{
					LookDictionaries.RegisterLook(li.Name, li.Parts);   // the static art of looks the stage kit does not list (the female bodies)
				}
			}
			Log.Info($"stage poses: {_poses.Clips.Count} clips, {_poses.Looks.Count} looks from {_poses.Root}");
		}
		else
		{
			Log.Info("stage poses: " + _posesError);
		}
	}

	private void StageOff()
	{
		BenchOff();
		if (_stagePreview)
		{
			SetStagePreview(false);
		}
		_stage = null;
		_stageRefresh = null;
		_viewport?.SetStageOverlay(null);
		_viewport?.ClearAllPosed();
		_poseShown[0] = _poseShown[1] = "";
		if (_overlay != null)
		{
			_overlay.Surface.StageDraw = null;
			_overlay.Surface.StagePreview = false;
		}
	}

	private void MarkStageDirty()
	{
		_dirtyFlag = true;
		_stageGuidesDirty = true;
		UpdateTitle();
	}

	/// <summary>Writes the sidecar next to the scene pak (from SaveScene).</summary>
	private void SaveStageSidecar()
	{
		if (_stage == null || _savePath == null || MenuStage.SceneOf(_sceneKey) == 0)
		{
			return;
		}
		try
		{
			SyncStageModels();
			MenuStage.Save(_stage, MenuStage.SidecarPath(_savePath));
		}
		catch (Exception ex)
		{
			Log.Error("stage sidecar save failed: " + ex.Message);
			ThemedMessageBox.Show(this, "The stage settings (camera fov, lights, poses) were NOT saved:\n" + ex.Message, "Save");
		}
	}

	/// <summary>The model's art group (t2r-stage-&lt;fac&gt;-&lt;sex&gt;) is the truth for its faction / body (undo follows it).</summary>
	private void SyncStageModels()
	{
		if (_stage == null)
		{
			return;
		}
		for (int k = 0; k < 2; k++)
		{
			Spawner? m = StageModel(k);
			if (m != null && MenuStage.ParseLook(m.ArtGroup, out int fac, out int sex))
			{
				MenuStage.ModelParams mp = _stage.Models[k];
				if (mp.Sex != sex && mp.Clip.Length > 0 && _poses?.FindClip(sex, mp.Clip)?.Sex != sex)
				{
					mp.Clip = "";
				}
				mp.Fac = fac;
				mp.Sex = sex;
			}
		}
	}

	// ------------------------------------------------------------------ periodic (UnityTick)

	private void StageTick()
	{
		if (_stage == null || _viewport == null)
		{
			return;
		}
		if (_overlay != null && _overlay.Surface.StageDraw == null)
		{
			_overlay.Surface.StageDraw = DrawStage;
		}
		double now = _stageClock.Elapsed.TotalSeconds;
		float dt = (float)Math.Clamp(now - _stageLastT, 0.0, 0.2);
		_stageLastT = now;
		SyncStageModels();
		TickPoses(dt);
		if (_stagePreview)
		{
			UpdatePreviewCamera();
		}
		if (_bench != null)
		{
			BenchTick();
			return;
		}
		BenchIdleTick();
		if (_stageGuidesDirty && (DateTime.Now - _stageGuideAt).TotalMilliseconds > (_viewport.IsDragging ? 90 : 0))
		{
			_stageGuidesDirty = false;
			_stageGuideAt = DateTime.Now;
			bool show = !_stagePreview || _settings.StageGuidesInPreview;
			_viewport.SetStageOverlay(show ? MenuStage.Guides(_stage, _document.Spawners, _viewport.HasArtMesh, _settings.StageFovVertical, _document.Selected, camera: !_stagePreview) : null);
			_stageRefresh?.Invoke();
			_overlay?.Surface.Invalidate();
		}
	}

	private void TickPoses(float dt)
	{
		if (_stage == null || _viewport == null)
		{
			return;
		}
		for (int k = 0; k < 2; k++)
		{
			Spawner? m = StageModel(k);
			if (m == null)
			{
				continue;
			}
			MenuStage.ModelParams mp = _stage.Models[k];
			StagePoses.Skin? skin = _poses?.GetSkin(m.ArtGroup ?? "");
			if (skin == null)
			{
				if (_viewport.IsPosed(m))
				{
					_viewport.ClearPosedMesh(m);
					_stageGuidesDirty = true;
				}
				_poseShown[k] = "";
				continue;
			}
			StagePoses.Anim? anim = mp.Clip.Length > 0 ? _poses!.GetAnim(mp.Sex, mp.Clip) : null;
			int frame = -1;
			if (anim != null)
			{
				if (mp.Playing)
				{
					mp.Frame += dt * anim.Fps * mp.Speed;
				}
				mp.Frame %= anim.Frames;
				if (mp.Frame < 0f)
				{
					mp.Frame += anim.Frames;
				}
				frame = Math.Clamp((int)mp.Frame, 0, anim.Frames - 1);
			}
			string key = m.ArtGroup + "|" + mp.Clip + "|" + frame;
			if (key == _poseShown[k] && _viewport.IsPosed(m))
			{
				continue;
			}
			Vector3[] buf = _poseBuf[k] != null && _poseBuf[k]!.Length >= skin.VCount ? _poseBuf[k]! : (_poseBuf[k] = new Vector3[skin.VCount]);
			StagePoses.Pose(skin, anim, frame, buf);
			bool wasPosed = _viewport.IsPosed(m);
			if (_viewport.SetPosedMesh(m, skin, buf, anim, frame))
			{
				_poseShown[k] = key;
				if (!wasPosed)
				{
					_stageGuidesDirty = true;
				}
			}
			_stageRefresh?.Invoke();
		}
	}

	// ------------------------------------------------------------------ camera preview

	private void ToggleStagePreview()
	{
		if (_bench != null)
		{
			SetBenchPicture(!_benchPicture);
		}
		else
		{
			SetStagePreview(!_stagePreview);
		}
	}

	private void SetStagePreview(bool on)
	{
		if (_viewport == null)
		{
			return;
		}
		if (on && (_stage == null || StageFind(MenuStage.CameraName) == null))
		{
			NoticeKit(_stage == null ? "Camera preview: open a menu stage first (Open Map > menu-wlf / menu-ser)." : "Camera preview: the scene has no cz-camera marker.");
			return;
		}
		if (on == _stagePreview)
		{
			return;
		}
		_stagePreview = on;
		if (on)
		{
			foreach (Spawner s in _document.Spawners.Where(s => MenuStage.IsStageMarker(s) && !s.SpawnerName.StartsWith("cz-model", StringComparison.Ordinal)).ToList())
			{
				if (s.SpawnerName != MenuStage.CameraName && _settings.StageGuidesInPreview)
				{
					continue;
				}
				if (!_viewport.IsSpawnerHidden(s))
				{
					_viewport.SetSpawnerHidden(s, true);
					_stageHidden.Add(s);
				}
			}
			UpdatePreviewCamera();
		}
		else
		{
			foreach (Spawner s in _stageHidden)
			{
				_viewport.SetSpawnerHidden(s, false);
			}
			_stageHidden.Clear();
			_viewport.ClearStageCamera();
		}
		if (_overlay != null)
		{
			_overlay.Surface.StagePreview = on;
			_overlay.Surface.Invalidate();
		}
		_stageGuidesDirty = true;
		if (on)
		{
			NoticeKit("Camera preview: the game's 16:9 frame with the page over it. Models / lights stay draggable. P or Esc = back to the editor camera.");
		}
	}

	private void UpdatePreviewCamera()
	{
		Spawner? c = StageFind(MenuStage.CameraName);
		if (c == null || _stage == null || _viewport == null)
		{
			SetStagePreview(false);
			return;
		}
		_viewport.SetStageCamera(c.Position, MenuStage.Forward(c.EffectiveRotationQuaternion), MenuStage.GameVerticalFov(_stage.Fov, _settings.StageFovVertical));
	}

	private ImageSource? StageImage()
	{
		string p = string.IsNullOrWhiteSpace(_settings.StageOverlayImage) ? new EditorSettings().StageOverlayImage : _settings.StageOverlayImage;
		if (p == _stageImgPath)
		{
			return _stageImg;
		}
		_stageImgPath = p;
		_stageImg = null;
		try
		{
			if (File.Exists(p))
			{
				BitmapImage b = new BitmapImage();
				b.BeginInit();
				b.CacheOption = BitmapCacheOption.OnLoad;
				b.UriSource = new Uri(p);
				b.EndInit();
				b.Freeze();
				_stageImg = b;
			}
		}
		catch (Exception ex)
		{
			Log.Warn("stage overlay image: " + ex.Message);
		}
		return _stageImg;
	}

	private void DrawStage(DrawingContext dc, double w, double h)
	{
		if (_stage == null || _overlay == null || _viewport == null)
		{
			return;
		}
		OverlaySurface surf = _overlay.Surface;
		if (_bench != null)
		{
			DrawBench(dc, w, h);
			return;
		}
		if (surf.StagePreview)
		{
			float gv = MenuStage.GameVerticalFov(_stage.Fov, _settings.StageFovVertical);
			var fr = MenuStage.Frame169(w, h, gv);
			if (fr.Y > 0.5)
			{
				dc.DrawRectangle(StageBar, null, new Rect(0, 0, w, fr.Y));
				dc.DrawRectangle(StageBar, null, new Rect(0, fr.Y + fr.H, w, Math.Max(0, h - fr.Y - fr.H)));
			}
			if (fr.X > 0.5)
			{
				dc.DrawRectangle(StageBar, null, new Rect(0, 0, fr.X, h));
				dc.DrawRectangle(StageBar, null, new Rect(fr.X + fr.W, 0, Math.Max(0, w - fr.X - fr.W), h));
			}
			ImageSource? img = StageImage();
			if (img != null)
			{
				dc.PushOpacity(Math.Clamp(_settings.StageOverlayOpacity, 0f, 1f));
				dc.DrawImage(img, new Rect(fr.X, fr.Y, fr.W, fr.H));
				dc.Pop();
			}
			string cap = $"STAGE PREVIEW  {_sceneKey}   fov {_stage.Fov:0.#} {(_settings.StageFovVertical ? "vertical" : "horizontal 16:9")} = {gv:0.0} vertical   ·   P / Esc exits";
			for (int k = 0; k < 2; k++)
			{
				MenuStage.ModelParams mp = _stage.Models[k];
				if (mp.Clip.Length > 0)
				{
					cap += $"   ·   {(k == 0 ? "front" : "back")}: {mp.Clip}";
				}
			}
			FormattedText ft = surf.Txt(cap, 11, StageText);
			Rect r = new Rect(fr.X + 8, fr.Y + 6, ft.Width + 12, ft.Height + 4);
			dc.DrawRoundedRectangle(StageBack, null, r, 3, 3);
			dc.DrawText(ft, new Point(r.X + 6, r.Y + 2));
			if (img == null)
			{
				FormattedText nt = surf.Txt("No UI overlay image (Stage > UI overlay image...): " + _stageImgPath, 11, StageWarn);
				dc.DrawText(nt, new Point(fr.X + 14, r.Bottom + 4));
			}
			return;
		}
		foreach (Spawner s in _document.Spawners)
		{
			if (!MenuStage.IsStageMarker(s) || _viewport.IsSpawnerHidden(s))
			{
				continue;
			}
			string n = s.SpawnerName;
			int li = MenuStage.LightIndex(s, out bool aim);
			string? label = n == MenuStage.Model0 ? $"FRONT  {FacName(_stage.Models[0].Fac)}" : n == MenuStage.Model1 ? $"BACK  {FacName(_stage.Models[1].Fac)}" : n == MenuStage.CameraName ? "STAGE CAMERA" : li >= 0 && li < 3 ? (aim ? LightLabel[li] + " aim" : LightLabel[li]) : null;
			if (label == null)
			{
				continue;
			}
			Vector3 at = s.Position + (n.StartsWith("cz-model", StringComparison.Ordinal) ? new Vector3(0f, 2.05f, 0f) : new Vector3(0f, 0.18f, 0f));
			if (!_viewport.WorldToView(at, out Point p))
			{
				continue;
			}
			FormattedText ft = surf.Txt(label, 10, aim ? StageDim : StageText);
			Rect r = new Rect(p.X - ft.Width / 2 - 4, p.Y - ft.Height - 4, ft.Width + 8, ft.Height + 2);
			dc.DrawRoundedRectangle(StageBack, null, r, 3, 3);
			dc.DrawText(ft, new Point(r.X + 4, r.Y + 1));
		}
	}

	private static string FacName(int fac) => fac == 1 ? "Seraphites" : "WLF";

	// ------------------------------------------------------------------ edits (undoable transforms)

	private void StageSetXf(Spawner s, Vector3 pos, Quaternion? q)
	{
		var old = (s, s.Position, s.RotationEuler, s.Scale, s.SourceRotationQuaternion);
		s.Position = pos;
		if (q.HasValue)
		{
			Quaternion n = Quaternion.Normalize(q.Value);
			s.RotationEuler = EulerMath.QuaternionToEulerDegrees(n);
			s.SourceRotationQuaternion = n;
		}
		_document.RecordTransformEdits(new[] { old });
		_document.NotifyChanged(s);
	}

	private void StageSetYaw(Spawner s, float yaw) => StageSetXf(s, s.Position, MenuStage.FromYawPitch(yaw, 0f));

	private void ModelsFaceCamera()
	{
		Spawner? c = StageFind(MenuStage.CameraName);
		if (c == null)
		{
			return;
		}
		for (int k = 0; k < 2; k++)
		{
			Spawner? m = StageModel(k);
			if (m != null)
			{
				StageSetYaw(m, MenuStage.YawToward(m.Position, c.Position));
			}
		}
		NoticeKit("Both models face the stage camera.");
	}

	private void CameraLookAt(Vector3 target)
	{
		Spawner? c = StageFind(MenuStage.CameraName);
		if (c == null)
		{
			return;
		}
		Vector3 d = target - c.Position;
		float yaw = MathF.Atan2(d.X, d.Z) * 180f / MathF.PI;
		float pitch = MathF.Atan2(-d.Y, MathF.Sqrt(d.X * d.X + d.Z * d.Z)) * 180f / MathF.PI;
		StageSetXf(c, c.Position, MenuStage.FromYawPitch(yaw, pitch));
	}

	/// <summary>Ctrl+Shift+F: the stage camera = the editor camera (position + view, no roll).</summary>
	private void AlignStageCameraWithView()
	{
		Spawner? c = StageFind(MenuStage.CameraName);
		if (c == null || _viewport == null)
		{
			NoticeKit("No stage camera (cz-camera) in this scene.");
			return;
		}
		if (_stagePreview)
		{
			NoticeKit("Leave the camera preview first (P): in the preview the view IS the stage camera.");
			return;
		}
		var cam = _viewport.Camera;
		Vector3 f = Vector3.Normalize(new Vector3(cam.ViewDirection.X, cam.ViewDirection.Y, cam.ViewDirection.Z));
		float yaw = MathF.Atan2(f.X, f.Z) * 180f / MathF.PI;
		float pitch = MathF.Atan2(-f.Y, MathF.Sqrt(f.X * f.X + f.Z * f.Z)) * 180f / MathF.PI;
		StageSetXf(c, new Vector3(cam.Position.X, cam.Position.Y, cam.Position.Z), MenuStage.FromYawPitch(yaw, pitch));
		NoticeKit($"Stage camera = this view (yaw {yaw:0.0}, pitch {pitch:0.0}). P previews it.");
	}

	private void EditorViewAtStageCamera()
	{
		Spawner? c = StageFind(MenuStage.CameraName);
		if (c == null || _viewport == null)
		{
			return;
		}
		SetStagePreview(false);
		_viewport.CameraController.PlaceAt(new Egodystonic.TinyFFR.Location(c.Position.X, c.Position.Y, c.Position.Z), MenuStage.Forward(c.EffectiveRotationQuaternion));
	}

	private void ApplyStageLook(int k, int fac, int sex)
	{
		Spawner? m = StageModel(k);
		if (m == null || _stage == null)
		{
			return;
		}
		string look = MenuStage.LookName(fac, sex);
		if (!string.Equals(m.ArtGroup, look, StringComparison.OrdinalIgnoreCase))
		{
			Spawner before = m.Clone();
			m.ArtGroup = look;
			_document.RecordSnapshotEdits(new List<(Spawner, Spawner)> { (m, before) }, "Stage model look");
			_document.NotifyChanged(m);
		}
		MenuStage.ModelParams mp = _stage.Models[k];
		if (mp.Sex != sex && mp.Clip.Length > 0)
		{
			mp.Clip = "";
		}
		mp.Fac = fac;
		mp.Sex = sex;
		_poseShown[k] = "";
		MarkStageDirty();
		RebuildKitPanel(true);
	}

	private void SetStagePose(int k, string clip)
	{
		if (_stage == null)
		{
			return;
		}
		MenuStage.ModelParams mp = _stage.Models[k];
		if (mp.Clip == clip)
		{
			return;
		}
		mp.Clip = clip;
		mp.Frame = 0f;
		mp.Playing = true;
		_poseShown[k] = "";
		MarkStageDirty();
	}

	// ------------------------------------------------------------------ menu

	private void AddStageMenu(Menu menu)
	{
		MenuItem Item(string header, string gesture, Action a)
		{
			MenuItem mi = new MenuItem { Header = header, InputGestureText = gesture };
			mi.Click += (_, _) => a();
			return mi;
		}
		MenuItem st = new MenuItem { Header = "S_tage" };
		MenuItem preview = new MenuItem { Header = "Camera preview (16:9 + page)", InputGestureText = "P", IsCheckable = true };
		preview.Click += (_, _) => SetStagePreview(preview.IsChecked);
		st.Items.Add(preview);
		MenuItem benchItem = Item("Workbench placer...", "", ShowBench);
		st.Items.Add(benchItem);
		st.Items.Add(new Separator());
		st.Items.Add(Item("Stage camera = this view", "Ctrl+Shift+F", AlignStageCameraWithView));
		st.Items.Add(Item("Editor view = stage camera (free to move)", "", EditorViewAtStageCamera));
		st.Items.Add(Item("Models face the camera", "", ModelsFaceCamera));
		st.Items.Add(Item("Snap models + light aims to the ground", "", () =>
		{
			List<Spawner> l = new[] { MenuStage.Model0, MenuStage.Model1 }.Select(StageFind).Where(s => s != null).Cast<Spawner>().ToList();
			SnapMarkers(l, "stage models");
		}));
		st.Items.Add(new Separator());
		st.Items.Add(Item("UI overlay image...", "", () =>
		{
			OpenFileDialog d = new OpenFileDialog { Title = "Page image drawn over the camera preview", Filter = "Images (*.png;*.jpg)|*.png;*.jpg|All files|*.*" };
			try
			{
				string cur = _settings.StageOverlayImage;
				if (cur.Length > 0 && Directory.Exists(Path.GetDirectoryName(cur)))
				{
					d.InitialDirectory = Path.GetDirectoryName(cur);
				}
			}
			catch
			{
			}
			if (d.ShowDialog(this) == true)
			{
				_settings.StageOverlayImage = d.FileName;
				_settings.Save();
				_overlay?.Surface.Invalidate();
			}
		}));
		Slider op = new Slider { Minimum = 0, Maximum = 1, Width = 160, Value = _settings.StageOverlayOpacity, Margin = new Thickness(8, 0, 0, 0) };
		TextBlock opT = new TextBlock { Text = $"UI overlay opacity {_settings.StageOverlayOpacity:0.00}", VerticalAlignment = VerticalAlignment.Center, MinWidth = 150 };
		op.ValueChanged += (_, _) =>
		{
			_settings.StageOverlayOpacity = (float)op.Value;
			opT.Text = $"UI overlay opacity {op.Value:0.00}";
			_overlay?.Surface.Invalidate();
		};
		op.LostMouseCapture += (_, _) => _settings.Save();
		StackPanel opRow = new StackPanel { Orientation = Orientation.Horizontal };
		opRow.Children.Add(opT);
		opRow.Children.Add(op);
		st.Items.Add(new MenuItem { Header = opRow, StaysOpenOnClick = true });
		MenuItem guides = new MenuItem { Header = "Light cones / arrows also in the preview", IsCheckable = true, IsChecked = _settings.StageGuidesInPreview, StaysOpenOnClick = true };
		guides.Click += (_, _) =>
		{
			_settings.StageGuidesInPreview = guides.IsChecked;
			_settings.Save();
			if (_stagePreview)
			{
				SetStagePreview(false);
				SetStagePreview(true);
			}
			_stageGuidesDirty = true;
		};
		st.Items.Add(guides);
		MenuItem vfov = new MenuItem { Header = "Stage fov is VERTICAL (off = the engine's 16:9 horizontal fov)", IsCheckable = true, IsChecked = _settings.StageFovVertical, StaysOpenOnClick = true };
		vfov.Click += (_, _) =>
		{
			_settings.StageFovVertical = vfov.IsChecked;
			_settings.Save();
			_stageGuidesDirty = true;
			_overlay?.Surface.Invalidate();
		};
		st.Items.Add(vfov);
		st.Items.Add(Item("Reload poses (pose browser data)", "", () =>
		{
			LoadPoses();
			RebuildKitPanel(true);
			NoticeKit(_poses != null ? $"Poses: {_poses.Clips.Count} clips, {_poses.Looks.Count} looks." : "Poses: " + _posesError);
		}));
		st.Items.Add(new Separator());
		st.Items.Add(Item("Save + export layout", "", StageSaveExport));
		st.Items.Add(Item("Show the layout lines", "", () =>
		{
			List<string>? l = _stage == null ? null : MenuStage.Lines(_stage, _document.Spawners, out string miss);
			ShowStageText("Stage layout lines", l == null ? "No stage open, or markers missing." : string.Join(Environment.NewLine, l));
		}));
		st.SubmenuOpened += (_, _) =>
		{
			bool on = _stage != null;
			foreach (object o in st.Items)
			{
				if (o is MenuItem mi && mi.Header is string)
				{
					mi.IsEnabled = on || ReferenceEquals(mi, vfov) || ReferenceEquals(mi, guides) || ReferenceEquals(mi, benchItem) || (mi.Header as string)!.StartsWith("UI overlay image", StringComparison.Ordinal);
				}
			}
			preview.IsChecked = _stagePreview;
			guides.IsChecked = _settings.StageGuidesInPreview;
			vfov.IsChecked = _settings.StageFovVertical;
		};
		menu.Items.Add(st);
	}

	// ------------------------------------------------------------------ save + export

	private string? StageRepo()
	{
		string[] cands = { _stage?.Repo ?? "", _settings.ToolsRepo ?? "", MapKit.RepoOverride, CollisionCache.RepoRoot ?? "" };
		return cands.FirstOrDefault(r => r.Length > 0 && File.Exists(Path.Combine(r, "tools", "maps", "editor_menu_stage.py")));
	}

	private void StageSaveExport()
	{
		if (_stage == null || _savePath == null)
		{
			NoticeKit("Open a menu stage first (Open Map > menu-wlf / menu-ser).");
			return;
		}
		SaveScene(false);
		if (IsDirty)
		{
			return;
		}
		string fac = _sceneKey!.Substring(5);
		string pak = _savePath;
		string outDir = Path.GetDirectoryName(Path.GetDirectoryName(pak)) ?? "";
		List<string>? mine = MenuStage.Lines(_stage, _document.Spawners, out string missing);
		if (mine == null)
		{
			ThemedMessageBox.Show(this, "Markers missing from the scene: " + missing + "\nUndo their deletion (Ctrl+Z) or prepare the stage again.", "Stage export");
			return;
		}
		string? repo = StageRepo();
		NoticeKit("Exporting the stage layout (editor_menu_stage.py import)...");
		Task.Run(() =>
		{
			if (repo == null)
			{
				return (-1, "tools/maps/editor_menu_stage.py not found (sidecar 'repo', Settings ToolsRepo).");
			}
			try
			{
				ProcessStartInfo psi = new ProcessStartInfo("python") { WorkingDirectory = repo, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
				psi.ArgumentList.Add(Path.Combine(repo, "tools", "maps", "editor_menu_stage.py"));
				psi.ArgumentList.Add("import");
				psi.ArgumentList.Add(fac);
				psi.ArgumentList.Add(pak);
				psi.ArgumentList.Add("--out");
				psi.ArgumentList.Add(outDir);
				using Process? p = Process.Start(psi);
				if (p == null)
				{
					return (-1, "python did not start");
				}
				Task<string> err = p.StandardError.ReadToEndAsync();
				string o = p.StandardOutput.ReadToEnd();
				p.WaitForExit(120000);
				return (p.ExitCode, o + err.Result);
			}
			catch (Exception ex)
			{
				return (-1, ex.Message);
			}
		}).ContinueWith(t => Dispatcher.BeginInvoke((Action)delegate
		{
			var (code, text) = t.Result;
			string both = Path.Combine(outDir, "t2r-cz-stage.txt");
			string head = code == 0
				? $"Exported. Next:\n  - live test without a rebuild: copy {both}\n    next to the game exe (TLOU Part II folder; the game re-reads it every second)\n  - shipped: {repo}\\tools\\ext\\customize_stage_layout.h was updated (scene {MenuStage.SceneOf(_sceneKey)} replaced, the other scene kept): rebuild the ext.\n\n"
				: "editor_menu_stage.py FAILED (exit " + code + "). The editor wrote its own lines instead:\n  " + WriteStageFallback(outDir, mine) + "\n(the header was NOT updated)\n\n";
			ShowStageText("Stage export", head + text.Trim() + "\n\n--- the editor's lines ---\n" + string.Join("\n", mine));
		}));
	}

	/// <summary>python missing / failed: the scene's lines into maps-edit/menu-&lt;f&gt;/t2r-cz-stage.txt (the per-scene snippet only).</summary>
	private string WriteStageFallback(string outDir, List<string> lines)
	{
		try
		{
			string d = Path.Combine(outDir, _sceneKey!);
			Directory.CreateDirectory(d);
			string f = Path.Combine(d, "t2r-cz-stage.txt");
			File.WriteAllText(f, $"# CUSTOMIZE stage, scene {MenuStage.SceneOf(_sceneKey)} from the Scene Editor (fallback writer)\r\n" + string.Join("\r\n", lines) + "\r\n");
			return f;
		}
		catch (Exception ex)
		{
			return "(could not write: " + ex.Message + ")";
		}
	}

	private void ShowStageText(string title, string text)
	{
		Window w = new Window { Owner = this, Title = title, Width = 900, Height = 560, WindowStartupLocation = WindowStartupLocation.CenterOwner };
		WindowStyling.Apply(w);
		TextBox tb = new TextBox { IsReadOnly = true, Text = text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine), FontFamily = new FontFamily("Consolas"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(10), Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xE0, 0xC8)) };
		Button copy = new Button { Content = "Copy", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
		copy.Click += (_, _) => TrySetClipboardText(tb.Text);
		Button close = new Button { Content = "Close", Padding = new Thickness(12, 3, 12, 3), IsCancel = true };
		close.Click += (_, _) => w.Close();
		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 0, 10, 10) };
		bar.Children.Add(copy);
		bar.Children.Add(close);
		DockPanel dp = new DockPanel();
		DockPanel.SetDock(bar, Dock.Bottom);
		dp.Children.Add(bar);
		dp.Children.Add(tb);
		w.Content = dp;
		w.Show();
	}

	// ------------------------------------------------------------------ Inspector panel (the selected cz-* marker)

	/// <summary>From RebuildKitPanel: true = the stage panel owns the kit foldout now.</summary>
	private bool BuildStagePanel(bool force)
	{
		if (_inspectorUnity == null || _stage == null)
		{
			return false;
		}
		Spawner? s = _document.Selected;
		if (s == null || !MenuStage.IsStageMarker(s) || _document.Selection.Count != 1)
		{
			if (_kitSig.StartsWith("stage:", StringComparison.Ordinal))
			{
				_stageRefresh = null;
			}
			return false;
		}
		string sig = "stage:" + s.SpawnerName + "#" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s) + "|" + s.ArtGroup + "|" + (_poses != null);
		if (!force && sig == _kitSig)
		{
			return true;
		}
		_kitSig = sig;
		StackPanel body = _inspectorUnity.KitFoldout.Body;
		body.Children.Clear();
		_inspectorUnity.KitFoldout.Visibility = Visibility.Visible;
		_stageRefresh = null;
		List<Action> refresh = new List<Action>();
		body.Children.Add(new TextBlock { Text = $"CUSTOMIZE stage ({_sceneKey})", FontWeight = FontWeights.SemiBold, Foreground = HierarchyPanel.PrimaryBrush, Margin = new Thickness(0, 0, 0, 4) });
		int li = MenuStage.LightIndex(s, out bool aim);
		if (s.SpawnerName.StartsWith("cz-model-", StringComparison.Ordinal))
		{
			BuildStageModelPanel(body, s, s.SpawnerName == MenuStage.Model0 ? 0 : 1, refresh);
		}
		else if (s.SpawnerName == MenuStage.CameraName)
		{
			BuildStageCameraPanel(body, s, refresh);
		}
		else if (li >= 0 && li < 3)
		{
			BuildStageLightPanel(body, li, aim, refresh);
		}
		// the lines (always)
		TextBox lines = new TextBox { IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 10, TextWrapping = TextWrapping.NoWrap, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 140, Margin = new Thickness(0, 8, 0, 0), Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xE0, 0xC8)) };
		body.Children.Add(new TextBlock { Text = "Layout lines (Stage > Save + export writes them)", Foreground = HierarchyPanel.SecondaryBrush, Margin = new Thickness(0, 8, 0, 0) });
		body.Children.Add(lines);
		refresh.Add(() =>
		{
			List<string>? l = _stage == null ? null : MenuStage.Lines(_stage, _document.Spawners, out string miss);
			string t = l == null ? "(markers missing)" : string.Join(Environment.NewLine, l);
			if (lines.Text != t)
			{
				lines.Text = t;
			}
		});
		_stageRefresh = () =>
		{
			_poseUi = true;
			try
			{
				foreach (Action a in refresh)
				{
					a();
				}
			}
			finally
			{
				_poseUi = false;
			}
		};
		_stageRefresh();
		return true;
	}

	private static TextBlock Lbl(string t) => new TextBlock { Text = t, Foreground = HierarchyPanel.SecondaryBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };

	private static Button Btn(string t, Action a, string tip = "")
	{
		Button b = new Button { Content = t, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 3, 6, 0) };
		if (tip.Length > 0)
		{
			b.ToolTip = tip;
		}
		b.Click += (_, _) => a();
		return b;
	}

	private static WrapPanel Row(params UIElement[] kids)
	{
		WrapPanel p = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
		foreach (UIElement k in kids)
		{
			p.Children.Add(k);
		}
		return p;
	}

	/// <summary>A number box: Enter / focus loss applies; the tick refresh never overwrites it while it has the focus.</summary>
	private static TextBox NumBox(Func<float> get, Action<float> set, List<Action> refresh, string fmt = "0.00", double width = 64)
	{
		TextBox tb = new TextBox { Width = width, Margin = new Thickness(0, 0, 10, 0) };
		void Apply()
		{
			if (float.TryParse(tb.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) && MathF.Abs(v - get()) > 1e-4f)
			{
				set(v);
			}
			tb.Text = get().ToString(fmt, CultureInfo.InvariantCulture);
		}
		tb.KeyDown += (_, e) =>
		{
			if (e.Key == Key.Return)
			{
				Apply();
				e.Handled = true;
			}
		};
		tb.LostKeyboardFocus += (_, _) => Apply();
		refresh.Add(() =>
		{
			if (!tb.IsKeyboardFocused)
			{
				string t = get().ToString(fmt, CultureInfo.InvariantCulture);
				if (tb.Text != t)
				{
					tb.Text = t;
				}
			}
		});
		return tb;
	}

	private void BuildStageModelPanel(StackPanel body, Spawner m, int k, List<Action> refresh)
	{
		MenuStage.ModelParams mp = _stage!.Models[k];
		body.Children.Add(new TextBlock { Text = k == 0 ? "Front model: the faction the player edits (the scene's own side)." : "Back model: the other faction (click in game = switch faction).", TextWrapping = TextWrapping.Wrap, Foreground = HierarchyPanel.SecondaryBrush, Margin = new Thickness(0, 0, 0, 4) });
		ComboBox facCb = new ComboBox { Width = 110, Margin = new Thickness(0, 0, 10, 0), ItemsSource = new[] { "WLF", "Seraphites" }, SelectedIndex = mp.Fac };
		ComboBox sexCb = new ComboBox { Width = 90, ItemsSource = new[] { "male", "female" }, SelectedIndex = mp.Sex };
		facCb.SelectionChanged += (_, _) => { if (!_poseUi && facCb.SelectedIndex >= 0) { ApplyStageLook(k, facCb.SelectedIndex, mp.Sex); } };
		sexCb.SelectionChanged += (_, _) => { if (!_poseUi && sexCb.SelectedIndex >= 0) { ApplyStageLook(k, mp.Fac, sexCb.SelectedIndex); } };
		body.Children.Add(Row(Lbl("Faction"), facCb, Lbl("Body"), sexCb));
		TextBlock art = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
		refresh.Add(() =>
		{
			bool shown = _viewport != null && _viewport.HasArtMesh(m);
			art.Text = (_viewport != null && _viewport.IsPosed(m)) ? $"{m.ArtGroup}: baked body ({(mp.Clip.Length > 0 ? "posed" : "bind pose")})" : shown ? $"{m.ArtGroup}: game art (bind pose)" : $"{m.ArtGroup}: art not loaded yet / not found - the 1.75 m stick figure stands in";
			art.Foreground = shown ? HierarchyPanel.SecondaryBrush : StageWarn;
		});
		body.Children.Add(art);
		body.Children.Add(Row(Lbl("Yaw"), NumBox(() => MenuStage.YawPitch(m.EffectiveRotationQuaternion).Yaw, v => StageSetYaw(m, v), refresh, "0.00"),
			Btn("Face the camera", () => { Spawner? c = StageFind(MenuStage.CameraName); if (c != null) { StageSetYaw(m, MenuStage.YawToward(m.Position, c.Position)); } })));
		body.Children.Add(Row(Btn("Snap to ground", () => SnapMarkers(new List<Spawner> { m }, "stage model")), Btn("Camera looks at it", () => CameraLookAt(m.Position + new Vector3(0f, 1.2f, 0f)))));
		BuildPosePanel(body, m, k, refresh);
	}

	private void BuildPosePanel(StackPanel body, Spawner m, int k, List<Action> refresh)
	{
		MenuStage.ModelParams mp = _stage!.Models[k];
		body.Children.Add(new TextBlock { Text = "Pose", FontWeight = FontWeights.SemiBold, Foreground = HierarchyPanel.PrimaryBrush, Margin = new Thickness(0, 10, 0, 2) });
		if (_poses == null)
		{
			body.Children.Add(new TextBlock { Text = "Pose browser data not found: " + _posesError + "\n(Settings StagePosesDir = " + _settings.StagePosesDir + ")", TextWrapping = TextWrapping.Wrap, Foreground = StageWarn });
			body.Children.Add(Row(Btn("Reload poses", () => { LoadPoses(); RebuildKitPanel(true); })));
			return;
		}
		if (_poses.GetSkin(m.ArtGroup ?? "") == null)
		{
			body.Children.Add(new TextBlock { Text = $"No baked body for {m.ArtGroup} (looks/{m.ArtGroup}.skin): poses cannot be shown on it.", TextWrapping = TextWrapping.Wrap, Foreground = StageWarn });
		}
		TextBox filter = new TextBox { Width = 170, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Filter the clip names (space = AND)" };
		CheckBox menuOnly = new CheckBox { Content = "menu-loaded only", Foreground = HierarchyPanel.PrimaryBrush, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Only clips whose pack is loaded in the menu world (the others may not play in game)" };
		CheckBox loopOnly = new CheckBox { Content = "loops only", IsChecked = true, Margin = new Thickness(8, 0, 0, 0), Foreground = HierarchyPanel.PrimaryBrush, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Only looping clips (the stage holds a clip for as long as the page is open: a one-shot ends in its last frame)" };
		body.Children.Add(Row(Lbl("Filter"), filter, menuOnly, loopOnly));
		ListBox list = new ListBox { Height = 210, Margin = new Thickness(0, 4, 0, 0), Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Foreground = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)), FontSize = 11 };
		VirtualizingPanel.SetIsVirtualizing(list, true);
		TextBlock count = new TextBlock { Foreground = HierarchyPanel.SecondaryBrush, FontSize = 11 };
		bool filling = false;
		void Fill()
		{
			filling = true;
			try
			{
				string[] terms = filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
				List<StagePoses.ClipInfo> clips = _poses.Clips.Where(c => c.Sex == mp.Sex && (menuOnly.IsChecked != true || c.MenuLoaded) && (loopOnly.IsChecked != true || c.Loop || c.Clip.EndsWith("-loop", StringComparison.OrdinalIgnoreCase) || c.Clip == mp.Clip) && terms.All(t => c.Clip.Contains(t, StringComparison.OrdinalIgnoreCase) || c.Pack.Contains(t, StringComparison.OrdinalIgnoreCase)))
					.OrderBy(c => c.MenuLoaded ? 0 : 1).ThenBy(c => c.Clip, StringComparer.OrdinalIgnoreCase).ToList();
				list.Items.Clear();
				ListBoxItem? sel = null;
				foreach (StagePoses.ClipInfo c in clips)
				{
					ListBoxItem it = new ListBoxItem
					{
						Content = $"{c.Clip}   {(c.MenuLoaded ? "menu: loaded" : "menu: " + (c.Menu.Length > 0 ? c.Menu : "?") + " - may not play in game")}",
						Tag = c.Clip,
						ToolTip = $"{c.Clip}\npack {c.Pack}\n{c.Frames} frames @ {c.Fps:0.#} fps{(c.Loop ? ", loop" : "")}\nmenu: {c.Menu}",
						Foreground = c.MenuLoaded ? new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)) : StageWarn
					};
					list.Items.Add(it);
					if (c.Clip == mp.Clip)
					{
						sel = it;
					}
				}
				list.SelectedItem = sel;
				sel?.BringIntoView();
				count.Text = $"{clips.Count} of {_poses.Clips.Count(c => c.Sex == mp.Sex)} {(mp.Sex == 1 ? "female" : "male")} clips";
			}
			finally
			{
				filling = false;
			}
		}
		filter.TextChanged += (_, _) => Fill();
		menuOnly.Click += (_, _) => Fill();
		loopOnly.Click += (_, _) => Fill();
		list.SelectionChanged += (_, _) =>
		{
			if (!filling && list.SelectedItem is ListBoxItem it)
			{
				SetStagePose(k, (string)it.Tag);
			}
		};
		body.Children.Add(list);
		body.Children.Add(count);
		Fill();
		TextBlock info = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) };
		Button play = new Button { Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 3, 6, 0) };
		play.Click += (_, _) => { mp.Playing = !mp.Playing; _stageRefresh?.Invoke(); };
		Button none = Btn("No pose", () => { SetStagePose(k, ""); list.SelectedItem = null; }, "The model stands in its bind pose; no fpose line is exported for it");
		Slider scrub = new Slider { Minimum = 0, Maximum = 1, Width = 220, Margin = new Thickness(0, 4, 8, 0), IsMoveToPointEnabled = true };
		TextBlock fr = new TextBlock { Foreground = HierarchyPanel.SecondaryBrush, VerticalAlignment = VerticalAlignment.Center, MinWidth = 70 };
		scrub.ValueChanged += (_, _) =>
		{
			if (_poseUi)
			{
				return;
			}
			mp.Playing = false;
			mp.Frame = (float)scrub.Value;
		};
		Slider speed = new Slider { Minimum = 0.05, Maximum = 2, Width = 140, Value = mp.Speed, Margin = new Thickness(0, 4, 8, 0) };
		TextBlock spT = new TextBlock { Foreground = HierarchyPanel.SecondaryBrush, VerticalAlignment = VerticalAlignment.Center };
		speed.ValueChanged += (_, _) =>
		{
			if (!_poseUi)
			{
				mp.Speed = (float)speed.Value;
			}
		};
		body.Children.Add(Row(play, none));
		body.Children.Add(Row(Lbl("Frame"), scrub, fr));
		body.Children.Add(Row(Lbl("Speed"), speed, spT));
		body.Children.Add(info);
		refresh.Add(() =>
		{
			StagePoses.ClipInfo? ci = mp.Clip.Length > 0 ? _poses.FindClip(mp.Sex, mp.Clip) : null;
			StagePoses.Anim? an = mp.Clip.Length > 0 ? _poses.GetAnim(mp.Sex, mp.Clip) : null;
			play.Content = mp.Playing ? "Pause" : "Play";
			play.IsEnabled = scrub.IsEnabled = an != null;
			int frames = an?.Frames ?? 1;
			scrub.Maximum = Math.Max(1, frames - 1);
			if (!scrub.IsMouseCaptureWithin)
			{
				scrub.Value = Math.Clamp(mp.Frame, 0, scrub.Maximum);
			}
			fr.Text = an != null ? $"{(int)mp.Frame} / {frames - 1}" : "-";
			if (!speed.IsMouseCaptureWithin)
			{
				speed.Value = mp.Speed;
			}
			spT.Text = $"x{mp.Speed:0.00}";
			if (mp.Clip.Length == 0)
			{
				info.Text = "No pose: bind pose, nothing exported for this model.";
				info.Foreground = HierarchyPanel.SecondaryBrush;
			}
			else if (an == null)
			{
				info.Text = $"{mp.Clip}: the clip file could not be read (see the log).";
				info.Foreground = StageWarn;
			}
			else
			{
				bool loaded = ci?.MenuLoaded == true;
				info.Text = $"{mp.Clip}: {an.Frames} frames @ {an.Fps:0.#} fps{(an.Loop ? ", loop" : "")}, pack {ci?.Pack}. Export line: spose {_stage!.Scene} {k} {mp.Clip}" + (loaded ? "" : "\nmenu: " + (ci?.Menu ?? "?") + " - its pack may not be loaded in the menu: it may not play in game (the game then falls back to its own pick).");
				info.Foreground = loaded ? HierarchyPanel.SecondaryBrush : StageWarn;
			}
		});
	}

	private void BuildStageCameraPanel(StackPanel body, Spawner c, List<Action> refresh)
	{
		body.Children.Add(new TextBlock { Text = "Stage camera: +Z of the marker is the view (no roll). E rotates it; Ctrl+Shift+F = this editor view.", TextWrapping = TextWrapping.Wrap, Foreground = HierarchyPanel.SecondaryBrush, Margin = new Thickness(0, 0, 0, 4) });
		body.Children.Add(Row(Lbl("Yaw"), NumBox(() => MenuStage.YawPitch(c.EffectiveRotationQuaternion).Yaw, v => StageSetXf(c, c.Position, MenuStage.FromYawPitch(v, MenuStage.YawPitch(c.EffectiveRotationQuaternion).Pitch)), refresh),
			Lbl("Pitch (down +)"), NumBox(() => MenuStage.YawPitch(c.EffectiveRotationQuaternion).Pitch, v => StageSetXf(c, c.Position, MenuStage.FromYawPitch(MenuStage.YawPitch(c.EffectiveRotationQuaternion).Yaw, v)), refresh)));
		TextBlock vf = new TextBlock { Foreground = HierarchyPanel.SecondaryBrush, VerticalAlignment = VerticalAlignment.Center };
		body.Children.Add(Row(Lbl("FOV"), NumBox(() => _stage!.Fov, v => { _stage!.Fov = Math.Clamp(v, 5f, 120f); MarkStageDirty(); }, refresh, "0.0"), vf));
		refresh.Add(() => vf.Text = _settings.StageFovVertical ? "(vertical)" : $"(16:9 horizontal = {MenuStage.GameVerticalFov(_stage!.Fov, false):0.0} vertical)");
		body.Children.Add(Row(Btn("Preview (P)", ToggleStagePreview), Btn("= this view", AlignStageCameraWithView), Btn("Editor view here", EditorViewAtStageCamera)));
		body.Children.Add(Row(Btn("Look at front model", () => { Spawner? m = StageModel(0); if (m != null) { CameraLookAt(m.Position + new Vector3(0f, 1.2f, 0f)); } }),
			Btn("Models face it", ModelsFaceCamera)));
	}

	private void BuildStageLightPanel(StackPanel body, int i, bool aimSelected, List<Action> refresh)
	{
		MenuStage.LightParams l = _stage!.Lights[i];
		body.Children.Add(new TextBlock { Text = $"{LightLabel[i]} (photo-mode spot {i}): move the light and its aim point (cz-light-{i}-aim). The cone shows its angle.", TextWrapping = TextWrapping.Wrap, Foreground = HierarchyPanel.SecondaryBrush, Margin = new Thickness(0, 0, 0, 4) });
		Border sw = new Border { Width = 46, Height = 18, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Margin = new Thickness(0, 4, 8, 0) };
		refresh.Add(() => sw.Background = new SolidColorBrush(Color.FromRgb((byte)(l.R * 255), (byte)(l.G * 255), (byte)(l.B * 255))));
		body.Children.Add(Row(Lbl("Colour"), sw));
		Slider Sl(string name, double min, double max, Func<float> get, Action<float> set, string fmt)
		{
			Slider s = new Slider { Minimum = min, Maximum = max, Width = 170, Value = get(), Margin = new Thickness(0, 4, 8, 0) };
			TextBlock t = new TextBlock { Foreground = HierarchyPanel.SecondaryBrush, VerticalAlignment = VerticalAlignment.Center, MinWidth = 44 };
			s.ValueChanged += (_, _) =>
			{
				if (_poseUi)
				{
					return;
				}
				set((float)s.Value);
				MarkStageDirty();
			};
			refresh.Add(() =>
			{
				if (!s.IsMouseCaptureWithin)
				{
					s.Value = get();
				}
				t.Text = get().ToString(fmt, CultureInfo.InvariantCulture);
			});
			TextBlock n = Lbl(name);
			n.MinWidth = 64;
			body.Children.Add(Row(n, s, t));
			return s;
		}
		Sl("Red", 0, 1, () => l.R, v => l.R = v, "0.00");
		Sl("Green", 0, 1, () => l.G, v => l.G = v, "0.00");
		Sl("Blue", 0, 1, () => l.B, v => l.B = v, "0.00");
		Sl("Intensity", 0, 30, () => l.Intensity, v => l.Intensity = v, "0.0");
		Sl("Cone", 5, 120, () => l.Cone, v => l.Cone = v, "0.0");
		CheckBox sh = new CheckBox { Content = "Casts shadows", IsChecked = l.Shadow, Foreground = HierarchyPanel.PrimaryBrush, Margin = new Thickness(0, 4, 0, 0) };
		sh.Click += (_, _) => { l.Shadow = sh.IsChecked == true; MarkStageDirty(); };
		body.Children.Add(sh);
		Spawner? lightM = StageFind(MenuStage.LightName(i)), aimM = StageFind(MenuStage.AimName(i));
		void AimAt(Vector3 p)
		{
			if (aimM != null)
			{
				StageSetXf(aimM, p, null);
			}
		}
		body.Children.Add(Row(Btn("Aim at front chest", () => { Spawner? m = StageModel(0); if (m != null) { AimAt(m.Position + new Vector3(0f, 1.25f, 0f)); } }),
			Btn("Aim at back chest", () => { Spawner? m = StageModel(1); if (m != null) { AimAt(m.Position + new Vector3(0f, 1.25f, 0f)); } })));
		body.Children.Add(Row(Btn(aimSelected ? "Select the light" : "Select its aim point", () => { Spawner? t = aimSelected ? lightM : aimM; if (t != null) { _document.Select(t); } }),
			Btn("Off (intensity 0)", () => { l.Intensity = 0f; MarkStageDirty(); _stageRefresh?.Invoke(); })));
	}
}
