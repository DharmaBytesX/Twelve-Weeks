using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;
using U = TLOUSceneEditor.Unity.UnityLook;

namespace TLOUSceneEditor;

/// <summary>
/// design-tools pass (DESIGN-TOOLS-PLAN.md): Geometry edit / Collision edit as scene modes. Mode buttons on the scene tool strip,
/// the docked Tool Settings panel (ToolPanel, built in BuildGeoWindow / BuildColWindow), a right-click menu of the mode's actions,
/// and mode keys (L lasso, Ctrl + / Ctrl - grow / shrink, Del, Enter, Esc cancels the running action before it leaves the mode).
/// </summary>
public partial class MainWindow
{
	private Button? _geoModeBtn, _colModeBtn, _pxModeBtn;

	/// <summary>Called from BuildToolsOverlay: a separator and the two mode buttons under Hand / Move / Rotate / Scale.</summary>
	private void AddModeButtons(StackPanel strip)
	{
		strip.Children.Add(new Border { Height = 1, Width = 18, Background = U.B(System.Windows.Media.Color.FromRgb(0x4A, 0x4A, 0x4A)), Margin = new Thickness(0, 3, 0, 5), HorizontalAlignment = HorizontalAlignment.Center });
		Button M(string glyph, string tip, Action click)
		{
			Button b = U.Btn(U.OverlayButton, U.Glyph(glyph, 14), "", tip, click);
			b.Width = 28;
			b.Height = 25;
			b.Margin = new Thickness(0, 0, 0, 2);
			strip.Children.Add(b);
			return b;
		}
		_geoModeBtn = M("", "Geometry edit (Ctrl+Shift+G): select level triangles, remove, move vertices, detach, snow", () => { if (_geoMode) { _geoWin?.Close(); } else { SetGeoMode(true); } });
		_colModeBtn = M("", "Collision edit (Ctrl+Shift+L): select collision triangles, move, flatten, delete, add boxes", () => SetColMode(!_colMode));
		_pxModeBtn = M("", "Prefab editor: choose objects, cut parts off like in Blender's Edit mode, save", () => { if (_pxMode) { _pxWin?.Close(); } else { PxOpen(_viewport?.SelectedMapItem); } });
	}

	private void UpdateModeButtons()
	{
		try
		{
			SetActive(_geoModeBtn, _geoMode);
			SetActive(_colModeBtn, _colMode);
			SetActive(_pxModeBtn, _pxMode);
		}
		catch
		{
		}
	}

