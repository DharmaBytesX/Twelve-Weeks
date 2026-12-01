using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

/// <summary>What a marker of the hand-edited MP map paks (maps-edit/README.md) is for.</summary>
public enum SpotKind
{
	Other, Player, Intro0, Intro1, Respawn, Box, BoxSlot, Satchel, Medkit, ItemSpot, Prop,
	/// <summary>One item marker of an item spawner (random-spot-N-i-&lt;item&gt;): its pose relative to the spawner is the item's offset / rotation.</summary>
	SpotItem,
	/// <summary>A placed vehicle cover preset (t2r-car-N-&lt;preset&gt;): the car actor + its vault / cover records.</summary>
	Vehicle,
	/// <summary>An interrogation safe candidate (to1-lockbox-t&lt;team&gt;-N): the NR crate, planned yaw, 1-3 per team.</summary>
	Lockbox0,
	Lockbox1,
	/// <summary>A loot scatter spot (loot-spot-N[-shared]): an item spawner of the "loot" group (tools/maps/loot_place.py); -shared = every player
	/// has their own copy, else the first taker removes it for everyone. Its items are ordinary random-spot-N-i-&lt;item&gt; markers.</summary>
	LootSpot
}

/// <summary>
/// Map-making kit : marker classification, the 1:1 art the GAME draws at a marker (and where), surface snapping, palette recipes
/// and the rule check. Pure logic (no UI), so it can be unit-checked without a GPU. The game side is documented in re/editor-offsets-1102.md:
/// - supply box  : tools/ext/nrbox.c puts actor rl-cache-crate-military at the spawner's exact position + rotation (pivot = floor centre).
/// - health kit  : tools/ext/medkits.c ray-snaps to the surface under the marker and spawns the pickup at surface + 0.005 (MK_UP).
/// - item spot   : tools/ext/itemspots.c same ray, pickup at surface + 0.06 (health-kit 0.005).
/// - satchel     : same ray, the bag actor mp-t2r-satchel-bag-00001 at surface + 0.004, yaw from the marker quaternion.
/// So with the marker ON the surface, every art below is drawn at marker + (0, lift, 0) and that is where it is in game.
/// </summary>
public static class MapKit
{
	public const string CrateArt = "rl-cache-crate-military";

	/// <summary>The Interrogation safe the game spawns at a lockbox candidate: SP's systemic-safe actor (sp-common). tools/ext/interrogation.c int_lockbox_props:
	/// origin = front-left-bottom corner, front face at local +z, body 0.85 wide (x 0..0.85) x 1.0 tall x 0.94 deep (z -0.9..+0.04).</summary>
	public const string SafeArt = "systemic-safe";
	public const float SafeW = 0.85f, SafeH = 1.0f, SafeZBack = -0.9f, SafeZFront = 0.04f;

	/// <summary>Safe origin relative to the candidate p, in the yaw frame (the crate's back face stays where the old crate's was).</summary>
	public static readonly Vector3 SafeLocal = new Vector3(-0.425f, 0f, 0.646f);

	/// <summary>Where the player stands to open it, relative to the safe origin (the SP clips' apReference), facing yaw + pi.</summary>
	public static readonly Vector3 PlayerSpotLocal = new Vector3(0.46f, 0f, 0.688f);

	/// <summary>The two invisible-block-050x150x100 collision blocks (0.5 x 1.5 x 1.0 m, origin = bottom corner) under the safe body.</summary>
	public static readonly Vector3 BlockSize = new Vector3(0.5f, 1.5f, 1.0f);

	public static bool IsLockbox(Spawner s) => Classify(s) is SpotKind.Lockbox0 or SpotKind.Lockbox1;

