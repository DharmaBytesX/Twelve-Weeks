using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>Map menu : item palette with click-to-place, snap to surface, per-kind visibility, rule rings, map check + editor_apply.
/// Pure logic lives in Core/MapKit.cs; drawing in Unity/MapKitUi.cs.</summary>
public partial class MainWindow
{
	private MapKitOverlay? _kit;
	private MapKit.PaletteItem? _armed;
	private string[]? _armedArts;
	private string _armedLabel = "";
	private float? _armedYaw;      // Q / E / R while a palette entry is armed turn the marker before it is placed (null = face the camera)

	/// <summary>Armed placement: Q / E turn the next marker -/+ 15 degrees (Shift = 5), R +15; the yaw sticks for the following clicks.</summary>
	private bool TryTurnArmed(Key key)
	{
		if (_armed == null || _viewport == null)
		{
			return false;
		}
		float step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 5f : 15f;
		TurnArmedBy(key == Key.Q ? -step : step);
		return true;
	}

	/// <summary>Turn the armed marker by deg degrees (starts from the facing it has now: toward the camera until the first turn); the ghost and the banner follow.</summary>
	private void TurnArmedBy(float deg)
	{
		if (_armed == null || _viewport == null)
		{
			return;
		}
		float cur = _armedYaw ?? GhostFacing();
		_armedYaw = cur + deg * MathF.PI / 180f;
		RefreshGhost();
		BannerUpdate();
	}

	private Vector3? _ghostAt;
	private long _ghostTick;

	private float GhostFacing()
	{
		var cam = _viewport!.Camera.Position;
		Vector3 at = _ghostAt ?? new Vector3(cam.X, cam.Y, cam.Z);
		return MathF.Atan2(cam.X - at.X, cam.Z - at.Z);
	}

	private static SpotKind KindOfPalette(MapKit.PaletteItem item) => item switch
	{
		MapKit.PaletteItem.IntroTeam0 => SpotKind.Intro0,
		MapKit.PaletteItem.IntroTeam1 => SpotKind.Intro1,
		MapKit.PaletteItem.SupplyBox => SpotKind.Box,
		MapKit.PaletteItem.LockboxTeam0 => SpotKind.Lockbox0,
		MapKit.PaletteItem.LockboxTeam1 => SpotKind.Lockbox1,
		MapKit.PaletteItem.Respawn => SpotKind.Respawn,
		MapKit.PaletteItem.Satchel => SpotKind.Satchel,
		MapKit.PaletteItem.Medkit => SpotKind.Medkit,
		_ => SpotKind.ItemSpot
	};

	/// <summary>Mouse moved while a marker is armed: the surface under the cursor (collision first, render ray as the fallback), throttled.</summary>
	private void UpdateGhost(Point p)
	{
		if (_armed == null || _viewport == null)
		{
			return;
		}
		long now = Environment.TickCount64;
		if (now - _ghostTick < 40)
		{
			return;
		}
		_ghostTick = now;
		try
		{
			var (sx, sy) = _viewport.CursorSurface;
			var hit = _viewport.PlacementPick(sx, sy, out bool pending);
			if (hit.HasValue)
			{
				_ghostAt = hit.Value.P;
			}
			if (hit.HasValue ? hit.Value.Kind != _ghostKind : pending != _ghostPending || now - _ghostLog > 2000)
			{
				_ghostKind = hit?.Kind ?? "";
				_ghostPending = pending;
				_ghostLog = now;
				Log.Info(hit.HasValue ? $"Place ray: cursor ({sx}, {sy}) wpf ({p.X:0}, {p.Y:0}) origin {Fmt(hit.Value.O)} dir {Fmt(hit.Value.D)} -> {hit.Value.Kind} at {hit.Value.T:0.##} m = {Fmt(hit.Value.P)}" : $"Place ray: cursor ({sx}, {sy}) wpf ({p.X:0}, {p.Y:0}) -> {(pending ? "surface index rebuilding, ghost kept" : "no surface")}");
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Ghost pick failed: " + ex.Message);
			return;
		}
		RefreshGhost();
	}

	private string _ghostKind = "";
	private bool _ghostPending;
	private long _ghostLog;

	private static string Fmt(Vector3 v) => $"({v.X:0.00}, {v.Y:0.00}, {v.Z:0.00})";

	private void RefreshGhost()
	{
		if (_kit == null || _armed == null || !_ghostAt.HasValue)
		{
			return;
		}
		_kit.Ghost = (_ghostAt.Value, _armedYaw ?? GhostFacing(), KindOfPalette(_armed.Value), _armedLabel);
		_overlay?.Surface.Invalidate();
	}

	private static readonly SpotKind[] YawRingKinds = { SpotKind.Intro0, SpotKind.Intro1, SpotKind.Respawn, SpotKind.Box, SpotKind.Satchel, SpotKind.Medkit, SpotKind.ItemSpot, SpotKind.Lockbox0, SpotKind.Lockbox1, SpotKind.LootSpot };

	private static bool YawRingFor(Spawner s) => YawRingKinds.Contains(MapKit.Classify(s));

	private Spawner? _yawDrag;
	private float _yawStart, _yawPointerStart;
	private List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)>? _yawUndo;

	private bool RingPointer(Point p, Spawner s, out float angle, out float dist)
	{
		angle = 0;
		dist = 0;
		if (_viewport == null)
		{
			return false;
		}
		var (o, d) = _viewport.RayFromSurface((int)p.X, (int)p.Y);
		float planeY = s.Position.Y + 0.05f;
		if (MathF.Abs(d.Y) < 1e-4f)
		{
			return false;
		}
		float t = (planeY - o.Y) / d.Y;
		if (t < 0)
		{
			return false;
		}
		Vector3 h = o + d * t;
		angle = MathF.Atan2(h.X - s.Position.X, h.Z - s.Position.Z);
		dist = MathF.Sqrt((h.X - s.Position.X) * (h.X - s.Position.X) + (h.Z - s.Position.Z) * (h.Z - s.Position.Z));
		return true;
	}

	/// <summary>Press on the yaw ring of the single selected marker (not while placing): the drag turns it right away, no tool switch.</summary>
	private bool TryBeginYawDrag(Point p)
	{
		if (_armed != null || _viewport == null || _document.Selection.Count != 1 || _document.Selected is not Spawner s || !YawRingFor(s))
		{
			return false;
		}
		if (!RingPointer(p, s, out float ang, out float dist))
		{
			return false;
		}
		// the ring band (1.1 m +- 3 % of the camera distance) covered the move arrows, so a move drag turned the marker. Only the yellow knob (14 px) starts a turn now.
		float yaw0 = MapKit.YawOf(s.EffectiveRotationQuaternion);
		Vector3 knob = s.Position + new Vector3(0, 0.05f, 0) + new Vector3(MathF.Sin(yaw0), 0, MathF.Cos(yaw0)) * MapKitOverlay.YawRingRadius;
		if (!_viewport.WorldToView(knob, out Point kp) || (kp - p).Length > 14)
		{
			return false;
		}
		_yawDrag = s;
		_yawStart = MapKit.YawOf(s.EffectiveRotationQuaternion);
		_yawPointerStart = ang;
		_yawUndo = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> { (s, s.Position, s.RotationEuler, s.Scale, s.SourceRotationQuaternion) };
		return true;
	}

	private void YawDragMove(Point p)
	{
		if (_yawDrag == null || !RingPointer(p, _yawDrag, out float ang, out _))
		{
			return;
		}
		float yaw = _yawStart + (ang - _yawPointerStart);
		if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
		{
			float step = 15f * MathF.PI / 180f;
			yaw = MathF.Round(yaw / step) * step;
		}
		Quaternion q = MapKit.YawQuat(yaw);
		_yawDrag.RotationEuler = EulerMath.QuaternionToEulerDegrees(q);
		_yawDrag.SourceRotationQuaternion = q;
		_document.NotifyChanged(_yawDrag);
		_overlay?.Surface.Invalidate();
	}

	private void YawDragEnd()
	{
		if (_yawDrag != null && _yawUndo != null)
		{
			_document.RecordTransformEdits(_yawUndo);
		}
		_yawDrag = null;
		_yawUndo = null;
	}

	// ------------------------------------------------------------------ Place toolbar 

	private readonly Dictionary<MapKit.PaletteItem, List<Button>> _placeBtns = new Dictionary<MapKit.PaletteItem, List<Button>>();

