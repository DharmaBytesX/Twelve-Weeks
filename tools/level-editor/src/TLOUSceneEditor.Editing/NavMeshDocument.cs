using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Editing;

public class NavMeshDocument
{
	private sealed class MeshListCommand : IEditorCommand
	{
		private readonly NavMeshDocument _navDoc;

		private readonly NavMeshInfo _mesh;

		private readonly bool _addOnApply;

		public string Description { get; }

		public MeshListCommand(NavMeshDocument navDoc, NavMeshInfo mesh, bool addOnApply, string description)
		{
			_navDoc = navDoc;
			_mesh = mesh;
			_addOnApply = addOnApply;
			Description = description;
		}

		public void Apply()
		{
			Set(_addOnApply);
		}

		public void Revert()
		{
			Set(!_addOnApply);
		}

		private void Set(bool present)
		{
			if (present && !_navDoc.Meshes.Contains(_mesh))
			{
				_navDoc.Meshes.Add(_mesh);
			}
			else if (!present && _navDoc.Meshes.Contains(_mesh))
			{
				_navDoc.Meshes.Remove(_mesh);
				if (_navDoc.SelectedMesh == _mesh)
				{
					_navDoc.Select(null);
				}
			}
			_navDoc.MeshesReset?.Invoke();
		}
	}

	public record MeshSnapshot(string Name, string LoginItemName, List<NavPoly> Polys, List<HashSet<int>> PostsRows, List<NavLink> Links, List<NavEdge> Edges, List<ulong> Symbols, List<List<NavOptionEntry>> OptionSets, Vector3 WorldPosition, bool Dirty, bool GeometryDirty);

	private sealed class NavPolysCommand : IEditorCommand
	{
		private readonly NavMeshDocument _navDoc;

		private readonly NavMeshInfo _mesh;

		private readonly MeshSnapshot _before;

		private readonly MeshSnapshot _after;

		public string Description { get; }

		public NavPolysCommand(NavMeshDocument navDoc, NavMeshInfo mesh, MeshSnapshot before, MeshSnapshot after, string description)
		{
			_navDoc = navDoc;
			_mesh = mesh;
			_before = before;
			_after = after;
			Description = description;
		}

		public void Apply()
		{
			_navDoc.RestoreSnapshot(_mesh, _after);
		}

		public void Revert()
		{
			_navDoc.RestoreSnapshot(_mesh, _before);
		}
	}

	private bool _frameRequest;

	private UndoStack? _undo;

	private const ulong OptionKeyFloat4 = 11731625618126233523uL;

	private const ulong OptionKeyIntMinus1 = 15120075615943898801uL;

	private const ulong OptionKeySourceMesh = 8945010631718130840uL;

	public List<NavMeshInfo> Meshes { get; } = new List<NavMeshInfo>();

	public string SourceFileName { get; private set; } = "";

	public NavMeshInfo? SelectedMesh { get; private set; }

	public int SelectedPolyIndex { get; private set; } = -1;

	public int SelectedEdgeIndex { get; private set; } = -1;

	public int SelectedLinkIndex { get; private set; } = -1;

	public NavPoly? SelectedPoly
	{
		get
		{
			if (SelectedMesh == null || SelectedPolyIndex < 0 || SelectedPolyIndex >= SelectedMesh.Polys.Count)
			{
				return null;
			}
			return SelectedMesh.Polys[SelectedPolyIndex];
		}
	}

	public NavEdge? SelectedEdge
	{
		get
		{
			if (SelectedMesh == null || SelectedEdgeIndex < 0 || SelectedEdgeIndex >= SelectedMesh.Edges.Count)
			{
				return null;
			}
			return SelectedMesh.Edges[SelectedEdgeIndex];
		}
	}

	public NavLink? SelectedLink
	{
		get
		{
			if (SelectedMesh == null || SelectedLinkIndex < 0 || SelectedLinkIndex >= SelectedMesh.Links.Count)
			{
				return null;
			}
			return SelectedMesh.Links[SelectedLinkIndex];
		}
	}

	public bool IsDraggingPoly { get; set; }

	public bool HasMeshes => Meshes.Count > 0;

	public bool AnyEdits => Meshes.Any((NavMeshInfo m) => m.Dirty || m.GeometryDirty);

	public event Action? MeshesReset;

	public event Action? SelectionChanged;

	public event Action<NavMeshInfo>? MeshVisibilityChanged;

	public event Action<NavMeshInfo>? PolyDataChanged;

