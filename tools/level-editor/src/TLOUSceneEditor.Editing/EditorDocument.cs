using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Editing;

public class EditorDocument
{
	private class CompositeCommand(string description, List<IEditorCommand> commands) : IEditorCommand
	{
		public string Description => description;

		public void Apply()
		{
			foreach (IEditorCommand item in commands)
			{
				item.Apply();
			}
		}

		public void Revert()
		{
			for (int num = commands.Count - 1; num >= 0; num--)
			{
				commands[num].Revert();
			}
		}
	}

	private class AddRemoveCommand(EditorDocument document, Spawner spawner, bool isAdd) : IEditorCommand
	{
		public string Description => (isAdd ? "Add " : "Delete ") + spawner.SpawnerName;

		public void Apply()
		{
			if (isAdd)
			{
				document.AddSpawner(spawner, recordUndo: false);
			}
			else
			{
				document.RemoveSpawner(spawner, recordUndo: false);
			}
		}

		public void Revert()
		{
			if (isAdd)
			{
				document.RemoveSpawner(spawner, recordUndo: false);
			}
			else
			{
				document.AddSpawner(spawner, recordUndo: false);
			}
		}
	}

	private class DeleteSubtreeCommand(EditorDocument document, List<Spawner> subtree) : IEditorCommand
	{
		public string Description => "Delete " + subtree[0].SpawnerName + ((subtree.Count > 1) ? $" (+{subtree.Count - 1})" : "");

		public void Apply()
		{
			bool flag = false;
			foreach (Spawner item in subtree)
			{
				document.Spawners.Remove(item);
				flag |= document.RemoveFromSelection(item);
				document.SpawnerRemoved?.Invoke(item);
			}
			if (flag)
			{
				document.SelectionChanged?.Invoke(document._primary);
			}
		}

		public void Revert()
		{
			foreach (Spawner item in subtree)
			{
				document.Spawners.Add(item);
				document.SpawnerAdded?.Invoke(item);
			}
		}
	}

	private class TransformCommand(EditorDocument document, Spawner spawner, Vector3 oldPos, Vector3 oldRot, Vector3 oldScale, Quaternion? oldQuat, Vector3 newPos, Vector3 newRot, Vector3 newScale, Quaternion? newQuat) : IEditorCommand
	{
		public string Description => "Transform " + spawner.SpawnerName;

		public void Apply()
		{
			Set(newPos, newRot, newScale, newQuat);
		}

		public void Revert()
		{
			Set(oldPos, oldRot, oldScale, oldQuat);
		}

		private void Set(Vector3 position, Vector3 rotation, Vector3 scale, Quaternion? sourceQuat)
		{
			spawner.Position = position;
			spawner.RotationEuler = rotation;
			spawner.SourceRotationQuaternion = sourceQuat;
			spawner.Scale = scale;
			document.NotifyChanged(spawner);
		}
	}

	private class SnapshotCommand(EditorDocument document, Spawner spawner, Spawner before, Spawner after, string description) : IEditorCommand
	{
		public string Description => description;

		public void Apply()
		{
			CopyInto(after);
		}

		public void Revert()
		{
			CopyInto(before);
		}

		private void CopyInto(Spawner source)
		{
			spawner.SpawnerName = source.SpawnerName;
			spawner.ProcessType = source.ProcessType;
			spawner.ArtGroup = source.ArtGroup;
			spawner.Parent = source.Parent;
			spawner.Position = source.Position;
			spawner.RotationEuler = source.RotationEuler;
			spawner.SourceRotationQuaternion = source.SourceRotationQuaternion;
			spawner.Scale = source.Scale;
			spawner.AutoSpawn = source.AutoSpawn;
			spawner.MultiSpawn = source.MultiSpawn;
			spawner.SpawnerNotes = source.SpawnerNotes;
			spawner.SpawnerProperties.Clear();
			foreach (SpawnerProperty spawnerProperty in source.SpawnerProperties)
			{
				spawner.SpawnerProperties.Add(spawnerProperty.Clone());
			}
			document.NotifyChanged(spawner);
		}
	}

	private readonly List<Spawner> _selection = new List<Spawner>();

	private Spawner? _primary;

	public List<Spawner> Spawners { get; } = new List<Spawner>();

	public UndoStack Undo { get; } = new UndoStack();

	public IReadOnlyList<Spawner> Selection => _selection;

	public Spawner? Selected => _primary;

	internal event Action<Spawner>? SpawnerAdded;

	internal event Action<Spawner>? SpawnerRemoved;

	public event Action<Spawner>? SpawnerChanged;

	public event Action<Spawner?>? SelectionChanged;

