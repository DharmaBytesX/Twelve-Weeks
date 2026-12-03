using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor;

/// <summary>Open Map > SP: the campaign as chapters and parts (resources/sp-campaign.json, made by sdk/sp_campaign.py from the game's chapter,
/// task and level-set data), and the extraction of a part's raw level paks from the game archives. Python is not needed.</summary>
internal static class SpCampaign
{
	public sealed class Part
	{
		public string Title = "", Set = "", Chapter = "", Area = "";
		public int N;
		public List<string> Steps = new List<string>();
		public string Key => "sp-" + (Set.StartsWith("tsk-", StringComparison.Ordinal) ? Set.Substring(4) : Set);
	}

	public sealed class Chapter
	{
		public int N;
		public string Title = "", Area = "";
		public List<Part> Parts = new List<Part>();
	}

	public sealed class MpMap
	{
		public string Key = "", Name = "", Group = "";
	}

	public sealed record Pak(string Name, string Archive, long Size);

	private static List<Chapter>? _chapters;
	private static readonly Dictionary<string, List<string>> _sets = new Dictionary<string, List<string>>();
	private static readonly Dictionary<string, Pak> _paks = new Dictionary<string, Pak>();

	private static string Res(string f) => Path.Combine(AppPaths.BaseDirectory, "resources", f);

	public static bool IsKey(string? key) => key != null && key.StartsWith("sp-", StringComparison.OrdinalIgnoreCase);

	public static List<Chapter> Chapters
	{
		get
		{
			if (_chapters != null)
			{
				return _chapters;
			}
			List<Chapter> r = new List<Chapter>();
			string f = Res("sp-campaign.json");
			if (File.Exists(f))
			{
				JObject o = JObject.Parse(File.ReadAllText(f));
				foreach (JToken a in (JArray)o["areas"]!)
				{
					foreach (JToken c in (JArray)a["chapters"]!)
					{
						Chapter ch = new Chapter { N = (int)c["n"]!, Title = (string)c["title"]!, Area = (string)a["title"]! };
						foreach (JToken p in (JArray)c["parts"]!)
						{
							ch.Parts.Add(new Part { Title = (string)p["title"]!, Set = (string)p["set"]!, N = ch.N, Chapter = ch.Title, Area = ch.Area, Steps = p["steps"]!.Select(x => (string)x!).ToList() });
						}
						r.Add(ch);
					}
				}
				foreach (var kv in (JObject)o["sets"]!)
				{
					_sets[kv.Key] = kv.Value!.Select(x => (string)x!).ToList();
				}
				foreach (var kv in (JObject)o["paks"]!)
				{
					_paks[kv.Key] = new Pak(kv.Key, (string)kv.Value![0]!, (long)kv.Value[1]!);
				}
			}
			return _chapters = r;
		}
	}

	public static List<MpMap> MpMaps()
	{
		string f = Res("mp-maps.json");
		return File.Exists(f) ? ((JArray)JObject.Parse(File.ReadAllText(f))["maps"]!).Select(m => new MpMap { Key = (string)m["key"]!, Name = (string)m["name"]!, Group = (string)m["group"]! }).ToList() : new List<MpMap>();
	}

	/// <summary>Every level the game loads for the part.</summary>
	public static List<string> Levels(Part p)
	{
		_ = Chapters;
		return _sets.TryGetValue(p.Set, out List<string>? l) ? l : new List<string>();
	}

	private static bool HasGeometry(string level) => _paks.TryGetValue(level, out Pak? p) && p.Size > 4096 && !level.StartsWith("part-", StringComparison.Ordinal) && !level.StartsWith("sky-", StringComparison.Ordinal);

	/// <summary>A "-low" / "-mid" / "-wide" copy of a level that the set also holds in full (or, for -wide, in -low): the game shows it only from far away.</summary>
	private static bool IsFarCopy(string level, HashSet<string> set)
	{
		foreach (string s in new[] { "-low", "-mid" })
		{
			if (level.EndsWith(s, StringComparison.Ordinal) && set.Contains(level.Substring(0, level.Length - s.Length)))
			{
				return true;
			}
		}
		if (level.EndsWith("-wide", StringComparison.Ordinal))
		{
			string b = level.Substring(0, level.Length - 5);
			return set.Contains(b) || set.Contains(b + "-low");
		}
		return false;
	}

	/// <summary>The part's paks by use: drawn geometry, far copies, collision of the drawn levels, spawner paks.</summary>
	public static (List<Pak> Geo, List<Pak> Far, List<Pak> Phys, List<Pak> Ingame) Paks(Part p)
	{
		List<string> lv = Levels(p);
		HashSet<string> set = new HashSet<string>(lv.Where(HasGeometry));
		List<Pak> geo = new List<Pak>(), far = new List<Pak>(), phys = new List<Pak>(), ing = new List<Pak>();
		foreach (string l in lv)
		{
			if (HasGeometry(l))
			{
				if (IsFarCopy(l, set))
				{
					far.Add(_paks[l]);
				}
				else
				{
					geo.Add(_paks[l]);
					if (_paks.TryGetValue(l + "-phys", out Pak? ph))
					{
						phys.Add(ph);
					}
				}
			}
			if (_paks.TryGetValue(l + "-ingame", out Pak? ig) && ig.Size > 2048)
			{
				ing.Add(ig);
			}
		}
		return (geo, far, phys, ing);
	}

