using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Input;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>
/// Climb edge tool (build-next53) and the edges the game really gets.
/// Tool: Map > "Climb edge tool (Alt+click)" (Ctrl+Shift+E). Alt+click puts a point on the surface under the cursor (collision first, like Alt+click teleport); two points make an
/// edge, every further point extends the chain; Enter closes the chain and starts the next one; Enter again with nothing added since = done (Esc also). Ctrl+Z / Ctrl+Y go through
/// the points on the editor's own undo stack. F flips the facing (arrow). Finished chains become CoverEdge pieces (ClimbEdgeSession.Build) and are saved with Ctrl+S into
/// tools/maps/data/&lt;key&gt;-user-edges.json (ShippedEdges).
/// Shipped set: when a map is opened, the merged featuredb of tools/maps/data/&lt;key&gt;-pak.json (stock + generated rails / windows / pile / ledges, the same records the build writes into the
/// in-game level pak) replaces the level paks' stock FEATURE_DB in the editor; generated edges are orange and read-only, user edges green.
/// </summary>
public partial class MainWindow
{
	private const string EdgeHint = "Edge tool: Alt+click point, Enter new edge, Enter twice finish, Ctrl+Z undo point";

	private bool _edgeMode;
	private ClimbEdgeSession? _edgeSes;
	private bool _edgeTrack;
	private Point _edgeDown;
	private Vector3? _edgeHover;
	private long _edgeHoverTick;

	private bool EdgeKeyDown(Key key, bool ctrl, bool shift)
	{
		if (!_edgeMode || _edgeSes == null || ctrl)
		{
			return false;
		}
		switch (key)
		{
		case Key.Return:
			if (!_edgeSes.Enter())
			{
				SetEdgeMode(false);          // Enter again with no new point since the last Enter: complete
			}
			else
			{
				EdgeRefresh("next edge started - Enter again (no new point) to finish");
			}
			return true;
		case Key.Escape:
			SetEdgeMode(false);
			return true;
		case Key.F when !shift:
			if (_edgeSes.Flip())
			{
				EdgeRefresh("facing flipped");
			}
			else
			{
				NoticeKit("Flip needs a chain with at least one segment.");
			}
			return true;
		}
		return false;
	}

	private void SetEdgeMode(bool on)
	{
		if (on == _edgeMode)
		{
			return;
		}
		if (on && _pxMode)
		{
			_pxWin?.Close();
		}
		if (on)
		{
			if (_viewport == null)
			{
				return;
			}
			if (_geoMode)
			{
				SetGeoMode(false);
			}
			if (_colMode)
			{
				SetColMode(false);
			}
			if (!_settings.ShowCover)
			{
				_settings.ShowCover = true;
				_settings.Save();
				UpdateToolButtons();
			}
			_featureDoc.Select(-1);
			_edgeSes = new ClimbEdgeSession(_document.Undo);
			_edgeSes.FloorAt = p => _viewport!.SurfaceBelow(p.X, p.Y - 0.3f, p.Z, 0.15f, 8f, out _);
			_edgeSes.Changed += EdgeOverlayRefresh;
			_edgeMode = true;
			_viewport.RebuildFeatureOverlay();
			NoticeKit(EdgeHint + ". F flips the facing.");
			Log.Info(EdgeHint);
			return;
		}
		_edgeMode = false;
		ClimbEdgeSession? ses = _edgeSes;
		_edgeSes = null;
		_edgeTrack = false;
		_edgeHover = null;
		_viewport?.SetEdgeToolOverlay(null);
		if (ses != null)
		{
			ses.Changed -= EdgeOverlayRefresh;
			RunWithTicksSuspended(delegate
			{
				int n = ses.Finish(_featureDoc, out List<string> notes);
				foreach (string note in notes.Distinct())
				{
					Log.Warn("Edge tool: " + note);
				}
				if (n > 0)
				{
					NoticeKit($"Climb edge tool done: {n} edge piece(s) added (Ctrl+Z removes them, Ctrl+S saves them to {_sceneKey}-user-edges.json).");
				}
				else
				{
					NoticeKit("Climb edge tool done: nothing added.");
				}
			});
		}
	}

	private void EdgeOverlayRefresh()
	{
		_viewport?.SetEdgeToolOverlay(_edgeSes?.OverlayLines(_edgeHover));
	}

	private void EdgeRefresh(string what)
	{
		EdgeOverlayRefresh();
		if (_edgeSes != null)
		{
			Log.Info($"{EdgeHint}   [{_edgeSes.PointCount} point(s), {_edgeSes.Chains.Count(c => c.Pts.Count > 1)} edge chain(s); {what}]");
		}
	}

	/// <summary>Alt+click released without dragging: put a point on the surface under the cursor (welded to a point / edge end within 12 cm).</summary>
	private void EdgePlace(Point p)
	{
		if (_edgeSes == null || _viewport == null || !ResolveClick(p, out Vector3 at, out _))
		{
			return;
		}
		at = EdgeWeld(at);
		var cam = _viewport.Camera.Position;
		if (_edgeSes.AddPoint(at, new Vector3(cam.X, cam.Y, cam.Z)))
		{
			_edgeHover = null;
			EdgeRefresh($"point at {at.X:0.00}, {at.Y:0.00}, {at.Z:0.00}");
		}
	}

