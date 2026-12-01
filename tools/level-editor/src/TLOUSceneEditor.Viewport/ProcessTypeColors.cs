using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Media;
using Egodystonic.TinyFFR;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

public static class ProcessTypeColors
{
	private static readonly ColorVect DarkGray = FromBytes(169, 169, 169);

	private static readonly ColorVect White = FromBytes(byte.MaxValue, byte.MaxValue, byte.MaxValue);

	private static readonly ColorVect Goldenrod = FromBytes(218, 165, 32);

	private static readonly ColorVect DeepSkyBlue = FromBytes(0, 191, byte.MaxValue);

	private static readonly ColorVect Purple = FromBytes(128, 0, 128);

	private static readonly ColorVect Cyan = FromBytes(0, byte.MaxValue, byte.MaxValue);

	private static readonly ColorVect Green = FromBytes(0, 128, 0);

	private static readonly ColorVect RoyalBlue = FromBytes(65, 105, 225);

	private static readonly ColorVect Brown = FromBytes(165, 42, 42);

	private static readonly ColorVect Fuchsia = FromBytes(byte.MaxValue, 0, byte.MaxValue);

	private static readonly ColorVect Yellow = FromBytes(byte.MaxValue, byte.MaxValue, 0);

	private static readonly ColorVect Navy = FromBytes(0, 0, 128);

	private static readonly ColorVect ForestGreen = FromBytes(34, 139, 34);

	private static readonly ColorVect Red = FromBytes(byte.MaxValue, 0, 0);

	private static readonly Dictionary<T2RProcessTypes, ColorVect> _overrides = new Dictionary<T2RProcessTypes, ColorVect>();

	private static ColorVect FromBytes(byte r, byte g, byte b)
	{
		return ColorVect.FromRgb24(r, g, b);
	}

	public static void SetOverrides(IReadOnlyDictionary<string, string>? overrides)
	{
		_overrides.Clear();
		if (overrides == null)
		{
			return;
		}
		foreach (var (value, text3) in overrides)
		{
			if (!string.IsNullOrEmpty(value) && !string.IsNullOrEmpty(text3) && Enum.TryParse<T2RProcessTypes>(value, out var result) && TryParseHex(text3, out var color))
			{
				_overrides[result] = color;
			}
		}
	}