	// ------------------------------------------------------------------ pictures

	private static readonly object _picLock = new object();

	/// <summary>The game's own chapter picture, read once from core.psarc into levelcache\previews.</summary>
	public static string? ChapterPicture(string gameMain, int chapter)
	{
		string dir = Path.Combine(AppPaths.BaseDirectory, "levelcache", "previews");
		string F(int n) => Path.Combine(dir, $"chapter-{n}.png");
		lock (_picLock)
		{
			if (!File.Exists(F(chapter)))
			{
				string core = Path.Combine(gameMain, "core.psarc");
				if (!File.Exists(core))
				{
					return null;
				}
				Directory.CreateDirectory(dir);
				using GameArchive a = new GameArchive(core);
				for (int n = 1; n < 60; n++)
				{
					string inner = $"gtex1/streaming/savedata_pc/chapters/{n}.png";
					if (!File.Exists(F(n)) && a.Files.TryGetValue(inner, out var e))
					{
						string tmp = F(n) + "." + Environment.ProcessId + ".tmp";
						File.WriteAllBytes(tmp, a.ReadFile(inner, 0, (int)e.Size));
						File.Move(tmp, F(n), overwrite: true);
					}
				}
			}
		}
		return File.Exists(F(chapter)) ? F(chapter) : null;
	}

	public static string? MpPicture(string key)
	{
		string f = Path.Combine(AppPaths.BaseDirectory, "resources", "map-previews", key + ".jpg");
		return File.Exists(f) ? f : null;
	}

	// ------------------------------------------------------------------ extraction

	public static string SpCache(string mapsEdit) => Path.Combine(mapsEdit, "_sp-cache");

	/// <summary>The extracted pak: the SP cache, else the MP cache when it holds the same raw level; null = not extracted yet.</summary>
	public static string? Cached(string mapsEdit, Pak p)
	{
		foreach (string d in new[] { SpCache(mapsEdit), Path.Combine(mapsEdit, "_geometry-cache") })
		{
			FileInfo f = new FileInfo(Path.Combine(d, p.Name + ".pak"));
			if (f.Exists && f.Length == p.Size)
			{
				return f.FullName;
			}
		}
		return null;
	}

