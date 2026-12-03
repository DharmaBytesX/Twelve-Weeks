using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>Draw mode "Game" (GameView.cs): the real-shader picture over the normal scene picture.</summary>
public sealed partial class ViewportHost
{
	private GameView? _gameView;
	private string _gameStatus = "";

	public GameView? GameViewInstance => _gameView;

	public bool GameViewOn => _gameView != null;

	/// <summary>Status line changes of the game view ("" = clear).</summary>
	public event Action<string>? GameViewStatus;

	/// <summary>Level item whose pak sits in a map's geometry folder: that folder is what the game view reads.</summary>
	public string? GameViewGeometryDir(string? fallback)
	{
		foreach (MapItem it in _mapItems)
		{
			string? d = Path.IsPathRooted(it.Source) ? Path.GetDirectoryName(it.Source) : null;
			if (d != null && string.Equals(Path.GetFileName(d), "geometry", StringComparison.OrdinalIgnoreCase))
			{
				return d;
			}
		}
		return fallback != null && Directory.Exists(fallback) ? fallback : null;
	}

	public bool StartGameView(string geometryDir, string mapName, string? gameMain)
	{
		StopGameView();
		if (!_windowMode || _nativeHost == null)
		{
			Log.Warn("Game view needs the window viewport (Settings: ViewportMode Window).");
			return false;
		}
		Log.Phase($"game view: {mapName} from {geometryDir}");
		_gameView = GameView.Start(_nativeHost, geometryDir, mapName, gameMain);
		if (_gameView != null)
		{
			IReadOnlyCollection<(string, Matrix4x4)> copies = LevelPrefabCopies();
			_gameView.UseBakedSurroundings = copies.Count > 0 && _gameView.BakeOutOfDate(copies) == 0;
		}
		return _gameView != null;
	}

	/// <summary>Every placed level prefab (a house from another map) and where it stands.</summary>
	public IReadOnlyCollection<(string Art, Matrix4x4 World)> LevelPrefabCopies()
	{
		List<(string, Matrix4x4)> r = new List<(string, Matrix4x4)>();
		foreach (KeyValuePair<Spawner, MarkerEntry> kv in _markers)
		{
			string art = MapKit.PreviewArt(kv.Key);
			if (LevelPrefabs.IsArt(art) && LevelPrefabs.IsReady(LevelPrefabs.NameOf(art)) && !_hiddenSpawners.Contains(kv.Key))
			{
				r.Add((art, kv.Value.Instance.Transform.ToMatrix()));
			}
		}
		return r;
	}

	/// <summary>Bakes this map's light onto the placed level prefabs (worker thread). "" = done.</summary>
	public string BakeLight(IReadOnlyCollection<(string Art, Matrix4x4 World)> copies, Action<int, string> say)
	{
		_bakeView = _gameView;   // the bake goes on when the Game view is closed
		return _bakeView?.Bake(copies, say) ?? "the Game view is off";
	}

	private GameView? _bakeView;

	public void StopBake() => _bakeView?.StopBake();

	/// <summary>Placed level prefabs whose light is not the light of their place.</summary>
	public int BakeOutOfDate => _gameView?.BakeOutOfDate(LevelPrefabCopies()) ?? 0;

	public void StopGameView()
	{
		if (_gameView == null)
		{
			return;
		}
		Log.Phase("game view: off");
		_gameView.Dispose();
		_gameView = null;
		_gameStatus = "";
		GameViewStatus?.Invoke("");
	}