	private Vector3 EdgeWeld(Vector3 at)
	{
		float best = 0.0144f;
		Vector3 res = at;
		void Try(Vector3 q)
		{
			float d = (q - at).LengthSquared();
			if (d < best)
			{
				best = d;
				res = q;
			}
		}
		if (_edgeSes != null)
		{
			foreach (ClimbEdgeSession.Chain c in _edgeSes.Chains)
			{
				foreach (Vector3 q in c.Pts)
				{
					Try(q);
				}
			}
		}
		FeatureDbInfo? f = _featureDoc.Features;
		if (f != null)
		{
			foreach (CoverEdge e in f.Edges)
			{
				Try(e.P0);
				Try(e.P1);
			}
		}
		return res;
	}

	private void EdgeHoverMove(Point p)
	{
		if (!_edgeMode || _edgeSes == null || _viewport == null || !_edgeSes.LastPoint.HasValue)
		{
			return;
		}
		long now = Environment.TickCount64;
		if (now - _edgeHoverTick < 40 || !_viewport.CollisionDataLoaded)
		{
			return;
		}
		_edgeHoverTick = now;
		var (sx, sy) = _viewport.CursorSurface;
		var hit = _viewport.PlacementPick(sx, sy, out bool pending);
		if (hit.HasValue && !pending && hit.Value.Kind != "ground-plane")
		{
			_edgeHover = hit.Value.P;
			EdgeOverlayRefresh();
		}
	}

	// ------------------------------------------------------------------ shipped set + user file

	private IEnumerable<string> EdgeRepoCandidates()
	{
		List<string> l = new List<string> { _settings.ToolsRepo ?? "", _settings.SourceRepo ?? "", MapKit.RepoOverride, CollisionCache.RepoRoot ?? "" };
		try
		{
			string wt = Environment.GetEnvironmentVariable("T2R_WT") ?? "";
			if (Directory.Exists(wt))
			{
				l.AddRange(Directory.GetDirectories(wt));
			}
		}
		catch
		{
		}
		return l.Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
	}

	/// <summary>The checkout whose data/&lt;key&gt;-pak.json is the newest = what the build ships (the ToolsRepo setting can point at an older worktree).</summary>
	private string? EdgePakRepo(string key)
	{
		string? best = null;
		DateTime bestT = DateTime.MinValue;
		foreach (string r in EdgeRepoCandidates())
		{
			string f = ShippedEdges.PakJson(r, key);
			if (File.Exists(f) && File.GetLastWriteTimeUtc(f) > bestT)
			{
				bestT = File.GetLastWriteTimeUtc(f);
				best = r;
			}
		}
		return best;
	}

	private string? EdgeUserRepo()
	{
		string? r = FindApplyRepo();
		if (r != null)
		{
			return r;
		}
		return EdgeRepoCandidates().FirstOrDefault(x => Directory.Exists(ShippedEdges.DataDir(x)));
	}

	/// <summary>Called when an Open Map import queue is done: the merged featuredb + the user's edges replace what the level paks gave.</summary>
	private void LoadShippedEdges()
	{
		if (_sceneKey == null)
		{
			return;
		}
		try
		{
			string? pakRepo = EdgePakRepo(_sceneKey);
			string? userRepo = EdgeUserRepo() ?? pakRepo;
			if (pakRepo == null && userRepo == null)
			{
				return;
			}
			FeatureDbInfo? db = ShippedEdges.Load(pakRepo ?? userRepo!, userRepo ?? pakRepo!, _sceneKey, out string note);
			if (db == null)
			{
				return;
			}
			FeatureDbInfo? old = _featureDoc.Features;
			db.TreeA = old?.TreeA?.Clone();
			db.TreeB = old?.TreeB?.Clone();
			db.TreeC = old?.TreeC?.Clone();
			db.Dirty = true;
			if (old != null && old.Edges.Count > 0 && old.Edges.Count != db.Edges.Count(e => e.Src == 0))
			{
				Log.Info($"Climb edges: the level paks carried {old.Edges.Count} edges, the build set has {db.Edges.Count(e => e.Src == 0)} stock ones.");
			}
			RunWithTicksSuspended(() => _featureDoc.Load(db));
			Log.Info($"Climb edges of {_sceneKey} as the game gets them: {note} [{pakRepo}]. Orange = generated by the build scripts (read-only), green = drawn in the editor, light = stock.");
		}
		catch (Exception ex)
		{
			Log.Warn("shipped climb edges: " + ex.Message);
		}
	}

	private void SaveUserEdges()
	{
		if (_sceneKey == null)
		{
			return;
		}
		try
		{
			string? repo = EdgeUserRepo();
			if (repo == null)
			{
				return;
			}
			string? f = ShippedEdges.SaveUser(repo, _sceneKey, _featureDoc.Features);
			if (f != null)
			{
				Log.Info($"Saved the climb edges drawn in the editor to {f}");
			}
		}
		catch (Exception ex)
		{
			Log.Warn("user climb edges not saved: " + ex.Message);
		}
	}
}