	/// <summary>Mode keys, before the shortcut registry (so Del / L / Enter mean the mode's action while a mode is on).</summary>
	private bool DesignKeyDown(KeyEventArgs e)
	{
		if (_pxMode && PxKeyDown(e))
		{
			return true;
		}
		ModifierKeys mods = Keyboard.Modifiers;
		bool ctrl = mods.HasFlag(ModifierKeys.Control);
		bool shift = mods.HasFlag(ModifierKeys.Shift);
		Key key = e.Key == Key.System ? e.SystemKey : e.Key;
		// command palette: Ctrl+Shift+P, Space (Unity-style editors), F3 (Blender search), Shift+C (Cinema 4D Commander).
		// A chord the user bound in Edit > Shortcuts wins.
		KeyChord chord = KeyChord.FromEvent(e);
		bool bound = _shortcuts != null && _shortcuts.Commands.Any(c => c.Binding == chord);
		// Space stays Space on a focused list row, check box or button (Hierarchy, Inspector)
		bool spaceFree = Keyboard.FocusedElement is not (ButtonBase or ListBoxItem or TreeViewItem or Selector or TreeView);
		if (!bound && _viewport?.IsDragging != true && !_stagePreview
			&& (chord == new KeyChord(Key.P, ModifierKeys.Control | ModifierKeys.Shift) || (spaceFree && chord == new KeyChord(Key.Space, ModifierKeys.None))
				|| chord == new KeyChord(Key.F3, ModifierKeys.None) || chord == new KeyChord(Key.C, ModifierKeys.Shift)))
		{
			ShowPalette();
			return true;
		}
		if (!bound && chord == new KeyChord(Key.M, ModifierKeys.None) && _viewport?.IsDragging != true)
		{
			SetMeasureMode(!_measureMode);
			return true;
		}
		if (_measureMode && key == Key.Escape)
		{
			SetMeasureMode(false);
			return true;
		}
		if (!_geoMode && !_colMode)
		{
			return false;
		}
		if (!bound && chord == new KeyChord(Key.R, ModifierKeys.Shift))
		{
			RepeatModeAction();
			return true;
		}
		bool plus = key == Key.OemPlus || key == Key.Add;
		bool minus = key == Key.OemMinus || key == Key.Subtract;
		if (_geoMode)
		{
			switch (key)
			{
			case Key.L when !ctrl && !shift:
				_geoLasso = !_geoLasso;
				if (_geoLassoBox != null)
				{
					_geoLassoBox.IsChecked = _geoLasso;
				}
				NoticeKit(_geoLasso ? "Geometry edit: drag draws a lasso (L = box again)." : "Geometry edit: drag draws a box (L = lasso).");
				return true;
			case Key.Delete when !ctrl:
				GeoRemove(false);
				return true;
			case Key.Return when _viewport != null && _viewport.DetachActive:
				GeoDetachCommit();
				return true;
			case Key.Escape when _viewport != null && _viewport.DetachActive:
				GeoDetachCancel();
				return true;
			}
			if (ctrl && plus)
			{
				GeoOp("grow");
				return true;
			}
			if (ctrl && minus)
			{
				GeoOp("shrink");
				return true;
			}
		}
		if (_colMode && ctrl && plus)
		{
			ColGrow();
			return true;
		}
		return false;
	}

	// ------------------------------------------------------------------ repeat last (Blender Shift+R)

	private (string Name, Action Run, bool Geo)? _lastModeAction;