	/// <summary>Extracts the missing paks from the game archives. Returns the names that could not be found.</summary>
	public static List<string> Extract(string mapsEdit, string gameMain, IEnumerable<Pak> paks, Action<string, double> progress, CancellationToken stop)
	{
		List<Pak> todo = paks.Where(p => Cached(mapsEdit, p) == null).ToList();
		List<string> bad = new List<string>();
		if (todo.Count == 0)
		{
			return bad;
		}
		long total = Math.Max(1, todo.Sum(p => p.Size)), done = 0;
		string cache = SpCache(mapsEdit);
		Directory.CreateDirectory(cache);
		string drive = Path.GetPathRoot(Path.GetFullPath(cache))!;
		long free = new DriveInfo(drive).AvailableFreeSpace;
		if (free < total + (1L << 30))
		{
			throw new IOException($"Not enough disk space: this part needs {total >> 20} MB and drive {drive} has {free >> 20} MB free. Use \"Free disk space\" in the SP tab, or make room on the drive.");
		}
		foreach (var g in todo.GroupBy(p => p.Archive))
		{
			string af = Path.Combine(gameMain, g.Key);
			using GameArchive? a = File.Exists(af) ? new GameArchive(af) : null;
			foreach (Pak p in g)
			{
				stop.ThrowIfCancellationRequested();
				progress(p.Name, done / (double)total);
				string inner = "pak68/" + p.Name + ".pak";
				if (a == null || !a.Files.TryGetValue(inner, out var e))
				{
					bad.Add(p.Name);
					continue;
				}
				string dst = Path.Combine(cache, p.Name + ".pak"), tmp = dst + "." + Environment.ProcessId + ".tmp";
				try
				{
					File.WriteAllBytes(tmp, a.ReadFile(inner, 0, (int)e.Size));
					File.Move(tmp, dst, overwrite: true);
				}
				finally
				{
					if (File.Exists(tmp))
					{
						File.Delete(tmp);
					}
				}
				done += p.Size;
			}
		}
		progress("", 1.0);
		return bad;
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern bool CreateHardLinkW(string link, string existing, IntPtr sec);

	/// <summary>dir holds exactly these paks (hard links to the cache, copies when links are not possible). Other .pak files in dir are removed.</summary>
	public static void Fill(string mapsEdit, string dir, IEnumerable<Pak> paks)
	{
		Directory.CreateDirectory(dir);
		HashSet<string> want = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (Pak p in paks)
		{
			string? src = Cached(mapsEdit, p);
			if (src == null)
			{
				continue;
			}
			string f = Path.Combine(dir, p.Name + ".pak");
			want.Add(f);
			if (File.Exists(f))
			{
				if (new FileInfo(f).Length == p.Size)
				{
					continue;
				}
				File.Delete(f);
			}
			if (!CreateHardLinkW(f, src, IntPtr.Zero))
			{
				File.Copy(src, f);
			}
		}
		foreach (string f in Directory.GetFiles(dir, "*.pak"))
		{
			if (!want.Contains(f))
			{
				File.Delete(f);
			}
		}
	}

	/// <summary>Bytes of the extracted campaign levels (never MP data, never a saved copy).</summary>
	public static long CacheBytes(string mapsEdit) => Directory.Exists(SpCache(mapsEdit)) ? Directory.GetFiles(SpCache(mapsEdit)).Sum(f => new FileInfo(f).Length) : 0;

	/// <summary>Removes the extracted campaign levels; they come back from the game files when a part is opened again. Saved copies (sp-x/sp-x.pak) and edits stay.</summary>
	public static void FreeCache(string mapsEdit, string? openKey)
	{
		foreach (string d in Directory.GetDirectories(mapsEdit, "sp-*"))
		{
			if (string.Equals(Path.GetFileName(d), openKey, StringComparison.OrdinalIgnoreCase) || !File.Exists(Path.Combine(d, "part.json")))
			{
				continue;
			}
			foreach (string sub in new[] { "geometry", "phys" })
			{
				string s = Path.Combine(d, sub);
				if (Directory.Exists(s))
				{
					foreach (string f in Directory.GetFiles(s, "*.pak"))
					{
						File.Delete(f);
					}
				}
			}
		}
		if (Directory.Exists(SpCache(mapsEdit)))
		{
			foreach (string f in Directory.GetFiles(SpCache(mapsEdit)))
			{
				try
				{
					File.Delete(f);
				}
				catch (IOException)
				{
				}
			}
		}
	}

	// ------------------------------------------------------------------ spawners

	private static bool Visible(string art) => art.Length > 0 && art != "script-icon" && art != "invisible-cube" && art != "light-skel" && !art.StartsWith("dummy", StringComparison.Ordinal)
		&& !art.StartsWith("charter-proxy", StringComparison.Ordinal) && !art.StartsWith('=') && !art.Contains('/');

	private static readonly HashSet<string> People = new HashSet<string>(StringComparer.Ordinal)
	{
		"SimpleNpc", "Npc", "Pirate", "Militia", "Scar", "Infected", "Clicker", "Runner", "Stalker", "Bloater", "Horse", "Dog", "Dina", "Jesse", "Tommy", "Joel", "Ellie", "Abby", "Lev", "Yara", "Mel", "Owen", "Manny", "Nora", "BuddyNpc"
	};

	private static readonly string[] EmitterNames = { "emt-", "fx-", "sfx-", "sfx_", "aud-", "amb-", "vfx-" };
	private static readonly string[] ChestNames = { "chest", "lockbox", "supplybox", "supply-box", "crate-military", "dead-drop", "lootbox", "loot-box", "stash" };
	private static readonly string[] DoorNames = { "door", "gate", "garage", "shutter", "turnstile" };
	private static readonly string[] PeopleNames = { "npc-", "ch-", "c-", "ai-" };

	/// <summary>Category of one campaign spawner in the SP reference layer ("emitter" = not listed). Same rules as tools/maps/sp_reference.py, plus character and object.</summary>
	public static string Category(Spawner s)
	{
		string n = s.SpawnerName.ToLowerInvariant(), t = s.ProcessType.ToString(), art = s.ArtGroup ?? "";
		bool Starts(params string[] xs) => xs.Any(x => n.StartsWith(x, StringComparison.Ordinal));
		if (n.Length == 0 || t is "ParticleSpawner" or "ParticleMultiSpawner" or "ParticleSpawnerWater" or "ProcessDynLight" or "NdLightObject" or "SsProcess" || Starts(EmitterNames))
		{
			return "emitter";
		}
		if (Starts("tap-"))
		{
			return "traversal";
		}
		if (Starts("cover-ap") || n.Contains("coverap", StringComparison.Ordinal))
		{
			return "cover";
		}
		if (ChestNames.Any(x => n.Contains(x, StringComparison.Ordinal)))
		{
			return "chest";
		}
		if (t is "ItemPickup" or "MeleeWeapon" || Starts("item-pickup", "pickup-", "pos-pickup"))
		{
			return "pickup";
		}
		if (t is "UpgradeManualPickup" or "JournalTreasure" || Starts("coll-"))
		{
			return "collectible";
		}
		if (!Visible(art))
		{
			return "other";
		}
		if (People.Contains(t) || Starts(PeopleNames))
		{
			return "character";
		}
		return DoorNames.Any(x => n.Contains(x, StringComparison.Ordinal) || art.Contains(x, StringComparison.OrdinalIgnoreCase)) ? "door" : "object";
	}
}
