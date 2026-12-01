using System;
using System.Numerics;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Editing;

public class FeatureDocument
{
	private sealed class EditCommand : IEditorCommand
	{
		private readonly FeatureDocument _doc;

		private readonly FeatureDbInfo _before;

		private readonly FeatureDbInfo _after;

		public string Description { get; }

		public EditCommand(FeatureDocument doc, FeatureDbInfo before, FeatureDbInfo after, string description)
		{
			_doc = doc;
			_before = before;
			_after = after;
			Description = description;
		}

		public void Apply()
		{
			_doc.Restore(_after.DeepClone());
		}

		public void Revert()
		{
			_doc.Restore(_before.DeepClone());
		}
	}

	private sealed class ReplaceCommand : IEditorCommand
	{
		private readonly FeatureDocument _doc;

		private readonly FeatureDbInfo? _before;

		private readonly FeatureDbInfo? _after;

		public string Description { get; }

		public ReplaceCommand(FeatureDocument doc, FeatureDbInfo? before, FeatureDbInfo? after, string description)
		{
			_doc = doc;
			_before = before;
			_after = after;
			Description = description;
		}

		public void Apply()
		{
			_doc.Restore(_after?.DeepClone());
		}

		public void Revert()
		{
			_doc.Restore(_before?.DeepClone());
		}
	}

	private UndoStack? _undo;

	public FeatureDbInfo? Features { get; private set; }

	public int SelectedEdgeIndex { get; private set; } = -1;

	public CoverEdge? SelectedEdge
	{
		get
		{
			if (Features == null || SelectedEdgeIndex < 0 || SelectedEdgeIndex >= Features.Edges.Count)
			{
				return null;
			}
			return Features.Edges[SelectedEdgeIndex];
		}
	}

	public bool HasFeatures
	{
		get
		{
			FeatureDbInfo features = Features;
			if (features != null)
			{
				return !features.IsEmpty;
			}
			return false;
		}
	}

	public bool IsDraggingEdge { get; set; }

	public event Action? FeaturesReset;

	public event Action? SelectionChanged;

	public event Action? DataChanged;

	public void AttachUndo(UndoStack undo)
	{
		_undo = undo;
	}

	public void Load(FeatureDbInfo? features)
	{
		if (Features != null)
		{
			_undo?.Clear();
		}
		Features = features;
		SelectedEdgeIndex = -1;
		this.FeaturesReset?.Invoke();
		this.SelectionChanged?.Invoke();
	}

	public void Clear()
	{
		Load(null);
	}

	public void Select(int edgeIndex)
	{
		if (SelectedEdgeIndex != edgeIndex)
		{
			SelectedEdgeIndex = ((Features != null && edgeIndex >= 0 && edgeIndex < Features.Edges.Count) ? edgeIndex : (-1));
			this.SelectionChanged?.Invoke();
		}
	}

	public FeatureDbInfo Snapshot()
	{
		return Features?.DeepClone() ?? new FeatureDbInfo();
	}

	public void ReplaceAll(FeatureDbInfo? features, string description)
	{
		FeatureDbInfo features2 = Features;
		Features = features;
		SelectedEdgeIndex = -1;
		_undo?.Record(new ReplaceCommand(this, features2?.DeepClone(), features?.DeepClone(), description));
		this.FeaturesReset?.Invoke();
		this.SelectionChanged?.Invoke();
	}

	public int AddEdge(Vector3 worldCenter)
	{
		if (Features == null)
		{
			FeatureDbInfo featureDbInfo = (Features = new FeatureDbInfo());
		}
		FeatureDbInfo before = Snapshot();
		Features.Edges.Add(new CoverEdge
		{
			P0 = worldCenter + new Vector3(-0.5f, 0f, 0f),
			P1 = worldCenter + new Vector3(0.5f, 0f, 0f),
			NUp = Vector3.UnitY,
			NFace = new Vector3(0f, 0f, 1f),
			Flags0 = 2,
			Flags1 = 1,
			Flags2 = 1,
			Flags3 = 1
		});
		Features.Dirty = true;
		RecordEdit(before, "Add climb edge");
		this.FeaturesReset?.Invoke();
		Select(Features.Edges.Count - 1);
		return Features.Edges.Count - 1;
	}

	/// <summary>Appends finished records (the Alt+click tool) as one undo step; selects the first new one.</summary>
	public void AppendEdges(System.Collections.Generic.IList<CoverEdge> edges, string description)
	{
		if (edges.Count == 0)
		{
			return;
		}
		if (Features == null)
		{
			Features = new FeatureDbInfo();
		}
		FeatureDbInfo before = Snapshot();
		int first = Features.Edges.Count;
		foreach (CoverEdge e in edges)
		{
			Features.Edges.Add(e);
		}
		Features.Dirty = true;
		RecordEdit(before, description);
		this.FeaturesReset?.Invoke();
		Select(first);
	}