	private Border BuildPlaceToolbar()
	{
		StackPanel sp = new StackPanel { Orientation = Orientation.Horizontal };
		sp.Children.Add(new TextBlock { Text = "Place", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0), Foreground = HierarchyPanel.FaintBrush });
		void Add(MapKit.PaletteItem item, string text, string label, string tip)
		{
			Button b = ToolBtn("", text, tip + " (click: arm, click again or Esc: off)", () =>
			{
				if (_armed == item && _armedLabel == label)
				{
					Disarm();
				}
				else
				{
					ArmPlacement(item, label);
				}
			});
			if (!_placeBtns.TryGetValue(item, out List<Button>? l))
			{
				_placeBtns[item] = l = new List<Button>();
			}
			b.Tag = label;
			l.Add(b);
			sp.Children.Add(b);
		}
		Add(MapKit.PaletteItem.IntroTeam0, "Intro A", "intro spawn team 0", "Intro spawn, team 0");
		Add(MapKit.PaletteItem.IntroTeam1, "Intro B", "intro spawn team 1", "Intro spawn, team 1");
		Add(MapKit.PaletteItem.Respawn, "Respawn", "respawn", "Respawn");
		sp.Children.Add(Sep());
		Add(MapKit.PaletteItem.SupplyBox, "Supply box", "supply box", "Supply box (No Return crate)");
		Add(MapKit.PaletteItem.LockboxTeam0, "Safe A", "interrogation safe team 0", "Interrogation safe, team 0 (max 3)");
		Add(MapKit.PaletteItem.LockboxTeam1, "Safe B", "interrogation safe team 1", "Interrogation safe, team 1 (max 3)");
		sp.Children.Add(Sep());
		Add(MapKit.PaletteItem.Satchel, "Satchel", "supply satchel", "Supply satchel");
		Add(MapKit.PaletteItem.Medkit, "Health kit", "health kit", "Health kit");
		Add(MapKit.PaletteItem.LootSpot, "Loot", "loot spot (unique)", "Loot spot, unique");
		Add(MapKit.PaletteItem.ItemSpawner, "Item spot", "item spawner", "Item spawner");
		sp.Children.Add(new TextBlock { Text = "   wheel / Q / E / R turn it (Shift = fine), click places, Esc ends", VerticalAlignment = VerticalAlignment.Center, Foreground = HierarchyPanel.FaintBrush });
		return new Border
		{
			Child = sp,
			Background = (TryFindResource("Brush.SurfaceRaised") as Brush) ?? new SolidColorBrush(Color.FromRgb(0x2D, 0x2D, 0x30)),
			BorderBrush = new SolidColorBrush(Color.FromRgb(0x3F, 0x3F, 0x46)),
			BorderThickness = new Thickness(0, 0, 0, 1),
			Padding = new Thickness(3, 2, 3, 2)
		};
	}

	private void UpdatePlaceToolbar()
	{
		foreach (var (item, list) in _placeBtns)
		{
			foreach (Button b in list)
			{
				string? lbl = _placeLabels.TryGetValue(b, out string? pl) ? pl : null;
				SetActive(b, _armed == item && lbl == _armedLabel);
			}
		}
		SetActive(_vehRowBtn, _armed == MapKit.PaletteItem.Vehicle);   // Place panel vehicle row
		if (_placeHint != null)
		{
			_placeHint.Visibility = _armed != null ? Visibility.Visible : Visibility.Collapsed;
		}
	}
	private MapCheckWindow? _checkWin;
	private readonly HashSet<string> _surfaceLoaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<MenuItem, string> _menuText = new Dictionary<MenuItem, string>();

	/// <summary>Every checkable item of the Map menu: stays open on click, and its header carries a visible check mark (the dark theme's own check glyph is not drawn).</summary>
	private void StyleChecks(MenuItem root)
	{
		foreach (MenuItem mi in root.Items.OfType<MenuItem>())
		{
			if (mi.IsCheckable)
			{
				_menuText[mi] = (mi.Header as string) ?? "";
				mi.StaysOpenOnClick = true;
				MenuItem it = mi;
				void Upd(object? _, RoutedEventArgs __) => it.Header = _menuText[it];   // the light drop-down row template draws the check itself
				mi.Checked += Upd;
				mi.Unchecked += Upd;
				Upd(null, null!);
			}
			StyleChecks(mi);
		}
	}

	private void AttachMapKit()
	{
		if (_viewport == null || _overlay == null || _kit != null)
		{
			return;
		}
		_kit = new MapKitOverlay(_viewport, _document);
		_kit.YawRingFilter = YawRingFor;
		_overlay.Surface.Kit = _kit;
		_document.SelectionChanged += _ => _overlay?.Surface.Invalidate();
	}

	// ------------------------------------------------------------------ item spawner + loot slot editing (Inspector > Map kit)

	private Spawner? _editMaster;          // sub-mode "Edit item positions": this spawner's item markers are shown and movable
	private Spawner? _crateBox;            // sub-mode "Edit loot slots": the opened crate of this box
	private List<Spawner> _crateSlots = new List<Spawner>();
	private readonly Dictionary<Spawner, (Vector3 P, Quaternion Q)> _spotPose = new Dictionary<Spawner, (Vector3, Quaternion)>();
	private bool _visPending;
	private int _slotPreview = -1;          // -1 = a different item per slot, else an index into MapKit.Catalog
	private string _kitSig = "";

	private void AttachKitPanel()
	{
		MapKit.WallRay = _viewport == null ? null : _viewport.SurfaceRay;
		MapKit.LoadPrefabs(Path.Combine(AppPaths.ResourcesDirectory, "prefabs.json"));
		MapKit.LoadCatalog(Path.Combine(AppPaths.ResourcesDirectory, "spot-items.json"));
		string? repo = FindApplyRepo();
		if (repo != null)
		{
			MapKit.LoadSlots(Path.Combine(repo, "tools", "maps", "data", "crate-slots.json"));
		}
		_document.SelectionChanged += _ => { RefreshSpotVisibility(); RebuildKitPanel(false); };
		_document.SpawnerAdded += s => { if (MapKit.IsMaster(s)) { _spotPose[s] = (s.Position, s.EffectiveRotationQuaternion); } ScheduleSpotVisibility(); };
		_document.SceneReset += () => { _spotPose.Clear(); ScheduleSpotVisibility(); };
		_document.SpawnerChanged += FollowSpawner;
		_document.SpawnerChanged += ClampSlotSpawner;
	}

	private void ScheduleSpotVisibility()
	{
		if (_visPending)
		{
			return;
		}
		_visPending = true;
		Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() => { _visPending = false; RefreshSpotVisibility(); }));
	}

	/// <summary>Item markers are only shown while their spawner (or one of them) is selected, or while that spawner is in the item-position sub-mode.</summary>
	private void RefreshSpotVisibility()
	{
		if (_viewport == null)
		{
			return;
		}
		HashSet<int> shown = new HashSet<int>();
		if (_editMaster != null)
		{
			shown.Add(MapKit.MasterNumber(_editMaster.SpawnerName));
		}
		foreach (Spawner s in _document.Selection)
		{
			Spawner? m = MapKit.MasterOf(_document.Spawners, s);
			if (m != null)
			{
				shown.Add(MapKit.MasterNumber(m.SpawnerName));
			}
		}
		foreach (Spawner c in _document.Spawners.Where(x => x.SpawnerName.StartsWith("random-spot-", StringComparison.Ordinal)).ToList())
		{
			if (MapKit.TryChild(c.SpawnerName, out int n, out _, out _))
			{
				_viewport.SetSpawnerHidden(c, !shown.Contains(n));
			}
		}
	}

	/// <summary>An item spawner moved / turned: its item markers follow rigidly (their pose relative to it IS the stored offset).</summary>
	private void FollowSpawner(Spawner s)
	{
		if (!MapKit.IsMaster(s))
		{
			return;
		}
		Quaternion q = s.EffectiveRotationQuaternion;
		if (_spotPose.TryGetValue(s, out var o) && ((o.P - s.Position).LengthSquared() > 1E-10f || MathF.Abs(Quaternion.Dot(o.Q, q)) < 0.999999999f))
		{
			Quaternion dq = Quaternion.Normalize(q * Quaternion.Inverse(o.Q));
			foreach (Spawner c in MapKit.ChildrenOf(_document.Spawners, MapKit.MasterNumber(s.SpawnerName)))
			{
				Quaternion nq = Quaternion.Normalize(dq * c.EffectiveRotationQuaternion);
				c.Position = s.Position + Vector3.Transform(c.Position - o.P, dq);
				c.RotationEuler = EulerMath.QuaternionToEulerDegrees(nq);
				c.SourceRotationQuaternion = nq;
				_document.NotifyChanged(c);
			}
		}
		_spotPose[s] = (s.Position, q);
	}

	private Spawner NewSpotItem(Spawner master, MapKit.ItemDef def, int weight = 1)
	{
		Spawner c = new Spawner
		{
			SpawnerName = MapKit.ChildName(MapKit.MasterNumber(master.SpawnerName), def.Id, weight),
			ProcessType = T2RProcessTypes.None,
			ArtGroup = def.Art,
			Position = master.Position,
			AutoSpawn = true
		};
		c.SourceRotationQuaternion = master.EffectiveRotationQuaternion;
		return c;
	}

	private void RebuildKitPanel(bool force)
	{
		if (_inspectorUnity == null)
		{
			return;
		}
		if (BuildStagePanel(force))
		{
			return;   // CUSTOMIZE stage marker selected (MainWindow.Stage.cs)
		}
		StackPanel body = _inspectorUnity.KitFoldout.Body;
		Spawner? prim = _document.Selected;
		Spawner? master = _crateBox != null ? null : prim != null ? MapKit.MasterOf(_document.Spawners, prim) : null;
		Spawner? box = _crateBox ?? (prim != null && MapKit.Classify(prim) == SpotKind.Box ? prim : null);
		string sig = _crateBox != null ? "crate" : master != null ? "m" + master.SpawnerName + _editMaster?.SpawnerName + MapKit.ChildrenOf(_document.Spawners, MapKit.MasterNumber(master.SpawnerName)).Count : box != null ? "box" + box.SpawnerName + "#" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(box) : "";   // per box: one shared "box" signature kept the first box's Edit button 
		if (!force && sig == _kitSig)
		{
			return;
		}
		_kitSig = sig;
		body.Children.Clear();
		_inspectorUnity.KitFoldout.Visibility = sig.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
		if (_crateBox != null)
		{
			BuildCratePanel(body);
		}
		else if (master != null)
		{
			BuildSpawnerPanel(body, master);
		}
		else if (box != null)
		{
			Button b = new Button { Content = "Edit loot slots (opened crate)", Padding = new Thickness(8, 3, 8, 3), ToolTip = "Shows the crate opened with its 12 loot slots; the layout is shared by every supply box" };
			Spawner bx = box;
			b.Click += (_, _) => EnterCrateEdit(bx);
			body.Children.Add(b);
			Button wb = new Button { Content = "Connect to closest wall (Shift+W)", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 4, 0, 0), ToolTip = "Back to the wall, front facing out, on the floor; checks the lid volume and the kneel zone" };
			wb.Click += (_, _) => ConnectBoxesToWall();
			body.Children.Add(wb);
		}
	}

	private void BuildSpawnerPanel(StackPanel body, Spawner master)
	{
		int num = MapKit.MasterNumber(master.SpawnerName);
		List<Spawner> kids = MapKit.ChildrenOf(_document.Spawners, num);
		bool loot = MapKit.Classify(master) == SpotKind.LootSpot;
		body.Children.Add(new TextBlock { Text = loot ? $"{master.SpawnerName}: loot spot, {kids.Count} item(s) in its pool (fill / respawn per room: tools/maps/data/<map>-itemspots.json; contact: loot_place.py check)" : $"{master.SpawnerName}: {kids.Count} item(s) can spawn here (one per spawn, 60 s respawn)", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4), Foreground = HierarchyPanel.SecondaryBrush });
		CheckBox lootCb = new CheckBox { Content = "Loot group (scarce scatter spot)", IsChecked = loot, Foreground = HierarchyPanel.PrimaryBrush, Margin = new Thickness(0, 0, 0, 2), ToolTip = "Loot spots are their own group (Map > Show > Loot spots); the import keeps their room / fill / respawn" };
		CheckBox sharedCb = new CheckBox { Content = "Shared: every player has their own copy", IsChecked = MapKit.IsLootShared(master), IsEnabled = loot, Foreground = HierarchyPanel.PrimaryBrush, Margin = new Thickness(16, 0, 0, 6), ToolTip = "Off = unique: the first player who takes it removes it for everyone until it respawns" };
		lootCb.Click += (_, _) => RenameMaster(master, lootCb.IsChecked == true, lootCb.IsChecked == true && sharedCb.IsChecked == true);
		sharedCb.Click += (_, _) => RenameMaster(master, true, sharedCb.IsChecked == true);
		body.Children.Add(lootCb);
		body.Children.Add(sharedCb);
		bool editing = ReferenceEquals(_editMaster, master);
		Button edit = new Button { Content = editing ? "Done editing item positions (Esc)" : "Edit item positions", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 0, 6), ToolTip = "Shows every ticked item's art at its own offset in the spawner; move / rotate each with the gizmo (Alt+click works)" };
		edit.Click += (_, _) =>
		{
			if (ReferenceEquals(_editMaster, master))
			{
				LeaveSubMode(true);
			}
			else
			{
				_editMaster = master;
				RefreshSpotVisibility();
				NoticeKit("Edit item positions: select an item marker and move / rotate it. Esc = done.");
				RebuildKitPanel(true);
			}
		};
		body.Children.Add(edit);
		for (int cat = 0; cat < MapKit.Cats.Count; cat++)
		{
			List<MapKit.ItemDef> defs = MapKit.Catalog.Where(d => d.Cat == cat).ToList();
			int ticked = defs.Count(d => kids.Any(k => MapKit.TryChild(k.SpawnerName, out _, out string? it, out _) && it == d.Id));
			Expander ex = new Expander { Header = $"{MapKit.Cats[cat]} ({ticked}/{defs.Count})", IsExpanded = ticked > 0, Foreground = HierarchyPanel.PrimaryBrush, Margin = new Thickness(0, 2, 0, 0) };
			StackPanel inner = new StackPanel { Margin = new Thickness(8, 2, 0, 2) };
			foreach (MapKit.ItemDef def in defs)
			{
				Spawner? existing = kids.FirstOrDefault(k => MapKit.TryChild(k.SpawnerName, out _, out string? it, out _) && it == def.Id);
				DockPanel row = new DockPanel();
				TextBox w = new TextBox { Width = 28, Text = existing != null && MapKit.TryChild(existing.SpawnerName, out _, out _, out int wt) ? wt.ToString() : "1", ToolTip = "Weight (1 = equal chance)", IsEnabled = existing != null, Margin = new Thickness(4, 0, 0, 0) };
				DockPanel.SetDock(w, Dock.Right);
				CheckBox cb = new CheckBox { Content = def.Label, IsChecked = existing != null, Foreground = HierarchyPanel.PrimaryBrush, VerticalContentAlignment = VerticalAlignment.Center };
				cb.Click += (_, _) => SetSpotItem(master, def, cb.IsChecked == true);
				w.LostFocus += (_, _) =>
				{
					Spawner? cur = MapKit.ChildrenOf(_document.Spawners, num).FirstOrDefault(k => MapKit.TryChild(k.SpawnerName, out _, out string? it, out _) && it == def.Id);
					if (cur != null && int.TryParse(w.Text, out int nw) && nw >= 1 && nw <= 99)
					{
						string nn = MapKit.ChildName(num, def.Id, nw);
						if (nn != cur.SpawnerName)
						{
							cur.SpawnerName = nn;
							_document.NotifyChanged(cur);
						}
					}
				};
				row.Children.Add(w);
				row.Children.Add(cb);
				inner.Children.Add(row);
			}
			ex.Content = inner;
			body.Children.Add(ex);
		}
	}

	/// <summary>Moves an item spawner in / out of the loot group or flips shared / unique: only the master's name changes (its items stay random-spot-N-i-...).</summary>
	private void RenameMaster(Spawner master, bool loot, bool shared)
	{
		string nn = MapKit.MasterName(MapKit.MasterNumber(master.SpawnerName), loot, shared);
		if (nn != master.SpawnerName)
		{
			master.SpawnerName = nn;
			_document.NotifyChanged(master);
			_viewport?.SetKindHidden(MapKit.Classify(master), false);
		}
		RebuildKitPanel(true);
	}

	private void SetSpotItem(Spawner master, MapKit.ItemDef def, bool on)
	{
		int num = MapKit.MasterNumber(master.SpawnerName);
		Spawner? existing = MapKit.ChildrenOf(_document.Spawners, num).FirstOrDefault(k => MapKit.TryChild(k.SpawnerName, out _, out string? it, out _) && it == def.Id);
		RunWithTicksSuspended(delegate
		{
			if (on && existing == null)
			{
				_document.AddSpawner(NewSpotItem(master, def));
			}
			else if (!on && existing != null)
			{
				_document.RemoveSpawner(existing);
			}
		});
		ScheduleSpotVisibility();
		RebuildKitPanel(true);
	}

	// ---- loot slots

	private bool _slotPreviewAll;

	/// <summary>Preview art of slot k: the normal mix; a picked melee item replaces the melee slot only, any other picked item replaces the selected item slot (else the first item slot) only; "ALL" shows it everywhere.</summary>
	private string SlotArt(int k, string[] arts)
	{
		if (_slotPreview < 0 || _slotPreview >= MapKit.Catalog.Count)
		{
			return arts[k];
		}
		MapKit.ItemDef d = MapKit.Catalog[_slotPreview];
		if (_slotPreviewAll)
		{
			return d.Art;
		}
		if (d.Cat >= 4)
		{
			return MapKit.SlotRole[k] == "melee" ? d.Art : arts[k];
		}
		int sel = _document.Selected != null ? MapKit.SlotIndexOf(_document.Selected) : -1;
		int target = sel >= 0 && MapKit.SlotRole[sel] != "melee" ? sel : Array.FindIndex(MapKit.SlotRole, r => r == "item");
		return k == target ? d.Art : arts[k];
	}

	private void RefreshSlotArts()
	{
		string[] arts = SlotPreviewArts();
		for (int k = 0; k < _crateSlots.Count; k++)
		{
			string a = SlotArt(k, arts);
			if (_crateSlots[k].ArtGroup != a)
			{
				_crateSlots[k].ArtGroup = a;
				_document.NotifyChanged(_crateSlots[k]);
			}
		}
	}

	private static string[] SlotPreviewArts()
	{
		string[] ids = { "ammo-rifle", "canister", "molotov", "health-kit", "rag", "ammo-pistol", "pipe-bomb", "binding", "ammo-shotgun", "alcohol", "health-small", "explosive" };
		string[] arts = new string[12];
		int n = 0;
		for (int k = 0; k < 12; k++)
		{
			arts[k] = MapKit.SlotRole[k] == "melee" ? (MapKit.Catalog.FirstOrDefault(d => d.Id == "baseball-bat")?.Art ?? "") : (MapKit.Catalog.FirstOrDefault(d => d.Id == ids[n++ % ids.Length])?.Art ?? "");
		}
		return arts;
	}

	private void EnterCrateEdit(Spawner box)
	{
		if (_viewport == null)
		{
			return;
		}
		LeaveSubMode(false);
		_crateBox = box;
		_crateEntryPos = box.Position;          // the crate pose at the start: every conversion slot world <-> crate-local uses THIS, not the live box values
		_crateEntryQ = box.EffectiveRotationQuaternion;
		_viewport.SetSpawnerHidden(box, true);
		if (!_viewport.ShowOpenCrate(box))
		{
			NoticeKit("The crate art could not be built (see the log): the slots are shown without it.");
		}
		string[] arts = SlotPreviewArts();
		_crateSlots = new List<Spawner>();
		Quaternion qb = box.EffectiveRotationQuaternion;
		for (int k = 0; k < 12; k++)
		{
			float[] v = MapKit.CrateSlots[k];
			Spawner s = new Spawner { SpawnerName = "__slot-" + (k + 1), ProcessType = T2RProcessTypes.None, ArtGroup = SlotArt(k, arts), AutoSpawn = true };
			s.Position = box.Position + Vector3.Transform(new Vector3(v[0], v[1], v[2]), qb);
			Quaternion q = Quaternion.Normalize(qb * MapKit.SlotQuat[k]);
			s.RotationEuler = EulerMath.QuaternionToEulerDegrees(q);
			s.SourceRotationQuaternion = q;
			_crateSlots.Add(s);
			_document.AddSpawner(s, recordUndo: false);
		}
		_document.Select(_crateSlots[0]);
		NoticeKit("Edit loot slots: 12 slots of the shared crate layout. Move / rotate with the gizmo, Done / Esc saves.");
		RebuildKitPanel(true);
	}

	private void BuildCratePanel(StackPanel body)
	{
		body.Children.Add(new TextBlock { Text = "Loot slots of the opened crate: ONE layout for every supply box (crate-local). Move / rotate the 12 slot markers; Done saves tools/maps/data/crate-slots.json and regenerates tools/ext/nrbox_slots.h.", TextWrapping = TextWrapping.Wrap, Foreground = HierarchyPanel.SecondaryBrush, Margin = new Thickness(0, 0, 0, 6) });
		ComboBox prev = new ComboBox { Margin = new Thickness(0, 0, 0, 6) };
		prev.Items.Add("Preview: a different item per slot");
		foreach (MapKit.ItemDef d in MapKit.Catalog)
		{
			prev.Items.Add("Preview: " + d.Label);
		}
		prev.SelectedIndex = _slotPreview + 1;
		prev.SelectionChanged += (_, _) =>
		{
			_slotPreview = prev.SelectedIndex - 1;
			RefreshSlotArts();
		};
		body.Children.Add(prev);
		CheckBox all = new CheckBox { Content = "ALL slots show this item (fit check; off = only the slot it would really use)", IsChecked = _slotPreviewAll, Foreground = HierarchyPanel.PrimaryBrush, Margin = new Thickness(0, 0, 0, 6) };
		all.Click += (_, _) =>
		{
			_slotPreviewAll = all.IsChecked == true;
			RefreshSlotArts();
		};
		body.Children.Add(all);
		body.Children.Add(new TextBlock { Text = "Slot role (green = item, orange = the melee slot, blue = spare). Spare slots are used only when the box has no melee weapon or more items than item slots.", TextWrapping = TextWrapping.Wrap, Foreground = HierarchyPanel.SecondaryBrush, Margin = new Thickness(0, 2, 0, 2) });
		ComboBox role = new ComboBox { ItemsSource = new[] { "item", "melee", "spare" }, Margin = new Thickness(0, 0, 0, 4) };
		bool roleBusy = false;
		void ShowRole()
		{
			int si = _document.Selected != null ? MapKit.SlotIndexOf(_document.Selected) : -1;
			roleBusy = true;
			role.IsEnabled = si >= 0;
			role.SelectedItem = si >= 0 ? MapKit.SlotRole[si] : null;
			roleBusy = false;
		}
		role.SelectionChanged += (_, _) =>
		{
			int si = _document.Selected != null ? MapKit.SlotIndexOf(_document.Selected) : -1;
			if (roleBusy || si < 0 || role.SelectedItem == null)
			{
				return;
			}
			string nr = (string)role.SelectedItem;
			if (nr == "melee")
			{
				for (int k = 0; k < 12; k++)
				{
					if (MapKit.SlotRole[k] == "melee" && k != si)
					{
						MapKit.SlotRole[k] = "item";      // exactly one melee slot
						_document.NotifyChanged(_crateSlots[k]);
					}
				}
			}
			MapKit.SlotRole[si] = nr;
			RefreshSlotArts();
		};
		_document.SelectionChanged += _ => { if (_crateBox != null) { ShowRole(); if (_slotPreview >= 0 && !_slotPreviewAll) { RefreshSlotArts(); } } };
		body.Children.Add(role);
		ComboBox mode = new ComboBox { ItemsSource = new[] { "Preview: all slots", "Preview: box WITH melee (melee + item slots)", "Preview: box WITHOUT melee (item + spare slots)" }, SelectedIndex = 0, Margin = new Thickness(0, 0, 0, 6) };
		mode.SelectionChanged += (_, _) =>
		{
			for (int k = 0; k < _crateSlots.Count; k++)
			{
				string r = MapKit.SlotRole[k];
				bool hide = mode.SelectedIndex == 1 ? r == "spare" : mode.SelectedIndex == 2 && r == "melee";
				_viewport?.SetSpawnerHidden(_crateSlots[k], hide);
			}
		};
		body.Children.Add(mode);
		ShowRole();
		body.Children.Add(new TextBlock { Text = "Extra rotation per item kind (degrees, applied after the slot's own rotation; stored in the layout file):", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 2), Foreground = HierarchyPanel.SecondaryBrush });
		StackPanel kr = new StackPanel { Orientation = Orientation.Horizontal };
		ComboBox kind = new ComboBox { Width = 90, ItemsSource = MapKit.SlotKinds, SelectedIndex = 0 };
		TextBox[] e = { new TextBox { Width = 40, Text = "0" }, new TextBox { Width = 40, Text = "0" }, new TextBox { Width = 40, Text = "0" } };
		void Show()
		{
			Quaternion q = MapKit.KindRot.TryGetValue((string)kind.SelectedItem, out Quaternion kq) ? kq : Quaternion.Identity;
			Vector3 d = EulerMath.QuaternionToEulerDegrees(q);
			e[0].Text = d.X.ToString("0.#"); e[1].Text = d.Y.ToString("0.#"); e[2].Text = d.Z.ToString("0.#");
		}
		kind.SelectionChanged += (_, _) => Show();
		Button set = new Button { Content = "Set", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(8, 0, 8, 0) };
		set.Click += (_, _) =>
		{
			if (float.TryParse(e[0].Text, out float x) && float.TryParse(e[1].Text, out float y) && float.TryParse(e[2].Text, out float z))
			{
				MapKit.KindRot[(string)kind.SelectedItem] = EulerMath.EulerDegreesToQuaternion(new Vector3(x, y, z));
			}
		};
		kr.Children.Add(kind);
		foreach (TextBox t in e)
		{
			kr.Children.Add(t);
		}
		kr.Children.Add(set);
		body.Children.Add(kr);
		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
		Button done = new Button { Content = "Done (save)", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
		done.Click += (_, _) => LeaveSubMode(true);
		Button cancel = new Button { Content = "Cancel", Padding = new Thickness(10, 3, 10, 3) };
		cancel.Click += (_, _) => LeaveSubMode(false);
		bar.Children.Add(done);
		bar.Children.Add(cancel);
		body.Children.Add(bar);
		Show();
	}

	private Vector3 _crateEntryPos;
	private Quaternion _crateEntryQ = Quaternion.Identity;
	private bool _slotClamping;

	private Vector3 SlotLocal(Spawner s) => Vector3.Transform(s.Position - _crateEntryPos, Quaternion.Inverse(_crateEntryQ));

	/// <summary>A slot marker that was moved / typed outside the crate's inner volume is put back inside (status note).</summary>
	private void ClampSlotSpawner(Spawner s)
	{
		int k = MapKit.SlotIndexOf(s);
		if (_crateBox == null || k < 0 || _slotClamping)
		{
			return;
		}
		Vector3 l = SlotLocal(s);
		Vector3 c = MapKit.ClampSlot(l, out bool clamped);
		if (!clamped)
		{
			return;
		}
		_slotClamping = true;
		try
		{
			s.Position = _crateEntryPos + Vector3.Transform(c, _crateEntryQ);
			_document.NotifyChanged(s);
			NoticeKit($"Slot {k + 1} was outside the crate (crate-local {l.X:0.00}, {l.Y:0.00}, {l.Z:0.00}): moved back inside.");
		}
		finally
		{
			_slotClamping = false;
		}
	}

	private void LeaveSubMode(bool save)
	{
		if (_editMaster != null)
		{
			_editMaster = null;
			RefreshSpotVisibility();
		}
		if (_crateBox != null && _viewport != null)
		{
			Spawner box = _crateBox;
			if (save)
			{
				for (int k = 0; k < _crateSlots.Count && k < 12; k++)       // refuse to save a slot outside the crate: select it and stay in the mode
				{
					Vector3 lc = SlotLocal(_crateSlots[k]);
					MapKit.ClampSlot(lc, out bool outside);
					if (outside)
					{
						_document.Select(_crateSlots[k]);
						NoticeKit($"Not saved: slot {k + 1} is outside the crate (crate-local {lc.X:0.00}, {lc.Y:0.00}, {lc.Z:0.00}). Move it back inside, then Done.");
						return;
					}
				}
				Quaternion inv = Quaternion.Inverse(_crateEntryQ);
				for (int k = 0; k < _crateSlots.Count && k < 12; k++)
				{
					Vector3 l = Vector3.Transform(_crateSlots[k].Position - _crateEntryPos, inv);
					MapKit.CrateSlots[k] = new[] { MathF.Round(l.X, 4), MathF.Round(l.Y, 4), MathF.Round(l.Z, 4) };
					Quaternion lq = Quaternion.Normalize(inv * _crateSlots[k].EffectiveRotationQuaternion);
					MapKit.SlotQuat[k] = lq.W < 0 ? new Quaternion(-lq.X, -lq.Y, -lq.Z, -lq.W) : lq;
				}
				SaveCrateSlots();
			}
			_crateBox = null;
			foreach (Spawner s in _crateSlots)
			{
				_document.RemoveSpawner(s, recordUndo: false);
			}
			_crateSlots.Clear();
			_viewport.HideOpenCrate();
			_viewport.SetSpawnerHidden(box, false);
			_document.Select(box);
		}
		RebuildKitPanel(true);
	}

	private void SaveCrateSlots()
	{
		string? repo = FindApplyRepo();
		if (repo == null)
		{
			NoticeKit("Loot slots NOT saved: no repo with tools/maps/editor_apply.py found (marker-art.json 'repo').");
			return;
		}
		try
		{
			MapKit.SaveSlots(Path.Combine(repo, "tools", "maps", "data", "crate-slots.json"));
			ProcessStartInfo psi = new ProcessStartInfo("python") { WorkingDirectory = repo, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
			psi.ArgumentList.Add("tools/maps/crate_slots.py");
			using Process? p = Process.Start(psi);
			p?.WaitForExit(15000);
			NoticeKit($"Loot slots saved: {repo}\\tools\\maps\\data\\crate-slots.json -> tools\\ext\\nrbox_slots.h (exit {p?.ExitCode}). Commit + build to use them.");
		}
		catch (Exception ex)
		{
			NoticeKit("Saving the loot slots failed: " + ex.Message);
		}
	}

	private void ConnectBoxesToWall()
	{
		ConnectToWall(_document.Selection.ToList());
	}

	/// <summary>Shift+W / Map menu / Shift+click while placing: supply boxes (full crate checks) and small pickup markers (kits, satchels, item spawners) go against the closest wall.</summary>
	private void ConnectToWall(List<Spawner> targets)
	{
		if (_viewport == null)
		{
			return;
		}
		List<Spawner> sel = new List<Spawner>();
		foreach (Spawner t in targets)
		{
			Spawner? m = MapKit.Classify(t) == SpotKind.SpotItem ? MapKit.MasterOf(_document.Spawners, t) : t;
			if (m != null && !sel.Contains(m) && MapKit.Classify(m) is SpotKind.Box or SpotKind.Lockbox0 or SpotKind.Lockbox1 or SpotKind.Medkit or SpotKind.Satchel or SpotKind.ItemSpot or SpotKind.LootSpot)
			{
				sel.Add(m);
			}
		}
		if (sel.Count == 0)
		{
			NoticeKit("Select supply boxes, kits, satchels or item spawners first.");
			return;
		}
		if (!_viewport.HasSurfaceData)
		{
			NoticeKit("No geometry loaded: open the map (geometry is imported with it) first.");
			return;
		}
		if (!_viewport.CollisionDataLoaded)
		{
			LoadCollisionSurfaces(false);
		}
		_viewport.PrepareSurfaceIndex();
		Log.Info("Connect to wall: " + _viewport.SurfaceIndexInfo);
		if (_viewport.SurfaceIndexBuilding)
		{
			NoticeKit("Surfaces are still loading (the surface index of this big map is being built): try again in a few seconds.");
			return;
		}
		List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> edits = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)>();
		List<string> notes = new List<string>();
		foreach (Spawner b in sel)
		{
			bool box = MapKit.Classify(b) is SpotKind.Box or SpotKind.Lockbox0 or SpotKind.Lockbox1;
			int rc0 = _viewport.RayColl, rr0 = _viewport.RayRender;
			MapKit.WallResult r = box
				? MapKit.WallProbe(b, _viewport.SurfaceRay, _viewport.SurfaceProbe)
				: MapKit.WallProbeSmall(b, MapKit.IsMaster(b) ? MapKit.ChildrenOf(_document.Spawners, MapKit.MasterNumber(b.SpawnerName)) : new List<Spawner>(), _viewport.SurfaceRay, _viewport.SurfaceProbe);
			Log.Info($"connect {b.SpawnerName} ({(box ? "box" : "pickup")}): {(r.Wall ? r.Debug : "no wall within 1.5 m")}; surface rays hit: collision {_viewport.RayColl - rc0}, render {_viewport.RayRender - rr0}");
			if (!r.Wall)
			{
				notes.Add($"{b.SpawnerName}: no wall within 1.5 m");
				continue;
			}
			if (b.Position == r.Pos && b.EffectiveRotationQuaternion == r.Rot)
			{
				notes.Add($"{b.SpawnerName}: already connected");
				continue;
			}
			edits.Add((b, b.Position, b.RotationEuler, b.Scale, b.SourceRotationQuaternion));
			b.Position = r.Pos;
			b.RotationEuler = EulerMath.QuaternionToEulerDegrees(r.Rot);
			b.SourceRotationQuaternion = r.Rot;
			_document.NotifyChanged(b);
			notes.Add($"{b.SpawnerName}: connected" + (box && r.LidBlocked ? ", LID BLOCKED" : "") + (box && r.KneelBlocked ? ", KNEEL ZONE BLOCKED" : ""));
		}
		if (edits.Count > 0)
		{
			_document.RecordTransformEdits(edits);
		}
		NoticeKit(string.Join("; ", notes.Take(4)) + (notes.Count > 4 ? $"; +{notes.Count - 4} more" : ""));
	}

	private int _collLoading;

	/// <summary>The click point on the COLLISION surface (the MP level collision); render geometry only where no collision exists (the notice says so). While the collision loads the click is refused.</summary>
	private bool ResolveClick(Point p, out Vector3 at, out bool coll)
	{
		at = default;
		coll = false;
		if (_viewport == null)
		{
			return false;
		}
		if (!_viewport.CollisionDataLoaded)
		{
			LoadCollisionSurfaces(false);
		}
		if (_collLoading > 0)
		{
			NoticeKit("Collision is still loading: click again in a moment (the click is not used on render geometry).");
			return false;
		}
		System.Diagnostics.Stopwatch swp = System.Diagnostics.Stopwatch.StartNew();
		Log.Info($"Alt+click / Place pick at ({p.X:0}, {p.Y:0}): collision loaded {_viewport.CollisionDataLoaded}, index building {_viewport.SurfaceIndexBuilding}");
		var (sx, sy) = _viewport.CursorSurface;
		var hit = _viewport.PlacementPick(sx, sy, out bool pending);
		Log.Info(hit.HasValue ? $"Click ray: cursor ({sx}, {sy}) wpf ({p.X:0}, {p.Y:0}) origin {Fmt(hit.Value.O)} dir {Fmt(hit.Value.D)} -> {hit.Value.Kind} at {hit.Value.T:0.##} m = {Fmt(hit.Value.P)} ({swp.ElapsedMilliseconds} ms)" : $"Click ray: cursor ({sx}, {sy}) -> {(pending ? "surface index rebuilding" : "no surface")}");
		if (pending)
		{
			NoticeKit("The surface index is still building (big map): click again in a moment.");
			return false;
		}
		if (hit.HasValue)
		{
			at = hit.Value.P;
			coll = hit.Value.Kind == "collision";
			if (!coll)
			{
				NoticeKit($"No collision here: used the {hit.Value.Kind}.");
			}
			return true;
		}
		NoticeKit("Nothing under the cursor to place on.");
		return false;
	}

	private bool _altTele;
	private Point _altTeleDown;

	/// <summary>Alt+click: the selection's primary lands on the clicked surface (render hit, refined by collision), the others keep their offsets and each re-snaps to its own surface.</summary>
	private void TeleportSelection(Point p, bool faceCamera)
	{
		Spawner? primary = _document.Selected ?? _document.Selection.FirstOrDefault();
		if (_viewport == null || primary == null)
		{
			return;
		}
		if (!ResolveClick(p, out Vector3 at, out bool coll))
		{
			return;
		}
		Vector3 d = at - primary.Position;
		var cam = _viewport.Camera.Position;
		List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> edits = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)>();
		foreach (Spawner s in _document.Selection.ToList())
		{
			Vector3 target = s.Position + d;
			if (!ReferenceEquals(s, primary))
			{
				float? sy = _viewport.SurfaceBelow(target.X, target.Y, target.Z, 0.3f, 60f, out _);
				if (sy.HasValue)
				{
					target.Y = sy.Value;
				}
			}
			edits.Add((s, s.Position, s.RotationEuler, s.Scale, s.SourceRotationQuaternion));
			s.Position = target;
			if (faceCamera)
			{
				Quaternion q = MapKit.YawQuat(MathF.Atan2(cam.X - target.X, cam.Z - target.Z));
				s.RotationEuler = EulerMath.QuaternionToEulerDegrees(q);
				s.SourceRotationQuaternion = q;
			}
			_document.NotifyChanged(s);
		}
		_document.RecordTransformEdits(edits);
		NoticeKit($"Moved {edits.Count} to {at.X:0.##}, {at.Y:0.##}, {at.Z:0.##} ({(coll ? "collision" : "render geometry")}).");
	}

	private void NoticeKit(string text)
	{
		_overlay?.Surface.ShowNotice(text, 3.0);
		Log.Info(text);
	}

	private void AddMapMenu(Menu menu)
	{
		MenuItem Item(string header, string gesture, Action a)
		{
			MenuItem mi = new MenuItem { Header = header, InputGestureText = gesture };
			mi.Click += (_, _) => a();
			return mi;
		}
		MenuItem map = new MenuItem { Header = "_Map" };
		MenuItem place = new MenuItem { Header = "Place (click in the scene)" };
		place.Items.Add(Item("Health kit", "", () => ArmPlacement(MapKit.PaletteItem.Medkit, "health kit")));
		place.Items.Add(Item("Supply satchel", "", () => ArmPlacement(MapKit.PaletteItem.Satchel, "supply satchel")));
		place.Items.Add(Item("Supply box (No Return crate)", "", () => ArmPlacement(MapKit.PaletteItem.SupplyBox, "supply box")));
		place.Items.Add(Item("Respawn", "", () => ArmPlacement(MapKit.PaletteItem.Respawn, "respawn")));
		place.Items.Add(Item("Interrogation safe, team 0 (max 3)", "", () => ArmPlacement(MapKit.PaletteItem.LockboxTeam0, "interrogation safe team 0")));
		place.Items.Add(Item("Interrogation safe, team 1 (max 3)", "", () => ArmPlacement(MapKit.PaletteItem.LockboxTeam1, "interrogation safe team 1")));
		place.Items.Add(Item("Intro spawn, team 0", "", () => ArmPlacement(MapKit.PaletteItem.IntroTeam0, "intro spawn team 0")));
		place.Items.Add(Item("Intro spawn, team 1", "", () => ArmPlacement(MapKit.PaletteItem.IntroTeam1, "intro spawn team 1")));
		place.Items.Add(new Separator());
		place.Items.Add(Item("Item spawner (tick its items in the Inspector)", "", () => ArmPlacement(MapKit.PaletteItem.ItemSpawner, "item spawner")));
		place.Items.Add(Item("Loot spot, unique (ingredient pool; first taker removes it for everyone)", "", () => ArmPlacement(MapKit.PaletteItem.LootSpot, "loot spot (unique)")));
		place.Items.Add(Item("Loot spot, shared (ingredient pool; every player has their own copy)", "", () => ArmPlacement(MapKit.PaletteItem.LootSpotShared, "loot spot (shared)")));
		place.Items.Add(Item("Item spawner, util preset (molotov, pipe bomb, smoke bomb, shiv ticked)", "", () => ArmPlacement(MapKit.PaletteItem.ItemSpawner, "item spawner (util preset)", new[] { "molotov", "pipe-bomb", "smoke-bomb", "shiv" })));
		MenuItem veh = new MenuItem { Header = "Vehicle (cover)" };
		veh.SubmenuOpened += (_, _) =>
		{
			veh.Items.Clear();
			foreach (MapKit.VehiclePreset v in MapKit.Vehicles)
			{
				MapKit.VehiclePreset vv = v;
				veh.Items.Add(Item(v.Label, "", () => ArmPlacement(MapKit.PaletteItem.Vehicle, "vehicle " + vv.Id, new[] { vv.Id })));
			}
			if (veh.Items.Count == 0)
			{
				veh.Items.Add(new MenuItem { Header = "(resources/prefabs.json not found)", IsEnabled = false });
			}
		};
		veh.Items.Add(new MenuItem { Header = "(loading)", IsEnabled = false });
		place.Items.Add(new Separator());
		place.Items.Add(veh);
		map.Items.Add(place);
		map.Items.Add(new Separator());
		map.Items.Add(Item("Snap selection to surface", "End", () => SnapMarkers(_document.Selection.ToList(), "selection")));
		map.Items.Add(Item("Snap ALL boxes, kits, satchels and item spots", "", () => SnapMarkers(_document.Spawners.Where(s => MapKit.Classify(s) is SpotKind.Box or SpotKind.Medkit or SpotKind.Satchel or SpotKind.ItemSpot or SpotKind.LootSpot).ToList(), "all spots")));
		map.Items.Add(Item("Snap every marker of the selected kind(s)", "", () =>
		{
			HashSet<SpotKind> kinds = new HashSet<SpotKind>(_document.Selection.Select(MapKit.Classify));
			SnapMarkers(_document.Spawners.Where(s => kinds.Contains(MapKit.Classify(s))).ToList(), "selected kind(s)");
		}));
		map.Items.Add(Item("Connect supply box(es) to the closest wall", "Shift+W", ConnectBoxesToWall));
		map.Items.Add(Item("Load collision for exact snapping", "", () => LoadCollisionSurfaces(true)));
		map.Items.Add(new Separator());
		MenuItem show = new MenuItem { Header = "Show" };
		foreach (SpotKind k in new[] { SpotKind.Intro0, SpotKind.Intro1, SpotKind.Respawn, SpotKind.Box, SpotKind.BoxSlot, SpotKind.Medkit, SpotKind.Satchel, SpotKind.ItemSpot, SpotKind.LootSpot, SpotKind.Prop, SpotKind.Other, SpotKind.Player })
		{
			SpotKind kk = k;
			MenuItem mi = new MenuItem { Header = MapKit.KindName(k), IsCheckable = true, IsChecked = _viewport == null || !_viewport.IsKindHidden(k), StaysOpenOnClick = true };
			mi.Click += (_, _) =>
			{
				_viewport?.SetKindHidden(kk, !mi.IsChecked);
				_overlay?.Surface.Invalidate();
			};
			mi.Tag = kk;
			show.Items.Add(mi);
		}
		show.SubmenuOpened += (_, _) =>
		{
			foreach (MenuItem m in show.Items.OfType<MenuItem>())
			{
				if (m.Tag is SpotKind sk && _viewport != null)
				{
					m.IsChecked = !_viewport.IsKindHidden(sk);
				}
			}
		};
		map.Items.Add(show);
		MenuItem sealShow = new MenuItem { Header = "MP collision added (red boxes: window seals, garage bands ...)", IsCheckable = true, IsChecked = true };
		sealShow.Click += (_, _) =>
		{
			_viewport?.SetSealsVisible(sealShow.IsChecked);
			if (_kit != null)
			{
				_kit.ShowSeals = sealShow.IsChecked;
			}
			_overlay?.Surface.Invalidate();
		};
		map.Items.Add(sealShow);
		MenuItem gridShow = new MenuItem { Header = "Ground grid", IsCheckable = true, IsChecked = _settings.ShowGroundGrid };
		gridShow.Click += (_, _) => SetGroundGrid(gridShow.IsChecked);
		map.Items.Add(gridShow);
		MenuItem spShow = new MenuItem { Header = "SP reference markers (the SP levels' own spawners, editable)" };
		foreach (string cat in SpCats)
		{
			string cc = cat;
			MenuItem mi = new MenuItem { Header = cat, IsCheckable = true, IsChecked = _spShown.Contains(cat), StaysOpenOnClick = true };
			mi.Click += (_, _) =>
			{
				try
				{
					SetSpCategory(cc, mi.IsChecked);
				}
				catch (Exception ex)
				{
					Log.Error("SP category toggle failed: " + ex);
				}
			};
			spShow.Items.Add(mi);
		}
		map.Items.Add(spShow);
		map.Items.Add(Item("Convert selected SP pickup / chest to our marker", "", ConvertSpSelection));
		map.Items.Add(Item("Removed geometry / SP spawner edits panel", "", () =>
		{
			if (_geoWin == null || !_geoWin.IsLoaded)
			{
				BuildGeoWindow();
			}
			_geoWin!.Show();
			LoadGeoEdits();
		}));
		MenuItem rings = new MenuItem { Header = "Distance rings of the selected marker", IsCheckable = true, IsChecked = true };
		rings.Click += (_, _) =>
		{
			if (_kit != null)
			{
				_kit.ShowRings = rings.IsChecked;
			}
			_overlay?.Surface.Invalidate();
		};
		map.Items.Add(rings);
		MenuItem crate = new MenuItem { Header = "Crate footprint, kneel zone and item slots", IsCheckable = true, IsChecked = true };
		crate.Click += (_, _) =>
		{
			if (_kit != null)
			{
				_kit.ShowCrate = crate.IsChecked;
			}
			_overlay?.Surface.Invalidate();
		};
		map.Items.Add(crate);
		map.Items.Add(new Separator());
		map.Items.Add(Item("Climb edge tool (Alt+click points, Enter next, Enter twice done)", "Ctrl+Shift+E", () => SetEdgeMode(!_edgeMode)));
		map.Items.Add(Item("Geometry edit mode (remove parts of the level)", "Ctrl+Shift+G", () => SetGeoMode(!_geoMode)));
		map.Items.Add(Item("Collision edit mode (move / delete / add collision)", "Ctrl+Shift+L", () => SetColMode(!_colMode)));
		map.Items.Add(Item("Prefab editor (choose objects, cut parts off, save)", "", () => { if (_pxMode) { _pxWin?.Close(); } else { PxOpen(_viewport?.SelectedMapItem); } }));
		map.Items.Add(Item("Map check...", "Ctrl+K", OpenMapCheck));
		StyleChecks(map);
		menu.Items.Add(map);
	}

	// ------------------------------------------------------------------ palette

	private void ArmPlacement(MapKit.PaletteItem item, string label, string[]? arts = null)
	{
		if (_viewport == null)
		{
			return;
		}
		SpotKind limitKind = item switch { MapKit.PaletteItem.IntroTeam0 => SpotKind.Intro0, MapKit.PaletteItem.IntroTeam1 => SpotKind.Intro1, MapKit.PaletteItem.SupplyBox => SpotKind.Box, MapKit.PaletteItem.LockboxTeam0 => SpotKind.Lockbox0, MapKit.PaletteItem.LockboxTeam1 => SpotKind.Lockbox1, _ => SpotKind.Other };
		int limit = limitKind == SpotKind.Box ? 12 : limitKind is SpotKind.Lockbox0 or SpotKind.Lockbox1 ? 3 : 4;
		if (limitKind != SpotKind.Other && _document.Spawners.Count(s => MapKit.Classify(s) == limitKind) >= limit)
		{
			NoticeKit($"There are already {limit} {MapKit.KindName(limitKind).ToLowerInvariant()} (the game has exactly that many slots): move or delete one instead.");
			return;
		}
		_armed = item;
		_armedArts = arts;
		_armedLabel = label;
		_armedYaw = null;
		_ghostAt = null;
		_placedCount = 0;
		_viewport.CameraController.WheelHook = delta =>
		{
			float step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 5f : 15f;
			float d = delta > 0 ? step : -step;
			Dispatcher.BeginInvoke(new Action(() => TurnArmedBy(d)));
			return true;
		};
		BannerUpdate();
		_overlay?.Surface.Invalidate();
		SceneView.Focus();
	}

	private int _placedCount;

	private void BannerUpdate()
	{
		UpdatePlaceToolbar();
		if (_kit != null)
		{
			_kit.Banner = $"Click to place {_armedLabel} - wheel / Q / E / R turn it (Shift = fine){(_armedYaw.HasValue ? $" [yaw {(_armedYaw.Value * 180f / MathF.PI) % 360f:0}]" : "")} - Esc / Enter when done ({_placedCount} placed), Ctrl+Z undoes the last";
		}
		_overlay?.Surface.Invalidate();
	}

	private void Disarm()
	{
		_armed = null;
		_ghostAt = null;
		if (_kit != null)
		{
			_kit.Ghost = null;
		}
		if (_viewport != null)
		{
			_viewport.CameraController.WheelHook = null;
		}
		UpdatePlaceToolbar();
		if (_kit != null)
		{
			_kit.Banner = null;
		}
		_overlay?.Surface.Invalidate();
	}

	/// <summary>Armed palette entry + a click: the marker lands on the surface under the cursor (collision first), its front facing the camera.</summary>
	private bool TryPlaceArmed(Point p)
	{
		if (_armed == null || _viewport == null)
		{
			return false;
		}
		SpotKind limitKind = _armed switch { MapKit.PaletteItem.IntroTeam0 => SpotKind.Intro0, MapKit.PaletteItem.IntroTeam1 => SpotKind.Intro1, MapKit.PaletteItem.SupplyBox => SpotKind.Box, MapKit.PaletteItem.LockboxTeam0 => SpotKind.Lockbox0, MapKit.PaletteItem.LockboxTeam1 => SpotKind.Lockbox1, _ => SpotKind.Other };
		int limit = limitKind == SpotKind.Box ? 12 : limitKind is SpotKind.Lockbox0 or SpotKind.Lockbox1 ? 3 : 4;
		if (limitKind != SpotKind.Other && _document.Spawners.Count(s => MapKit.Classify(s) == limitKind) >= limit)
		{
			NoticeKit($"There are already {limit} {MapKit.KindName(limitKind).ToLowerInvariant()} (the game has exactly that many slots): nothing placed. Enter / Esc to finish.");
			return true;
		}
		if (!ResolveClick(p, out Vector3 at, out bool pickColl))
		{
			return true;
		}
		var cam = _viewport.Camera.Position;
		float yaw = _armedYaw ?? MathF.Atan2(cam.X - at.X, cam.Z - at.Z);
		List<Spawner> made = MapKit.Create(_armed.Value, _document.Spawners.ToList(), at, yaw, null, _armedArts);
		if (made.Count == 0)
		{
			return true;
		}
		_viewport.SetKindHidden(MapKit.Classify(made[0]), false);
		if (_armed is MapKit.PaletteItem.LootSpot or MapKit.PaletteItem.LootSpotShared)
		{
			foreach (var (id, w) in MapKit.LootPool)
			{
				MapKit.ItemDef? def = MapKit.Catalog.FirstOrDefault(x => x.Id == id);
				if (def != null)
				{
					made.Add(NewSpotItem(made[0], def, w));
				}
			}
		}
		if (_armed == MapKit.PaletteItem.ItemSpawner && _armedArts != null)
		{
			foreach (string id in _armedArts)
			{
				MapKit.ItemDef? def = MapKit.Catalog.FirstOrDefault(x => x.Id == id);
				if (def != null)
				{
					made.Add(NewSpotItem(made[0], def));
				}
			}
		}
		RunWithTicksSuspended(delegate
		{
			_document.AddSpawners(made);
			_document.Select(made[0]);
		});
		NoticeKit($"Placed {made[0].SpawnerName}{(made.Count > 1 ? $" (+{made.Count - 1} stacked candidates)" : "")} at {at.X:0.##}, {at.Y:0.##}, {at.Z:0.##}.");
		_placedCount++;
		BannerUpdate();
		if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
		{
			ConnectToWall(made);        // Shift+click while placing = place AND connect to the nearest wall
		}
		return true;
	}

	// ------------------------------------------------------------------ snap

	private void SnapMarkers(List<Spawner> list, string what)
	{
		if (_viewport == null)
		{
			return;
		}
		if (list.Count == 0)
		{
			NoticeKit("Nothing to snap: select a marker first.");
			return;
		}
		if (!_viewport.HasSurfaceData)
		{
			NoticeKit("No geometry loaded: import the map's geometry paks first (maps-edit/<key>/geometry).");
			return;
		}
		bool coll = _viewport.CollisionDataLoaded;
		if (!coll)
		{
			LoadCollisionSurfaces(false);
		}
		var (moved, missed, usedColl) = _viewport.SnapToSurface(list);
		string src = usedColl ? "collision" : coll ? "render geometry (no collision under them)" : "render geometry (collision is loading: snap again for the exact surface)";
		NoticeKit($"Snapped {moved} of {list.Count} ({what}) onto the {src}.{(missed > 0 ? $" {missed} had no surface below." : "")}");
		_overlay?.Surface.Invalidate();
	}

	/// <summary>Reads each imported level's collision triangles for snapping and the check (CPU only, no GPU meshes unless the overlay is on).</summary>
	private void LoadCollisionSurfaces(bool verbose)
	{
		if (_viewport == null)
		{
			return;
		}
		if (_settings.ShowCollisionOverlay)
		{
			LoadCollisionForImportedLevels();
		}
		foreach (var (stem, full) in CollisionLevelStems())
		{
			if (_collisionLoaded.Contains(stem) || !_surfaceLoaded.Add(stem))
			{
				continue;
			}
			_collLoading++;
			ColLoadEditedAsync(stem, full).ContinueWith(t =>
			{
				Dispatcher.BeginInvoke((Action)delegate
				{
					_collLoading--;
					var r = t.IsCompletedSuccessfully ? t.Result : null;
					if (r.HasValue && _viewport != null)
					{
						_viewport.AddCollisionSurface(stem, r.Value.Tris, r.Value.Count);
						NoteCollSource(stem, r.Value.Phys);
						Log.Info($"Snap surface: {stem} collision ({r.Value.Count:N0} triangles).");
						if (verbose)
						{
							NoticeKit($"Collision of {stem} loaded for snapping.");
						}
					}
					else
					{
						_surfaceLoaded.Remove(stem);
					}
				});
			});
		}
	}

	// ------------------------------------------------------------------ map check + apply

	private void OpenMapCheck()
	{
		if (_checkWin == null || !_checkWin.IsLoaded)
		{
			_checkWin = new MapCheckWindow(this)
			{
				Run = RunChecks,
				Focus = s =>
				{
					_document.Select(s);
					_viewport?.FrameSelected();
				},
				SnapFlagged = l => SnapMarkers(l, "flagged"),
				Apply = RunApply
			};
			_checkWin.Show();
		}
		LoadCollisionSurfaces(false);
		_checkWin.Activate();
		_checkWin.Refresh();
	}

	private List<MapKit.Issue> RunChecks()
	{
		List<MapKit.Issue> l = MapKit.Check(_document.Spawners.ToList(), _viewport == null || !_viewport.HasSurfaceData ? null : _viewport.SurfaceProbe);
		if (_viewport == null || !_viewport.HasSurfaceData)
		{
			l.Insert(0, new MapKit.Issue { Level = MapKit.Severity.Info, Text = "No level geometry imported: the surface checks were skipped (rules were checked)." });
		}
		try
		{
			// design-tools fork (MapBalance.cs): balance per half, safes, spawn headroom, intro sightlines, out-of-bounds holes
			bool surf = _viewport != null && _viewport.HasSurfaceData;
			if (_collLoading > 0)
			{
				l.Add(new MapKit.Issue { Level = MapKit.Severity.Warn, Text = $"collision still loading ({_collLoading} level(s)): surface, headroom, sightline and hole results use the render mesh until then; press Re-check when it is done" });
			}
			l.AddRange(MapBalance.Check(_document.Spawners.ToList(), surf ? _viewport!.SurfaceProbe : null, surf ? _viewport!.SurfaceRay : null));
		}
		catch (Exception ex)
		{
			Log.Warn("Map check balance pass failed: " + ex);
		}
		if (_kit != null)
		{
			_kit.Issues = l;
		}
		_overlay?.Surface.Invalidate();
		return l;
	}

	/// <summary>The checkout the map data (geoedits / colledits / spedits / crate slots ...) is written to: Settings ToolsRepo first (the hard-coded mstats / editor-1102 worktrees came first and
	/// took the user's removals into a stale checkout), then the repo override, then the collision cache's repo.</summary>
	private string? FindApplyRepo()
	{
		if (IsSpScene)
		{
			return SpEditRoot();        // campaign part: edit lists stay in maps-edit/sp-x/edits
		}
		foreach (string r in new[] { _settings.ToolsRepo ?? "", MapKit.RepoOverride, CollisionCache.RepoRoot ?? "" })
		{
			if (r.Length > 0 && File.Exists(Path.Combine(r, "tools", "maps", "editor_apply.py")))
			{
				return r;
			}
		}
		return null;
	}

	private void RunApply(bool write)
	{
		if (_checkWin == null)
		{
			return;
		}
		if (_savePath == null)
		{
			_checkWin.SetOutput("Open a maps-edit/<key>/<key>.pak first (File > Open): the scene has no file to save to.");
			return;
		}
		if (IsSpScene)
		{
			_checkWin.SetOutput("This is a part of the campaign, not an MP map: there is nothing to apply to the build. Save (Ctrl+S) keeps your copy.");
			return;
		}
		string? repo = FindApplyRepo();
		if (repo == null)
		{
			_checkWin.SetOutput("tools/maps/editor_apply.py not found. Set \"repo\" in resources/marker-art.json to a checkout that has it (night-1102 or later).");
			return;
		}
		if (write && !ThemedMessageBox.Confirm(this, $"Write the edits into the repo at {repo}?\n\nThis updates data/*.json, sp_maps.json, medkits.h, itemspots.h and rebuilds the map's level pak there. Commit afterwards.", "Apply", "Apply", "Cancel"))
		{
			return;
		}
		SaveScene(false);
		string key = Path.GetFileNameWithoutExtension(_savePath);
		string pak = _savePath;
		_checkWin.SetOutput($"> python tools/maps/editor_apply.py {key} \"{pak}\"{(write ? " --apply" : "")}   (in {repo})");
		MapCheckWindow win = _checkWin;
		bool geo = File.Exists(Path.Combine(repo, "tools", "maps", "data", key + "-geoedits.json")) || File.Exists(Path.Combine(repo, "tools", "maps", "data", key + "-colledits.json"));
		Task.Run(() =>
		{
			int RunPy(params string[] args)
			{
				try
				{
					ProcessStartInfo psi = new ProcessStartInfo("python") { WorkingDirectory = repo, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
					foreach (string a in args)
					{
						psi.ArgumentList.Add(a);
					}
					using Process? p = Process.Start(psi);
					if (p == null)
					{
						Dispatcher.BeginInvoke((Action)(() => win.AppendOutput("python could not be started.")));
						return -1;
					}
					p.OutputDataReceived += (_, e) => { if (e.Data != null) { Dispatcher.BeginInvoke((Action)(() => win.AppendOutput(e.Data))); } };
					p.ErrorDataReceived += (_, e) => { if (e.Data != null) { Dispatcher.BeginInvoke((Action)(() => win.AppendOutput(e.Data))); } };
					p.BeginOutputReadLine();
					p.BeginErrorReadLine();
					p.WaitForExit();
					int code = p.ExitCode;   // read before the using disposes p: the queued UI lambda runs later
					Dispatcher.BeginInvoke((Action)(() => win.AppendOutput($"-- exit code {code}")));
					return code;
				}
				catch (Exception ex)
				{
					Dispatcher.BeginInvoke((Action)(() => win.AppendOutput("failed: " + ex.Message)));
					return -1;
				}
			}
			string[] a1 = write ? new[] { "tools/maps/editor_apply.py", key, pak, "--apply" } : new[] { "tools/maps/editor_apply.py", key, pak };
			RunPy(a1);
			if (geo)
			{
				// geometry removals (data/<key>-geoedits.json): the same pipeline the build runs (level_edit: render triangles / placements + collision), then its verify
				Dispatcher.BeginInvoke((Action)(() => win.AppendOutput($"> python tools/maps/level_edit.py apply {key}   (sp_maps.json edits + {key}-geoedits.json + {key}-colledits.json -> re/maps/level-edit-cache/out/{key})")));
				if (RunPy("tools/maps/level_edit.py", "apply", key) == 0)
				{
					RunPy("tools/maps/level_edit.py", "verify", key);
				}
			}
		});
	}
}
