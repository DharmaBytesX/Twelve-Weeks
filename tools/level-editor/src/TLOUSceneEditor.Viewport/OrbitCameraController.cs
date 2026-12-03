using System;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Input;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.Environment.Input;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Editing;

namespace TLOUSceneEditor.Viewport;

public class OrbitCameraController
{
	private enum CameraGesture
	{
		None,
		Orbit,
		Pan,
		Zoom,
		Fly
	}

	private readonly Camera _camera;

	private readonly EditorSettings _settings;

	private readonly UIElement _viewportElement;

	private Location _orbitCenter = Location.Origin;

	private float _distance = 16f;

	private Angle _yaw = Angle.FromDegrees(45f);

	private Angle _pitch = Angle.FromDegrees(-30f);

	private Point? _lastCursorPosition;

	private CameraGesture _activeGesture;

	private long _lastTickTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

	private const float MinDistance = 0.5f;

	/// <summary>True while the right mouse button is held in the viewport (WASD / QE fly, Shift = faster).</summary>
	public bool IsFlying => _activeGesture == CameraGesture.Fly;

	public Location OrbitCenter => _orbitCenter;

	public float Distance => _distance;

	/// <summary>Unity hand tool (Q): left drag pans.</summary>
	public bool HandToolActive { get; set; }

	public bool IsOrthographic => _camera.ProjectionType == CameraProjectionType.Orthographic;

	/// <summary>Raised when the fly speed changes (scroll while flying).</summary>
	public event Action<float>? FlySpeedChanged;

	// ---- Unity manual pass (UNITY-MANUAL-GAPS-1201.md)

	/// <summary>Unity Lock View to Selected (Shift+F): while set, the orbit pivot follows this point every tick. Orbit / zoom keep it; pan, fly and arrow walking release it.</summary>
	public Func<Vector3?>? FollowTarget { get; set; }

	/// <summary>Raised when a camera move released the Lock View to Selected follow.</summary>
	public event Action? FollowReleased;

	/// <summary>Default vertical field of view of the scene camera (read at start, used when SceneCameraFov is 0).</summary>
	public float DefaultFovDegrees { get; private set; } = 60f;

	private Vector3 _flyVelocity;
	private float _flyHeldSeconds;

	/// <summary>Applies the Camera Settings (FOV, Dynamic Clipping / Near / Far) from the editor settings.</summary>
	public void ApplyCameraSettings()
	{
		float fov = _settings.SceneCameraFov > 0f ? _settings.SceneCameraFov : DefaultFovDegrees;
		_camera.VerticalFieldOfView = Angle.FromDegrees(Math.Clamp(fov, 4f, 160f));
		if (!_settings.SceneCameraDynamicClipping)
		{
			float near = Math.Clamp(_settings.SceneCameraNear, 0.001f, 100f);
			_camera.NearPlaneDistance = near;
			_camera.FarPlaneDistance = Math.Max(near * 2f, _settings.SceneCameraFar);
		}
		ApplyToCamera();
	}

	/// <summary>Unity Dynamic Clipping: near / far follow the pivot distance (near small when close, far covers the level).</summary>
	private void ApplyDynamicClipping()
	{
		_camera.NearPlaneDistance = Math.Clamp(_distance * 0.002f, 0.02f, 1f);
		_camera.FarPlaneDistance = Math.Max(4000f, _distance * 8f);
	}

	/// <summary>Arrow keys walk the camera (Unity): Up / Down forward / back on the ground plane, Left / Right pan. Shift = faster. Only while the cursor is over the scene.</summary>
	private void TickArrowWalk(float dt)
	{
		if (!CursorIsOverViewport() || Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
		{
			return;
		}
		if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)
		{
			return;
		}
		float f = (Keyboard.IsKeyDown(Key.Up) ? 1f : 0f) - (Keyboard.IsKeyDown(Key.Down) ? 1f : 0f);
		float r = (Keyboard.IsKeyDown(Key.Right) ? 1f : 0f) - (Keyboard.IsKeyDown(Key.Left) ? 1f : 0f);
		if (f == 0f && r == 0f)
		{
			return;
		}
		WalkBy(f, r, dt);
	}

