using System;
using System.Collections.Generic;
using System.Numerics;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.Assets.Meshes;
using Egodystonic.TinyFFR.Factory.Local;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

public static class MeshBuilding
{
	/// <summary>Coordinates beyond this are treated as corrupt (the level is ~km scale, FarPlane is 4000).</summary>
	public const float MaxAbsCoordinate = 1000000f;

	/// <summary>Vertices a single mesh may hold (index buffers stay well inside 32-bit, uploads stay small).</summary>
	public const int AbsoluteMaxVerticesPerMesh = 1000000;

	/// <summary>Largest chunk uploaded in one CreateMesh call: 400k vertices * 56 B stays below the 32 MB CPU->GPU transfer limit used in safe mode.</summary>
	public const int MaxVerticesPerUpload = 400000;

	public static bool IsValidVertex(Vector3 v)
	{
		if (float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && MathF.Abs(v.X) <= MaxAbsCoordinate && MathF.Abs(v.Y) <= MaxAbsCoordinate)
		{
			return MathF.Abs(v.Z) <= MaxAbsCoordinate;
		}
		return false;
	}

	/// <summary>Counts of data dropped by validation (for the log).</summary>
	public struct ValidationReport
	{
		public int BadTriangles;
		public int BadVertices;
		public int DroppedMeshes;

		public bool Any => BadTriangles > 0 || BadVertices > 0 || DroppedMeshes > 0;
	}

	public static Mesh? BuildMergedMesh(LocalTinyFfrFactory factory, IEnumerable<MeshData> meshDatas, string name)
	{
		ValidationReport report = default(ValidationReport);
		Mesh? result = BuildMergedMeshValidated(factory, meshDatas, name, ref report, keep: true);
		if (report.Any)
		{
			Log.Warn($"Mesh '{name}': dropped {report.BadTriangles} invalid triangle(s), {report.BadVertices} non-finite/out-of-range vertex(es), {report.DroppedMeshes} oversized mesh(es).");
		}
		return result;
	}

	/// <summary>Splits the mesh list into chunks of at most maxVertices vertices (a single oversized MeshData is skipped) and builds one mesh per chunk.</summary>
	public static List<Mesh> BuildMergedMeshChunks(LocalTinyFfrFactory? factory, IEnumerable<MeshData> meshDatas, string name, int maxVertices, Action<MeshVertex[], VertexTriangle[]>? headlessSink = null, bool wireframe = false, bool canopyNormals = false, bool keep = false)
	{
		maxVertices = Math.Clamp(maxVertices, 3000, MaxVerticesPerUpload);
		List<Mesh> list = new List<Mesh>();
		ValidationReport report = default(ValidationReport);
		List<MeshData> list2 = new List<MeshData>();
		int num = 0;
		int num2 = 0;
		foreach (MeshData meshData in meshDatas)
		{
			if (meshData.Vertices.Count == 0 || meshData.Indices.Count == 0)
			{
				continue;
			}
			if (meshData.Vertices.Count > maxVertices)
			{
				report.DroppedMeshes++;
				continue;
			}
			if (num + meshData.Vertices.Count > maxVertices)
			{
				Flush();
			}
			list2.Add(meshData);
			num += meshData.Vertices.Count;
		}
		Flush();
		if (report.Any)
		{
			Log.Warn($"Mesh group '{name}': dropped {report.BadTriangles} invalid triangle(s), {report.BadVertices} non-finite/out-of-range vertex(es), {report.DroppedMeshes} oversized mesh(es).");
		}
		return list;
		void Flush()
		{
			if (list2.Count != 0)
			{
				if (factory == null)
				{
					// headless (selftest): same validation + merge, no GPU upload
					var built = BuildMergedArrays(list2, ref report);
					if (built.HasValue)
					{
						headlessSink?.Invoke(built.Value.Vertices, built.Value.Triangles);
					}
					num2++;
					list2.Clear();
					num = 0;
					return;
				}
				Mesh? mesh = BuildMergedMeshValidated(factory, list2, num2 == 0 ? name : (name + "#" + num2), ref report, wireframe, canopyNormals, keep);
				num2++;
				if (mesh.HasValue)
				{
					list.Add(mesh.Value);
				}
				list2.Clear();
				num = 0;
			}
		}
	}

	private static Mesh? BuildMergedMeshValidated(LocalTinyFfrFactory factory, IEnumerable<MeshData> meshDatas, string name, ref ValidationReport report, bool wireframe = false, bool canopyNormals = false, bool keep = false)
	{
		(MeshVertex[] Vertices, VertexTriangle[] Triangles)? built = BuildMergedArrays(meshDatas, ref report, canopyNormals);
		if (!built.HasValue)
		{
			return null;
		}
		// wireframe data = a de-indexed copy (3 vertices per triangle) uploaded beside the mesh: only built while the Wireframe draw mode is on
		Mesh mesh = factory.AssetLoader.MeshBuilder.CreateMesh(built.Value.Vertices.AsSpan(), built.Value.Triangles.AsSpan(), new MeshCreationConfig
		{
			Name = name.AsSpan(),
			GenerateWireframeData = wireframe
		});
		return keep ? Mirror.Keep(mesh, built.Value.Vertices, built.Value.Triangles, name) : mesh;
	}