	/// <summary>Remember a mode action for Shift+R. Selection helpers, mode switches and modal starts are not repeatable.</summary>
	private void NoteModeAction(string name, Action run)
	{
		string[] skip = { "Clear", "Leave", "Pick", "Drag =", "Commit", "Cancel", "Detach", "handle", "Repeat", "Lasso" };
		if (skip.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase)) || (!_geoMode && !_colMode))
		{
			return;
		}
		_lastModeAction = (name, run, _geoMode);
	}

	private void RepeatModeAction()
	{
		if (_lastModeAction is not { } last || last.Geo != _geoMode)
		{
			NoticeKit("Nothing to repeat yet in this mode.");
			return;
		}
		try
		{
			last.Run();
			NoticeKit("Repeated: " + last.Name);
		}
		catch (Exception ex)
		{
			Log.Warn("Repeat '" + last.Name + "' failed: " + ex);
			NoticeKit("Repeat '" + last.Name + "' failed: " + ex.Message);
		}
	}

	// ------------------------------------------------------------------ command palette (Search window, commands first)

	/// <summary>The Search window opened on commands ("m:"), titled Command palette. The mode's actions and the design tools come first.</summary>
	private void ShowPalette()
	{
		if (_searchWin != null && _searchWin.IsLoaded)
		{
			if (!_searchWin.Query.StartsWith("m:", StringComparison.OrdinalIgnoreCase))
			{
				_searchWin.Query = "m: ";
			}
			_searchWin.Activate();
			return;
		}
		_searchWin = new SearchWindow(this, RunSearch, "m: ") { Title = "Command palette" };
		_searchWin.Closed += (_, _) => _searchWin = null;
		_searchWin.Show();
	}

	/// <summary>Fuzzy: every term is a substring of provider + title, or its letters appear in order in the title, starting at a word start
	/// ("addbox" finds "Add box at view centre", "rmtri" finds "Remove triangles"). 0 = no match, 2 = all substrings, 1 = fuzzy.</summary>
	private static int FuzzyAll(List<string> terms, string provider, string title)
	{
		int score = 2;
		foreach (string t in terms)
		{
			if ((provider + " " + title).Contains(t, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			score = 1;
			int start = -1;
			for (int k = 0; k < title.Length; k++)
			{
				if ((k == 0 || title[k - 1] == ' ') && char.ToLowerInvariant(title[k]) == char.ToLowerInvariant(t[0]))
				{
					start = k;
					break;
				}
			}
			if (start < 0)
			{
				return 0;
			}
			int at = 0;
			foreach (char ch in title.Substring(start))
			{
				if (at < t.Length && char.ToLowerInvariant(ch) == char.ToLowerInvariant(t[at]))
				{
					at++;
				}
			}
			if (at < t.Length)
			{
				return 0;
			}
		}
		return score;
	}

	/// <summary>Search provider (RunSearch, "m:" and no prefix): the active mode's right-click actions, Repeat, and the design tools.</summary>
	private List<SearchHit> DesignSearchHits(string? prov, List<string> terms)
	{
		List<SearchHit> hits = new List<SearchHit>();
		if (prov is not (null or "m"))
		{
			return hits;
		}
		List<SearchHit> fuzzy = new List<SearchHit>();
		void Hit(string provider, string title, string detail, Action run)
		{
			int sc = FuzzyAll(terms, provider, title);
			if (sc > 0)
			{
				(sc == 2 ? hits : fuzzy).Add(new SearchHit { Provider = provider, Title = title, Detail = detail, Run = run });
			}
		}
		try
		{
			string mode = _geoMode ? "Geometry edit" : _colMode ? "Collision edit" : _pxMode ? "Prefab editor" : "";
			if (mode.Length > 0)
			{
				if (_lastModeAction is { } last && last.Geo == _geoMode)
				{
					Hit(mode, "Repeat " + last.Name, "Shift+R", RepeatModeAction);
				}
				foreach (MenuItem mi in BuildModeContextMenu().Items.OfType<MenuItem>().Where(m => m.IsEnabled))
				{
					MenuItem m = mi;
					Hit(mode, m.Header as string ?? "", m.InputGestureText, () => m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));
				}
			}
			Hit("Tool", _geoMode ? "Leave Geometry edit" : "Geometry edit", "Ctrl+Shift+G", () => { if (_geoMode) { _geoWin?.Close(); } else { SetGeoMode(true); } });
			Hit("Tool", _colMode ? "Leave Collision edit" : "Collision edit", "Ctrl+Shift+L", () => SetColMode(!_colMode));
			Hit("Tool", _pxMode ? "Leave Prefab editor" : "Prefab editor (choose objects, cut, save)", "", () => { if (_pxMode) { _pxWin?.Close(); } else { PxOpen(_viewport?.SelectedMapItem); } });
			Hit("Overlay", _measureMode ? "Measure off" : "Measure (two points: distance, height, slope)", "M", () => SetMeasureMode(!_measureMode));
			Hit("Overlay", (_mannequinOn ? "Hide" : "Show") + " player mannequin + height ruler", "", ToggleMannequin);
			Hit("Overlay", (_sightOn ? "Hide" : "Show") + " intro spawn sightlines", "", ToggleSightlines);
			Hit("Tool", "Validation (Map check: balance, spawns, sightlines, holes)", "", OpenMapCheck);
			Hit("Tool", "Command palette keys", "Space · Ctrl+Shift+P · F3 · Shift+C", () => NoticeKit("Command palette: Space, Ctrl+Shift+P, F3 (Blender) or Shift+C (Cinema 4D)."));
		}
		catch (Exception ex)
		{
			Log.Warn("Design search hits: " + ex.Message);
		}
		hits.AddRange(fuzzy);   // exact (substring) matches first
		return hits;
	}

	/// <summary>Right click without drag in Geometry / Collision mode (PollSceneRightClick): the mode's actions at the cursor.</summary>
	private void ShowModeContextMenu(Point at)
	{
		BuildModeContextMenu().IsOpen = true;
	}

	/// <summary>The mode's right-click menu, not opened (the design self-test reads its rows).</summary>
	private ContextMenu BuildModeContextMenu()
	{
		ContextMenu m = new ContextMenu { PlacementTarget = SceneView, Placement = PlacementMode.MousePoint };
		if (_pxMode)
		{
			PxFillMenu(m);
			return m;
		}
		void Head(string t) => m.Items.Add(new MenuItem { Header = t, IsEnabled = false, FontWeight = FontWeights.Bold });
		void Add(string header, string gesture, Action a)
		{
			MenuItem mi = new MenuItem { Header = header, InputGestureText = gesture };
			mi.Click += (_, _) =>
			{
				try
				{
					a();
					NoteModeAction(header, a);
				}
				catch (Exception ex)
				{
					Log.Warn("Mode menu '" + header + "' failed: " + ex);
					NoticeKit("'" + header + "' failed: " + ex.Message);
				}
			};
			m.Items.Add(mi);
		}
		void Sep() => m.Items.Add(new Separator());
		if (_geoMode)
		{
			bool detaching = _viewport?.DetachActive == true;
			Head(detaching ? "Detached piece" : _geoSel.Count > 0 ? $"{_geoSel.Count} triangle(s)" : "Geometry edit");
			if (detaching)
			{
				Add("Commit detach", "Enter", GeoDetachCommit);
				Add("Cancel detach", "Esc", GeoDetachCancel);
				return m;
			}
			Add("Grow", "Ctrl +", () => GeoOp("grow"));
			Add("Shrink", "Ctrl -", () => GeoOp("shrink"));
			Add("Same plane", "", () => GeoOp("coplanar"));
			Add("Closed part", "", () => GeoOp("closed"));
			Add("Island", "", () => GeoOp("island"));
			Add("Whole submesh", "", () => GeoOp("all"));
			Add("Clear selection", "", GeoClear);
			Sep();
			Add("Remove triangles", "Del", () => GeoRemove(false));
			Add("Remove whole object", "", () => GeoRemove(true));
			Sep();
			Add("Flatten to Y", "", () => GeoMorph(true));
			Add("Move vertices by typed X Y Z", "", () => GeoMorph(false));
			Add("Detach selection", "", GeoDetachBegin);
			Add("Snow selection", "", GeoSnow);
			Sep();
			Add(_geoLasso ? "Drag = box" : "Drag = lasso", "L", () =>
			{
				_geoLasso = !_geoLasso;
				if (_geoLassoBox != null)
				{
					_geoLassoBox.IsChecked = _geoLasso;
				}
			});
			Add("Leave Geometry edit", "Esc", () => _geoWin?.Close());
		}
		else if (_colMode)
		{
			Head("Collision edit");
			Add("Select all in view", "Ctrl+A", ColSelectAllVisible);
			Add("Grow", "Ctrl +", ColGrow);
			Add("Clear selection", "Esc", () => ColSelect(Array.Empty<long>(), false, false));
			Sep();
			Add("Move handle", "W", ColBeginMove);
			Add("Flatten to average Y", "", () => ColFlatten("avg"));
			Add("Flatten to best-fit plane", "", () => ColFlatten("plane"));
			Sep();
			Add("Delete triangles", "Del", ColDeleteTris);
			Add("Reset selected", "", ColResetSelected);
			Sep();
			Add("Add box at view centre", "", ColAddBox);
			Add("Add quad from 4 vertices", "", ColAddQuad);
			Add("Add box collider prop", "", ColAddBoxProp);
			Sep();
			Add("Leave Collision edit", "", () => SetColMode(false));
		}
		return m;
	}
}