	/// <summary>One arrow-walk step (also used by the self-test): forward / right in units of the walk speed times dt.</summary>
	public void WalkBy(float forward, float right, float dt)
	{
		Direction view = ViewDirectionFromAngles();
		Vector3 fwd = new Vector3(view.X, 0f, view.Z);
		if (fwd.LengthSquared() < 1E-6f)
		{
			fwd = new Vector3(0f, 0f, 1f);
		}
		fwd = Vector3.Normalize(fwd);
		Direction rd = view.Cross(Direction.Up);
		Vector3 rv = new Vector3(rd.X, rd.Y, rd.Z);
		float speed = MathF.Max(2f, _distance * 0.6f) * ((Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift)) ? 4f : 1f);
		Vector3 m = (fwd * forward + rv * right) * speed * dt;
		_orbitCenter = new Location(_orbitCenter.X + m.X, _orbitCenter.Y + m.Y, _orbitCenter.Z + m.Z);
		_animating = false;
		ReleaseFollow();
		ApplyToCamera();
	}

	private void ReleaseFollow()
	{
		if (FollowTarget != null)
		{
			FollowTarget = null;
			FollowReleased?.Invoke();
		}
	}

	/// <summary>Unity "Align View to Selected": keeps the pivot distance and view direction, moves the pivot to the point (animated).</summary>
	public void LookAtPoint(Location center)
	{
		StartAnimation(center, _distance, _yaw.Degrees, _pitch.Degrees);
	}

	/// <summary>Current camera position and view direction (Align With View).</summary>
	public (Vector3 Position, Vector3 Forward) ViewPose()
	{
		Direction d = ViewDirectionFromAngles();
		Location p = _orbitCenter - d * _distance;
		return (new Vector3(p.X, p.Y, p.Z), new Vector3(d.X, d.Y, d.Z));
	}

	// smooth framing / view snapping (Unity animates the scene camera)
	private bool _animating;
	private float _animT;
	private Location _animFromCenter;
	private Location _animToCenter;
	private float _animFromDistance;
	private float _animToDistance;
	private float _animFromYaw;
	private float _animToYaw;
	private float _animFromPitch;
	private float _animToPitch;
	private const float AnimSeconds = 0.25f;

	/// <summary>T2R_EDITOR_CAMTRACE=1: who moves the scene camera.</summary>
	private static readonly bool TraceOn = Environment.GetEnvironmentVariable("T2R_EDITOR_CAMTRACE") == "1";

	private static void Trace(string what)
	{
		if (TraceOn)
		{
			TLOUSceneEditor.Core.Log.Info("camera: " + what + " from " + string.Join(" < ", new System.Diagnostics.StackTrace(2).GetFrames().Take(6).Select(f => f.GetMethod()?.Name)));
		}
	}

	private void StartAnimation(Location toCenter, float toDistance, float toYawDeg, float toPitchDeg)
	{
		Trace("animate to " + toCenter + " distance " + toDistance);
		_animFromCenter = _orbitCenter;
		_animFromDistance = _distance;
		_animFromYaw = _yaw.Degrees;
		_animFromPitch = _pitch.Degrees;
		_animToCenter = toCenter;
		_animToDistance = toDistance;
		float dy = toYawDeg - _animFromYaw;
		dy = ((dy % 360f) + 540f) % 360f - 180f;
		_animToYaw = _animFromYaw + dy;
		_animToPitch = toPitchDeg;
		_animT = 0f;
		_animating = true;
	}

	private void TickAnimation(float dt)
	{
		if (!_animating)
		{
			return;
		}
		_animT = Math.Min(1f, _animT + dt / AnimSeconds);
		float k = 1f - (1f - _animT) * (1f - _animT) * (1f - _animT);
		_orbitCenter = new Location(_animFromCenter.X + (_animToCenter.X - _animFromCenter.X) * k, _animFromCenter.Y + (_animToCenter.Y - _animFromCenter.Y) * k, _animFromCenter.Z + (_animToCenter.Z - _animFromCenter.Z) * k);
		_distance = _animFromDistance + (_animToDistance - _animFromDistance) * k;
		_yaw = Angle.FromDegrees(_animFromYaw + (_animToYaw - _animFromYaw) * k);
		_pitch = Angle.FromDegrees(_animFromPitch + (_animToPitch - _animFromPitch) * k);
		if (_animT >= 1f)
		{
			_animating = false;
		}
	}

	/// <summary>Looks along a world direction (axis gizmo clicks): animated, keeps the pivot.</summary>
	public void LookAlong(Vector3 direction)
	{
		direction = Vector3.Normalize(direction);
		float bestYaw = _yaw.Degrees;
		float bestPitch = _pitch.Degrees;
		float best = float.MaxValue;
		for (int pass = 0; pass < 3; pass++)
		{
			float step = pass == 0 ? 5f : pass == 1 ? 0.5f : 0.05f;
			float span = pass == 0 ? 180f : pass == 1 ? 5f : 0.5f;
			float cy = pass == 0 ? 0f : bestYaw;
			float cp = pass == 0 ? 0f : bestPitch;
			float pLo = pass == 0 ? -89.9f : Math.Max(cp - span, -89.9f);
			float pHi = pass == 0 ? 89.9f : Math.Min(cp + span, 89.9f);
			for (float y = cy - span; y <= cy + span; y += step)
			{
				for (float pch = pLo; pch <= pHi; pch += step)
				{
					Direction d = DirectionFromAngles(Angle.FromDegrees(y), Angle.FromDegrees(pch));
					float err = (new Vector3(d.X, d.Y, d.Z) - direction).LengthSquared();
					if (err < best)
					{
						best = err;
						bestYaw = y;
						bestPitch = pch;
					}
				}
			}
		}
		StartAnimation(_orbitCenter, _distance, bestYaw, Math.Clamp(bestPitch, -89.9f, 89.9f));
	}

	public void SetOrthographic(bool ortho)
	{
		_camera.ProjectionType = ortho ? CameraProjectionType.Orthographic : CameraProjectionType.Perspective;
		ApplyToCamera();
	}

	public OrbitCameraController(Camera camera, EditorSettings settings, UIElement viewportElement)
	{
		_camera = camera;
		_settings = settings;
		_viewportElement = viewportElement;
		DefaultFovDegrees = camera.VerticalFieldOfView.Degrees;
		ApplyToCamera();
	}

	/// <summary>True once the Camera Settings window / settings took over near / far (before that the renderer keeps its own 4000 m far plane and default near).</summary>
	private bool _clipManaged;

	/// <summary>Turns on settings-driven clipping (called once after start when the settings differ from the defaults, and by the Camera Settings window).</summary>
	public void ManageClipping()
	{
		_clipManaged = true;
		ApplyCameraSettings();
	}

	public void Tick(ILatestKeyboardAndMouseInputRetriever input)
	{
		long nowStamp = System.Diagnostics.Stopwatch.GetTimestamp();
		float dt = Math.Clamp((float)((nowStamp - _lastTickTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency), 0f, 0.1f);
		_lastTickTimestamp = nowStamp;
		CameraGesture cameraGesture = (_activeGesture = ReadGesture());
		if (cameraGesture != CameraGesture.None)
		{
			_animating = false;
		}
		TickAnimation(dt);
		if (cameraGesture == CameraGesture.Pan || cameraGesture == CameraGesture.Fly)
		{
			ReleaseFollow();
		}
		if (cameraGesture == CameraGesture.None)
		{
			TickArrowWalk(dt);
		}
		if (FollowTarget != null && FollowTarget() is Vector3 ft)
		{
			_animating = false;
			_orbitCenter = new Location(ft.X, ft.Y, ft.Z);
		}
		Vector2 vector = ConsumeCursorDelta(cameraGesture != CameraGesture.None);
		if (cameraGesture != CameraGesture.Fly)
		{
			_flyVelocity = Vector3.Zero;
			_flyHeldSeconds = 0f;
		}
		switch (cameraGesture)
		{
		case CameraGesture.Fly:
			TickFly(vector, dt);
			break;
		case CameraGesture.Orbit:
			_yaw += Angle.FromDegrees((0f - vector.X) * 0.4f * _settings.CameraOrbitSensitivity);
			_pitch += Angle.FromDegrees((0f - vector.Y) * 0.4f * _settings.CameraOrbitSensitivity);
			_pitch = Angle.FromDegrees(Math.Clamp(_pitch.Degrees, -89f, 89f));
			break;
		case CameraGesture.Pan:
		{
			float num = _distance * 0.0016f * _settings.CameraPanSensitivity;
			Direction direction = _camera.ViewDirection.Cross(_camera.UpDirection);
			_orbitCenter += direction * ((0f - vector.X) * num) + _camera.UpDirection * (vector.Y * num);
			break;
		}
		case CameraGesture.Zoom:
			Zoom((vector.X - vector.Y) * 0.01f * _settings.CameraZoomSensitivity);
			break;
		}
		int mouseScrollWheelDelta = input.MouseScrollWheelDelta;
		if (mouseScrollWheelDelta != 0 && cameraGesture == CameraGesture.Fly)
		{
			// Unity: scroll while flying changes the fly speed
			float m = _settings.FlySpeedMultiplier <= 0f ? 1f : _settings.FlySpeedMultiplier;
			// clamped to Camera Settings Speed Min / Max
			float lo = Math.Clamp(_settings.SceneCameraSpeedMin, 0.01f, 98f);
			float hi = Math.Clamp(_settings.SceneCameraSpeedMax, lo + 0.01f, 99f);
			m = Math.Clamp(m * MathF.Pow(1.25f, -mouseScrollWheelDelta), lo, hi);
			_settings.FlySpeedMultiplier = m;
			FlySpeedChanged?.Invoke(m);
		}
		else if (mouseScrollWheelDelta != 0 && WheelHook != null && WheelHook(mouseScrollWheelDelta))
		{
			// consumed by armed marker placement (the wheel turns the marker, the camera does not zoom)
		}
		else if (mouseScrollWheelDelta != 0)
		{
			_animating = false;
			Zoom((float)mouseScrollWheelDelta * 0.1f * _settings.CameraZoomSensitivity);
		}
		ApplyToCamera();
	}

	/// <summary>Set while a marker is armed for placement: gets the wheel delta, true = used (no zoom).</summary>
	public Func<int, bool>? WheelHook;

	private CameraGesture ReadGesture()
	{
		if (_activeGesture != CameraGesture.None)
		{
			if (ButtonForGesture(_activeGesture) != MouseButtonState.Pressed)
			{
				return CameraGesture.None;
			}
			return _activeGesture;
		}
		if (!CursorIsOverViewport())
		{
			return CameraGesture.None;
		}
		bool flag = Keyboard.IsKeyDown(Key.LeftAlt) || Keyboard.IsKeyDown(Key.RightAlt);
		if (Mouse.MiddleButton == MouseButtonState.Pressed)
		{
			return CameraGesture.Pan;
		}
		if (HandToolActive && !flag && Mouse.LeftButton == MouseButtonState.Pressed)
		{
			return CameraGesture.Pan;
		}
		if (!flag)
		{
			return (Mouse.RightButton == MouseButtonState.Pressed) ? CameraGesture.Fly : CameraGesture.None;
		}
		if (Mouse.LeftButton == MouseButtonState.Pressed)
		{
			return CameraGesture.Orbit;
		}
		if (Mouse.RightButton == MouseButtonState.Pressed)
		{
			return CameraGesture.Zoom;
		}
		return CameraGesture.None;
	}

	private MouseButtonState ButtonForGesture(CameraGesture gesture)
	{
		return gesture switch
		{
			CameraGesture.Pan => (Mouse.MiddleButton == MouseButtonState.Pressed || (HandToolActive && Mouse.LeftButton == MouseButtonState.Pressed)) ? MouseButtonState.Pressed : MouseButtonState.Released, 
			CameraGesture.Orbit => Mouse.LeftButton, 
			CameraGesture.Zoom => Mouse.RightButton, 
			CameraGesture.Fly => Mouse.RightButton, 
			_ => MouseButtonState.Released, 
		};
	}

	private bool CursorIsOverViewport()
	{
		if (!_viewportElement.IsVisible || !_viewportElement.IsMouseOver)
		{
			return false;
		}
		Window window = Window.GetWindow(_viewportElement);
		if (window == null || !window.IsActive)
		{
			return false;
		}
		if (_viewportElement.IsMouseCaptured)
		{
			Point position = Mouse.GetPosition(_viewportElement);
			if (!new Rect(_viewportElement.RenderSize).Contains(position))
			{
				return false;
			}
		}
		return true;
	}

	private Vector2 ConsumeCursorDelta(bool gestureActive)
	{
		if (System.Windows.PresentationSource.FromVisual(_viewportElement) == null)   // re-docking a panel (the hierarchy) detaches the viewport for a frame - PointToScreen threw and crashed the editor
		{
			_lastCursorPosition = null;
			return Vector2.Zero;
		}
		Point value = _viewportElement.PointToScreen(Mouse.GetPosition(_viewportElement));
		Point? lastCursorPosition = _lastCursorPosition;
		_lastCursorPosition = (gestureActive ? new Point?(value) : ((Point?)null));
		if (!gestureActive || !lastCursorPosition.HasValue)
		{
			return Vector2.Zero;
		}
		return new Vector2((float)(value.X - lastCursorPosition.Value.X), (float)(value.Y - lastCursorPosition.Value.Y));
	}

	/// <summary>Scroll / drag zoom with no hard floor: once the pivot distance reaches MinDistance, further zoom-in dollies the pivot forward through the scene.</summary>
	private void Zoom(float amount)
	{
		if (amount >= 0f)
		{
			_distance = Math.Min(_distance * (1f + amount), 3500f);
			return;
		}
		float step = MathF.Max(_distance, 1f) * (-amount);
		if (_distance - step >= MinDistance)
		{
			_distance -= step;
			return;
		}
		float remaining = step - MathF.Max(_distance - MinDistance, 0f);
		_distance = MinDistance;
		_orbitCenter += ViewDirectionFromAngles() * remaining;
	}

	private void TickFly(Vector2 mouseDelta, float dt)
	{
		Location position = _camera.Position;
		_yaw += Angle.FromDegrees((0f - mouseDelta.X) * 0.4f * _settings.CameraOrbitSensitivity);
		_pitch += Angle.FromDegrees((0f - mouseDelta.Y) * 0.4f * _settings.CameraOrbitSensitivity);
		_pitch = Angle.FromDegrees(Math.Clamp(_pitch.Degrees, -89f, 89f));
		Direction view = ViewDirectionFromAngles();
		Direction right = view.Cross(Direction.Up);
		Vector3 move = Vector3.Zero;
		if (Keyboard.IsKeyDown(Key.W)) move += new Vector3(view.X, view.Y, view.Z);
		if (Keyboard.IsKeyDown(Key.S)) move -= new Vector3(view.X, view.Y, view.Z);
		if (Keyboard.IsKeyDown(Key.D)) move += new Vector3(right.X, right.Y, right.Z);
		if (Keyboard.IsKeyDown(Key.A)) move -= new Vector3(right.X, right.Y, right.Z);
		if (Keyboard.IsKeyDown(Key.E)) move += new Vector3(0f, 1f, 0f);
		if (Keyboard.IsKeyDown(Key.Q)) move -= new Vector3(0f, 1f, 0f);
		float mult = _settings.FlySpeedMultiplier <= 0f ? 1f : _settings.FlySpeedMultiplier;
		float speed = 8f * mult * ((Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift)) ? 4f : 1f);
		Vector3 want = Vector3.Zero;
		if (move.LengthSquared() > 0f)
		{
			// Unity Camera Acceleration: the speed keeps growing while a move key is held
			_flyHeldSeconds += dt;
			float accel = _settings.SceneCameraAcceleration ? Math.Min(1f + _flyHeldSeconds * 0.75f, 6f) : 1f;
			want = Vector3.Normalize(move) * speed * accel;
		}
		else
		{
			_flyHeldSeconds = 0f;
		}
		if (_settings.SceneCameraEasing)
		{
			// Unity Camera Easing: ease in / out of the motion (time constant 0.12 s)
			float k = 1f - MathF.Exp(-dt / 0.12f);
			_flyVelocity += (want - _flyVelocity) * k;
		}
		else
		{
			_flyVelocity = want;
		}
		if (_flyVelocity.LengthSquared() > 1E-8f)
		{
			Vector3 step = _flyVelocity * dt;
			position = new Location(position.X + step.X, position.Y + step.Y, position.Z + step.Z);
		}
		_orbitCenter = position + view * _distance;
	}

	public bool IsControllingCamera(ILatestKeyboardAndMouseInputRetriever input)
	{
		return ReadGesture() != CameraGesture.None;
	}

	private Direction ViewDirectionFromAngles()
	{
		return DirectionFromAngles(_yaw, _pitch);
	}

	private static Direction DirectionFromAngles(Angle yaw, Angle pitch)
	{
		Rotation rotation = Direction.Up % yaw;
		Direction direction = (Direction.Forward * rotation).Cross(Direction.Up);
		return Direction.Forward * rotation * (direction % pitch);
	}

	private void ApplyToCamera()
	{
		if (_clipManaged && _settings.SceneCameraDynamicClipping && _camera.ProjectionType != CameraProjectionType.Orthographic)
		{
			ApplyDynamicClipping();
		}
		Direction direction2 = ViewDirectionFromAngles();
		_camera.Position = _orbitCenter - direction2 * _distance;
		_camera.SetViewAndUpDirection(direction2, Direction.Up);
		if (_camera.ProjectionType == CameraProjectionType.Orthographic)
		{
			_camera.OrthographicHeight = MathF.Max(0.5f, 2f * _distance * MathF.Tan(_camera.VerticalFieldOfView.Radians * 0.5f));
		}
	}

	public void Frame(Location center, float radius)
	{
		float x = _camera.VerticalFieldOfView.Radians * 0.5f;
		float dist = Math.Clamp(radius / MathF.Max(MathF.Tan(x), 0.1f) * 1.2f, 1f, 4000f);
		StartAnimation(center, dist, _yaw.Degrees, _pitch.Degrees);
	}

	/// <summary>Immediate (not animated) framing.</summary>
	public void FrameNow(Location center, float radius)
	{
		_animating = false;
		_orbitCenter = center;
		float x = _camera.VerticalFieldOfView.Radians * 0.5f;
		_distance = Math.Clamp(radius / MathF.Max(MathF.Tan(x), 0.1f) * 1.2f, 1f, 4000f);
		ApplyToCamera();
	}

	/// <summary>Puts the editor camera exactly at `position` looking along `direction` (CUSTOMIZE stage: leaving the camera preview at the stage camera).</summary>
	public void PlaceAt(Location position, Vector3 direction)
	{
		direction = Vector3.Normalize(direction);
		float bestYaw = 0f, bestPitch = 0f, best = float.MaxValue;
		for (int pass = 0; pass < 3; pass++)
		{
			float step = pass == 0 ? 5f : pass == 1 ? 0.5f : 0.05f;
			float span = pass == 0 ? 180f : pass == 1 ? 5f : 0.5f;
			float cy = pass == 0 ? 0f : bestYaw, cp = pass == 0 ? 0f : bestPitch;
			float pLo = pass == 0 ? -89.9f : Math.Max(cp - span, -89.9f), pHi = pass == 0 ? 89.9f : Math.Min(cp + span, 89.9f);
			for (float y = cy - span; y <= cy + span; y += step)
			{
				for (float pch = pLo; pch <= pHi; pch += step)
				{
					Direction d = DirectionFromAngles(Angle.FromDegrees(y), Angle.FromDegrees(pch));
					float err = (new Vector3(d.X, d.Y, d.Z) - direction).LengthSquared();
					if (err < best)
					{
						best = err;
						bestYaw = y;
						bestPitch = pch;
					}
				}
			}
		}
		Trace("place at " + position + " direction " + direction + " yaw " + bestYaw + " pitch " + bestPitch);
		_animating = false;
		_yaw = Angle.FromDegrees(bestYaw);
		_pitch = Angle.FromDegrees(Math.Clamp(bestPitch, -89.9f, 89.9f));
		_distance = 2f;
		_orbitCenter = position + ViewDirectionFromAngles() * _distance;
		ApplyToCamera();
	}

	public void SetOrbitCenter(Location center)
	{
		_orbitCenter = center;
		ApplyToCamera();
	}
}
