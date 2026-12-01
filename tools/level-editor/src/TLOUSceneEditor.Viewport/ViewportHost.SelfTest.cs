using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>
/// in-app check of the Unity Center / Pivot group handle (T2R_EDITOR_SELFTEST=group): drives the real gizmo drag handlers with set handle transforms,
/// so no mouse input or window focus is needed. Expects 3 selected marker spawners at (0,0,0), (4,0,0), (0,0,4) with no rotation.
/// </summary>
public sealed partial class ViewportHost
{
	public List<string> SelfTestGroup(IReadOnlyList<Spawner> sp)
	{
		List<string> rep = new List<string>();
		int fails = 0;
		void Check(bool ok, string what)
		{
			rep.Add((ok ? "PASS " : "FAIL ") + what);
			if (!ok)
			{
				fails++;
			}
		}
		static string V(Vector3 v) => $"({v.X:0.###}, {v.Y:0.###}, {v.Z:0.###})";
		static bool Near(Vector3 a, Vector3 b) => (a - b).Length() < 0.002f;
		static bool SameRot(Quaternion a, Quaternion b) => MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))) > 0.99999f;

		Vector3[] p0 = sp.Select(s => s.Position).ToArray();
		Quaternion[] r0 = sp.Select(s => s.EffectiveRotationQuaternion).ToArray();
		Vector3[] s0 = sp.Select(s => s.Scale).ToArray();
		Check(sp.All(s => _markers.ContainsKey(s)), "all 3 test objects have markers");
		Check(_document.Selection.Count == sp.Count, $"selection holds {_document.Selection.Count} objects");

		void Drag(ModelInstance inst, Vector3 pos, Quaternion rot, Vector3 scl)
		{
			OnGizmoDragStarted(inst);
			inst.SetTransform(new Transform(new Vect(pos.X, pos.Y, pos.Z), rot, new Vect(scl.X, scl.Y, scl.Z)));
			OnGizmoTransformChanged(inst);
			OnGizmoDragEnded(inst);
		}
		void UndoAndCheck(string what)
		{
			_document.Undo.Undo();
			bool back = true;
			for (int i = 0; i < sp.Count; i++)
			{
				back &= Near(sp[i].Position, p0[i]) && SameRot(sp[i].EffectiveRotationQuaternion, r0[i]) && Near(sp[i].Scale, s0[i]);
			}
			Check(back, what + ": one Ctrl+Z restores all 3 objects");
		}
		ModelInstance? Proxy()
		{
			_groupRepark = true;
			UpdateGroupHandle();
			return _groupProxy ? _proxyInst : null;
		}

		Vector3 c = GroupCentre(sp.ToList());
		Quaternion q90 = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);

		// 1. Center + Global, rotate 90 deg about world Y: the group swings around its centre, each object also turns 90 deg
		HandleAtCenter = true;
		Orientation = GizmoOrientation.World;
		Mode = GizmoMode.Rotation;
		ModelInstance? h = Proxy();
		Check(h.HasValue, "Center: 2+ selected = one group handle");
		if (h.HasValue)
		{
			Location hp = h.Value.Position;
			Check(Near(new Vector3(hp.X, hp.Y, hp.Z), c), $"Center: handle at the selection centre {V(c)} (is {V(new Vector3(hp.X, hp.Y, hp.Z))})");
			Check(SameRot(h.Value.RotationQuaternion, Quaternion.Identity), "Center + Global: handle axes = world axes");
			Drag(h.Value, c, q90, Vector3.One);
			bool ok = true;
			string got = "";
			for (int i = 0; i < sp.Count; i++)
			{
				Vector3 want = c + Vector3.Transform(p0[i] - c, q90);
				ok &= Near(sp[i].Position, want) && SameRot(sp[i].EffectiveRotationQuaternion, q90 * r0[i]);
				got += $" {sp[i].SpawnerName} {V(sp[i].Position)} want {V(want)};";
			}
			Check(ok, "Center + Global rotate 90: objects orbit the centre and turn 90 deg." + got);
			UndoAndCheck("Center + Global rotate");
		}

		// 2. Center, scale x2: offsets from the centre double, every object's scale doubles
		Mode = GizmoMode.Scaling;
		h = Proxy();
		if (h.HasValue)
		{
			Drag(h.Value, c, Quaternion.Identity, new Vector3(2, 2, 2));
			bool ok = true;
			for (int i = 0; i < sp.Count; i++)
			{
				ok &= Near(sp[i].Position, c + (p0[i] - c) * 2f) && Near(sp[i].Scale, s0[i] * 2f);
			}
			Check(ok, "Center scale x2: spread and size double around the centre");
			UndoAndCheck("Center scale");
		}

		// 3. Center, move: all move by the same delta
		Mode = GizmoMode.Translation;
		h = Proxy();
		if (h.HasValue)
		{
			Vector3 d = new Vector3(1, 2, 3);
			Drag(h.Value, c + d, Quaternion.Identity, Vector3.One);
			bool ok = true;
			for (int i = 0; i < sp.Count; i++)
			{
				ok &= Near(sp[i].Position, p0[i] + d) && SameRot(sp[i].EffectiveRotationQuaternion, r0[i]);
			}
			Check(ok, "Center move: every object moves by the handle delta, no turn");
			UndoAndCheck("Center move");
		}

		// 4. Center + Local: the handle takes the active object's axes; turning about the handle's local X swings the group around that axis
		Spawner active = sp[1];
		Quaternion qa = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4f);
		active.RotationEuler = EulerMath.QuaternionToEulerDegrees(qa);
		if (_markers.TryGetValue(active, out MarkerEntry ae))
		{
			ApplyMarkerTransform(active, ae);
		}
		Quaternion[] r1 = sp.Select(s => s.EffectiveRotationQuaternion).ToArray();
		_document.SelectMany(sp, active);
		Orientation = GizmoOrientation.Local;
		Mode = GizmoMode.Rotation;
		h = Proxy();
		if (h.HasValue)
		{
			Check(SameRot(h.Value.RotationQuaternion, active.EffectiveRotationQuaternion), "Center + Local: handle axes = the active object's axes");
			Quaternion rot0 = h.Value.RotationQuaternion;
			Quaternion rot1 = rot0 * Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f);   // 90 deg about the handle's own X
			Drag(h.Value, c, rot1, Vector3.One);
			Quaternion dq = Quaternion.Normalize(rot1 * Quaternion.Inverse(rot0));
			bool ok = true;
			for (int i = 0; i < sp.Count; i++)
			{
				ok &= Near(sp[i].Position, c + Vector3.Transform(p0[i] - c, dq)) && SameRot(sp[i].EffectiveRotationQuaternion, dq * r1[i]);
			}
			Check(ok, "Center + Local rotate 90 about local X: group swings around the tilted axis");
			_document.Undo.Undo();
		}
		active.RotationEuler = Vector3.Zero;
		if (_markers.TryGetValue(active, out ae))
		{
			ApplyMarkerTransform(active, ae);
		}
		Orientation = GizmoOrientation.World;

		// 5. Pivot: no group handle; turning the active object's handle turns every object in place
		HandleAtCenter = false;
		Check(!_groupProxy, "Pivot: no group handle");
		if (_markers.TryGetValue(active, out ae))
		{
			ModelInstance inst = ae.Instance;
			Location ip = inst.Position;
			Drag(inst, new Vector3(ip.X, ip.Y, ip.Z), q90, Vector3.One);
			bool ok = true;
			string got = "";
			for (int i = 0; i < sp.Count; i++)
			{
				ok &= Near(sp[i].Position, p0[i]) && SameRot(sp[i].EffectiveRotationQuaternion, q90 * r0[i]);
				got += $" {sp[i].SpawnerName} {V(sp[i].Position)};";
			}
			Check(ok, "Pivot rotate 90: every object turns in place, none moves." + got);
			UndoAndCheck("Pivot rotate");
		}
		HandleAtCenter = true;
		Check(Proxy().HasValue, "back to Center: group handle again");
		rep.Insert(0, fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
		return rep;
	}
}
