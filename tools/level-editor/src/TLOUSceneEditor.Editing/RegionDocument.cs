using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Editing;

public class RegionDocument
{
	public enum RegionFamily
	{
		Prone,
		ChainedInfected,
		Darkness,
		Pursue,
		SafeSpawn,
		Other
	}

	private sealed class RegionListCommand : IEditorCommand
	{
		private readonly RegionDocument _doc;

		private readonly RegionInfo _region;

		private readonly RegionTreeInfo? _createdTree;

		private readonly bool _addOnApply;

		private readonly (bool Dirty, bool GeometryDirty) _beforeFlags;

		public string Description { get; }

		public RegionListCommand(RegionDocument doc, RegionInfo region, RegionTreeInfo? createdTree, bool addOnApply, (bool, bool) beforeFlags, string description)
		{
			_doc = doc;
			_region = region;
			_createdTree = createdTree;
			_addOnApply = addOnApply;
			_beforeFlags = beforeFlags;
			Description = description;
		}

		public void Apply()
		{
			Set(_addOnApply, restoreFlags: false);
		}

		public void Revert()
		{
			Set(!_addOnApply, restoreFlags: true);
		}

		private void Set(bool present, bool restoreFlags)
		{
			if (present)
			{
				if (_createdTree != null && _doc.Tree == null)
				{
					_doc.Tree = _createdTree;
				}
				if (_doc.Tree != null && !_doc.Tree.Regions.Contains(_region))
				{
					_doc.Tree.Regions.Add(_region);
				}
			}
			else if (_doc.Tree != null && _doc.Tree.Regions.Contains(_region))
			{
				_doc.Tree.Regions.Remove(_region);
				if (_doc.SelectedRegion == _region)
				{
					_doc.Select(null);
				}
				if (_createdTree != null && _doc.Tree == _createdTree && _doc.Tree.Regions.Count == 0)
				{
					_doc.Tree = null;
				}
			}
			if (_doc.Tree != null)
			{
				if (restoreFlags)
				{
					(_doc.Tree.Dirty, _doc.Tree.GeometryDirty) = _beforeFlags;
				}
				else
				{
					_doc.Tree.Dirty = (_doc.Tree.GeometryDirty = true);
				}
			}
			_doc.RegionsReset?.Invoke();
		}
	}

	private sealed class RegionEditCommand : IEditorCommand
	{
		private readonly RegionDocument _doc;

		private readonly RegionInfo _region;

		private readonly RegionInfo _before;

		private readonly RegionInfo _after;

		private readonly (bool, bool) _beforeFlags;

		private readonly (bool, bool) _afterFlags;

		public string Description { get; }

		public RegionEditCommand(RegionDocument doc, RegionInfo region, RegionInfo before, RegionInfo after, (bool, bool) beforeFlags, (bool, bool) afterFlags, string description)
		{
			_doc = doc;
			_region = region;
			_before = before;
			_after = after;
			_beforeFlags = beforeFlags;
			_afterFlags = afterFlags;
			Description = description;
		}

		public void Apply()
		{
			_doc.RestoreSnapshot(_region, _after, _afterFlags);
		}

		public void Revert()
		{
			_doc.RestoreSnapshot(_region, _before, _beforeFlags);
		}
	}

	private static readonly List<RegionInfo> _empty = new List<RegionInfo>();

	private UndoStack? _undo;

	private bool _frameRequest;

	public RegionTreeInfo? Tree { get; private set; }

	public RegionInfo? SelectedRegion { get; private set; }

	public bool HasRegions
	{
		get
		{
			RegionTreeInfo tree = Tree;
			if (tree != null)
			{
				List<RegionInfo> regions = tree.Regions;
				if (regions != null)
				{
					return regions.Count > 0;
				}
			}
			return false;
		}
	}

	public bool AnyEdits
	{
		get
		{
			RegionTreeInfo tree = Tree;
			if (tree != null && (tree.Dirty || tree.GeometryDirty))
			{
				return true;
			}
			return false;
		}
	}

	public List<RegionInfo> Regions => Tree?.Regions ?? _empty;

	public event Action? RegionsReset;

	public event Action? SelectionChanged;

	public event Action<RegionInfo>? RegionVisibilityChanged;

	public event Action<RegionInfo>? RegionDataChanged;

	public void AttachUndo(UndoStack undo)
	{
		_undo = undo;
	}

	public void RequestFrameOnSelect()
	{
		_frameRequest = true;
	}

	public bool ConsumeFrameRequest()
	{
		bool frameRequest = _frameRequest;
		_frameRequest = false;
		return frameRequest;
	}

	public void Load(RegionTreeInfo? tree)
	{
		if (Tree != null)
		{
			_undo?.Clear();
		}
		Tree = tree;
		SelectedRegion = null;
		this.RegionsReset?.Invoke();
		this.SelectionChanged?.Invoke();
	}

