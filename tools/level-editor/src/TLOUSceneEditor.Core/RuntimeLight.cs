using System;
using System.Numerics;

namespace TLOUSceneEditor.Core;

/// <summary>one runtime (realtime) light of a level pak's LIGHT_TABLE_1 (format 0xb). The game lights these per frame on top of the
/// baked lightmap. Item payload (item + 0x30): +0x00 u32 version 0xb, +0x18 u32 light count, +0x38 pointer to the records, 100 bytes each:
/// +0x00 colour rgb, +0x0C position, +0x18 direction (unit, the cone axis), +0x24 position again, +0x30 u16 kind (0x0a), u16 flags,
/// +0x34 range (m), +0x38 near (0.02), +0x3C / +0x40 size (not used here), +0x44 intensity, +0x54 cone half angle (rad),
/// +0x58 cone penumbra (rad). The houses set: 9 lights in t2r-assault-level-layout-1 (door fills "neighbor-door-RTShape-*"),
/// none in the res-neighborhood-fight-houses layers. Units are the game's; the bake and the viewport scale them (T2R_EDITOR_LMLIGHT 4th value).</summary>
public readonly record struct RuntimeLight(Vector3 Color, Vector3 Position, Vector3 Direction, float Range, float Intensity, float ConeHalfAngle, float ConePenumbra, int Kind, int Flags)
{
	public const int RecordSize = 100;

	/// <summary>Reads one record; null when the values are not a plausible light (bad pointer, NaN, zero range).</summary>
	public static RuntimeLight? Read(byte[] d, long o)
	{
		if (o <= 0 || o + RecordSize > d.Length)
		{
			return null;
		}
		float F(int k) => BitConverter.ToSingle(d, (int)o + k);
		Vector3 V(int k) => new Vector3(F(k), F(k + 4), F(k + 8));
		Vector3 col = V(0x00), pos = V(0x0C), dir = V(0x18);
		float range = F(0x34), intensity = F(0x44), cone = F(0x54), pen = F(0x58);
		if (!float.IsFinite(col.X + col.Y + col.Z + pos.X + pos.Y + pos.Z + dir.X + dir.Y + dir.Z + range + intensity + cone + pen) || range <= 0f || range > 10000f)
		{
			return null;
		}
		float len = dir.Length();
		dir = len > 1e-4f ? dir / len : -Vector3.UnitY;
		if (cone <= 0f || cone > MathF.PI)
		{
			cone = MathF.PI;   // no cone: point light
		}
		return new RuntimeLight(col, pos, dir, range, intensity, cone, Math.Clamp(pen, 0f, cone), BitConverter.ToUInt16(d, (int)o + 0x30), BitConverter.ToUInt16(d, (int)o + 0x32));
	}

	/// <summary>Light reaching a surface at p with normal n, in the game's units before the editor scale: colour * intensity * windowed
	/// inverse-square falloff * cone * n.l.</summary>
	public Vector3 Irradiance(Vector3 p, Vector3 n)
	{
		Vector3 toL = Position - p;
		float d2 = toL.LengthSquared();
		if (d2 >= Range * Range)
		{
			return Vector3.Zero;
		}
		float d = MathF.Sqrt(d2);
		Vector3 l = d > 1e-4f ? toL / d : Vector3.UnitY;
		float nl = Vector3.Dot(n, l);
		if (nl <= 0f)
		{
			return Vector3.Zero;
		}
		float x = d / Range, x4 = x * x * x * x;
		float win = Math.Clamp(1f - x4, 0f, 1f);
		float atten = win * win / (d2 + 1f);
		float spot = 1f;
		if (ConeHalfAngle < MathF.PI - 1e-3f)
		{
			float c = Vector3.Dot(Direction, -l);
			float outer = MathF.Cos(ConeHalfAngle), inner = MathF.Cos(Math.Max(ConeHalfAngle - Math.Max(ConePenumbra, 0.02f), 0f));
			float t = Math.Clamp((c - outer) / Math.Max(inner - outer, 1e-4f), 0f, 1f);
			spot = t * t * (3f - 2f * t);
		}
		return Color * (Intensity * atten * spot * nl);
	}
}
