using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using Newtonsoft.Json;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Unity;

/// <summary>one key chord: a key plus modifiers ("Ctrl+Shift+V", "Shift+Space", "\", "`").</summary>
public readonly record struct KeyChord(Key Key, ModifierKeys Mods)
{
	public static readonly KeyChord None = new KeyChord(System.Windows.Input.Key.None, ModifierKeys.None);

	public bool IsNone => Key == System.Windows.Input.Key.None;

	private static readonly (Key K, string Name)[] Names =
	{
		(Key.Oem5, "\\"), (Key.OemOpenBrackets, "["), (Key.Oem6, "]"), (Key.Oem3, "`"), (Key.OemMinus, "-"), (Key.OemPlus, "="),
		(Key.OemComma, ","), (Key.OemPeriod, "."), (Key.Oem2, "/"), (Key.Oem1, ";"), (Key.Oem7, "'"), (Key.Space, "Space"),
		(Key.Return, "Enter"), (Key.Back, "Backspace"), (Key.Escape, "Esc"), (Key.Delete, "Delete"), (Key.Prior, "PageUp"), (Key.Next, "PageDown"),
		(Key.D0, "0"), (Key.D1, "1"), (Key.D2, "2"), (Key.D3, "3"), (Key.D4, "4"), (Key.D5, "5"), (Key.D6, "6"), (Key.D7, "7"), (Key.D8, "8"), (Key.D9, "9"),
	};

	public static string KeyName(Key k)
	{
		foreach (var (key, name) in Names)
		{
			if (key == k)
			{
				return name;
			}
		}
		return k.ToString();
	}

	public override string ToString()
	{
		if (IsNone)
		{
			return "";
		}
		List<string> p = new List<string>();
		if (Mods.HasFlag(ModifierKeys.Control)) p.Add("Ctrl");
		if (Mods.HasFlag(ModifierKeys.Alt)) p.Add("Alt");
		if (Mods.HasFlag(ModifierKeys.Shift)) p.Add("Shift");
		p.Add(KeyName(Key));
		return string.Join("+", p);
	}

	public static KeyChord Parse(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return None;
		}
		string t = text.Trim();
		ModifierKeys m = ModifierKeys.None;
		while (true)
		{
			if (t.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase)) { m |= ModifierKeys.Control; t = t.Substring(5); }
			else if (t.StartsWith("Alt+", StringComparison.OrdinalIgnoreCase)) { m |= ModifierKeys.Alt; t = t.Substring(4); }
			else if (t.StartsWith("Shift+", StringComparison.OrdinalIgnoreCase)) { m |= ModifierKeys.Shift; t = t.Substring(6); }
			else break;
		}
		foreach (var (key, name) in Names)
		{
			if (string.Equals(name, t, StringComparison.OrdinalIgnoreCase))
			{
				return new KeyChord(key, m);
			}
		}
		return Enum.TryParse(t, true, out Key k) ? new KeyChord(k, m) : None;
	}

	/// <summary>The chord of a key event (Alt combinations arrive as Key.System).</summary>
	public static KeyChord FromEvent(KeyEventArgs e)
	{
		Key k = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
		if (k == System.Windows.Input.Key.ImeProcessed)
		{
			k = e.ImeProcessedKey;
		}
		return new KeyChord(k, Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift));
	}

	public static bool IsModifierKey(Key k) => k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;
}

/// <summary>one rebindable command of the Shortcuts Manager.</summary>
public sealed class ShortcutCommand
{
	public string Id = "";
	public string Category = "";
	public string Name = "";
	public KeyChord Default;
	public KeyChord Binding;
	public Action Run = () => { };
	public Func<bool>? CanRun;
	public bool IsRebound => Binding != Default;
}

/// <summary>
/// Unity Shortcuts Manager model: commands with a default chord and a user binding (shortcuts.json next to the exe:
/// { "command.id": "Ctrl+Alt+F", "other.id": "" }; an empty string = no shortcut). Keys of a rebound command's default no longer run it.
/// </summary>
public sealed class ShortcutRegistry
{
	private readonly List<ShortcutCommand> _commands = new List<ShortcutCommand>();

	public IReadOnlyList<ShortcutCommand> Commands => _commands;

	public static string FilePath => Path.Combine(AppPaths.BaseDirectory, "shortcuts.json");

	public event Action? Changed;

	public ShortcutCommand Add(string id, string category, string name, string chord, Action run, Func<bool>? canRun = null)
	{
		KeyChord c = KeyChord.Parse(chord);
		ShortcutCommand cmd = new ShortcutCommand { Id = id, Category = category, Name = name, Default = c, Binding = c, Run = run, CanRun = canRun };
		_commands.Add(cmd);
		return cmd;
	}

	public ShortcutCommand? Find(string id) => _commands.FirstOrDefault(c => c.Id == id);

	public string ChordText(string id) => Find(id)?.Binding.ToString() ?? "";

	public void Load()
	{
		try
		{
			if (!File.Exists(FilePath))
			{
				return;
			}
			Dictionary<string, string>? map = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(FilePath));
			if (map == null)
			{
				return;
			}
			foreach (ShortcutCommand c in _commands)
			{
				if (map.TryGetValue(c.Id, out string? s))
				{
					c.Binding = KeyChord.Parse(s);
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn("shortcuts.json could not be read: " + ex.Message);
		}
	}

	public void Save()
	{
		try
		{
			Dictionary<string, string> map = _commands.Where(c => c.IsRebound).ToDictionary(c => c.Id, c => c.Binding.ToString());
			File.WriteAllText(FilePath, JsonConvert.SerializeObject(map, Formatting.Indented));
		}
		catch (Exception ex)
		{
			Log.Warn("shortcuts.json could not be written: " + ex.Message);
		}
		Changed?.Invoke();
	}

	public void Rebind(ShortcutCommand cmd, KeyChord chord)
	{
		cmd.Binding = chord;
		Save();
	}

	/// <summary>Other commands that use this chord.</summary>
	public List<ShortcutCommand> ConflictsOf(ShortcutCommand cmd) => cmd.Binding.IsNone ? new List<ShortcutCommand>() : _commands.Where(c => c != cmd && c.Binding == cmd.Binding).ToList();

	/// <summary>Runs the command bound to chord. True = handled (also true for the default chord of a command that was rebound away: that key then does nothing,
	/// so the old hard-wired handler does not run either).</summary>
	public bool TryRun(KeyChord chord)
	{
		if (chord.IsNone || KeyChord.IsModifierKey(chord.Key))
		{
			return false;
		}
		foreach (ShortcutCommand c in _commands)
		{
			if (c.Binding == chord && (c.CanRun == null || c.CanRun()))
			{
				try
				{
					c.Run();
				}
				catch (Exception ex)
				{
					Log.Error($"Shortcut '{c.Name}' failed: {ex.Message}");
				}
				return true;
			}
		}
		return _commands.Any(c => c.IsRebound && c.Default == chord && !_commands.Any(o => o.Binding == chord));
	}
}