	public event Action? SceneReset;

	public void Select(Spawner? spawner)
	{
		if (_primary != spawner || _selection.Count > 1)
		{
			_selection.Clear();
			if (spawner != null)
			{
				_selection.Add(spawner);
			}
			_primary = spawner;
			this.SelectionChanged?.Invoke(_primary);
		}
	}

	public void ToggleSelect(Spawner spawner)
	{
		if (_selection.Remove(spawner))
		{
			if (_primary == spawner)
			{
				object primary;
				if (_selection.Count <= 0)
				{
					primary = null;
				}
				else
				{
					List<Spawner> selection = _selection;
					primary = selection[selection.Count - 1];
				}
				_primary = (Spawner?)primary;
			}
		}
		else
		{
			_selection.Add(spawner);
			_primary = spawner;
		}
		this.SelectionChanged?.Invoke(_primary);
	}

	public void SelectMany(IEnumerable<Spawner> spawners, Spawner? primary = null)
	{
		_selection.Clear();
		foreach (Spawner spawner in spawners)
		{
			if (!_selection.Contains(spawner))
			{
				_selection.Add(spawner);
			}
		}
		object obj = primary;
		if (obj == null)
		{
			if (_selection.Count <= 0)
			{
				obj = null;
			}
			else
			{
				List<Spawner> selection = _selection;
				obj = selection[selection.Count - 1];
			}
		}
		_primary = (Spawner?)obj;
		if (_primary != null && !_selection.Contains(_primary))
		{
			_selection.Add(_primary);
		}
		this.SelectionChanged?.Invoke(_primary);
	}

	public void NotifyChanged(Spawner spawner)
	{
		this.SpawnerChanged?.Invoke(spawner);
	}

	public void ResetScene()
	{
		Spawners.Clear();
		_selection.Clear();
		_primary = null;
		Undo.Clear();
		this.SceneReset?.Invoke();
		this.SelectionChanged?.Invoke(null);
	}

	public void LoadSpawners(IEnumerable<Spawner> spawners)
	{
		foreach (Spawner spawner in spawners)
		{
			Spawners.Add(spawner);
			this.SpawnerAdded?.Invoke(spawner);
		}
	}

	public string GenerateSpawnerName(string baseName, ISet<string>? reservedNames = null)
	{
		string value = Regex.Replace(baseName, "-\\d+$", "");
		int num = 1;
		string newName;
		do
		{
			newName = $"{value}-{num}";
			num++;
		}
		while (Spawners.Any((Spawner s) => s.SpawnerName == newName) || (reservedNames != null && reservedNames.Contains(newName)));
		return newName;
	}

	public void AddSpawner(Spawner spawner, bool recordUndo = true)
	{
		Spawners.Add(spawner);
		this.SpawnerAdded?.Invoke(spawner);
		if (recordUndo)
		{
			Undo.Record(new AddRemoveCommand(this, spawner, isAdd: true));
		}
	}

	public void RemoveSpawner(Spawner spawner, bool recordUndo = true)
	{
		List<Spawner> list = CollectSubtree(spawner);
		bool flag = false;
		foreach (Spawner item in list)
		{
			Spawners.Remove(item);
			flag |= RemoveFromSelection(item);
			this.SpawnerRemoved?.Invoke(item);
		}
		if (flag)
		{
			this.SelectionChanged?.Invoke(_primary);
		}
		if (recordUndo)
		{
			Undo.Record(new DeleteSubtreeCommand(this, list));
		}
	}

	public void RemoveSpawners(IReadOnlyList<Spawner> spawners)
	{
		List<List<Spawner>> list = new List<List<Spawner>>();
		bool flag = false;
		foreach (Spawner spawner in spawners)
		{
			if (!Spawners.Contains(spawner))
			{
				continue;
			}
			List<Spawner> list2 = CollectSubtree(spawner);
			foreach (Spawner item in list2)
			{
				Spawners.Remove(item);
				flag |= RemoveFromSelection(item);
				this.SpawnerRemoved?.Invoke(item);
			}
			list.Add(list2);
		}
		if (flag)
		{
			this.SelectionChanged?.Invoke(_primary);
		}
		if (list.Count == 0)
		{
			return;
		}
		if (list.Count == 1)
		{
			Undo.Record(new DeleteSubtreeCommand(this, list[0]));
			return;
		}
		int value = list.Sum((List<Spawner> subtree) => subtree.Count);
		Undo.Record(new CompositeCommand($"Delete {value} spawners", ((IEnumerable<List<Spawner>>)list).Select((Func<List<Spawner>, IEditorCommand>)((List<Spawner> subtree) => new DeleteSubtreeCommand(this, subtree))).ToList()));
	}

