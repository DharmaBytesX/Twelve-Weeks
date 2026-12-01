using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Egodystonic.TinyFFR.Assets.Meshes;
using Egodystonic.TinyFFR.World;
using Egodystonic.TinyFFR;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>Unity's hierarchy search as a scene filter: "t:prop", "t: x", "n:door", plain text, '*' wildcards, terms ANDed. Case-insensitive substring match.
/// t: matches by kind (prop / spawner / box / loot / baked / geometry / the process type, ...); when no entity has such a kind the term matches names instead.</summary>
public sealed class SceneFilter
{
	private sealed class Term
	{
		public bool Type;                 // t: (else a name match)
		public string Text = "";
		public Regex? Rx;                 // when the text has '*'
		public bool IsKind;               // t: and some entity has such a kind (else it matches names)
	}

	public string Text { get; }
	private readonly List<Term> _terms = new List<Term>();

	private SceneFilter(string text)
	{
		Text = text;
	}

	private static bool Has(Term t, string s) => t.Rx != null ? t.Rx.IsMatch(s) : s.Contains(t.Text, StringComparison.OrdinalIgnoreCase);

	public static SceneFilter? Parse(string text)
	{
		text = (text ?? "").Trim();
		if (text.Length == 0)
		{
			return null;
		}
		SceneFilter f = new SceneFilter(text);
		string[] tok = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
		for (int i = 0; i < tok.Length; i++)
		{
			string s = tok[i];
			bool type = false;
			if (s.StartsWith("t:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("n:", StringComparison.OrdinalIgnoreCase))
			{
				type = char.ToLowerInvariant(s[0]) == 't';
				s = s.Substring(2);
				if (s.Length == 0 && i + 1 < tok.Length)
				{
					s = tok[++i];             // "t: x" with a space
				}
			}
			if (s.Length == 0)
			{
				continue;
			}
			Term t = new Term { Type = type, Text = s };
			if (s.Contains('*'))
			{
				t.Rx = new Regex(string.Join(".*", s.Split('*').Select(Regex.Escape)), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
			}
			f._terms.Add(t);
		}
		return f._terms.Count == 0 ? null : f;
	}

	/// <summary>known = every kind token that exists in the scene (so "t: x" falls back to the name when x is no kind). Call once per evaluation.</summary>
	public void Bind(HashSet<string> known)
	{
		foreach (Term t in _terms)
		{
			t.IsKind = t.Type && known.Any(k => Has(t, k));
		}
	}

	public bool Match(string name, IReadOnlyList<string> kinds)
	{
		foreach (Term t in _terms)
		{
			bool ok;
			if (t.Type)
			{
				ok = t.IsKind ? kinds.Any(k => Has(t, k)) : Has(t, name);
			}
			else
			{
				ok = Has(t, name);
			}
			if (!ok)
			{
				return false;
			}
		}
		return true;
	}

	public static List<string> KindsOf(Spawner s)
	{
		List<string> k = new List<string> { "spawner", s.ProcessType.ToString().ToLowerInvariant() };
		if (s.ArtGroup.Length > 0)
		{
			k.Add("prop");
		}
		SpotKind sk = MapKit.Classify(s);
		k.Add(sk.ToString().ToLowerInvariant());
		switch (sk)
		{
		case SpotKind.Box:
		case SpotKind.BoxSlot:
			k.Add("box");
			k.Add("supply");
			break;
		case SpotKind.ItemSpot:
		case SpotKind.SpotItem:
		case SpotKind.LootSpot:
		case SpotKind.Satchel:
		case SpotKind.Medkit:
			k.Add("loot");
			k.Add("item");
			break;
		case SpotKind.Player:
		case SpotKind.Intro0:
		case SpotKind.Intro1:
		case SpotKind.Respawn:
			k.Add("spawn");
			break;
		case SpotKind.Prop:
			k.Add("prop");
			break;
		}
		return k;
	}

	public static List<string> KindsOf(MapItem it) => new List<string> { "baked", "geometry", "mesh", "level", it.Source.Length > 0 ? System.IO.Path.GetFileNameWithoutExtension(it.Source).ToLowerInvariant() : "" };
}

public sealed partial class ViewportHost
{
	private SceneFilter? _sceneFilter;
	private HashSet<Spawner>? _filterSpawners;
	private HashSet<MapItem>? _filterItems;
	private readonly HashSet<Spawner> _filterUnpickable = new HashSet<Spawner>();
	private static readonly ColorVect FilterGrey = ColorVect.FromRgb24(0x2B2B2B);

	public bool SceneFilterActive => _sceneFilter != null;

	public int SceneFilterMatches => (_filterSpawners?.Count ?? 0) + (_filterItems?.Count ?? 0);

	private ColorVect FilterColor(Spawner s, ColorVect normal) => _filterSpawners != null && !_filterSpawners.Contains(s) ? FilterGrey : normal;

	private ColorVect MapItemBase(MapItem it) => _filterItems != null && !_filterItems.Contains(it) ? FilterGrey : MapDefaultColor;

	/// <summary>Computes the match set ONCE, then greys every non-match with a base-colour change (no mesh rebuild) and makes it unpickable. null = filter off.</summary>
	public void SetSceneFilter(SceneFilter? f)
	{
		_sceneFilter = f;
		if (f == null)
		{
			_filterSpawners = null;
			_filterItems = null;
		}
		else
		{
			HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			Dictionary<Spawner, List<string>> sk = new Dictionary<Spawner, List<string>>();
			foreach (Spawner s in _markers.Keys)
			{
				List<string> k = SceneFilter.KindsOf(s);
				sk[s] = k;
				known.UnionWith(k);
			}
			Dictionary<MapItem, List<string>> ik = new Dictionary<MapItem, List<string>>();
			foreach (MapItem it in _mapItems)
			{
				List<string> k = SceneFilter.KindsOf(it);
				ik[it] = k;
				known.UnionWith(k);
			}
			f.Bind(known);
			_filterSpawners = new HashSet<Spawner>(sk.Where(kv => f.Match(kv.Key.SpawnerName + " " + kv.Key.ArtGroup, kv.Value)).Select(kv => kv.Key));
			_filterItems = new HashSet<MapItem>(ik.Where(kv => f.Match(kv.Key.Name, kv.Value)).Select(kv => kv.Key));
		}
		ApplyFilterColors();
	}

	private void ApplyFilterColors()
	{
		foreach (MapItem it in _mapItems)
		{
			SetMapItemColor(it, _mapSel.Contains(it) ? MapSelectedColor : MapItemBase(it));
		}
		foreach (var (spawner, entry) in _markers)
		{
			entry.Instance.SetDefaultMaterialBaseColor(MarkerColor(spawner));
			bool off = _filterSpawners != null && !_filterSpawners.Contains(spawner);
			if (off && !_filterUnpickable.Contains(spawner) && !_hiddenSpawners.Contains(spawner) && !_lockedSpawners.Contains(spawner))
			{
				_gizmo.RemoveSelectable(entry.Instance);
				_filterUnpickable.Add(spawner);
			}
			else if (!off && _filterUnpickable.Remove(spawner) && !_hiddenSpawners.Contains(spawner) && !_lockedSpawners.Contains(spawner))
			{
				_gizmo.AddSelectable(entry.Instance);
			}
		}
	}
}
