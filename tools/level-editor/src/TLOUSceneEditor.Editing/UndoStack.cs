using System;
using System.Collections.Generic;

namespace TLOUSceneEditor.Editing;

public class UndoStack
{
	private const int MaxDepth = 200;

	private readonly List<IEditorCommand> _undo = new List<IEditorCommand>();

	private readonly List<IEditorCommand> _redo = new List<IEditorCommand>();

	public bool CanUndo => _undo.Count > 0;

	public bool CanRedo => _redo.Count > 0;

	public string? NextUndoDescription
	{
		get
		{
			if (_undo.Count <= 0)
			{
				return null;
			}
			List<IEditorCommand> undo = _undo;
			return undo[undo.Count - 1].Description;
		}
	}

	public string? NextRedoDescription
	{
		get
		{
			if (_redo.Count <= 0)
			{
				return null;
			}
			List<IEditorCommand> redo = _redo;
			return redo[redo.Count - 1].Description;
		}
	}

	public event Action? Changed;

	/// <summary>The command on top of the undo list (identity marker for the dirty "*" state).</summary>
	public object? Top => _undo.Count > 0 ? _undo[_undo.Count - 1] : null;

	public void Record(IEditorCommand command)
	{
		_undo.Add(command);
		if (_undo.Count > 200)
		{
			_undo.RemoveAt(0);
		}
		_redo.Clear();
		this.Changed?.Invoke();
	}

	public void Undo()
	{
		if (_undo.Count != 0)
		{
			List<IEditorCommand> undo = _undo;
			IEditorCommand editorCommand = undo[undo.Count - 1];
			_undo.RemoveAt(_undo.Count - 1);
			editorCommand.Revert();
			_redo.Add(editorCommand);
			this.Changed?.Invoke();
		}
	}

	public void Redo()
	{
		if (_redo.Count != 0)
		{
			List<IEditorCommand> redo = _redo;
			IEditorCommand editorCommand = redo[redo.Count - 1];
			_redo.RemoveAt(_redo.Count - 1);
			editorCommand.Apply();
			_undo.Add(editorCommand);
			this.Changed?.Invoke();
		}
	}

	/// <summary>Drops every command matching the predicate from both lists (a finished edge-tool session replaces its per-point commands with one).</summary>
	public void RemoveWhere(Predicate<IEditorCommand> match)
	{
		_undo.RemoveAll(match);
		_redo.RemoveAll(match);
		this.Changed?.Invoke();
	}

	/// <summary>Undo History window: descriptions, oldest first.</summary>
	public IReadOnlyList<string> UndoDescriptions => _undo.ConvertAll(c => c.Description);

	/// <summary>Undo History window: redo descriptions, next redo first.</summary>
	public IReadOnlyList<string> RedoDescriptions
	{
		get
		{
			List<string> l = _redo.ConvertAll(c => c.Description);
			l.Reverse();
			return l;
		}
	}

	public int UndoCount => _undo.Count;

	/// <summary>folds the commands recorded since undo depth `fromCount` into one step (Create Empty Parent, Paste as Child).</summary>
	public void MergeSince(int fromCount, string description)
	{
		int n = _undo.Count - fromCount;
		if (fromCount < 0 || n < 2)
		{
			return;
		}
		List<IEditorCommand> part = _undo.GetRange(fromCount, n);
		_undo.RemoveRange(fromCount, n);
		_undo.Add(new MergedCommand(description, part));
		this.Changed?.Invoke();
	}

	private sealed class MergedCommand : IEditorCommand
	{
		private readonly List<IEditorCommand> _parts;

		public string Description { get; }

		public MergedCommand(string description, List<IEditorCommand> parts)
		{
			Description = description;
			_parts = parts;
		}

		public void Apply()
		{
			foreach (IEditorCommand c in _parts)
			{
				c.Apply();
			}
		}

		public void Revert()
		{
			for (int i = _parts.Count - 1; i >= 0; i--)
			{
				_parts[i].Revert();
			}
		}
	}

	public void Clear()
	{
		_undo.Clear();
		_redo.Clear();
		this.Changed?.Invoke();
	}
}