	public event Action<NavMeshInfo>? StructureChanged;

	public NavMeshInfo? FindLinkPartner(NavMeshInfo mesh, ulong sid)
	{
		return Meshes.FirstOrDefault((NavMeshInfo m) => m != mesh && m.Links.Any((NavLink l) => l.Sid == sid));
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

	public void AttachUndo(UndoStack undo)
	{
		_undo = undo;
	}

	public void Load(List<NavMeshInfo> meshes, string sourceFileName)
	{
		if (Meshes.Count > 0)
		{
			_undo?.Clear();
		}
		Meshes.Clear();
		Meshes.AddRange(meshes);
		SourceFileName = sourceFileName;
		SelectedMesh = null;
		SelectedPolyIndex = -1;
		this.MeshesReset?.Invoke();
		this.SelectionChanged?.Invoke();
	}

	/// <summary>Additive import (Unity: a second package adds to the scene). Meshes whose name already exists are skipped; undo history is kept.</summary>
	public int Append(List<NavMeshInfo> meshes, string sourceFileName)
	{
		if (Meshes.Count == 0)
		{
			Load(meshes, sourceFileName);
			return meshes.Count;
		}
		HashSet<string> names = new HashSet<string>(Meshes.Select((NavMeshInfo m) => m.LoginItemName + "|" + m.Name));
		int added = 0;
		foreach (NavMeshInfo m in meshes)
		{
			if (names.Add(m.LoginItemName + "|" + m.Name))
			{
				Meshes.Add(m);
				added++;
			}
		}
		SourceFileName = SourceFileName.Length > 0 ? SourceFileName + " + " + sourceFileName : sourceFileName;
		this.MeshesReset?.Invoke();
		this.SelectionChanged?.Invoke();
		return added;
	}

	public void Clear()
	{
		if (Meshes.Count != 0)
		{
			Meshes.Clear();
			SourceFileName = "";
			SelectedMesh = null;
			SelectedPolyIndex = -1;
			this.MeshesReset?.Invoke();
			this.SelectionChanged?.Invoke();
		}
	}

	public void Select(NavMeshInfo? mesh, int polyIndex = -1, int edgeIndex = -1, int linkIndex = -1)
	{
		if (SelectedMesh == mesh && SelectedPolyIndex == polyIndex && SelectedEdgeIndex == edgeIndex && SelectedLinkIndex == linkIndex)
		{
			if (mesh != null)
			{
				this.SelectionChanged?.Invoke();
			}
		}
		else
		{
			SelectedMesh = mesh;
			SelectedPolyIndex = ((mesh != null) ? polyIndex : (-1));
			SelectedEdgeIndex = ((mesh != null) ? edgeIndex : (-1));
			SelectedLinkIndex = ((mesh != null) ? linkIndex : (-1));
			this.SelectionChanged?.Invoke();
		}
	}

	public void SetVisibility(NavMeshInfo mesh, bool visible)
	{
		if (mesh.VisibleInViewport != visible)
		{
			mesh.VisibleInViewport = visible;
			this.MeshVisibilityChanged?.Invoke(mesh);
		}
	}

	public NavMeshInfo CreateMesh(string name, Vector3 worldPosition)
	{
		NavMeshInfo navMeshInfo = new NavMeshInfo
		{
			LoginItemName = name,
			Name = name,
			WorldPosition = worldPosition,
			Dirty = true,
			GeometryDirty = true
		};
		navMeshInfo.OptionSets.Add(new List<NavOptionEntry>
		{
			Float(),
			IntMinus()
		});
		navMeshInfo.OptionSets.Add(new List<NavOptionEntry>
		{
			new NavOptionEntry
			{
				Key = 8945010631718130840uL,
				Type = 13,
				Sid = NavMeshInfo.Sid(name)
			},
			Float(),
			IntMinus()
		});
		navMeshInfo.Polys.Add(new NavPoly
		{
			VertexCount = 4,
			OptionsIdx = 1,
			Verts = new Vector3[4]
			{
				new Vector3(-1f, -0.25f, -1f),
				new Vector3(-1f, -0.25f, 1f),
				new Vector3(1f, 0.25f, 1f),
				new Vector3(1f, 0.25f, -1f)
			}
		});
		navMeshInfo.PostsRows.Add(new HashSet<int> { 0 });
		Meshes.Add(navMeshInfo);
		_undo?.Record(new MeshListCommand(this, navMeshInfo, addOnApply: true, "Create nav mesh"));
		this.MeshesReset?.Invoke();
		Select(navMeshInfo, 0);
		return navMeshInfo;
		static NavOptionEntry Float()
		{
			return new NavOptionEntry
			{
				Key = 11731625618126233523uL,
				Type = 4,
				Raw = BitConverter.GetBytes(4f)
			};
		}
		static NavOptionEntry IntMinus()
		{
			return new NavOptionEntry
			{
				Key = 15120075615943898801uL,
				Type = 1,
				Raw = BitConverter.GetBytes(-1)
			};
		}
	}

	public void DeleteMesh(NavMeshInfo mesh)
	{
		if (!Meshes.Contains(mesh))
		{
			return;
		}
		foreach (ulong item in mesh.Links.Select((NavLink l) => l.Sid).Distinct().ToList())
		{
			RemoveLinkFromPartners(mesh, item);
		}
		Meshes.Remove(mesh);
		_undo?.Record(new MeshListCommand(this, mesh, addOnApply: false, "Delete nav mesh"));
		if (SelectedMesh == mesh)
		{
			Select(null);
		}
		this.MeshesReset?.Invoke();
	}

	public MeshSnapshot Snapshot(NavMeshInfo mesh)
	{
		return new MeshSnapshot(mesh.Name, mesh.LoginItemName, mesh.Polys.Select((NavPoly p) => p.Clone()).ToList(), mesh.PostsRows.Select((HashSet<int> r) => new HashSet<int>(r)).ToList(), mesh.Links.Select((NavLink l) => new NavLink
		{
			Sid = l.Sid,
			PolyA = l.PolyA,
			PolyB = l.PolyB
		}).ToList(), mesh.Edges.Select((NavEdge e) => e.Clone()).ToList(), new List<ulong>(mesh.Symbols), mesh.OptionSets.Select((List<NavOptionEntry> s) => s.Select((NavOptionEntry o) => o.Clone()).ToList()).ToList(), mesh.WorldPosition, mesh.Dirty, mesh.GeometryDirty);
	}

	public void CommitPolyEdit(NavMeshInfo mesh, MeshSnapshot before, string description)
	{
		mesh.Dirty = true;
		mesh.GeometryDirty = true;
		RecordCommand(mesh, before, description);
		this.PolyDataChanged?.Invoke(mesh);
	}

	public void NotifyPolyChanged(NavMeshInfo mesh)
	{
		mesh.Dirty = true;
		this.PolyDataChanged?.Invoke(mesh);
	}

	public NavPoly AddPoly(NavMeshInfo mesh, Vector3 localCenter, float depth = 1f)
	{
		MeshSnapshot before = Snapshot(mesh);
		short[][] array = NavMeshBuilder.DeriveNeighbors(mesh.Polys);
		float num = float.MaxValue;
		int num2 = -1;
		int num3 = -1;
		for (int i = 0; i < mesh.Polys.Count; i++)
		{
			NavPoly navPoly = mesh.Polys[i];
			for (int j = 0; j < navPoly.VertexCount; j++)
			{
				if (array[i][j] < 0)
				{
					float num4 = ((navPoly.Verts[j] + navPoly.Verts[(j + 1) % navPoly.VertexCount]) * 0.5f - localCenter).LengthSquared();
					if (num4 < num)
					{
						num = num4;
						num2 = i;
						num3 = j;
					}
				}
			}
		}
		if (num2 < 0)
		{
			return null;
		}
		NavPoly navPoly2 = mesh.Polys[num2];
		Vector3 vector = navPoly2.Verts[num3];
		Vector3 vector2 = navPoly2.Verts[(num3 + 1) % navPoly2.VertexCount];
		Vector3 zero = Vector3.Zero;
		for (int k = 0; k < navPoly2.VertexCount; k++)
		{
			zero += navPoly2.Verts[k];
		}
		zero /= (float)(int)navPoly2.VertexCount;
		Vector3 vector3 = new Vector3(vector2.X - vector.X, 0f, vector2.Z - vector.Z);
		Vector3 vector4 = Vector3.Normalize(new Vector3(vector3.Z, 0f, 0f - vector3.X));
		Vector3 vector5 = (vector + vector2) * 0.5f;
		if (Vector3.Dot(vector4, vector5 - zero) < 0f)
		{
			vector4 = -vector4;
		}
		Vector3 vector6 = vector4 * depth;
		NavPoly navPoly3 = new NavPoly();
		navPoly3.VertexCount = 4;
		navPoly3.OptionsIdx = (short)Math.Clamp(navPoly2.OptionsIdx, 0, Math.Max(mesh.OptionSets.Count - 1, 0));
		navPoly3.Verts = new Vector3[4]
		{
			vector2,
			vector,
			vector + vector6,
			vector2 + vector6
		};
		NavPoly navPoly4 = navPoly3;
		mesh.Polys.Add(navPoly4);
		int num5 = mesh.Polys.Count - 1;
		mesh.PostsRows.Add(new HashSet<int> { num5, num2 });
		if (num2 < mesh.PostsRows.Count)
		{
			mesh.PostsRows[num2].Add(num5);
		}
		mesh.Dirty = (mesh.GeometryDirty = true);
		RecordCommand(mesh, before, "Add nav poly");
		this.StructureChanged?.Invoke(mesh);
		Select(mesh, num5);
		return navPoly4;
	}

	public void DeletePoly(NavMeshInfo mesh, int polyIndex)
	{
		if (polyIndex < 0 || polyIndex >= mesh.Polys.Count || mesh.Polys.Count == 1)
		{
			return;
		}
		MeshSnapshot before = Snapshot(mesh);
		mesh.Polys.RemoveAt(polyIndex);
		if (polyIndex < mesh.PostsRows.Count)
		{
			mesh.PostsRows.RemoveAt(polyIndex);
		}
		foreach (HashSet<int> postsRow in mesh.PostsRows)
		{
			List<int> list = (from j in postsRow
				where j != polyIndex
				select (j <= polyIndex) ? j : (j - 1)).ToList();
			postsRow.Clear();
			foreach (int item in list)
			{
				postsRow.Add(item);
			}
		}
		List<ulong> list2 = (from l in mesh.Links
			where l.PolyA == polyIndex || l.PolyB == polyIndex
			select l.Sid).ToList();
		mesh.Links.RemoveAll((NavLink l) => l.PolyA == polyIndex || l.PolyB == polyIndex);
		foreach (NavLink link in mesh.Links)
		{
			if (link.PolyA > polyIndex)
			{
				link.PolyA--;
			}
			if (link.PolyB > polyIndex)
			{
				link.PolyB--;
			}
		}
		mesh.Dirty = (mesh.GeometryDirty = true);
		RecordCommand(mesh, before, "Delete nav poly");
		foreach (ulong item2 in list2)
		{
			RemoveLinkFromPartners(mesh, item2);
		}
		if (SelectedMesh == mesh)
		{
			SelectedPolyIndex = -1;
			this.SelectionChanged?.Invoke();
		}
		this.StructureChanged?.Invoke(mesh);
	}

	public void DeleteLink(NavMeshInfo mesh, int linkIndex)
	{
		if (linkIndex >= 0 && linkIndex < mesh.Links.Count)
		{
			MeshSnapshot before = Snapshot(mesh);
			ulong sid = mesh.Links[linkIndex].Sid;
			mesh.Links.RemoveAt(linkIndex);
			mesh.Dirty = (mesh.GeometryDirty = true);
			RecordCommand(mesh, before, "Delete nav link");
			RemoveLinkFromPartners(mesh, sid);
			if (SelectedMesh == mesh)
			{
				SelectedLinkIndex = -1;
				this.SelectionChanged?.Invoke();
			}
			this.StructureChanged?.Invoke(mesh);
		}
	}

	private void RemoveLinkFromPartners(NavMeshInfo mesh, ulong sid)
	{
		foreach (NavMeshInfo mesh2 in Meshes)
		{
			if (mesh2 != mesh && !mesh2.Links.All((NavLink l) => l.Sid != sid))
			{
				MeshSnapshot before = Snapshot(mesh2);
				mesh2.Links.RemoveAll((NavLink l) => l.Sid == sid);
				mesh2.Dirty = (mesh2.GeometryDirty = true);
				RecordCommand(mesh2, before, "Remove nav link");
				this.StructureChanged?.Invoke(mesh2);
				Log.Info($"Traversal link removed from '{mesh2.Name}' (its pair in '{mesh.Name}' was deleted).");
			}
		}
	}

	public int SubdividePoly(NavMeshInfo mesh, int polyIndex, float maxCell = 8f)
	{
		if (polyIndex < 0 || polyIndex >= mesh.Polys.Count)
		{
			return 0;
		}
		NavPoly poly = mesh.Polys[polyIndex];
		if (poly.VertexCount != 4)
		{
			return 0;
		}
		Vector3 vector = poly.Verts[0];
		Vector3 vector2 = poly.Verts[1];
		Vector3 vector3 = poly.Verts[2];
		Vector3 vector4 = poly.Verts[3];
		int num = Math.Max(1, (int)MathF.Ceiling(MathF.Max((vector2 - vector).Length(), (vector3 - vector4).Length()) / maxCell));
		int num2 = Math.Max(1, (int)MathF.Ceiling(MathF.Max((vector4 - vector).Length(), (vector3 - vector2).Length()) / maxCell));
		if (num * num2 <= 1)
		{
			return 0;
		}
		MeshSnapshot before = Snapshot(mesh);
		Vector3[,] grid = new Vector3[num + 1, num2 + 1];
		for (int i = 0; i <= num; i++)
		{
			for (int j = 0; j <= num2; j++)
			{
				float amount = (float)i / (float)num;
				float amount2 = (float)j / (float)num2;
				grid[i, j] = Vector3.Lerp(Vector3.Lerp(vector, vector2, amount), Vector3.Lerp(vector4, vector3, amount), amount2);
			}
		}
		mesh.Polys[polyIndex] = Cell(0, 0);
		for (int k = 0; k < num; k++)
		{
			for (int l = 0; l < num2; l++)
			{
				if (k != 0 || l != 0)
				{
					mesh.Polys.Add(Cell(k, l));
				}
			}
		}
		mesh.PostsRows.Clear();
		for (int m = 0; m < mesh.Polys.Count; m++)
		{
			mesh.PostsRows.Add(new HashSet<int>());
		}
		mesh.Dirty = (mesh.GeometryDirty = true);
		RecordCommand(mesh, before, "Subdivide nav poly");
		this.StructureChanged?.Invoke(mesh);
		Select(mesh, polyIndex);
		return num * num2;
		NavPoly Cell(int iu, int iv)
		{
			return new NavPoly
			{
				VertexCount = 4,
				OptionsIdx = poly.OptionsIdx,
				Verts = new Vector3[4]
				{
					grid[iu, iv],
					grid[iu + 1, iv],
					grid[iu + 1, iv + 1],
					grid[iu, iv + 1]
				}
			};
		}
	}

	private static void ApplyWeldedMoves(NavMeshInfo mesh, List<(Vector3 From, Vector3 To)> moves)
	{
		List<(NavPoly, int, Vector3)> list = new List<(NavPoly, int, Vector3)>();
		foreach (var (vector, item) in moves)
		{
			foreach (NavPoly poly in mesh.Polys)
			{
				for (int i = 0; i < 4; i++)
				{
					if (poly.Verts[i] == vector)
					{
						list.Add((poly, i, item));
					}
				}
			}
		}
		foreach (var (navPoly, num, vector2) in list)
		{
			navPoly.Verts[num] = vector2;
		}
	}

	public void MoveVertexWelded(NavMeshInfo mesh, Vector3 from, Vector3 to)
	{
		ApplyWeldedMoves(mesh, new List<(Vector3, Vector3)> { (from, to) });
		mesh.Dirty = (mesh.GeometryDirty = true);
		this.PolyDataChanged?.Invoke(mesh);
	}

	public void TranslatePoly(NavMeshInfo mesh, int polyIndex, Vector3 delta)
	{
		if (polyIndex >= 0 && polyIndex < mesh.Polys.Count)
		{
			NavPoly navPoly = mesh.Polys[polyIndex];
			HashSet<Vector3> hashSet = new HashSet<Vector3>();
			for (int i = 0; i < navPoly.VertexCount; i++)
			{
				hashSet.Add(navPoly.Verts[i]);
			}
			ApplyWeldedMoves(mesh, hashSet.Select((Vector3 s) => (s: s, s + delta)).ToList());
			mesh.Dirty = (mesh.GeometryDirty = true);
			this.PolyDataChanged?.Invoke(mesh);
		}
	}

	public NavEdge AddEdge(NavMeshInfo mesh, Vector3 localCenter)
	{
		MeshSnapshot before = Snapshot(mesh);
		NavEdge navEdge = new NavEdge
		{
			A = localCenter + new Vector3(-0.5f, 0f, 0f),
			B = localCenter + new Vector3(0.5f, 0f, 0f),
			Flag = 1
		};
		navEdge.XzLength = ComputeXzLength(navEdge);
		mesh.Edges.Add(navEdge);
		NavMeshDerive.ReregisterEdge(mesh, mesh.Edges.Count - 1);
		NavMeshDerive.RefreshSymbols(mesh);
		mesh.Dirty = true;
		RecordCommand(mesh, before, "Add nav edge");
		this.StructureChanged?.Invoke(mesh);
		Select(mesh, -1, mesh.Edges.Count - 1);
		return navEdge;
	}

	public void DeleteEdge(NavMeshInfo mesh, int edgeIndex)
	{
		if (edgeIndex >= 0 && edgeIndex < mesh.Edges.Count)
		{
			MeshSnapshot before = Snapshot(mesh);
			mesh.Edges.RemoveAt(edgeIndex);
			NavMeshDerive.RemoveEdgeRegistration(mesh, edgeIndex);
			NavMeshDerive.RefreshSymbols(mesh);
			mesh.Dirty = true;
			RecordCommand(mesh, before, "Delete nav edge");
			if (SelectedMesh == mesh && SelectedEdgeIndex >= 0)
			{
				SelectedEdgeIndex = -1;
				this.SelectionChanged?.Invoke();
			}
			this.StructureChanged?.Invoke(mesh);
		}
	}

	public void CommitEdgeEdit(NavMeshInfo mesh, int edgeIndex, MeshSnapshot before, string description)
	{
		if (edgeIndex >= 0 && edgeIndex < mesh.Edges.Count)
		{
			mesh.Edges[edgeIndex].XzLength = ComputeXzLength(mesh.Edges[edgeIndex]);
			NavMeshDerive.ReregisterEdge(mesh, edgeIndex);
			NavMeshDerive.RefreshSymbols(mesh);
			mesh.Dirty = true;
			RecordCommand(mesh, before, description);
			this.StructureChanged?.Invoke(mesh);
		}
	}

	private static float ComputeXzLength(NavEdge edge)
	{
		return (float)Math.Sqrt(((double)edge.B.X - (double)edge.A.X) * ((double)edge.B.X - (double)edge.A.X) + ((double)edge.B.Z - (double)edge.A.Z) * ((double)edge.B.Z - (double)edge.A.Z));
	}

	public void CommitMeshEdit(NavMeshInfo mesh, MeshSnapshot before, string description)
	{
		mesh.Dirty = true;
		RecordCommand(mesh, before, description);
		this.PolyDataChanged?.Invoke(mesh);
	}

	private void RecordCommand(NavMeshInfo mesh, MeshSnapshot before, string description)
	{
		if (_undo != null)
		{
			MeshSnapshot after = Snapshot(mesh);
			_undo.Record(new NavPolysCommand(this, mesh, before, after, description));
		}
	}

	private void RestoreSnapshot(NavMeshInfo mesh, MeshSnapshot snapshot)
	{
		mesh.Name = snapshot.Name;
		mesh.LoginItemName = snapshot.LoginItemName;
		mesh.Polys.Clear();
		mesh.Polys.AddRange(snapshot.Polys.Select((NavPoly p) => p.Clone()));
		mesh.PostsRows.Clear();
		mesh.PostsRows.AddRange(snapshot.PostsRows.Select((HashSet<int> r) => new HashSet<int>(r)));
		mesh.Links.Clear();
		mesh.Links.AddRange(snapshot.Links.Select((NavLink l) => new NavLink
		{
			Sid = l.Sid,
			PolyA = l.PolyA,
			PolyB = l.PolyB
		}));
		mesh.Edges.Clear();
		mesh.Edges.AddRange(snapshot.Edges.Select((NavEdge e) => e.Clone()));
		mesh.Symbols.Clear();
		mesh.Symbols.AddRange(snapshot.Symbols);
		mesh.OptionSets.Clear();
		mesh.OptionSets.AddRange(snapshot.OptionSets.Select((List<NavOptionEntry> s) => s.Select((NavOptionEntry o) => o.Clone()).ToList()));
		mesh.WorldPosition = snapshot.WorldPosition;
		mesh.Dirty = snapshot.Dirty;
		mesh.GeometryDirty = snapshot.GeometryDirty;
		if (SelectedMesh == mesh && (SelectedPolyIndex >= mesh.Polys.Count || SelectedEdgeIndex >= mesh.Edges.Count || SelectedLinkIndex >= mesh.Links.Count))
		{
			SelectedPolyIndex = -1;
			SelectedEdgeIndex = -1;
			SelectedLinkIndex = -1;
			this.SelectionChanged?.Invoke();
		}
		this.StructureChanged?.Invoke(mesh);
	}
}