	/// <summary>Additive import: regions of a second package are appended (the tree, volumes and grid rebuild on export); undo history is kept.</summary>
	public int Merge(RegionTreeInfo tree)
	{
		if (Tree == null)
		{
			Load(tree);
			return tree.Regions.Count;
		}
		System.Numerics.Vector3 lo = System.Numerics.Vector3.Min(Tree.GridOrigin, tree.GridOrigin);
		System.Numerics.Vector3 hi = System.Numerics.Vector3.Max(Tree.GridOrigin + Tree.GridSize, tree.GridOrigin + tree.GridSize);
		Tree.GridOrigin = lo;
		Tree.GridSize = hi - lo;
		Tree.Regions.AddRange(tree.Regions);
		Tree.Dirty = true;
		Tree.GeometryDirty = true;
		this.RegionsReset?.Invoke();
		this.SelectionChanged?.Invoke();
		return tree.Regions.Count;
	}

	public void Clear()
	{
		Load(null);
	}

	public void Select(RegionInfo? region)
	{
		if (SelectedRegion == region)
		{
			if (region != null)
			{
				this.SelectionChanged?.Invoke();
			}
		}
		else
		{
			SelectedRegion = region;
			this.SelectionChanged?.Invoke();
		}
	}

	public void SetVisibility(RegionInfo region, bool visible)
	{
		if (region.VisibleInViewport != visible)
		{
			region.VisibleInViewport = visible;
			this.RegionVisibilityChanged?.Invoke(region);
		}
	}

	public static RegionFamily FamilyOf(RegionInfo region)
	{
		using (List<RegionTag>.Enumerator enumerator = region.Tags.GetEnumerator())
		{
			while (enumerator.MoveNext())
			{
				switch (enumerator.Current.Key)
				{
				case 15903039832000899700uL:
					return RegionFamily.Prone;
				case 7881469136535104639uL:
					return RegionFamily.ChainedInfected;
				case 1469283538981883372uL:
					return RegionFamily.Darkness;
				case 11789600199441636386uL:
				case 17084036100902730506uL:
					return RegionFamily.Pursue;
				case 15954648318244057488uL:
				case 1719559511321284203uL:
					return RegionFamily.SafeSpawn;
				}
			}
		}
		return RegionFamily.Other;
	}

	public static string FamilyLabel(RegionFamily family)
	{
		return family switch
		{
			RegionFamily.Prone => "prone hiding space", 
			RegionFamily.ChainedInfected => "chained infected", 
			RegionFamily.Darkness => "perception darkness", 
			RegionFamily.Pursue => "pursue region", 
			RegionFamily.SafeSpawn => "safe spawn", 
			_ => "region", 
		};
	}

	public RegionInfo CreateRegion(string name, Vector3 worldCenter, RegionFamily family, float halfX = 3f, float halfZ = 3f, float height = 2.5f)
	{
		bool flag = Tree == null;
		if (Tree == null)
		{
			RegionTreeInfo regionTreeInfo = (Tree = new RegionTreeInfo());
		}
		RegionInfo regionInfo = new RegionInfo
		{
			Name = name
		};
		regionInfo.Corners.AddRange(new Vector3[4]
		{
			worldCenter + new Vector3(0f - halfX, 0f, 0f - halfZ),
			worldCenter + new Vector3(0f - halfX, 0f, halfZ),
			worldCenter + new Vector3(halfX, 0f, halfZ),
			worldCenter + new Vector3(halfX, 0f, 0f - halfZ)
		});
		ApplyFamilyTags(regionInfo, family);
		RegionTreeDerive.RegenerateVolumes(regionInfo, height);
		(bool, bool) beforeFlags = (Tree.Dirty, Tree.GeometryDirty);
		Tree.Regions.Add(regionInfo);
		Tree.Dirty = (Tree.GeometryDirty = true);
		_undo?.Record(new RegionListCommand(this, regionInfo, flag ? Tree : null, addOnApply: true, beforeFlags, "Create region"));
		this.RegionsReset?.Invoke();
		Select(regionInfo);
		return regionInfo;
	}