	public void AddSpawners(IReadOnlyList<Spawner> spawners)
	{
		foreach (Spawner spawner in spawners)
		{
			Spawners.Add(spawner);
			this.SpawnerAdded?.Invoke(spawner);
		}
		if (spawners.Count == 0)
		{
			return;
		}
		if (spawners.Count == 1)
		{
			Undo.Record(new AddRemoveCommand(this, spawners[0], isAdd: true));
			return;
		}
		Undo.Record(new CompositeCommand($"Add {spawners.Count} spawners", ((IEnumerable<Spawner>)spawners).Select((Func<Spawner, IEditorCommand>)((Spawner s) => new AddRemoveCommand(this, s, isAdd: true))).ToList()));
	}

	private bool RemoveFromSelection(Spawner spawner)
	{
		if (!_selection.Remove(spawner))
		{
			return false;
		}
		if (_primary == spawner)
		{
			object primary;
			if (_selection.Count <= 0)
			{
				primary = null;
			}
			else
			{
				List<Spawner> selection = _selection;
				primary = selection[selection.Count - 1];
			}
			_primary = (Spawner?)primary;
		}
		return true;
	}

	public List<Spawner> CollectSubtree(Spawner root)
	{
		List<Spawner> list = new List<Spawner> { root };
		for (int i = 0; i < list.Count; i++)
		{
			foreach (Spawner spawner in Spawners)
			{
				if (spawner.Parent == list[i] && !list.Contains(spawner))
				{
					list.Add(spawner);
				}
			}
		}
		return list;
	}

	public bool WouldCreateParentCycle(Spawner spawner, Spawner? candidateParent)
	{
		HashSet<Spawner> hashSet = new HashSet<Spawner>();
		for (Spawner spawner2 = candidateParent; spawner2 != null; spawner2 = spawner2.Parent)
		{
			if (spawner2 == spawner || !hashSet.Add(spawner2))
			{
				return true;
			}
		}
		return false;
	}

	public void RecordTransformEdit(Spawner spawner, Vector3 oldPosition, Vector3 oldRotation, Vector3 oldScale, Quaternion? oldSourceQuat)
	{
		Undo.Record(new TransformCommand(this, spawner, oldPosition, oldRotation, oldScale, oldSourceQuat, spawner.Position, spawner.RotationEuler, spawner.Scale, spawner.SourceRotationQuaternion));
	}

	public void RecordTransformEdits(IReadOnlyList<(Spawner Spawner, Vector3 OldPosition, Vector3 OldRotation, Vector3 OldScale, Quaternion? OldSourceQuat)> edits)
	{
		if (edits.Count == 0)
		{
			return;
		}
		if (edits.Count == 1)
		{
			(Spawner, Vector3, Vector3, Vector3, Quaternion?) tuple = edits[0];
			RecordTransformEdit(tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5);
			return;
		}
		List<IEditorCommand> commands = edits.Select<(Spawner, Vector3, Vector3, Vector3, Quaternion?), IEditorCommand>(((Spawner Spawner, Vector3 OldPosition, Vector3 OldRotation, Vector3 OldScale, Quaternion? OldSourceQuat) e) => new TransformCommand(this, e.Spawner, e.OldPosition, e.OldRotation, e.OldScale, e.OldSourceQuat, e.Spawner.Position, e.Spawner.RotationEuler, e.Spawner.Scale, e.Spawner.SourceRotationQuaternion)).ToList();
		Undo.Record(new CompositeCommand($"Transform {edits.Count} spawners", commands));
	}

	/// <summary>One undo step for several snapshot edits (hierarchy reparent / rename of a multi-selection).</summary>
	public void RecordSnapshotEdits(IReadOnlyList<(Spawner Spawner, Spawner Before)> edits, string description)
	{
		if (edits.Count == 0)
		{
			return;
		}
		List<IEditorCommand> commands = edits.Select<(Spawner, Spawner), IEditorCommand>(e => new SnapshotCommand(this, e.Item1, e.Item2, CloneWithParent(e.Item1), description)).ToList();
		Undo.Record(commands.Count == 1 ? commands[0] : new CompositeCommand(description, commands));
	}

	private static Spawner CloneWithParent(Spawner s)
	{
		Spawner c = s.Clone();
		c.Parent = s.Parent;
		return c;
	}

	public void RecordSnapshotEdit(Spawner spawner, Spawner beforeSnapshot, string description)
	{
		Undo.Record(new SnapshotCommand(this, spawner, beforeSnapshot, spawner.Clone(), description));
	}
}
