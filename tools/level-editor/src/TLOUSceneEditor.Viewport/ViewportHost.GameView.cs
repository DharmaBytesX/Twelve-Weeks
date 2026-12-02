using System;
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
		return _gameView != null;
	}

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
}