	public static void ApplyFamilyTags(RegionInfo region, RegionFamily family)
	{
		region.Tags.RemoveAll(delegate(RegionTag t)
		{
			switch (t.Key)
			{
			case 11789600199441636386uL:
			case 14848776067067198830uL:
			case 15903039832000899700uL:
			case 15954648318244057488uL:
			case 17084036100902730506uL:
			case 1469283538981883372uL:
			case 1719559511321284203uL:
			case 7881469136535104639uL:
				return true;
			default:
				return false;
			}
		});
		Ensure(960346203759766679uL, isSid: true, 5008278420455340480uL, 0);
		Ensure(8415387489477942148uL, isSid: false, 0uL, 0);
		switch (family)
		{
		case RegionFamily.Prone:
			region.Tags.Add(new RegionTag
			{
				Key = 15903039832000899700uL,
				IsSid = false,
				Int = 1
			});
			region.Tags.Add(new RegionTag
			{
				Key = 14848776067067198830uL,
				IsSid = true,
				Sid = 2803618851611121115uL
			});
			break;
		case RegionFamily.ChainedInfected:
			region.Tags.Add(new RegionTag
			{
				Key = 7881469136535104639uL,
				IsSid = false,
				Int = 1
			});
			break;
		case RegionFamily.Darkness:
			region.Tags.Add(new RegionTag
			{
				Key = 1469283538981883372uL,
				IsSid = false,
				Int = 1
			});
			SetObservedBy(region, 2375878709367000176uL);
			break;
		case RegionFamily.Pursue:
			region.Tags.Add(new RegionTag
			{
				Key = 11789600199441636386uL,
				IsSid = false,
				Int = 1
			});
			break;
		case RegionFamily.SafeSpawn:
			region.Tags.Add(new RegionTag
			{
				Key = 1719559511321284203uL,
				IsSid = false,
				Int = 1
			});
			break;
		}
		void Ensure(ulong key, bool isSid, ulong sid, int value)
		{
			if (!region.Tags.Any((RegionTag t) => t.Key == key))
			{
				region.Tags.Add(new RegionTag
				{
					Key = key,
					IsSid = isSid,
					Sid = sid,
					Int = value
				});
			}
		}
	}

	public static void SetObservedBy(RegionInfo region, ulong classSid)
	{
		RegionTag regionTag = region.Tags.FirstOrDefault((RegionTag t) => t.Key == 960346203759766679L);
		if (regionTag == null)
		{
			region.Tags.Add(new RegionTag
			{
				Key = 960346203759766679uL,
				IsSid = true,
				Sid = classSid
			});
		}
		else
		{
			regionTag.Sid = classSid;
		}
	}

	public void DeleteRegion(RegionInfo region)
	{
		if (Tree != null && Tree.Regions.Contains(region))
		{
			(bool, bool) beforeFlags = (Tree.Dirty, Tree.GeometryDirty);
			Tree.Regions.Remove(region);
			Tree.Dirty = (Tree.GeometryDirty = true);
			_undo?.Record(new RegionListCommand(this, region, null, addOnApply: false, beforeFlags, "Delete region"));
			if (SelectedRegion == region)
			{
				Select(null);
			}
			this.RegionsReset?.Invoke();
		}
	}

	public RegionInfo Snapshot(RegionInfo region)
	{
		return region.Clone();
	}

	public void CommitRegionEdit(RegionInfo region, RegionInfo before, string description, bool geometryChanged, float? height = null)
	{
		if (Tree != null)
		{
			if (geometryChanged && !region.IsPoint && region.Corners.Count >= 3)
			{
				RegionTreeDerive.RegenerateVolumes(region, height ?? RegionTreeDerive.MeasureHeight(region));
			}
			(bool, bool) beforeFlags = (Tree.Dirty, Tree.GeometryDirty);
			Tree.Dirty = true;
			if (geometryChanged)
			{
				Tree.GeometryDirty = true;
			}
			(bool, bool) afterFlags = (Tree.Dirty, Tree.GeometryDirty);
			_undo?.Record(new RegionEditCommand(this, region, before, Snapshot(region), beforeFlags, afterFlags, description));
			this.RegionDataChanged?.Invoke(region);
		}
	}

	public void TranslateRegion(RegionInfo region, Vector3 delta)
	{
		if (region.IsPoint)
		{
			region.PointPos += delta;
			return;
		}
		for (int i = 0; i < region.Corners.Count; i++)
		{
			region.Corners[i] += delta;
		}
	}

	public static Vector3 RegionCenter(RegionInfo region)
	{
		if (region.IsPoint)
		{
			return region.PointPos;
		}
		if (region.Corners.Count == 0)
		{
			return Vector3.Zero;
		}
		Vector3 zero = Vector3.Zero;
		foreach (Vector3 corner in region.Corners)
		{
			zero += corner;
		}
		return zero / region.Corners.Count;
	}

	private void RestoreSnapshot(RegionInfo region, RegionInfo snapshot, (bool Dirty, bool GeometryDirty) flags)
	{
		region.Name = snapshot.Name;
		region.IsPoint = snapshot.IsPoint;
		region.PointPos = snapshot.PointPos;
		region.PointQuat = snapshot.PointQuat;
		region.PointRadius = snapshot.PointRadius;
		region.Tags.Clear();
		region.Tags.AddRange(snapshot.Tags.Select((RegionTag t) => t.Clone()));
		region.Volumes.Clear();
		region.Volumes.AddRange(snapshot.Volumes.Select((List<RegionFace> v) => v.Select((RegionFace f) => f.Clone()).ToList()));
		region.Corners.Clear();
		region.Corners.AddRange(snapshot.Corners);
		if (Tree != null)
		{
			(Tree.Dirty, Tree.GeometryDirty) = flags;
		}
		this.RegionDataChanged?.Invoke(region);
	}
}