	public void DeleteEdge(int index)
	{
		if (Features == null || index < 0 || index >= Features.Edges.Count || Features.Edges[index].IsGenerated)
		{
			return;
		}
		FeatureDbInfo before = Snapshot();
		CoverEdge coverEdge = Features.Edges[index];
		if (coverEdge.PrevIndex != ushort.MaxValue && coverEdge.PrevIndex < Features.Edges.Count)
		{
			Features.Edges[coverEdge.PrevIndex].NextIndex = ushort.MaxValue;
		}
		if (coverEdge.NextIndex != ushort.MaxValue && coverEdge.NextIndex < Features.Edges.Count)
		{
			Features.Edges[coverEdge.NextIndex].PrevIndex = ushort.MaxValue;
		}
		ClearLoopFlag(index);
		Features.Edges.RemoveAt(index);
		foreach (CoverEdge edge in Features.Edges)
		{
			if (edge.PrevIndex != ushort.MaxValue)
			{
				if (edge.PrevIndex == index)
				{
					edge.PrevIndex = ushort.MaxValue;
				}
				else if (edge.PrevIndex > index)
				{
					edge.PrevIndex--;
				}
			}
			if (edge.NextIndex != ushort.MaxValue)
			{
				if (edge.NextIndex == index)
				{
					edge.NextIndex = ushort.MaxValue;
				}
				else if (edge.NextIndex > index)
				{
					edge.NextIndex--;
				}
			}
		}
		Features.Dirty = true;
		RecordEdit(before, "Delete climb edge");
		SelectedEdgeIndex = -1;
		this.FeaturesReset?.Invoke();
		this.SelectionChanged?.Invoke();
	}

	private void ClearLoopFlag(int start)
	{
		if (Features == null)
		{
			return;
		}
		int num = start;
		for (int i = 0; i <= Features.Edges.Count; i++)
		{
			if (num == 65535)
			{
				break;
			}
			if (num >= Features.Edges.Count)
			{
				break;
			}
			Features.Edges[num].Flags1 &= 191;
			num = Features.Edges[num].NextIndex;
			if (num == start)
			{
				break;
			}
		}
		num = Features.Edges[start].PrevIndex;
		for (int j = 0; j <= Features.Edges.Count; j++)
		{
			if (num == 65535)
			{
				break;
			}
			if (num >= Features.Edges.Count)
			{
				break;
			}
			Features.Edges[num].Flags1 &= 191;
			num = Features.Edges[num].PrevIndex;
			if (num == start)
			{
				break;
			}
		}
	}

	public void MoveEndpointWelded(int edgeIndex, bool endB, Vector3 to, bool notify = true)
	{
		if (Features == null || edgeIndex < 0 || edgeIndex >= Features.Edges.Count)
		{
			return;
		}
		CoverEdge coverEdge = Features.Edges[edgeIndex];
		if (coverEdge.IsGenerated)
		{
			return;      // generated by the build scripts: read-only here (change tools/part1/p1_*.py)
		}
		Vector3 vector = (endB ? coverEdge.P1 : coverEdge.P0);
		if (endB)
		{
			coverEdge.P1 = to;
		}
		else
		{
			coverEdge.P0 = to;
		}
		ushort num = (endB ? coverEdge.NextIndex : coverEdge.PrevIndex);
		if (num != ushort.MaxValue && num < Features.Edges.Count)
		{
			CoverEdge coverEdge2 = Features.Edges[num];
			if (endB && coverEdge2.P0 == vector)
			{
				coverEdge2.P0 = to;
			}
			else if (!endB && coverEdge2.P1 == vector)
			{
				coverEdge2.P1 = to;
			}
		}
		Features.Dirty = true;
		if (notify)
		{
			this.DataChanged?.Invoke();
		}
	}

	public void TranslateEdge(int edgeIndex, Vector3 delta)
	{
		if (Features != null && edgeIndex >= 0 && edgeIndex < Features.Edges.Count)
		{
			CoverEdge coverEdge = Features.Edges[edgeIndex];
			if (coverEdge.IsGenerated)
			{
				return;
			}
			MoveEndpointWelded(edgeIndex, endB: false, coverEdge.P0 + delta, notify: false);
			MoveEndpointWelded(edgeIndex, endB: true, coverEdge.P1 + delta);
		}
	}

	public void CommitEdit(FeatureDbInfo before, string description)
	{
		if (Features != null)
		{
			Features.Dirty = true;
			RecordEdit(before, description);
			this.DataChanged?.Invoke();
		}
	}

	private void RecordEdit(FeatureDbInfo before, string description)
	{
		_undo?.Record(new EditCommand(this, before, Snapshot(), description));
	}

	private void Restore(FeatureDbInfo? state)
	{
		Features = state;
		if (Features == null || SelectedEdgeIndex >= Features.Edges.Count)
		{
			SelectedEdgeIndex = -1;
		}
		this.FeaturesReset?.Invoke();
		this.SelectionChanged?.Invoke();
	}
}
