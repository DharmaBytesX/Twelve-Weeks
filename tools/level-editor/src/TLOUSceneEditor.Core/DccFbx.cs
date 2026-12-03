using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace TLOUSceneEditor.Core;

/// <summary>
/// DCC bridge FBX: the editor already ships assimp (assimp-vc143-mt.dll, TinyFFR's mesh loader) and its FBX exporter / importer, so FBX is a
/// conversion of the glTF the bridge writes / reads. Export: glb -> assimp -> FBX (Y-up, centimetres: assimp's GlobalScale x100, so a 4 m wall is 400 cm
/// with UnitScaleFactor 1 and every DCC app reads it as 4 m). Import: FBX -> assimp -> glb, scaled by the file's own UnitScaleFactor (assimp keeps file
/// units). Node names survive; glTF extras do not (marker names carry the spawner name, so markers still match).
/// </summary>
public static class DccFbx
{
	private const string Dll = "assimp-vc143-mt.dll";
	private const uint GlobalScale = 0x8000000;   // aiProcess_GlobalScale

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern IntPtr aiCreatePropertyStore();

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern void aiReleasePropertyStore(IntPtr p);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern void aiSetImportPropertyFloat(IntPtr store, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, float value);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern IntPtr aiImportFileExWithProperties([MarshalAs(UnmanagedType.LPUTF8Str)] string file, uint flags, IntPtr fs, IntPtr props);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern int aiExportScene(IntPtr scene, [MarshalAs(UnmanagedType.LPUTF8Str)] string formatId, [MarshalAs(UnmanagedType.LPUTF8Str)] string file, uint preprocessing);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern void aiReleaseImport(IntPtr scene);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern IntPtr aiGetErrorString();

	private static string Err() => Marshal.PtrToStringUTF8(aiGetErrorString()) ?? "";

	/// <summary>aiProcess_GlobalScale multiplies by GLOBAL_SCALE_FACTOR x the importer's file scale (FBX: UnitScaleFactor / 100, glTF: 1), so with the
	/// flag on and factor 1 an FBX comes in as metres whatever unit it was saved in (checked with the selftest cm file; inch / m files from Max / C4D not tested yet).</summary>
	private static void Convert(string src, string dst, string format, float scale)
	{
		IntPtr store = aiCreatePropertyStore();
		IntPtr scene = IntPtr.Zero;
		try
		{
			aiSetImportPropertyFloat(store, "GLOBAL_SCALE_FACTOR", scale);
			uint flags = GlobalScale;
			scene = aiImportFileExWithProperties(src, flags, IntPtr.Zero, store);
			if (scene == IntPtr.Zero)
			{
				throw new InvalidDataException("assimp could not read " + Path.GetFileName(src) + ": " + Err());
			}
			string tmp = dst + ".tmp" + Path.GetExtension(dst);
			if (aiExportScene(scene, format, tmp, 0) != 0)
			{
				throw new InvalidDataException("assimp could not write " + format + ": " + Err());
			}
			File.Move(tmp, dst, overwrite: true);
		}
		finally
		{
			if (scene != IntPtr.Zero) aiReleaseImport(scene);
			aiReleasePropertyStore(store);
		}
	}

	/// <summary>glb/gltf (metres) -> FBX binary (centimetres, UnitScaleFactor 1).</summary>
	public static void GlbToFbx(string glb, string fbx) => Convert(glb, fbx, "fbx", 100f);

	/// <summary>FBX -> glb in metres (assimp applies the file's UnitScaleFactor); returns that unit scale (file unit -> metres) for the log.</summary>
	public static float FbxToGlb(string fbx, string glb)
	{
		float usf = UnitScaleFactor(fbx) ?? 1f;   // FBX units are centimetres x UnitScaleFactor
		Convert(fbx, glb, "glb2", 1f);
		DccFbxTextures.Patch(fbx, glb);   // texture size / rotation / shift, which assimp drops
		return usf / 100f;
	}

	/// <summary>GlobalSettings UnitScaleFactor of a binary or ASCII FBX (null = not found).</summary>
	public static float? UnitScaleFactor(string fbx)
	{
		byte[] d = File.ReadAllBytes(fbx);
		byte[] key = Encoding.ASCII.GetBytes("UnitScaleFactor");
		bool binary = d.Length > 23 && Encoding.ASCII.GetString(d, 0, 18) == "Kaydara FBX Binary";
		for (int i = d.AsSpan().IndexOf(key); i >= 0 && i < d.Length;)
		{
			if (binary)
			{
				// P record: "UnitScaleFactor" 'S' "double" 'S' "Number" 'S' "" 'D' <f64>
				int p = i + key.Length;
				for (int k = 0; k < 6 && p < d.Length; k++)
				{
					char t = (char)d[p];
					if (t == 'S' && p + 5 <= d.Length)
					{
						p += 5 + BitConverter.ToInt32(d, p + 1);
					}
					else if (t == 'D' && p + 9 <= d.Length)
					{
						return (float)BitConverter.ToDouble(d, p + 1);
					}
					else if (t == 'F' && p + 5 <= d.Length)
					{
						return BitConverter.ToSingle(d, p + 1);
					}
					else
					{
						break;
					}
				}
			}
			else
			{
				string tail = Encoding.ASCII.GetString(d, i, Math.Min(160, d.Length - i));
				Match m = Regex.Match(tail, "UnitScaleFactor\"\\s*,\\s*\"double\"\\s*,\\s*\"Number\"\\s*,\\s*\"[^\"]*\"\\s*,\\s*([-+0-9.eE]+)");
				if (m.Success && float.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f))
				{
					return f;
				}
			}
			int next = d.AsSpan(i + 1).IndexOf(key);
			i = next < 0 ? -1 : i + 1 + next;
		}
		return null;
	}

	public static bool IsFbx(string path) => path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
}
