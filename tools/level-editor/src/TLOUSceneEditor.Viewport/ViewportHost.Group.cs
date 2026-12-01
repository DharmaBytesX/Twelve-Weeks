using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>
/// Unity handle position (Center / Pivot) for multi-selections.
/// Center: with two or more objects selected the handle sits at the centre of the selection and move / rotate / scale act on the selection as ONE group
/// (rotating swings every object around that centre, like Unity). Global = the handle's axes are the world axes; Local = the axes of the active (last
/// selected) object. Pivot: the handle stays on the active object and every object turns / scales in place (the behaviour before ).
/// The group handle is the same proxy instance Collision / Geometry / level-object editing use; it is only taken while none of those owns it.
/// </summary>
public sealed partial class ViewportHost
{
	private bool _groupProxy;
	private string _groupSig = "";
	private bool _groupRepark;
	private bool _groupDragging;
	private Vector3 _groupPivot0;
	private Quaternion _groupRot0 = Quaternion.Identity;
	private readonly List<Spawner> _groupMembers = new List<Spawner>();
	private readonly Dictionary<Spawner, DragStartState> _groupStart = new Dictionary<Spawner, DragStartState>();

	/// <summary>True = Unity "Center" (group handle), false = "Pivot".</summary>
	public bool HandleAtCenter
	{
		get => !string.Equals(_settings.HandlePivot, "Pivot", StringComparison.OrdinalIgnoreCase);
		set
		{
			_settings.HandlePivot = value ? "Center" : "Pivot";
			_groupSig = "";
			UpdateGroupHandle();
			if (!_groupProxy)
			{
				SyncGizmoToPrimary();
			}
		}
	}

	/// <summary>The handle orientation changed (Local / Global): the group handle takes the new axes.</summary>
	public void RefreshGroupHandle()
	{
		_groupSig = "";
		UpdateGroupHandle();
	}

	private bool GroupHandleWanted(out List<Spawner> members)
	{
		members = _document.Selection.Where(s => _markers.ContainsKey(s)).ToList();
		if (!HandleAtCenter || members.Count < 2)
		{
			return false;
		}
		// another tool owns the proxy handle (collision / geometry edit, level objects, detach) or level items are selected
		if (_colEditActive || ProxyModal || ProxyKeep || _detachInst.HasValue || _mapSel.Count > 0)
		{
			return false;
		}
		return !(_proxyInst.HasValue && !_groupProxy);
	}

	private Vector3 GroupCentre(List<Spawner> members)
	{
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		foreach (Spawner s in members)
		{
			lo = Vector3.Min(lo, s.Position);
			hi = Vector3.Max(hi, s.Position);
		}
		return (lo + hi) * 0.5f;
	}

	/// <summary>Creates, moves or removes the group handle for the current selection. Returns true when the group handle is the gizmo selection.</summary>
	private bool _groupBusy;

	private bool UpdateGroupHandle()
	{
		if (_groupDragging || _gizmo.IsDragging || _groupBusy)
		{
			return _groupProxy;
		}
		_groupBusy = true;
		try
		{
			return UpdateGroupHandleCore();
		}
		finally
		{
			_groupBusy = false;
		}
	}

	private bool UpdateGroupHandleCore()
	{
		if (!GroupHandleWanted(out List<Spawner> members))
		{
			if (_groupProxy)
			{
				_groupProxy = false;
				_groupSig = "";
				EndProxy();
			}
			return false;
		}
		Spawner active = _document.Selected ?? members[^1];
		bool local = _gizmo.Orientation == GizmoOrientation.Local;
		string sig = string.Join("|", members.Select(m => m.GetHashCode().ToString())) + (local ? "L" : "G") + "@" + active.GetHashCode();
		if (_groupProxy && _proxyInst.HasValue && sig == _groupSig && !_groupRepark)
		{
			_gizmo.Select(_proxyInst.Value);
			return true;
		}
		Vector3 c = GroupCentre(members);
		Quaternion r = local ? active.EffectiveRotationQuaternion : Quaternion.Identity;
		if (!BeginProxy(c))
		{
			_groupProxy = false;
			return false;
		}
		if (local && _proxyInst.HasValue)
		{
			_proxyInst.Value.SetTransform(new Transform(new Vect(c.X, c.Y, c.Z), r, new Vect(1, 1, 1)));
			_gizmo.Select(_proxyInst.Value);
		}
		_groupProxy = true;
		_groupSig = sig;
		_groupRepark = false;
		return true;
	}