	public static Quaternion YawOnly(Quaternion q) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, 2f * MathF.Atan2(q.Y, q.W));

	/// <summary>Offset candidate p -> safe origin (world), pure yaw as in the game (x' = lx cos + lz sin, z' = -lx sin + lz cos).</summary>
	public static Vector3 SafeOffset(Quaternion q) => Vector3.Transform(SafeLocal, YawOnly(q));

	public static Vector3 SafeOrigin(Spawner s) => s.Position + SafeOffset(s.EffectiveRotationQuaternion);

	public static Vector3 PlayerSpot(Spawner s) => SafeOrigin(s) + Vector3.Transform(PlayerSpotLocal, YawOnly(s.EffectiveRotationQuaternion));

	/// <summary>The two collision blocks of the safe as (origin corner, rotation) - same formula as the ext: p + ez*(zc + 0.25) - 0.5*ex, sunk 0.5 m, yaw + 90 deg.</summary>
	public static IEnumerable<(Vector3 Origin, Quaternion Rot)> SafeBlocks(Spawner s)
	{
		Quaternion q = s.EffectiveRotationQuaternion;
		float yaw = 2f * MathF.Atan2(q.Y, q.W), sn = MathF.Sin(yaw), cs = MathF.Cos(yaw);
		for (int k = 0; k < 2; k++)
		{
			float zc = 0.216f + (k == 1 ? 0.25f : -0.25f);
			yield return (new Vector3(s.Position.X + sn * (zc + 0.25f) - 0.5f * cs, s.Position.Y - 0.5f, s.Position.Z + cs * (zc + 0.25f) + 0.5f * sn), Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw + 1.5707963f));
		}
	}

	/// <summary>Safe markers whose yaw the data does not hold (the game derives it toward the other team's candidate): name -> (yaw deg the editor shows, "T1 #1").</summary>
	public static readonly Dictionary<string, (float Yaw, string Toward)> DerivedYaw = new Dictionary<string, (float, string)>();

	public const string BagArt = "mp-t2r-satchel-bag-00001";

	/// <summary>The crate's item lining slots in crate-local metres (tools/ext/nrbox.c NRB_LOC; NR's 4 offsets, then our grid).</summary>
	public static readonly float[][] CrateSlots =
	{
		new[] { -0.3560f, 0.38f, 0.0836f }, new[] { -0.3815f, 0.38f, -0.1159f }, new[] { 0.0182f, 0.38f, -0.0607f }, new[] { 0.3795f, 0.38f, -0.0499f },
		new[] { -0.45f, 0.40f, 0.12f }, new[] { -0.15f, 0.40f, 0.12f }, new[] { 0.15f, 0.40f, 0.12f }, new[] { 0.45f, 0.40f, 0.12f },
		new[] { -0.45f, 0.40f, -0.12f }, new[] { -0.15f, 0.40f, -0.12f }, new[] { 0.15f, 0.40f, -0.12f }, new[] { 0.45f, 0.40f, -0.12f }
	};

	/// <summary>Crate footprint (rl-cache-crate-military mesh): half length (x), half depth (z), height.</summary>
	public const float CrateHalfX = 0.657f, CrateHalfZ = 0.254f, CrateHeight = 0.491f;

	private static readonly Regex RxIntro = new Regex(@"^to1-t([01])-intro-spawn-point-\d+$", RegexOptions.Compiled);
	private static readonly Regex RxResp = new Regex(@"^to1-spawn-point-\d+$", RegexOptions.Compiled);
	private static readonly Regex RxBox = new Regex(@"^to1-supplybox-\d+$", RegexOptions.Compiled);
	private static readonly Regex RxSlot = new Regex(@"^to1-supplybox-\d+-itempos-\d+$", RegexOptions.Compiled);
	private static readonly Regex RxSatchel = new Regex(@"^random-satchel-\d+$", RegexOptions.Compiled);
	private static readonly Regex RxRandom = new Regex(@"^random-(.+?)(?:-\d.*)?$", RegexOptions.Compiled);
	private static readonly Regex RxCarName = new Regex(@"^t2r-car-(\d+)-(.+)$", RegexOptions.Compiled);
	private static readonly Regex RxLockbox = new Regex(@"^to1-lockbox-t([01])-(\d+)$", RegexOptions.Compiled);
	private static readonly Regex RxSpotMaster = new Regex(@"^(?:random|loot)-spot-(\d+)(?:-shared)?$", RegexOptions.Compiled);
	private static readonly Regex RxLoot = new Regex(@"^loot-spot-(\d+)(-shared)?$", RegexOptions.Compiled);
	private static readonly Regex RxSpotItem = new Regex(@"^random-spot-(\d+)-i-(.+?)(?:-w(\d+))?$", RegexOptions.Compiled);
	private static readonly Regex RxProp = new Regex(@"^to1-prop-\d+$", RegexOptions.Compiled);

	public static SpotKind Classify(Spawner s)
	{
		string n = s.SpawnerName ?? "";
		if (n == "player" || n == "camera")
		{
			return SpotKind.Player;
		}
		Match m = RxIntro.Match(n);
		if (m.Success)
		{
			return m.Groups[1].Value == "0" ? SpotKind.Intro0 : SpotKind.Intro1;
		}
		if (RxResp.IsMatch(n))
		{
			return SpotKind.Respawn;
		}
		if (RxSlot.IsMatch(n))
		{
			return SpotKind.BoxSlot;
		}
		if (RxBox.IsMatch(n))
		{
			return SpotKind.Box;
		}
		if (RxSatchel.IsMatch(n))
		{
			return SpotKind.Satchel;
		}
		Match lb = RxLockbox.Match(n);
		if (lb.Success)
		{
			return lb.Groups[1].Value == "0" ? SpotKind.Lockbox0 : SpotKind.Lockbox1;
		}
		if (RxCarName.IsMatch(n))
		{
			return SpotKind.Vehicle;
		}
		if (RxSpotItem.IsMatch(n))
		{
			return SpotKind.SpotItem;
		}
		if (RxLoot.IsMatch(n))
		{
			return SpotKind.LootSpot;
		}
		if (RxSpotMaster.IsMatch(n))
		{
			return SpotKind.ItemSpot;
		}
		if (RxRandom.IsMatch(n))
		{
			return string.Equals(s.ArtGroup, "satchel", StringComparison.OrdinalIgnoreCase) ? SpotKind.Satchel : SpotKind.ItemSpot;
		}
		if (string.Equals(s.ArtGroup, "medkit", StringComparison.OrdinalIgnoreCase))
		{
			return SpotKind.Medkit;
		}
		if (!string.IsNullOrEmpty(s.ArtGroup) && (s.ProcessType == T2RProcessTypes.SimpleObject || RxProp.IsMatch(n)))
		{
			return SpotKind.Prop;
		}
		return SpotKind.Other;
	}

	public static string KindName(SpotKind k) => k switch
	{
		SpotKind.Player => "Start pose (player/camera)",
		SpotKind.Intro0 => "Intro spawns team 0",
		SpotKind.Intro1 => "Intro spawns team 1",
		SpotKind.Respawn => "Respawns",
		SpotKind.Box => "Supply boxes",
		SpotKind.BoxSlot => "Box item slots (derived)",
		SpotKind.Satchel => "Satchels",
		SpotKind.Medkit => "Health kits",
		SpotKind.ItemSpot => "Item spawners",
		SpotKind.SpotItem => "Item spawner items",
		SpotKind.LootSpot => "Loot spots",
		SpotKind.Vehicle => "Vehicle cover",
		SpotKind.Lockbox0 => "Interrogation safes team 0",
		SpotKind.Lockbox1 => "Interrogation safes team 1",
		SpotKind.Prop => "Cover props",
		_ => "Other"
	};

	// ------------------------------------------------------------------ configuration (resources/marker-art.json, optional)

	public sealed class Rule
	{
		public string A = "";
		public string B = "";
		public float Min;
		public string Label = "";
		/// <summary>The planner measures this one in PATH metres (always >= straight), so a straight-line miss is only a hint.</summary>
		public bool Path;
	}

	/// <summary>Geometry the game only renders into the shadow maps or uses for occlusion (merged low-detail proxies such as t2r-shipyard-assault-lagoon.tfrag-merge-shadows: 42 k triangles over 170 x 157 m).
	/// Name rule; the real render-pass flag of the level pak was not located.</summary>
	public static bool IsProxyGeometry(string name, string asset)
	{
		string n = ((name ?? "") + " " + (asset ?? "")).ToLowerInvariant();
		return n.Contains("merge-shadows") || n.Contains("shadow-proxy") || n.Contains("shadowproxy") || n.Contains("shadowcaster") || n.Contains("shadow-caster") || n.Contains("occluder");
	}

	public static string RepoOverride = "";

	/// <summary>marker-art.json "rest_quat": {"art": [x,y,z,w]} replaces the automatic rest pose (tall thin arts lie on their side) of an item art.</summary>
	/// <summary>marker-art.json "rest": {"art": "upright" | "lying"} replaces the built-in rule below.</summary>
	public static readonly Dictionary<string, string> RestMode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	private static readonly Regex RxLying = new Regex(@"^(pipe-bomb|knife-|two-hand-melee|shiv|rag-|binding-|blade-)", RegexOptions.Compiled);

	/// <summary>Explicit rest pose of an item art: pipe bombs, shivs, melee weapons, rags, bindings and blades lie on their side; bottles, cans, molotovs and smoke / stun bombs (everything else) stand upright (yaw only).</summary>
	public static bool RestLies(string art) => RestMode.TryGetValue(art, out string? m) ? m == "lying" : RxLying.IsMatch(art ?? "");

	public static readonly Dictionary<string, Quaternion> RestOverride = new Dictionary<string, Quaternion>(StringComparer.OrdinalIgnoreCase);

	/// <summary>Horizontal ray against the level surfaces (set by the main window: collision first, then render geometry); used by the box wall checks.</summary>
	public static Func<Vector3, Vector3, float, (float T, Vector3 N)?>? WallRay;

	public static readonly List<Rule> Rules = new List<Rule>
	{
		new Rule { A = "box", B = "intro", Min = 8f, Label = "box - intro 8 m" },
		new Rule { A = "box", B = "respawn", Min = 6f, Label = "box - respawn 6 m" },
		new Rule { A = "box", B = "box", Min = 12f, Label = "box - box 12 m" },
		new Rule { A = "satchel", B = "box", Min = 14f, Label = "satchel - box 14 m (path)", Path = true },
		new Rule { A = "satchel", B = "satchel", Min = 20f, Label = "satchel - satchel 20 m (path)", Path = true },
		new Rule { A = "medkit", B = "intro", Min = 8f, Label = "kit - intro 8 m" },
		new Rule { A = "medkit", B = "respawn", Min = 5f, Label = "kit - respawn 5 m" },
		new Rule { A = "medkit", B = "box", Min = 5f, Label = "kit - box 5 m" }
	};

	private static readonly Dictionary<string, string> PreviewOverride = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
	private static readonly Dictionary<string, float> LiftOverride = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

	/// <summary>Reads resources/marker-art.json when it exists: {"repo": "...", "preview": {"box": "art"}, "lift": {"itemspot": 0.06}, "rules": [{a,b,min,label}]}.</summary>
	public static void LoadConfig(string path)
	{
		try
		{
			if (!File.Exists(path))
			{
				return;
			}
			JObject o = JObject.Parse(File.ReadAllText(path));
			RepoOverride = (string?)o["repo"] ?? "";
			if (o["preview"] is JObject pv)
			{
				foreach (JProperty p in pv.Properties())
				{
					PreviewOverride[p.Name] = (string)p.Value!;
				}
			}
			if (o["lift"] is JObject lf)
			{
				foreach (JProperty p in lf.Properties())
				{
					LiftOverride[p.Name] = (float)p.Value;
				}
			}
			if (o["rest"] is JObject rm)
			{
				foreach (JProperty p in rm.Properties())
				{
					RestMode[p.Name] = (string)p.Value!;
				}
			}
			if (o["rest_quat"] is JObject rq)
			{
				foreach (JProperty p in rq.Properties())
				{
					JArray a = (JArray)p.Value;
					RestOverride[p.Name] = new Quaternion((float)a[0], (float)a[1], (float)a[2], (float)a[3]);
				}
			}
			if (o["rules"] is JArray ra && ra.Count > 0)
			{
				Rules.Clear();
				foreach (JToken r in ra)
				{
					Rules.Add(new Rule { A = (string?)r["a"] ?? "", B = (string?)r["b"] ?? "", Min = (float?)r["min"] ?? 0f, Label = (string?)r["label"] ?? "", Path = (bool?)r["path"] ?? false });
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn("marker-art.json: " + ex.Message);
		}
	}

	// ------------------------------------------------------------------ 1:1 art

	/// <summary>The art group the viewport draws for this marker (what the game spawns there), or the marker's own art.</summary>
	public static string PreviewArt(Spawner s)
	{
		switch (Classify(s))
		{
		case SpotKind.Lockbox0:
		case SpotKind.Lockbox1:
			return PreviewOverride.TryGetValue("safe", out string? sf) ? sf : SafeArt;
		case SpotKind.Box:
			return PreviewOverride.TryGetValue("box", out string? b) ? b : CrateArt;
		case SpotKind.Satchel:
			return PreviewOverride.TryGetValue("satchel", out string? t) ? t : BagArt;
		default:
			return s.ArtGroup ?? "";
		}
	}

	private static float Lift(string key, float def) => LiftOverride.TryGetValue(key, out float v) ? v : def;

	/// <summary>Metres the game's object origin sits above a marker that stands on the surface (ext spawn lifts).</summary>
	public static float Lift(Spawner s)
	{
		switch (Classify(s))
		{
		case SpotKind.Medkit:
			return Lift("medkit", 0.005f);
		case SpotKind.Satchel:
			return Lift("satchel", 0.004f);
		case SpotKind.SpotItem:
			return TryChild(s.SpawnerName, out _, out string? it, out _) ? ItemLift(it!) : Lift("itemspot", 0.06f);
		case SpotKind.LootSpot:
		case SpotKind.ItemSpot:
			return string.Equals(s.ArtGroup, "medkit", StringComparison.OrdinalIgnoreCase) ? Lift("medkit", 0.005f) : Lift("itemspot", 0.06f);
		default:
			return 0f;
		}
	}

	/// <summary>tools/ext/itemspots.c isp_up: how far the game lifts a spawned pickup above the surface (measured pickup meshes, ).</summary>
	public static float ItemLift(string item)
	{
		switch (item)
		{
		case "health-kit": case "health-small": case "alcohol": case "rag": case "canister": case "explosive": case "binding": case "blade":
		case "ammo-pistol": case "ammo-revolver": case "ammo-revolver-joel": case "ammo-rifle": case "ammo-rifle-vepr": case "ammo-rifle-mpx5": case "ammo-shotgun": case "ammo-shotgun-baserri":
		case "trap-mine":
			return 0.003f;
		case "ammo-arrow": case "ammo-crossbow": return 0.017f;
		case "molotov": return 0.090f;
		case "smoke-bomb": return 0.005f;
		case "pipe-bomb": case "stun-bomb": return 0.046f;
		case "shiv": return 0.038f;
		default: return Lift("itemspot", 0.06f);
		}
	}

	/// <summary>loot-spot-N-shared -> true (per-player copy).</summary>
	public static bool IsLootShared(Spawner s) => RxLoot.Match(s.SpawnerName ?? "") is { Success: true } m && m.Groups[2].Success;

	/// <summary>The master's name in the loot group (shared / unique) or as a plain item spawner; the items keep their random-spot-N-i- names.</summary>
	public static string MasterName(int num, bool loot, bool shared) => loot ? $"loot-spot-{num}" + (shared ? "-shared" : "") : $"random-spot-{num}";

	/// <summary>The default pool of a new loot spot (tools/maps/loot_place.py POOLS "shelf": ingredients + a little ammo), id -> weight.</summary>
	public static readonly (string Id, int W)[] LootPool = { ("rag", 4), ("alcohol", 4), ("binding", 3), ("blade", 3), ("canister", 2), ("explosive", 2), ("health-small", 1), ("ammo-pistol", 1) };

	public static int TintRgb(Spawner s)
	{
		switch (Classify(s))
		{
		case SpotKind.Intro0: return 0x3A8DDE;
		case SpotKind.Intro1: return 0xE8822E;
		case SpotKind.Respawn: return 0x5FC46A;
		case SpotKind.Box: return 0xD9B24C;
		case SpotKind.Medkit: return 0xE04848;
		case SpotKind.Satchel: return 0xC9A27A;
		case SpotKind.ItemSpot: return 0xB070E0;
		case SpotKind.SpotItem: return 0xD7B4F0;
		case SpotKind.LootSpot: return IsLootShared(s) ? 0x9BE15D : 0x2EC4B6;
		case SpotKind.Vehicle: return -1;
		case SpotKind.Lockbox0: return 0x7FB8F0;
		case SpotKind.Other when (s.SpawnerName ?? "").StartsWith("__slot-", StringComparison.Ordinal):
		{
			int si = SlotIndexOf(s);
			return si < 0 ? -1 : SlotRole[si] == "melee" ? 0xFF8A00 : SlotRole[si] == "spare" ? 0x6AA0FF : 0x6ADC6A;
		}
		case SpotKind.Lockbox1: return 0xF0A060;
		case SpotKind.Player: return 0xFFFFFF;
		default: return -1;
		}
	}

	/// <summary>Crate-lining slot k of a box in world space.</summary>
	public static Vector3 SlotWorld(Spawner box, int k)
	{
		float[] v = CrateSlots[k % CrateSlots.Length];
		return box.Position + Vector3.Transform(new Vector3(v[0], v[1], v[2]), box.EffectiveRotationQuaternion);
	}

	public static float YawOf(Quaternion q) => 2f * MathF.Atan2(q.Y, q.W);

	public static Quaternion YawQuat(float yaw) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);

	private static readonly Regex RxNameLockbox = new Regex(@"^to1-lockbox-t([01])-(\d+)$", RegexOptions.Compiled);
	private static readonly Regex RxNameIntro = new Regex(@"^to1-t([01])-intro-spawn-point-(\d+)$", RegexOptions.Compiled);
	private static readonly Regex RxNameResp = new Regex(@"^to1-spawn-point-(\d+)$", RegexOptions.Compiled);
	private static readonly Regex RxNameBox = new Regex(@"^to1-supplybox-(\d+)$", RegexOptions.Compiled);
	private static readonly Regex RxNameSatchel = new Regex(@"^random-satchel-(\d+)$", RegexOptions.Compiled);
	private static readonly Regex RxNameKit = new Regex(@"^to1-healthkit-(\d+)$", RegexOptions.Compiled);
	private static readonly Regex RxNameSpot = new Regex(@"^(random|loot)-spot-(\d+)(-shared)?$", RegexOptions.Compiled);

	/// <summary>Yaw of a marker in degrees, 0..360 (the unit the lockbox json keeps as yaw_deg; forward = +Z at 0).</summary>
	public static float YawDeg(Quaternion q)
	{
		float d = YawOf(q) * 180f / MathF.PI % 360f;
		return d < 0 ? d + 360f : d;
	}

	/// <summary>Readable label of a map marker ("Lockbox T0 #1 (yaw 71)", "Intro T1 #3", "Supply box #4", "Respawn #7"); other spawners keep their name (int-1106).</summary>
	public static string DisplayName(Spawner s)
	{
		string n = s.SpawnerName ?? "";
		Match m;
		if ((m = RxNameLockbox.Match(n)).Success)
		{
			float yd = YawDeg(s.EffectiveRotationQuaternion);
			string der = "";
			if (DerivedYaw.TryGetValue(n, out var dv) && MathF.Abs(((dv.Yaw - yd + 540f) % 360f) - 180f) < 0.6f)
			{
				der = $", derived like the game: toward {dv.Toward}";
			}
			return $"Lockbox T{m.Groups[1].Value} #{m.Groups[2].Value} (yaw {yd:0}{der})";
		}
		if ((m = RxNameIntro.Match(n)).Success)
		{
			return $"Intro T{m.Groups[1].Value} #{m.Groups[2].Value}";
		}
		if ((m = RxNameBox.Match(n)).Success)
		{
			return $"Supply box #{m.Groups[1].Value}";
		}
		if ((m = RxNameResp.Match(n)).Success)
		{
			return $"Respawn #{m.Groups[1].Value}";
		}
		if ((m = RxNameSatchel.Match(n)).Success)
		{
			return $"Satchel #{m.Groups[1].Value}";
		}
		if ((m = RxNameKit.Match(n)).Success)
		{
			return $"Health kit #{m.Groups[1].Value}";
		}
		if ((m = RxNameSpot.Match(n)).Success)
		{
			return (m.Groups[1].Value == "loot" ? "Loot spot #" : "Item spot #") + m.Groups[2].Value + (m.Groups[3].Success ? " (shared)" : "");
		}
		return n;
	}


	// ------------------------------------------------------------------ item spawner : one spawner + one marker per ticked item

	public sealed class ItemDef
	{
		public string Id = "";
		public int Cat;
		public string Label = "";
		public string Art = "";
		public int Count;
	}

	public static readonly List<string> Cats = new List<string>();

	public static readonly List<ItemDef> Catalog = new List<ItemDef>();

	/// <summary>resources/spot-items.json (made by tools/maps/itemspots.py from the ext's box loot lists): {cats: [], items: [{id, cat, label, art, count}]}.</summary>
	public static void LoadCatalog(string path)
	{
		try
		{
			if (!File.Exists(path))
			{
				Log.Warn("spot-items.json not found: the item spawner checklist is empty.");
				return;
			}
			JObject o = JObject.Parse(File.ReadAllText(path));
			Cats.Clear();
			Catalog.Clear();
			foreach (JToken c in (JArray)o["cats"]!)
			{
				Cats.Add((string)c!);
			}
			foreach (JToken i in (JArray)o["items"]!)
			{
				Catalog.Add(new ItemDef { Id = (string)i["id"]!, Cat = (int)i["cat"]!, Label = (string)i["label"]!, Art = (string)i["art"]!, Count = (int?)i["count"] ?? 1 });
			}
		}
		catch (Exception ex)
		{
			Log.Warn("spot-items.json: " + ex.Message);
		}
	}

	public static bool IsMaster(Spawner s) => RxSpotMaster.IsMatch(s.SpawnerName ?? "");

	public static int MasterNumber(string name)
	{
		Match m = RxSpotMaster.Match(name ?? "");
		return m.Success ? int.Parse(m.Groups[1].Value) : -1;
	}

	/// <summary>random-spot-N-i-&lt;item&gt;[-wK] -> (N, item, K).</summary>
	public static bool TryChild(string name, out int master, out string? item, out int weight)
	{
		Match m = RxSpotItem.Match(name ?? "");
		master = m.Success ? int.Parse(m.Groups[1].Value) : -1;
		item = m.Success ? m.Groups[2].Value : null;
		weight = m.Success && m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 1;
		return m.Success;
	}

	public static string ChildName(int master, string item, int weight) => $"random-spot-{master}-i-{item}" + (weight != 1 ? $"-w{weight}" : "");

	public static List<Spawner> ChildrenOf(IEnumerable<Spawner> all, int master) => all.Where(x => x.SpawnerName.StartsWith("random-spot-", StringComparison.Ordinal) && TryChild(x.SpawnerName, out int n, out _, out _) && n == master).ToList();

	/// <summary>The item spawner a selected master / item marker belongs to.</summary>
	public static Spawner? MasterOf(IEnumerable<Spawner> all, Spawner s)
	{
		if (IsMaster(s))
		{
			return s;
		}
		return TryChild(s.SpawnerName, out int n, out _, out _) ? all.FirstOrDefault(x => MasterNumber(x.SpawnerName) == n) : null;
	}

	// ------------------------------------------------------------------ vehicle cover presets (resources/prefabs.json, tools/maps/vehicle_presets.py)

	public sealed class VehiclePreset
	{
		public string Id = "";
		public string Label = "";
		public string Art = "";
		/// <summary>Actor-local record segments: kind 0 = vault / climb edge, 1 = cover post, 2 = cover outline.</summary>
		public List<(Vector3 A, Vector3 B, int Kind)> Lines = new List<(Vector3, Vector3, int)>();
	}

	public static readonly List<VehiclePreset> Vehicles = new List<VehiclePreset>();

	private static readonly Regex RxCar = new Regex(@"^t2r-car-(\d+)-(.+)$", RegexOptions.Compiled);

	public static void LoadPrefabs(string path)
	{
		try
		{
			if (!File.Exists(path))
			{
				return;
			}
			JObject o = JObject.Parse(File.ReadAllText(path));
			Vehicles.Clear();
			Vector3 V(JToken t) => new Vector3((float)t[0]!, (float)t[1]!, (float)t[2]!);
			foreach (JToken p in (JArray)o["presets"]!)
			{
				VehiclePreset v = new VehiclePreset { Id = (string)p["id"]!, Label = (string?)p["label"] ?? (string)p["id"]!, Art = (string)p["art"]! };
				int k = 0;
				foreach (string arr in new[] { "edges", "posts", "outlines" })
				{
					if (p[arr] is JArray ja)
					{
						foreach (JToken e in ja)
						{
							v.Lines.Add((V(e["p0"]!), V(e["p1"]!), k));
						}
					}
					k++;
				}
				Vehicles.Add(v);
			}
		}
		catch (Exception ex)
		{
			Log.Warn("prefabs.json: " + ex.Message);
		}
	}

	public static VehiclePreset? VehicleOf(Spawner s)
	{
		Match m = RxCar.Match(s.SpawnerName ?? "");
		return m.Success ? Vehicles.FirstOrDefault(v => v.Id == m.Groups[2].Value) : null;
	}

	// ------------------------------------------------------------------ shared crate loot slots (data/crate-slots.json -> tools/ext/nrbox_slots.h)

	public static readonly string[] SlotKinds = { "ammo", "ingredient", "throwable", "health", "melee" };

	/// <summary>Item category index (Cats) -> slot kind.</summary>
	public static string KindOfCat(int cat) => cat == 0 ? "ammo" : cat == 1 ? "ingredient" : cat == 2 ? "throwable" : cat == 3 ? "health" : "melee";

	/// <summary>Slot roles: "melee" (the one slot the weapon lies on, along the long axis, lower half), "item" (upper half), "spare" (lower-half item spots, used only when the box has no melee or too many items).
	/// Default = the layout (slot 6 melee; 5, 9, 10 spare; the rest items) when the json carries no role.</summary>
	public static readonly string[] SlotRole = Enumerable.Range(0, 12).Select(i => i == 5 ? "melee" : i == 4 || i == 8 || i == 9 ? "spare" : "item").ToArray();

	public static int SlotIndexOf(Spawner s) => s.SpawnerName.StartsWith("__slot-", StringComparison.Ordinal) && int.TryParse(s.SpawnerName.Substring(7), out int n) ? n - 1 : -1;

	/// <summary>Inner volume of the crate (crate-local): the lining footprint x -0.575..0.582, z -0.226..0.205 minus 2 cm, between the lining top and the rim. A slot outside it is moved back in.</summary>
	public static readonly Vector3 SlotMin = new Vector3(-0.555f, 0.34f, -0.206f), SlotMax = new Vector3(0.562f, 0.49f, 0.185f);

	public static Vector3 ClampSlot(Vector3 l, out bool clamped)
	{
		Vector3 c = Vector3.Clamp(l, SlotMin, SlotMax);
		clamped = (c - l).LengthSquared() > 1E-8f;
		return c;
	}

	public static readonly Quaternion[] SlotQuat = Enumerable.Repeat(Quaternion.Identity, 12).ToArray();

	public static readonly Dictionary<string, Quaternion> KindRot = new Dictionary<string, Quaternion>();

	public static void LoadSlots(string path)
	{
		try
		{
			if (!File.Exists(path))
			{
				return;
			}
			JObject o = JObject.Parse(File.ReadAllText(path));
			JArray sl = (JArray)o["slots"]!;
			for (int i = 0; i < 12 && i < sl.Count; i++)
			{
				JArray p = (JArray)sl[i]["pos"]!;
				CrateSlots[i] = new[] { (float)p[0], (float)p[1], (float)p[2] };
				JArray? q = sl[i]["quat"] as JArray;
				SlotQuat[i] = q != null ? new Quaternion((float)q[0], (float)q[1], (float)q[2], (float)q[3]) : Quaternion.Identity;
				string? role = (string?)sl[i]["role"];
				if (role != null)
				{
					SlotRole[i] = role;
				}
			}
			KindRot.Clear();
			if (o["kind_rot"] is JObject kr)
			{
				foreach (JProperty p in kr.Properties())
				{
					JArray q = (JArray)p.Value;
					KindRot[p.Name] = new Quaternion((float)q[0], (float)q[1], (float)q[2], (float)q[3]);
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn("crate-slots.json: " + ex.Message);
		}
	}

	public static void SaveSlots(string path)
	{
		JObject o = File.Exists(path) ? JObject.Parse(File.ReadAllText(path)) : new JObject();
		JArray sl = new JArray();
		for (int i = 0; i < 12; i++)
		{
			JObject e = new JObject { ["pos"] = new JArray(Math.Round(CrateSlots[i][0], 4), Math.Round(CrateSlots[i][1], 4), Math.Round(CrateSlots[i][2], 4)), ["role"] = SlotRole[i] };
			Quaternion q = SlotQuat[i];
			if (MathF.Abs(q.X) + MathF.Abs(q.Y) + MathF.Abs(q.Z) > 1E-5f)
			{
				e["quat"] = new JArray(Math.Round(q.X, 6), Math.Round(q.Y, 6), Math.Round(q.Z, 6), Math.Round(q.W, 6));
			}
			sl.Add(e);
		}
		o["slots"] = sl;
		JObject kr = new JObject();
		foreach (var kv in KindRot)
		{
			if (MathF.Abs(kv.Value.X) + MathF.Abs(kv.Value.Y) + MathF.Abs(kv.Value.Z) > 1E-5f)
			{
				kr[kv.Key] = new JArray(Math.Round(kv.Value.X, 6), Math.Round(kv.Value.Y, 6), Math.Round(kv.Value.Z, 6), Math.Round(kv.Value.W, 6));
			}
		}
		o["kind_rot"] = kr;
		File.WriteAllText(path, o.ToString(Newtonsoft.Json.Formatting.Indented));
	}

	// ------------------------------------------------------------------ surface index

	/// <summary>Uniform XZ grid over triangle soups: highest surface under a point (what the ext's downward static-world ray finds).</summary>
	public sealed class SurfaceIndex
	{
		private const float Cell = 8f;
		private readonly List<float[]> _arrays = new List<float[]>();
		private readonly List<int> _prefix = new List<int> { 0 };
		private Dictionary<long, List<int>> _cells = new Dictionary<long, List<int>>();
		private readonly List<int> _big = new List<int>();

		public int TriangleCount => _prefix[^1];

		public static SurfaceIndex Build(IEnumerable<(float[] Tris, int Count)> sources)
		{
			SurfaceIndex ix = new SurfaceIndex();
			foreach (var (tris, count) in sources)
			{
				ix._arrays.Add(tris);
				ix._prefix.Add(ix._prefix[^1] + count);
			}
			int a = 0;
			for (int g = 0; g < ix.TriangleCount; g++)
			{
				while (g >= ix._prefix[a + 1])
				{
					a++;
				}
				float[] t = ix._arrays[a];
				int o = (g - ix._prefix[a]) * 9;
				float minX = MathF.Min(t[o], MathF.Min(t[o + 3], t[o + 6])), maxX = MathF.Max(t[o], MathF.Max(t[o + 3], t[o + 6]));
				float minZ = MathF.Min(t[o + 2], MathF.Min(t[o + 5], t[o + 8])), maxZ = MathF.Max(t[o + 2], MathF.Max(t[o + 5], t[o + 8]));
				if (!float.IsFinite(minX + maxX + minZ + maxZ))
				{
					continue;
				}
				int x0 = (int)MathF.Floor(minX / Cell), x1 = (int)MathF.Floor(maxX / Cell), z0 = (int)MathF.Floor(minZ / Cell), z1 = (int)MathF.Floor(maxZ / Cell);
				if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > 48)
				{
					ix._big.Add(g);
					continue;
				}
				for (int x = x0; x <= x1; x++)
				{
					for (int z = z0; z <= z1; z++)
					{
						long key = ((long)x << 32) ^ (uint)z;
						if (!ix._cells.TryGetValue(key, out List<int>? l))
						{
							ix._cells[key] = l = new List<int>(4);
						}
						l.Add(g);
					}
				}
			}
			return ix;
		}

		private bool Hit(int g, float x, float z, out float y)
		{
			int a = _prefix.BinarySearch(g);
			if (a < 0)
			{
				a = ~a - 1;
			}
			else if (a >= _arrays.Count)
			{
				a = _arrays.Count - 1;
			}
			while (g >= _prefix[a + 1])
			{
				a++;
			}
			float[] t = _arrays[a];
			int o = (g - _prefix[a]) * 9;
			float ax = t[o], ay = t[o + 1], az = t[o + 2], bx = t[o + 3], by = t[o + 4], bz = t[o + 5], cx = t[o + 6], cy = t[o + 7], cz = t[o + 8];
			float den = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz);
			y = 0f;
			if (MathF.Abs(den) < 1E-9f)
			{
				return false;
			}
			float u = ((bz - cz) * (x - cx) + (cx - bx) * (z - cz)) / den;
			float v = ((cz - az) * (x - cx) + (ax - cx) * (z - cz)) / den;
			if (u < -1E-4f || v < -1E-4f || u + v > 1f + 1E-4f)
			{
				return false;
			}
			y = u * ay + v * by + (1f - u - v) * cy;
			return true;
		}

		/// <summary>Nearest triangle hit along a ray (double sided) within maxT: (t, unit normal facing the ray origin). Sampled along the ray, so keep maxT small (a few metres).</summary>
		public (float T, Vector3 N)? Ray(Vector3 o, Vector3 d, float maxT, float minArea = 0f)
		{
			// (Resort Alt+click hang): the old version collected the triangles of EVERY cell along 400 m first (millions in a dense map). Now the cells are walked in order,
			// the walk stops once the best hit lies behind the cell being left, and a 120 ms budget bounds the worst case (best hit so far is returned).
			System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
			HashSet<long> seen = new HashSet<long>();
			(float, Vector3)? best = null;
			void Test(int g)
			{
				int a = _prefix.BinarySearch(g);
				if (a < 0)
				{
					a = ~a - 1;
				}
				else if (a >= _arrays.Count)
				{
					a = _arrays.Count - 1;
				}
				while (g >= _prefix[a + 1])
				{
					a++;
				}
				float[] t = _arrays[a];
				int k = (g - _prefix[a]) * 9;
				Vector3 v0 = new Vector3(t[k], t[k + 1], t[k + 2]), v1 = new Vector3(t[k + 3], t[k + 4], t[k + 5]), v2 = new Vector3(t[k + 6], t[k + 7], t[k + 8]);
				Vector3 e1 = v1 - v0, e2 = v2 - v0, pv = Vector3.Cross(d, e2);
				float det = Vector3.Dot(e1, pv);
				if (MathF.Abs(det) < 1E-9f)
				{
					return;
				}
				if (minArea > 0f && 0.5f * Vector3.Cross(e1, e2).Length() < minArea)
				{
					return;      // micro triangles (grass tufts, leaf / debris meshes) are not a surface to place on
				}
				float inv = 1f / det;
				Vector3 tv = o - v0;
				float u = Vector3.Dot(tv, pv) * inv;
				if (u < 0f || u > 1f)
				{
					return;
				}
				Vector3 qv = Vector3.Cross(tv, e1);
				float v = Vector3.Dot(d, qv) * inv;
				if (v < 0f || u + v > 1f)
				{
					return;
				}
				float tt = Vector3.Dot(e2, qv) * inv;
				if (tt > 0.001f && tt <= maxT && (!best.HasValue || tt < best.Value.Item1))
				{
					Vector3 n = Vector3.Normalize(Vector3.Cross(e1, e2));
					best = (tt, Vector3.Dot(n, d) > 0 ? -n : n);
				}
			}
			foreach (int g in _big)
			{
				Test(g);
			}
			float step = Cell * 0.5f;
			int steps = (int)MathF.Ceiling(maxT / step);
			for (int s = 0; s <= steps; s++)
			{
				float tStart = MathF.Min(maxT, s * step);
				if (best.HasValue && best.Value.Item1 <= tStart - Cell)
				{
					break;
				}
				if (sw.ElapsedMilliseconds > 120)
				{
					break;
				}
				Vector3 p = o + d * tStart;
				long key = ((long)(int)MathF.Floor(p.X / Cell) << 32) ^ (uint)(int)MathF.Floor(p.Z / Cell);
				if (seen.Add(key) && _cells.TryGetValue(key, out List<int>? l))
				{
					foreach (int g in l)
					{
						Test(g);
					}
				}
			}
			return best;
		}

		/// <summary>Highest surface y at (x, z) with startY - down &lt;= y &lt;= startY + up, or null.</summary>
		public float? Down(float x, float startY, float z, float up, float down)
		{
			float? best = null;
			float hi = startY + up, lo = startY - down;
			void Test(int g)
			{
				if (Hit(g, x, z, out float y) && y <= hi && y >= lo && (!best.HasValue || y > best.Value))
				{
					best = y;
				}
			}
			if (_cells.TryGetValue(((long)(int)MathF.Floor(x / Cell) << 32) ^ (uint)(int)MathF.Floor(z / Cell), out List<int>? l))
			{
				foreach (int g in l)
				{
					Test(g);
				}
			}
			foreach (int g in _big)
			{
				Test(g);
			}
			return best;
		}
	}

	// ------------------------------------------------------------------ connect a supply box to the closest wall

	public sealed class WallResult
	{
		public bool Wall;              // a near-vertical surface was found within reach
		public float Gap;              // metres between the crate's back face and the wall plane (current pose)
		public float YawErrDeg;        // how far the crate's front is from the wall normal (current pose)
		public Vector3 Normal;
		public bool LidBlocked, KneelBlocked;
		public Vector3 Pos;            // the connected pose
		public Quaternion Rot = Quaternion.Identity;
		public string Note = "";
		public string Debug = "";
	}

	/// <summary>Horizontal rays at knee (0.3) and waist (0.7) height, 16 directions, within 1.5 m of the centre. Near-vertical hits (|normal.y| &lt; 0.3) are clustered into planes (same normal within 10 deg, same offset
	/// within 10 cm); the plane most rays agree on wins (ties: the nearest), so a shelf or a pipe in front of the wall cannot decide the yaw. -> (unit horizontal normal facing the crate, plane offset along it, agreeing rays, nearest distance).</summary>
	private static (Vector3 N, float Plane, int Agree, float Dist)? FindWall(Vector3 c, Func<Vector3, Vector3, float, (float T, Vector3 N)?> ray)
	{
		List<(float T, Vector3 N, Vector3 P)> hits = new List<(float, Vector3, Vector3)>();
		foreach (float h in new[] { 0.3f, 0.7f })
		{
			for (int i = 0; i < 16; i++)
			{
				float a = i * MathF.PI / 8f;
				Vector3 d = new Vector3(MathF.Sin(a), 0f, MathF.Cos(a));
				Vector3 o = c + new Vector3(0, h, 0);
				var hit = ray(o, d, 1.5f);
				if (hit.HasValue && MathF.Abs(hit.Value.N.Y) < 0.3f)
				{
					Vector3 nh = Vector3.Normalize(new Vector3(hit.Value.N.X, 0, hit.Value.N.Z));
					hits.Add((hit.Value.T, nh, o + d * hit.Value.T));
				}
			}
		}
		if (hits.Count == 0)
		{
			return null;
		}
		List<int> best = new List<int>();
		float bestMin = float.MaxValue;
		foreach (var seed in hits)
		{
			List<int> mem = new List<int>();
			for (int k = 0; k < hits.Count; k++)
			{
				if (Vector3.Dot(hits[k].N, seed.N) > 0.985f && MathF.Abs(Vector3.Dot(seed.N, hits[k].P - seed.P)) < 0.10f)
				{
					mem.Add(k);
				}
			}
			float mn = mem.Min(k => hits[k].T);
			if (mem.Count > best.Count || (mem.Count == best.Count && mn < bestMin))
			{
				best = mem;
				bestMin = mn;
			}
		}
		Vector3 n = Vector3.Zero;
		foreach (int k in best)
		{
			n += hits[k].N;
		}
		n = Vector3.Normalize(n);
		float plane = best.Average(k => Vector3.Dot(n, hits[k].P));
		return (n, plane, best.Count, bestMin);
	}

	private static bool Blocked(Func<float, float, float, float, float, float?> down, Vector3 floorPos, Quaternion q, float lx, float lz, float lo, float hi)
	{
		Vector3 w = floorPos + Vector3.Transform(new Vector3(lx, 0, lz), q);
		return down(w.X, floorPos.Y + hi, w.Z, 0f, hi - lo).HasValue;     // any surface in [floor + lo, floor + hi] there
	}

	/// <summary>Footprint half extents (x = across the item, z = along its art's long axis) of one item, by category: the arts of held weapons / throwables are long along local Z.</summary>
	public static (float Hx, float Hz, bool Long) ItemFootprint(string? item)
	{
		ItemDef? d = Catalog.FirstOrDefault(x => x.Id == item);
		if (d == null)
		{
			return item == "medkit" || item == "health-kit" ? (0.085f, 0.08f, false) : item == "satchel" ? (0.086f, 0.124f, false) : (0.1f, 0.1f, false);
		}
		return d.Cat switch
		{
			0 => (0.10f, 0.08f, false),      // ammo boxes
			1 => (0.07f, 0.07f, false),      // ingredients
			2 => item == "pipe-bomb" || item == "shiv" ? (0.06f, 0.14f, true) : (0.05f, 0.05f, false),       // pipe bomb / shiv lie long; molotov and smoke / stun bomb stand upright (yaw only)
			3 => (0.09f, 0.07f, false),      // health
			_ => (0.07f, 0.32f, true)        // melee weapons
		};
	}

	/// <summary>Wall-connected pose of a small pickup marker (kit, satchel, item spawner): the largest footprint among its items goes flush against the closest wall (1.5 cm gap), the long axis along the wall for elongated items,
	/// the per-item offsets kept (`children` = their markers: the whole set must clear the wall), on the floor. No lid / kneel checks.</summary>
	public static WallResult WallProbeSmall(Spawner s, IReadOnlyList<Spawner> children, Func<Vector3, Vector3, float, (float T, Vector3 N)?> ray, Func<float, float, float, float, float, float?> down)
	{
		WallResult r = new WallResult { Pos = s.Position, Rot = s.EffectiveRotationQuaternion };
		var w = FindWall(s.Position, ray);
		if (!w.HasValue)
		{
			r.Note = "no wall within 1.5 m";
			return r;
		}
		r.Wall = true;
		Vector3 n = w.Value.N;
		List<(Vector3 Off, string? Item)> parts = new List<(Vector3, string?)>();
		foreach (Spawner c in children)
		{
			TryChild(c.SpawnerName, out _, out string? it, out _);
			parts.Add((c.Position - s.Position, it));
		}
		if (parts.Count == 0)
		{
			parts.Add((Vector3.Zero, Classify(s) == SpotKind.Satchel ? "satchel" : "health-kit"));
		}
		bool elongated = parts.Any(p => ItemFootprint(p.Item).Long);
		// forward (local Z): the wall normal, or along the wall when an item is long
		Vector3 fwd = elongated ? Vector3.Normalize(new Vector3(-n.Z, 0, n.X)) : n;
		Quaternion q = YawQuat(MathF.Atan2(fwd.X, fwd.Z));
		Quaternion oldQ = s.EffectiveRotationQuaternion;
		Quaternion dq = Quaternion.Normalize(q * Quaternion.Inverse(oldQ));
		float minExt = float.MaxValue;
		foreach (var (off, item) in parts)
		{
			var fp = ItemFootprint(item);
			Vector3 o = Vector3.Transform(off, dq);                     // the item's offset after the turn
			Vector3 ax = Vector3.Transform(Vector3.UnitX, q), az = Vector3.Transform(Vector3.UnitZ, q);
			float ext = MathF.Abs(Vector3.Dot(ax, n)) * fp.Hx + MathF.Abs(Vector3.Dot(az, n)) * fp.Hz;   // half extent of the item along the wall normal
			minExt = MathF.Min(minExt, Vector3.Dot(n, o) - ext);
		}
		float along = Vector3.Dot(n, s.Position);
		Vector3 c0 = s.Position + n * (w.Value.Plane + 0.015f - minExt - along);
		float? h = down(c0.X, s.Position.Y, c0.Z, 0.3f, 1.0f);
		c0.Y = h ?? s.Position.Y;
		if (Vector3.DistanceSquared(c0, s.Position) < 1E-6f && MathF.Abs(Quaternion.Dot(q, oldQ)) > 0.99999990f)
		{
			c0 = s.Position;
			q = oldQ;
		}
		r.Pos = c0;
		r.Rot = q;
		r.Normal = n;
		r.Note = "against the wall";
		r.Debug = $"wall: {w.Value.Agree}/32 rays agree, n ({n.X:0.000},{n.Z:0.000}) plane {w.Value.Plane:0.000} nearest {w.Value.Dist:0.00} m; {parts.Count} item(s), largest half extent along n {-minExt:0.000}, elongated {elongated}; floor {(h.HasValue ? h.Value.ToString("0.000") : "none")}; result pos ({c0.X:0.000},{c0.Y:0.000},{c0.Z:0.000}) yaw {MathF.Atan2(Vector3.Transform(Vector3.UnitZ, q).X, Vector3.Transform(Vector3.UnitZ, q).Z) * 57.2958f:0.0} deg";
		return r;
	}

	/// <summary>Analyse the wall situation of a supply box and compute its wall-connected pose.</summary>
	public static WallResult WallProbe(Spawner box, Func<Vector3, Vector3, float, (float T, Vector3 N)?> ray, Func<float, float, float, float, float, float?> down)
	{
		WallResult r = new WallResult { Pos = box.Position, Rot = box.EffectiveRotationQuaternion };
		Vector3 p = box.Position;
		var w = FindWall(p, ray);
		if (!w.HasValue)
		{
			r.Note = "no wall within 1.5 m";
			return r;
		}
		r.Wall = true;
		Vector3 n = w.Value.N;
		r.Normal = n;
		Vector3 fwd = Vector3.Transform(Vector3.UnitZ, box.EffectiveRotationQuaternion);
		Vector3 fh = new Vector3(fwd.X, 0, fwd.Z);
		r.YawErrDeg = MathF.Acos(MathF.Min(1f, MathF.Max(-1f, Vector3.Dot(fh, n) / MathF.Max(1E-6f, fh.Length())))) * 180f / MathF.PI;
		r.Gap = Vector3.Dot(n, p) - CrateHalfZ - w.Value.Plane;
		float yaw = MathF.Atan2(n.X, n.Z);
		Quaternion qy = YawQuat(yaw);
		Vector3 c = p + n * (w.Value.Plane + CrateHalfZ + 0.02f - Vector3.Dot(n, p));
		// floor under the footprint: 9 samples (corners, edge middles, centre); anything more than 5 cm above the low floor level (props, clutter) is ignored;
		// on a flat floor (inlier corners within 3 cm) the crate stays EXACTLY level
		List<float> hh = new List<float>();
		float[] cornerH = new float[4];
		int ci = 0;
		string samples = "";
		foreach (float sz in new[] { -1f, 0f, 1f })
		{
			foreach (float sx in new[] { -1f, 0f, 1f })
			{
				Vector3 cw = c + Vector3.Transform(new Vector3(sx * CrateHalfX, 0, sz * CrateHalfZ), qy);
				float? h = down(cw.X, p.Y, cw.Z, 0.3f, 1.0f);
				samples += h.HasValue ? $"{h.Value:0.000} " : "- ";
				if (h.HasValue)
				{
					hh.Add(h.Value);
				}
				if (sx != 0f && sz != 0f)
				{
					cornerH[ci++] = h ?? float.NaN;
				}
			}
		}
		Quaternion rot = qy;
		float y = p.Y;
		string floorNote;
		if (hh.Count == 0)
		{
			floorNote = "no floor";
		}
		else
		{
			List<float> sorted = hh.OrderBy(v => v).ToList();
			float floorRef = sorted[(sorted.Count - 1) / 4];
			List<float> inl = hh.Where(v => MathF.Abs(v - floorRef) <= 0.05f).ToList();
			bool allCorners = cornerH.All(v => !float.IsNaN(v) && MathF.Abs(v - floorRef) <= 0.05f);
			float spread = allCorners ? cornerH.Max() - cornerH.Min() : 0f;
			y = inl.Max();
			floorNote = $"ref {floorRef:0.000}, {inl.Count}/{hh.Count} inliers, corner spread {spread * 100:0.0} cm";
			if (allCorners && spread > 0.03f)
			{
				y = cornerH.Average();
				Vector3 xa = Vector3.Transform(Vector3.UnitX, qy), za = Vector3.Transform(Vector3.UnitZ, qy);
				float dx = ((cornerH[1] - cornerH[0]) + (cornerH[3] - cornerH[2])) / (4f * CrateHalfX);
				float dz = ((cornerH[2] - cornerH[0]) + (cornerH[3] - cornerH[1])) / (4f * CrateHalfZ);
				Vector3 up = Vector3.Normalize(new Vector3(0, 1, 0) - xa * dx - za * dz);
				float ang = MathF.Acos(MathF.Min(1f, up.Y));
				float maxAng = 10f * MathF.PI / 180f;
				if (ang > maxAng)
				{
					up = Vector3.Normalize(new Vector3(up.X, 0, up.Z)) * MathF.Sin(maxAng) + Vector3.UnitY * MathF.Cos(maxAng);   // clamp the ANGLE, keep the direction
				}
				Vector3 axis = Vector3.Cross(Vector3.UnitY, up);
				if (axis.LengthSquared() > 1E-10f)
				{
					rot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(MathF.Min(1f, up.Y))) * qy);
				}
				floorNote += $", fitted slope {ang * 57.2958f:0.0} deg, applied {MathF.Acos(MathF.Min(1f, up.Y)) * 57.2958f:0.0} deg";
			}
			else
			{
				floorNote += ", flat (no tilt)";
			}
		}
		r.Debug = $"wall: {w.Value.Agree}/32 rays agree, n ({n.X:0.000},{n.Z:0.000}) plane {w.Value.Plane:0.000} nearest {w.Value.Dist:0.00} m, gap now {r.Gap * 100:0.0} cm, yaw off {r.YawErrDeg:0.0} deg; floor samples [{samples.Trim()}] {floorNote}";
		c.Y = y;
		Vector3 fl = c;
		for (float away = 0f; away <= 0.6f; away += 0.05f)
		{
			Vector3 cc = fl + n * away;
			bool blocked = false;
			foreach (float lx in new[] { -0.5f, 0f, 0.5f })
			{
				foreach (float lz in new[] { -0.2f, 0f, 0.2f })
				{
					blocked |= Blocked(down, cc, qy, lx, lz, 0.55f, 1.0f);
				}
			}
			if (!blocked)
			{
				c = cc;
				r.LidBlocked = false;
				break;
			}
			r.LidBlocked = true;
		}
		foreach (float lx in new[] { -0.5f, 0f, 0.5f })
		{
			foreach (float lz in new[] { 0.4f, 0.8f, 1.1f })
			{
				r.KneelBlocked |= Blocked(down, c, qy, lx, lz, 0.2f, 1.0f);
			}
		}
		// idempotent: already there (within 1 mm / 0.05 deg) = no change at all
		if (Vector3.DistanceSquared(c, p) < 1E-6f && MathF.Abs(Quaternion.Dot(Quaternion.Normalize(rot), Quaternion.Normalize(box.EffectiveRotationQuaternion))) > 0.99999990f)
		{
			c = p;
			rot = box.EffectiveRotationQuaternion;
		}
		r.Pos = c;
		r.Rot = rot;
		r.Note = $"wall {r.Gap * 100:0} cm behind the crate, yaw off {r.YawErrDeg:0} deg";
		r.Debug += $"; result pos ({c.X:0.000},{c.Y:0.000},{c.Z:0.000}) yaw {MathF.Atan2(Vector3.Transform(Vector3.UnitZ, rot).X, Vector3.Transform(Vector3.UnitZ, rot).Z) * 57.2958f:0.0} deg, tilt {MathF.Acos(MathF.Min(1f, Vector3.Transform(Vector3.UnitY, rot).Y)) * 57.2958f:0.0} deg, lid {(r.LidBlocked ? "BLOCKED" : "ok")}, kneel {(r.KneelBlocked ? "BLOCKED" : "ok")}";
		return r;
	}

	// ------------------------------------------------------------------ palette recipes

	public enum PaletteItem
	{
		Medkit, Satchel, SupplyBox, Respawn, IntroTeam0, IntroTeam1, UtilSpot, ItemSpawner, Vehicle, LockboxTeam0, LockboxTeam1, LootSpot, LootSpotShared
	}

	public static readonly string[] UtilArts = { "molotov", "pipe-bomb", "knife-shiv", "stun-bomb" };

	private const string FlagProp = "#C626F6D2A6CF9184";

	private static int NextIndex(IEnumerable<Spawner> all, Regex rx)
	{
		int max = 0;
		foreach (Spawner s in all)
		{
			Match m = rx.Match(s.SpawnerName ?? "");
			if (m.Success && int.TryParse(m.Groups[1].Value, out int n) && n > max)
			{
				max = n;
			}
		}
		return max + 1;
	}

	private static Spawner Fresh(IReadOnlyList<Spawner> all, Func<Spawner, bool> template, string name, T2RProcessTypes type, string art, Vector3 pos, Quaternion q)
	{
		Spawner? t = all.FirstOrDefault(template);
		Spawner n = t != null ? t.Clone() : new Spawner();
		n.Parent = null;
		n.SpawnerName = name;
		n.ProcessType = t != null ? t.ProcessType : type;
		n.ArtGroup = t != null ? t.ArtGroup : art;
		n.Position = pos;
		n.SourceRotationQuaternion = q;
		n.Scale = Vector3.One;
		if (t == null)
		{
			SpawnerProperty? flag = all.SelectMany(x => x.SpawnerProperties).FirstOrDefault(p => p.PropertyName == FlagProp);
			if (flag != null && type != T2RProcessTypes.None || flag != null && art == "ellie")
			{
				n.SpawnerProperties.Add(flag.Clone());
			}
		}
		return n;
	}

	/// <summary>The spawners one palette entry adds (a util spot is a stack of one spawner per candidate art, same position).</summary>
	public static List<Spawner> Create(PaletteItem item, IReadOnlyList<Spawner> all, Vector3 pos, float yaw, string? family = null, IReadOnlyList<string>? arts = null)
	{
		Quaternion q = YawQuat(yaw);
		List<Spawner> r = new List<Spawner>();
		switch (item)
		{
		case PaletteItem.Medkit:
			r.Add(Fresh(all, s => Classify(s) == SpotKind.Medkit, "to1-healthkit-" + NextIndex(all, new Regex(@"^to1-healthkit-(\d+)$")), T2RProcessTypes.ItemPickup, "medkit", pos, Quaternion.Identity));
			break;
		case PaletteItem.Satchel:
			r.Add(Fresh(all, s => Classify(s) == SpotKind.Satchel && RxSatchel.IsMatch(s.SpawnerName), "random-satchel-" + NextIndex(all, new Regex(@"^random-satchel-(\d+)$")), T2RProcessTypes.None, "satchel", pos, q));
			break;
		case PaletteItem.SupplyBox:
			r.Add(Fresh(all, s => Classify(s) == SpotKind.Box, "to1-supplybox-" + NextIndex(all, new Regex(@"^to1-supplybox-(\d+)$")), T2RProcessTypes.SimpleObject, "pickup-chest", pos, q));
			break;
		case PaletteItem.Respawn:
			r.Add(Fresh(all, s => Classify(s) == SpotKind.Respawn, "to1-spawn-point-" + NextIndex(all, new Regex(@"^to1-spawn-point-(\d+)$")), T2RProcessTypes.None, "ellie", pos, q));
			break;
		case PaletteItem.IntroTeam0:
		case PaletteItem.IntroTeam1:
		{
			int team = item == PaletteItem.IntroTeam0 ? 0 : 1;
			r.Add(Fresh(all, s => Classify(s) == (team == 0 ? SpotKind.Intro0 : SpotKind.Intro1), $"to1-t{team}-intro-spawn-point-" + NextIndex(all, new Regex($@"^to1-t{team}-intro-spawn-point-(\d+)$")), T2RProcessTypes.None, "ellie", pos, q));
			break;
		}
		case PaletteItem.Vehicle:
		{
			VehiclePreset? vp = Vehicles.FirstOrDefault(v => v.Id == (arts != null && arts.Count > 0 ? arts[0] : ""));
			if (vp != null)
			{
				r.Add(Fresh(all, s => false, "t2r-car-" + NextIndex(all, new Regex(@"^t2r-car-(\d+)-")) + "-" + vp.Id, T2RProcessTypes.SimpleObject, vp.Art, pos, q));
			}
			break;
		}
		case PaletteItem.LockboxTeam0:
		case PaletteItem.LockboxTeam1:
		{
			int team = item == PaletteItem.LockboxTeam0 ? 0 : 1;
			r.Add(Fresh(all, s => false, $"to1-lockbox-t{team}-" + NextIndex(all, new Regex($@"^to1-lockbox-t{team}-(\d+)$")), T2RProcessTypes.None, SafeArt, pos, q));
			break;
		}
		case PaletteItem.ItemSpawner:
			r.Add(Fresh(all, s => false, "random-spot-" + NextIndex(all, new Regex(@"^(?:random|loot)-spot-(\d+)")), T2RProcessTypes.None, "", pos, q));
			break;
		case PaletteItem.LootSpot:
		case PaletteItem.LootSpotShared:
			r.Add(Fresh(all, s => false, MasterName(NextIndex(all, new Regex(@"^(?:random|loot)-spot-(\d+)")), true, item == PaletteItem.LootSpotShared), T2RProcessTypes.None, "", pos, q));
			break;
		case PaletteItem.UtilSpot:
		{
			string fam = string.IsNullOrEmpty(family) ? "util" : family;
			int n = NextIndex(all, new Regex("^random-" + Regex.Escape(fam) + @"-(\d+)-"));
			foreach (string art in arts ?? UtilArts)
			{
				Spawner s = Fresh(all, x => false, $"random-{fam}-{n}-{art}", T2RProcessTypes.None, art, pos, q);
				r.Add(s);
			}
			break;
		}
		}
		return r;
	}

	// ------------------------------------------------------------------ rule check

	public enum Severity { Info, Warn, Error }

	public sealed class Issue
	{
		public Severity Level;
		public Spawner? Spawner;
		public string Text = "";

		public override string ToString() => $"[{Level}] {Spawner?.SpawnerName}: {Text}";
	}

	public static bool Matches(string tag, SpotKind k) => tag switch
	{
		"box" => k == SpotKind.Box,
		"intro" => k == SpotKind.Intro0 || k == SpotKind.Intro1,
		"respawn" => k == SpotKind.Respawn,
		"satchel" => k == SpotKind.Satchel,
		"medkit" => k == SpotKind.Medkit,
		"item" => k == SpotKind.ItemSpot || k == SpotKind.LootSpot,
		_ => false
	};

	public static string[] RuleTags(SpotKind k) => new[] { "box", "intro", "respawn", "satchel", "medkit", "item" }.Where(t => Matches(t, k)).ToArray();

	/// <summary>Rules whose first or second side is this kind: (rule, other side tag).</summary>
	public static IEnumerable<(Rule Rule, string Other)> RulesFor(SpotKind k)
	{
		foreach (Rule r in Rules)
		{
			if (Matches(r.A, k))
			{
				yield return (r, r.B);
			}
			else if (Matches(r.B, k))
			{
				yield return (r, r.A);
			}
		}
	}

	public static float FlatDistance(Spawner a, Spawner b) => MathF.Sqrt((a.Position.X - b.Position.X) * (a.Position.X - b.Position.X) + (a.Position.Z - b.Position.Z) * (a.Position.Z - b.Position.Z));

	/// <summary>Floating / sunk markers and rule violations. down(x, y, z, up, down) = surface y or null (the viewport's collision-first index).</summary>
	public static List<Issue> Check(IReadOnlyList<Spawner> all, Func<float, float, float, float, float, float?>? down)
	{
		List<Issue> res = new List<Issue>();
		Dictionary<Spawner, SpotKind> kind = all.ToDictionary(s => s, Classify);
		int noSurface = 0;
		foreach (Spawner s in all)
		{
			SpotKind k = kind[s];
			if (k == SpotKind.Other || k == SpotKind.Prop || k == SpotKind.BoxSlot || k == SpotKind.SpotItem || k == SpotKind.Vehicle || k == SpotKind.Lockbox0 || k == SpotKind.Lockbox1 || k == SpotKind.Player || down == null)
			{
				continue;
			}
			Vector3 p = s.Position;
			bool gameSnaps = k == SpotKind.Medkit || k == SpotKind.Satchel || k == SpotKind.ItemSpot || k == SpotKind.LootSpot;
			float? hy = down(p.X, p.Y, p.Z, 0.25f, 1.8f);
			if (!hy.HasValue)
			{
				noSurface++;
				continue;
			}
			float d = p.Y - hy.Value;
			if (gameSnaps)
			{
				if (d > 0.3f)
				{
					res.Add(new Issue { Level = Severity.Info, Spawner = s, Text = $"{d * 100:0} cm above the loaded geometry: fine on a shelf / prop whose surface is only in the collision (turn Collision on and re-check); otherwise it hovers" });
				}
				else if (d > 0.03f)
				{
					res.Add(new Issue { Level = Severity.Warn, Spawner = s, Text = $"{d * 100:0.#} cm above the surface: the game ray drops it onto the surface, the editor shows it floating (Snap fixes the view)" });
				}
				else if (d < -0.02f)
				{
					res.Add(new Issue { Level = Severity.Warn, Spawner = s, Text = $"{-d * 100:0.#} cm below the surface: the game ray starts 25 cm above the marker and lifts it" });
				}
			}
			else if (k == SpotKind.Box)
			{
				if (d > 0.05f)
				{
					res.Add(new Issue { Level = Severity.Error, Spawner = s, Text = $"crate floats {d * 100:0.#} cm above the surface (boxes are NOT re-snapped in game)" });
				}
				else if (d < -0.03f)
				{
					res.Add(new Issue { Level = Severity.Error, Spawner = s, Text = $"crate sunk {-d * 100:0.#} cm into the surface" });
				}
				// footprint: 4 corners; a crate on an edge / slope hangs in the air
				Quaternion q = s.EffectiveRotationQuaternion;
				float worst = 0f;
				int missing = 0;
				foreach ((float sx, float sz) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
				{
					Vector3 c = p + Vector3.Transform(new Vector3(sx * CrateHalfX, 0f, sz * CrateHalfZ), q);
					float? h = down(c.X, p.Y, c.Z, 0.3f, 0.5f);
					if (!h.HasValue)
					{
						missing++;
					}
					else
					{
						worst = MathF.Max(worst, MathF.Abs(h.Value - hy.Value));
					}
				}
				if (missing > 0)
				{
					res.Add(new Issue { Level = Severity.Error, Spawner = s, Text = $"crate overhangs: {missing} of 4 corners have no floor within 50 cm" });
				}
				else if (worst > 0.08f)
				{
					res.Add(new Issue { Level = Severity.Warn, Spawner = s, Text = $"crate footprint is uneven (corners differ by {worst * 100:0} cm): it rests on a slope or an edge" });
				}
			}
			else if (d > 0.3f)
			{
				res.Add(new Issue { Level = Severity.Info, Spawner = s, Text = $"{d * 100:0} cm above the floor" });
			}
		}
		if (noSurface > 0)
		{
			res.Add(new Issue { Level = Severity.Info, Text = $"{noSurface} marker(s) have no geometry within 25 cm above / 1.8 m below (level geometry not imported, or a hole): the surface check could not run for them" });
		}
		// rules
		foreach (Rule r in Rules)
		{
			List<Spawner> aa = all.Where(s => Matches(r.A, kind[s])).ToList();
			List<Spawner> bb = all.Where(s => Matches(r.B, kind[s])).ToList();
			foreach (Spawner a in aa)
			{
				foreach (Spawner b in bb)
				{
					if (ReferenceEquals(a, b) || (r.A == r.B && string.CompareOrdinal(a.SpawnerName, b.SpawnerName) > 0))
					{
						continue;
					}
					float d = FlatDistance(a, b);
					if (d < r.Min && MathF.Abs(a.Position.Y - b.Position.Y) < 6f)
					{
						res.Add(new Issue { Level = r.Path ? Severity.Info : Severity.Warn, Spawner = a, Text = $"{r.Label}: only {d:0.#} m straight from {b.SpawnerName}" });
					}
				}
			}
		}
		// supply boxes against walls (box not against a wall / lid blocked / kneel zone blocked)
		if (down != null && WallRay != null)
		{
			foreach (Spawner s in all.Where(x => kind[x] == SpotKind.Box))
			{
				WallResult w = WallProbe(s, WallRay, down);
				if (!w.Wall)
				{
					res.Add(new Issue { Level = Severity.Info, Spawner = s, Text = "box not against a wall (no wall within 1.5 m): Map > Connect supply box(es) to the closest wall" });
					continue;
				}
				if (w.Gap > 0.15f || w.Gap < -0.02f || w.YawErrDeg > 10f)
				{
					res.Add(new Issue { Level = Severity.Info, Spawner = s, Text = $"box not flush against the wall ({w.Note}): Connect to closest wall (Shift+W)" });
				}
				if (w.LidBlocked)
				{
					res.Add(new Issue { Level = Severity.Warn, Spawner = s, Text = "lid blocked: geometry in the open-lid volume even 60 cm out from the wall" });
				}
				if (w.KneelBlocked)
				{
					res.Add(new Issue { Level = Severity.Warn, Spawner = s, Text = "kneel zone blocked: collision within 0.9 m in front of the crate" });
				}
			}
		}
		// counts and names
		int boxes = kind.Count(kv => kv.Value == SpotKind.Box);
		if (boxes > 12)
		{
			res.Add(new Issue { Level = Severity.Error, Text = $"{boxes} supply boxes: the game uses at most 12" });
		}
		foreach (var g in all.GroupBy(s => s.SpawnerName).Where(g => g.Count() > 1 && kind[g.First()] is not (SpotKind.ItemSpot or SpotKind.LootSpot) || g.Count() > 1 && RxSpotMaster.IsMatch(g.Key)))
		{
			res.Add(new Issue { Level = Severity.Error, Spawner = g.First(), Text = $"name used {g.Count()} times (names are SIDs)" });
		}
		foreach (var g in all.Where(IsMaster).GroupBy(s => MasterNumber(s.SpawnerName)).Where(g => g.Count() > 1))
		{
			res.Add(new Issue { Level = Severity.Error, Spawner = g.First(), Text = $"item spawner number {g.Key} used by {string.Join(" and ", g.Select(x => x.SpawnerName))}: its items (random-spot-{g.Key}-i-...) belong to both" });
		}
		int i0 = kind.Count(kv => kv.Value == SpotKind.Intro0), i1 = kind.Count(kv => kv.Value == SpotKind.Intro1);
		if (i0 != 4 || i1 != 4)
		{
			res.Add(new Issue { Level = Severity.Info, Text = $"intro spawns: team 0 has {i0}, team 1 has {i1} (4 each is the norm)" });
		}
		return res;
	}
}