	/// <summary>Device-free half of the mesh build: validates + merges MeshData into the arrays that get uploaded. Used by the headless --selftest-import.</summary>
	public static (MeshVertex[] Vertices, VertexTriangle[] Triangles)? BuildMergedArrays(IEnumerable<MeshData> meshDatas, ref ValidationReport report, bool canopyNormals = false)
	{
		int num = 0;
		int num2 = 0;
		List<MeshData> list = new List<MeshData>();
		foreach (MeshData meshData in meshDatas)
		{
			if (meshData.Vertices.Count != 0 && meshData.Indices.Count != 0)
			{
				if (meshData.Vertices.Count > AbsoluteMaxVerticesPerMesh || (long)num + meshData.Vertices.Count > AbsoluteMaxVerticesPerMesh || (long)num2 + meshData.Indices.Count > 3L * AbsoluteMaxVerticesPerMesh)
				{
					report.DroppedMeshes++;
				}
				else
				{
					list.Add(meshData);
					num += meshData.Vertices.Count;
					num2 += meshData.Indices.Count;
				}
			}
		}
		if (num == 0 || num2 == 0)
		{
			return null;
		}
		MeshVertex[] array = new MeshVertex[num];
		// foliage is two-sided in game (grass blades, leaf cards): the back face is added with the reverse winding
		VertexTriangle[] array2 = new VertexTriangle[num2 / 3 * (canopyNormals ? 2 : 1)];
		Vector3[] array3 = new Vector3[num];
		bool[] array4 = new bool[num];
		int num3 = 0;
		int num4 = 0;
		foreach (MeshData item in list)
		{
			int count = item.Vertices.Count;
			for (int k = 0; k < count; k++)
			{
				array4[num3 + k] = IsValidVertex(item.Vertices[k]);
				if (!array4[num3 + k])
				{
					report.BadVertices++;
				}
			}
			for (int i = 0; i + 2 < item.Indices.Count; i += 3)
			{
				int num5 = item.Indices[i];
				int num6 = item.Indices[i + 1];
				int num7 = item.Indices[i + 2];
				if ((uint)num5 < (uint)count && (uint)num6 < (uint)count && (uint)num7 < (uint)count && array4[num3 + num5] && array4[num3 + num6] && array4[num3 + num7])
				{
					Vector3 vector = Vector3.Cross(item.Vertices[num6] - item.Vertices[num5], item.Vertices[num7] - item.Vertices[num5]);
					if (!float.IsFinite(vector.X) || !float.IsFinite(vector.Y) || !float.IsFinite(vector.Z))
					{
						report.BadTriangles++;
						continue;
					}
					array3[num3 + num5] += vector;
					array3[num3 + num6] += vector;
					array3[num3 + num7] += vector;
					array2[num4++] = new VertexTriangle(num3 + num5, num3 + num6, num3 + num7);
					if (canopyNormals)
					{
						array2[num4++] = new VertexTriangle(num3 + num5, num3 + num7, num3 + num6);
					}
				}
				else
				{
					report.BadTriangles++;
				}
			}
			num3 += count;
		}
		// foliage (Textured draw mode): leaf cards have random winding and double-sided cards cancel, so normals from the
		// triangles point away from every light (black leaves). Canopy normals instead: out from the lower middle of the
		// plant's box, biased up - the usual game trick, every leaf lit softly from above and the outside.
		Vector3 canopyCentre = Vector3.Zero;
		if (canopyNormals)
		{
			Vector3 bmin = new Vector3(float.MaxValue), bmax = new Vector3(float.MinValue);
			int vi = 0;
			foreach (MeshData cm in list)
			{
				for (int k = 0; k < cm.Vertices.Count; k++)
				{
					if (array4[vi + k])
					{
						bmin = Vector3.Min(bmin, cm.Vertices[k]);
						bmax = Vector3.Max(bmax, cm.Vertices[k]);
					}
				}
				vi += cm.Vertices.Count;
			}
			if (bmin.X <= bmax.X)
			{
				canopyCentre = (bmin + bmax) * 0.5f;
				canopyCentre.Y = bmin.Y + (bmax.Y - bmin.Y) * 0.3f;
			}
		}
		num3 = 0;
		foreach (MeshData item2 in list)
		{
			for (int j = 0; j < item2.Vertices.Count; j++)
			{
				Vector3 value = array3[num3 + j];
				if (canopyNormals && array4[num3 + j])
				{
					Vector3 outDir = item2.Vertices[j] - canopyCentre;
					outDir = outDir.LengthSquared() > 1E-8f ? Vector3.Normalize(outDir) : Vector3.UnitY;
					value = outDir + new Vector3(0f, 0.9f, 0f);
				}
				Direction normal = ((value.LengthSquared() > 1E-12f && float.IsFinite(value.LengthSquared())) ? Direction.FromVector3PreNormalized(Vector3.Normalize(value)) : Direction.Up);
				Direction direction = normal.AnyOrthogonal();
				Direction bitangent = normal.Cross(direction);
				Vector3 vector2 = (array4[num3 + j] ? item2.Vertices[j] : Vector3.Zero);
				Vector2 uv = item2.UVs != null && j < item2.UVs.Count ? item2.UVs[j] : Vector2.Zero;   // UV0 for the Textured draw mode
				if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y))
				{
					uv = Vector2.Zero;
				}
				array[num3 + j] = new MeshVertex(new Location(vector2.X, vector2.Y, vector2.Z), new XYPair<float>(uv.X, uv.Y), direction, bitangent, normal);
			}
			num3 += item2.Vertices.Count;
		}
		if (num4 == 0)
		{
			return null;
		}
		if (num4 != array2.Length)
		{
			Array.Resize(ref array2, num4);
		}
		return (array, array2);
	}
}