	private void GroupDragStarted()
	{
		_groupDragging = true;
		ProxyXform(out _groupPivot0, out _groupRot0, out _);
		_groupMembers.Clear();
		_groupStart.Clear();
		foreach (Spawner s in _document.Selection)
		{
			if (_markers.ContainsKey(s))
			{
				_groupMembers.Add(s);
				_groupStart[s] = new DragStartState(s.Position, s.RotationEuler, s.Scale, s.SourceRotationQuaternion, s.EffectiveRotationQuaternion);
			}
		}
	}

	private void GroupDragChanged()
	{
		if (!_groupDragging)
		{
			return;
		}
		ProxyXform(out Vector3 pos, out Quaternion rot, out Vector3 scl);
		rot = Quaternion.Normalize(rot);
		Quaternion dq = Quaternion.Normalize(rot * Quaternion.Inverse(_groupRot0));
		if (!float.IsFinite(dq.X) || !float.IsFinite(dq.Y) || !float.IsFinite(dq.Z) || !float.IsFinite(dq.W))
		{
			return;
		}
		bool turned = MathF.Abs(dq.W) < 0.9999999f;
		bool scaling = _gizmo.Mode == GizmoMode.Scaling;
		Vector3 s = scaling ? SnapScale(scl) : Vector3.One;
		Quaternion inv0 = Quaternion.Inverse(_groupRot0);
		foreach (Spawner m in _groupMembers)
		{
			if (!_groupStart.TryGetValue(m, out DragStartState st))
			{
				continue;
			}
			// offset from the handle in the handle's own axes, scaled, then put back with the handle's current rotation
			Vector3 o = Vector3.Transform(st.Position - _groupPivot0, inv0) * s;
			m.Position = pos + Vector3.Transform(o, rot);
			if (turned)
			{
				m.RotationEuler = EulerMath.QuaternionToEulerDegrees(Quaternion.Normalize(dq * st.EffectiveQuat));
			}
			else
			{
				m.RotationEuler = st.Rotation;
				m.SourceRotationQuaternion = st.SourceQuat;
			}
			if (scaling)
			{
				m.Scale = st.Scale * s;
			}
			if (_markers.TryGetValue(m, out MarkerEntry e))
			{
				ApplyMarkerTransform(m, e);
			}
			_document.NotifyChanged(m);
		}
	}

	private void GroupDragEnded()
	{
		if (!_groupDragging)
		{
			return;
		}
		_groupDragging = false;
		List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> list = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)>();
		foreach (Spawner m in _groupMembers)
		{
			if (_groupStart.TryGetValue(m, out DragStartState st) && (m.Position != st.Position || m.RotationEuler != st.Rotation || m.Scale != st.Scale || m.SourceRotationQuaternion != st.SourceQuat))
			{
				list.Add((m, st.Position, st.Rotation, st.Scale, st.SourceQuat));
			}
		}
		if (list.Count > 0)
		{
			_document.RecordTransformEdits(list);
		}
		_groupMembers.Clear();
		_groupStart.Clear();
		_groupRepark = true;   // a fresh handle at the new centre once the gizmo has finished this drag (Tick)
	}

	/// <summary>Called every frame: re-parks the group handle after a drag / undo moved the selection.</summary>
	private void GroupTick()
	{
		if (_groupProxy && !_gizmo.IsDragging && !_groupDragging)
		{
			if (!_groupRepark && _proxyInst.HasValue && _frameCount % 15 == 0 && GroupHandleWanted(out List<Spawner> members))
			{
				// the selection moved without the handle (undo, inspector edit, snap): follow it
				Location p = _proxyInst.Value.Position;
				if ((GroupCentre(members) - new Vector3(p.X, p.Y, p.Z)).LengthSquared() > 1e-6f)
				{
					_groupRepark = true;
				}
			}
			if (_groupRepark)
			{
				UpdateGroupHandle();
			}
		}
	}
}