	public static bool TryParseHex(string hex, out ColorVect color)
	{
		color = default(ColorVect);
		string text = hex.TrimStart('#');
		if (text.Length != 6 || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var result))
		{
			return false;
		}
		color = ColorVect.FromRgb24((byte)(result >> 16), (byte)(result >> 8), (byte)result);
		return true;
	}

	public static string ToHex(ColorVect color)
	{
		return $"#{Channel(color.Red):X2}{Channel(color.Green):X2}{Channel(color.Blue):X2}";
		static byte Channel(float v)
		{
			return (byte)Math.Clamp(v * 255f, 0f, 255f);
		}
	}

	public static ColorVect For(T2RProcessTypes processType)
	{
		if (!_overrides.TryGetValue(processType, out var value))
		{
			return Default(processType);
		}
		return value;
	}

	public static ColorVect Default(T2RProcessTypes processType)
	{
		switch (processType)
		{
		case T2RProcessTypes.None:
			return DarkGray;
		case T2RProcessTypes.AttachableDebris:
		case T2RProcessTypes.DebrisObject:
		case T2RProcessTypes.DebrisObjectLarge:
		case T2RProcessTypes.DebrisObjectVehicle:
		case T2RProcessTypes.NdSimpleObject:
		case T2RProcessTypes.SimpleAttachable:
		case T2RProcessTypes.SimpleObject:
		case T2RProcessTypes.SimpleObjectLarge:
		case T2RProcessTypes.SimpleObjectVehicle:
			return White;
		case T2RProcessTypes.SsProcess:
		case T2RProcessTypes.SsProcessLarge:
			return Goldenrod;
		case T2RProcessTypes.DoorwayProcess:
		case T2RProcessTypes.ProcessNavBlocker:
			return DeepSkyBlue;
		case T2RProcessTypes.ParticleMultiSpawner:
		case T2RProcessTypes.ParticleSpawner:
		case T2RProcessTypes.ParticleSpawnerWater:
			return Purple;
		case T2RProcessTypes.NdLightObject:
		case T2RProcessTypes.ProcessDynLight:
		case T2RProcessTypes.ProcessLightningController:
		case T2RProcessTypes.ProcessMenuCamera:
			return Cyan;
		case T2RProcessTypes.ConversationPiece:
		case T2RProcessTypes.ItemPickup:
		case T2RProcessTypes.JournalTreasure:
		case T2RProcessTypes.MeleeWeapon:
		case T2RProcessTypes.ProcessPhantomShooter:
		case T2RProcessTypes.ProcessWeapon:
		case T2RProcessTypes.ProcessWeaponBase:
		case T2RProcessTypes.ProcessWeaponCrossbow:
		case T2RProcessTypes.ProcessWeaponFlamethrower:
		case T2RProcessTypes.UpgradeManualPickup:
			return Green;
		case T2RProcessTypes.Alice:
		case T2RProcessTypes.Dina:
		case T2RProcessTypes.Dog:
		case T2RProcessTypes.FlockingBird:
		case T2RProcessTypes.FlockingFish:
		case T2RProcessTypes.Horse:
		case T2RProcessTypes.Jerry:
		case T2RProcessTypes.Jesse:
		case T2RProcessTypes.Joel:
		case T2RProcessTypes.Lev:
		case T2RProcessTypes.Manny:
		case T2RProcessTypes.Mel:
		case T2RProcessTypes.Nora:
		case T2RProcessTypes.Owen:
		case T2RProcessTypes.Sheep:
		case T2RProcessTypes.SimpleBird:
		case T2RProcessTypes.SimpleNpc:
		case T2RProcessTypes.Tommy:
		case T2RProcessTypes.Yara:
			return RoyalBlue;
		case T2RProcessTypes.Infected:
		case T2RProcessTypes.Pirate:
			return Brown;
		case T2RProcessTypes.AnalogDoor:
		case T2RProcessTypes.ArcadeCabinetT2:
		case T2RProcessTypes.BigBreakable:
		case T2RProcessTypes.HintNew:
		case T2RProcessTypes.LookAtObject:
		case T2RProcessTypes.OpenableObject:
		case T2RProcessTypes.PushObject:
		case T2RProcessTypes.SimpleLookAtActor:
		case T2RProcessTypes.TargetableObject:
		case T2RProcessTypes.TargetablePoint:
			return Fuchsia;
		case T2RProcessTypes.BackgroundLadder:
		case T2RProcessTypes.BoatCord:
		case T2RProcessTypes.CarryPlank:
		case T2RProcessTypes.CarryRope:
		case T2RProcessTypes.CarryRopeEnd:
		case T2RProcessTypes.GrappleRope:
		case T2RProcessTypes.ProcessPhysRopeLarge:
		case T2RProcessTypes.ProcessTripWire:
		case T2RProcessTypes.WallRope:
			return Yellow;
		case T2RProcessTypes.DriveableBoat:
		case T2RProcessTypes.ProcessMenuBoat:
			return Navy;
		case T2RProcessTypes.FlockingRepulsor:
		case T2RProcessTypes.ProcessPhysVegetation:
		case T2RProcessTypes.ProcessWaterDetector:
		case T2RProcessTypes.SnowPile:
			return ForestGreen;
		default:
			return Red;
		}
	}

	public static ColorVect Highlighted(T2RProcessTypes processType)
	{
		ColorVect colorVect = For(processType);
		return ColorVect.FromRgb24(Mix(colorVect.Red, 1f), Mix(colorVect.Green, 0.67f), Mix(colorVect.Blue, 0.24f));
		static byte Mix(float value, float target)
		{
			return (byte)Math.Clamp((value + (target - value) * 0.55f) * 255f, 0f, 255f);
		}
	}

	public static Color ToWpfColor(T2RProcessTypes processType)
	{
		return ToWpfColor(For(processType));
	}

	public static Color ToWpfDefaultColor(T2RProcessTypes processType)
	{
		return ToWpfColor(Default(processType));
	}

	private static Color ToWpfColor(ColorVect c)
	{
		return Color.FromRgb((byte)Math.Clamp(c.Red * 255f, 0f, 255f), (byte)Math.Clamp(c.Green * 255f, 0f, 255f), (byte)Math.Clamp(c.Blue * 255f, 0f, 255f));
	}
}