	/// <summary>True while the game picture covers the scene: the normal picture is then drawn only now and then (it keeps its own housekeeping going).</summary>
	private bool TickGameView()
	{
		GameView? g = _gameView;
		if (g == null)
		{
			return false;
		}
		if (g.Status != _gameStatus)
		{
			_gameStatus = g.Status;
			GameViewStatus?.Invoke(_gameStatus);
		}
		bool persp = _camera.ProjectionType != CameraProjectionType.Orthographic;
		g.Tick(new Vector3(_camera.Position.X, _camera.Position.Y, _camera.Position.Z), new Vector3(_camera.ViewDirection.X, _camera.ViewDirection.Y, _camera.ViewDirection.Z), _camera.VerticalFieldOfView.Degrees, persp && g.Ready, _mapItems, _mapSel);
		long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
		SyncLive(g);
		g.LiveSyncMs = Math.Max(g.LiveSyncMs * 0.98, System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
		return g.Ready && persp;
	}

	/// <summary>Handle of the current selection for the overlay (the 3D handle is under the game picture): place, axes, mode.</summary>
	public bool GameViewHandle(out Vector3 at, out Vector3 x, out Vector3 y, out Vector3 z, out int mode)
	{
		at = x = y = z = default;
		mode = 0;
		if (_gameView == null || !_gameView.Ready || _gizmo.SelectedInstance is not ModelInstance m)
		{
			return false;
		}
		at = new Vector3(m.Position.X, m.Position.Y, m.Position.Z);
		x = Vector3.UnitX;
		y = Vector3.UnitY;
		z = Vector3.UnitZ;
		if (Orientation == GizmoOrientation.Local)
		{
			Matrix4x4 t = m.Transform.ToMatrix();
			x = Vector3.Normalize(new Vector3(t.M11, t.M12, t.M13));
			y = Vector3.Normalize(new Vector3(t.M21, t.M22, t.M23));
			z = Vector3.Normalize(new Vector3(t.M31, t.M32, t.M33));
		}
		string n = _gizmo.Mode.ToString();
		mode = n.StartsWith("Rot", StringComparison.OrdinalIgnoreCase) ? 1 : n.StartsWith("Scal", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
		return true;
	}

	/// <summary>World length that covers the handle's share of the view height at that place.</summary>
	public float GameViewHandleLength(Vector3 at)
	{
		Vector3 d = at - new Vector3(_camera.Position.X, _camera.Position.Y, _camera.Position.Z);
		float depth = Vector3.Dot(d, new Vector3(_camera.ViewDirection.X, _camera.ViewDirection.Y, _camera.ViewDirection.Z));
		return MathF.Max(depth, 0.05f) * 2f * MathF.Tan(_camera.VerticalFieldOfView.Radians * 0.5f) * _settings.GizmoSize;
	}

	private IReadOnlyList<float[]> _gameLamps = Array.Empty<float[]>();

	/// <summary>Lamps the editor adds to the Game view (at most 8, 32 numbers each: BenchPlaces.GameLamp).</summary>
	public void SetGameLamps(IReadOnlyList<float[]>? lamps) => _gameLamps = lamps ?? Array.Empty<float[]>();

	private int _liveTick;
	private readonly List<(Mirror.CpuMesh, uint, int, Matrix4x4)> _liveMeshes = new List<(Mirror.CpuMesh, uint, int, Matrix4x4)>();
	private readonly HashSet<ModelInstance> _liveSkip = new HashSet<ModelInstance>();
	private readonly Dictionary<MapItem, Dictionary<MeshData, (List<Vector3> V, List<int> I)>> _liveEdits = new Dictionary<MapItem, Dictionary<MeshData, (List<Vector3>, List<int>)>>();
	private readonly Queue<(MapItem Item, MeshData Mesh)> _liveEditQueue = new Queue<(MapItem, MeshData)>();
	private GameView? _liveFor;

	/// <summary>Level meshes changed by the mesh editor, as the Game view must draw them.</summary>
	private void NoteLiveEdit(MapItem item, Dictionary<MeshData, HashSet<int>> removed, Dictionary<MeshData, Dictionary<int, Vector3>>? moved)
	{
		if (!_liveEdits.TryGetValue(item, out Dictionary<MeshData, (List<Vector3> V, List<int> I)>? was))
		{
			_liveEdits[item] = was = new Dictionary<MeshData, (List<Vector3>, List<int>)>();
		}
		foreach (MeshData m in item.Meshes)
		{
			bool rm = removed.TryGetValue(m, out HashSet<int>? gone) && gone!.Count > 0;
			Dictionary<int, Vector3>? mv = null;
			bool mo = moved != null && moved.TryGetValue(m, out mv) && mv!.Count > 0;
			if (!rm && !mo)
			{
				if (was.Remove(m))
				{
					_liveEditQueue.Enqueue((item, m));   // back to the original
				}
				continue;
			}
			List<Vector3> v = m.Vertices;
			if (mo)
			{
				v = new List<Vector3>(m.Vertices);
				foreach (KeyValuePair<int, Vector3> k in mv!)
				{
					v[k.Key] = k.Value;
				}
			}
			List<int> x = m.Indices;
			if (rm)
			{
				x = new List<int>(m.Indices.Count);
				for (int i = 0; i + 2 < m.Indices.Count; i += 3)
				{
					bool no = gone!.Contains(i / 3);   // a deleted face stays as a point
					x.Add(m.Indices[i]);
					x.Add(m.Indices[no ? i : i + 1]);
					x.Add(m.Indices[no ? i : i + 2]);
				}
			}
			was[m] = (v, x);
			_liveEditQueue.Enqueue((item, m));
		}
	}

	/// <summary>Everything the editor draws that is not the level itself goes to the Game view: objects with the game's shaders, the rest as it looks here.</summary>
	private void SyncLive(GameView g)
	{
		if (!g.BeginLive())
		{
			return;
		}
		if (_liveFor != g)
		{
			_liveFor = g;
			_liveEditQueue.Clear();
			foreach (KeyValuePair<MapItem, Dictionary<MeshData, (List<Vector3> V, List<int> I)>> e in _liveEdits)
			{
				foreach (MeshData m in e.Value.Keys)
				{
					_liveEditQueue.Enqueue((e.Key, m));
				}
			}
		}
		_liveSkip.Clear();
		foreach (KeyValuePair<Spawner, MarkerEntry> kv in _markers)
		{
			Spawner s = kv.Key;
			bool filtered = _filterSpawners != null && !_filterSpawners.Contains(s);
			if (_hiddenSpawners.Contains(s))
			{
				continue;
			}
			string art = MapKit.PreviewArt(s);
			if (!filtered && _stagePose.TryGetValue(s, out (StagePoses.Skin Skin, StagePoses.Anim? Anim, int Frame) pose))
			{
				if (!string.IsNullOrEmpty(s.ArtGroup) && g.PlacePosed(s, s.SpawnerName ?? "", s.ArtGroup, kv.Value.Instance.Transform.ToMatrix(), pose.Skin, pose.Anim, pose.Frame))
				{
					_liveSkip.Add(kv.Value.Instance);
				}
				continue;
			}
			if (!filtered && !_stagePosed.ContainsKey(s) && _spawnerMat.TryGetValue(s, out ProjectMaterial? pm))
			{
				if (SyncObjectMaterial(g, s, kv.Value, pm, art))
				{
					_liveSkip.Add(kv.Value.Instance);
				}
				continue;
			}
			if (!kv.Value.UsesArtGroupMesh || _stagePosed.ContainsKey(s) || filtered || string.IsNullOrEmpty(art) || MapKit.Classify(s) is SpotKind.Respawn or SpotKind.Intro0 or SpotKind.Intro1)   // spawn points keep their team colour
			{
				continue;
			}
			if (g.Place(s, art, kv.Value.Instance.Transform.ToMatrix()))
			{
				_liveSkip.Add(kv.Value.Instance);
			}
		}
		while (_liveEditQueue.Count > 0)
		{
			(MapItem item, MeshData m) = _liveEditQueue.Dequeue();
			(List<Vector3> V, List<int> I) e = _liveEdits.TryGetValue(item, out Dictionary<MeshData, (List<Vector3> V, List<int> I)>? d) && d.TryGetValue(m, out (List<Vector3> V, List<int> I) q) ? q : (m.Vertices, m.Indices);
			g.Edit(item, m, e.V, e.I);
		}
		g.SendLamps(_gameLamps);
		SyncItemMaterials(g);
		SyncDcc(g);
		SyncPieces(g);
		List<(Mirror.CpuMesh, uint, int, Matrix4x4)>? list = null;
		if (_liveTick++ % 3 == 0)
		{
			list = _liveMeshes;
			list.Clear();
			foreach (ModelInstance inst in _scene.ContainedModelInstances)
			{
				if (!Mirror.Looks.TryGetValue(inst, out Mirror.Look look) || _liveSkip.Contains(inst) || _gridInst.Contains(inst) || !Mirror.Meshes.TryGetValue(inst.Mesh, out Mirror.CpuMesh? mesh))
				{
					continue;
				}
				bool marker = _instanceToSpawner.ContainsKey(inst);
				list.Add((mesh, look.Rgba, look.Style | (marker ? 0 : 4), look.World ?? inst.Transform.ToMatrix()));
			}
		}
		g.EndLive(list);
	}
}
