using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace TLOUSceneEditor.Core;

public static class Ndarc
{
	private const string DllName = "ndarc.dll";

	private static bool? _available;

	public static bool IsAvailable
	{
		get
		{
			bool valueOrDefault = _available == true;
			if (!_available.HasValue)
			{
				valueOrDefault = NativeLibrary.TryLoad("ndarc.dll", typeof(Ndarc).Assembly, null, out var _);
				_available = valueOrDefault;
				return valueOrDefault;
			}
			return valueOrDefault;
		}
	}

	private unsafe static NdarcResult ExtractFile(string archivePath, string fileName, out nint outData, out int outSize)
	{
		outData = 0;
		outSize = 0;
		byte* ptr = default(byte*);
		NdarcResult ndarcResult = NdarcResult.Success;
		Utf8StringMarshaller.ManagedToUnmanagedIn managedToUnmanagedIn = default(Utf8StringMarshaller.ManagedToUnmanagedIn);
		Utf8StringMarshaller.ManagedToUnmanagedIn managedToUnmanagedIn2 = default(Utf8StringMarshaller.ManagedToUnmanagedIn);
		try
		{
			string managed = fileName;
			Span<byte> buffer = stackalloc byte[Utf8StringMarshaller.ManagedToUnmanagedIn.BufferSize];
			managedToUnmanagedIn.FromManaged(managed, buffer);
			managed = archivePath;
			buffer = stackalloc byte[Utf8StringMarshaller.ManagedToUnmanagedIn.BufferSize];
			managedToUnmanagedIn2.FromManaged(managed, buffer);
			fixed (int* _outSize_native = &outSize)
			{
				fixed (nint* _outData_native = &outData)
				{
					ptr = managedToUnmanagedIn.ToUnmanaged();
					return __PInvoke(managedToUnmanagedIn2.ToUnmanaged(), ptr, _outData_native, _outSize_native);
				}
			}
		}
		finally
		{
			managedToUnmanagedIn.Free();
			managedToUnmanagedIn2.Free();
		}
		[DllImport("ndarc.dll", EntryPoint = "ExtractFile", ExactSpelling = true)]
		static extern unsafe NdarcResult __PInvoke(byte* __archivePath_native, byte* __fileName_native, nint* __outData_native, int* __outSize_native);
	}

	private unsafe static NdarcResult GetFileList(string archivePath, out nint outFiles, out int count)
	{
		outFiles = 0;
		count = 0;
		NdarcResult ndarcResult = NdarcResult.Success;
		Utf8StringMarshaller.ManagedToUnmanagedIn managedToUnmanagedIn = default(Utf8StringMarshaller.ManagedToUnmanagedIn);
		try
		{
			Span<byte> buffer = stackalloc byte[Utf8StringMarshaller.ManagedToUnmanagedIn.BufferSize];
			managedToUnmanagedIn.FromManaged(archivePath, buffer);
			fixed (int* _count_native = &count)
			{
				fixed (nint* _outFiles_native = &outFiles)
				{
					return __PInvoke(managedToUnmanagedIn.ToUnmanaged(), _outFiles_native, _count_native);
				}
			}
		}
		finally
		{
			managedToUnmanagedIn.Free();
		}
		[DllImport("ndarc.dll", EntryPoint = "GetFileList", ExactSpelling = true)]
		static extern unsafe NdarcResult __PInvoke(byte* __archivePath_native, nint* __outFiles_native, int* __count_native);
	}

	private unsafe static NdarcResult FileExists(string archivePath, string fileName, [MarshalAs(UnmanagedType.Bool)] out bool exists)
	{
		exists = false;
		byte* ptr = default(byte*);
		int num = 0;
		NdarcResult ndarcResult = NdarcResult.Success;
		Utf8StringMarshaller.ManagedToUnmanagedIn managedToUnmanagedIn = default(Utf8StringMarshaller.ManagedToUnmanagedIn);
		Utf8StringMarshaller.ManagedToUnmanagedIn managedToUnmanagedIn2 = default(Utf8StringMarshaller.ManagedToUnmanagedIn);
		try
		{
			string managed = fileName;
			Span<byte> buffer = stackalloc byte[Utf8StringMarshaller.ManagedToUnmanagedIn.BufferSize];
			managedToUnmanagedIn.FromManaged(managed, buffer);
			managed = archivePath;
			buffer = stackalloc byte[Utf8StringMarshaller.ManagedToUnmanagedIn.BufferSize];
			managedToUnmanagedIn2.FromManaged(managed, buffer);
			ptr = managedToUnmanagedIn.ToUnmanaged();
			ndarcResult = __PInvoke(managedToUnmanagedIn2.ToUnmanaged(), ptr, &num);
			exists = num != 0;
			return ndarcResult;
		}
		finally
		{
			managedToUnmanagedIn.Free();
			managedToUnmanagedIn2.Free();
		}
		[DllImport("ndarc.dll", EntryPoint = "FileExists", ExactSpelling = true)]
		static extern unsafe NdarcResult __PInvoke(byte* __archivePath_native, byte* __fileName_native, int* __exists_native);
	}

	[DllImport("ndarc.dll", ExactSpelling = true)]
	private static extern void FreeMemory(nint ptr);

	[DllImport("ndarc.dll", ExactSpelling = true)]
	private static extern nint GetLastErrorMessage();

	private static string LastError()
	{
		nint lastErrorMessage = GetLastErrorMessage();
		if (lastErrorMessage == IntPtr.Zero)
		{
			return "unknown error";
		}
		return Marshal.PtrToStringUTF8(lastErrorMessage) ?? "unknown error";
	}

	private static void ThrowIfError(NdarcResult result)
	{
		if (result != NdarcResult.Success)
		{
			throw new NdarcException(result, LastError());
		}
	}

	public static byte[] ExtractFileBytes(string archivePath, string fileName)
	{
		ArgumentException.ThrowIfNullOrEmpty(archivePath, "archivePath");
		ArgumentException.ThrowIfNullOrEmpty(fileName, "fileName");
		if (!File.Exists(archivePath))
		{
			throw new FileNotFoundException("Archive file '" + archivePath + "' does not exist.");
		}
		nint outData = IntPtr.Zero;
		try
		{
			ThrowIfError(ExtractFile(archivePath, fileName, out outData, out var outSize));
			if (outData == IntPtr.Zero || outSize == 0)
			{
				return Array.Empty<byte>();
			}
			byte[] array = new byte[outSize];
			Marshal.Copy(outData, array, 0, outSize);
			return array;
		}
		finally
		{
			if (outData != IntPtr.Zero)
			{
				FreeMemory(outData);
			}
		}
	}

	public static List<PsarcFileInfo> ListFiles(string archivePath)
	{
		ArgumentException.ThrowIfNullOrEmpty(archivePath, "archivePath");
		if (!File.Exists(archivePath))
		{
			throw new FileNotFoundException("Archive file '" + archivePath + "' does not exist.");
		}
		ThrowIfError(GetFileList(archivePath, out var outFiles, out var count));
		List<PsarcFileInfo> list = new List<PsarcFileInfo>();
		if (outFiles == IntPtr.Zero || count == 0)
		{
			return list;
		}
		try
		{
			int num = Marshal.SizeOf<PsarcFileInfo>();
			for (int i = 0; i < count; i++)
			{
				list.Add(Marshal.PtrToStructure<PsarcFileInfo>(IntPtr.Add(outFiles, i * num)));
			}
			return list;
		}
		finally
		{
			FreeMemory(outFiles);
		}
	}

	public static byte[]? FindAndExtractActor(string? targetPackageName, string gameDirectoryMain)
	{
		if (string.IsNullOrEmpty(targetPackageName) || !IsAvailable)
		{
			return null;
		}
		ActorPackageInfo actorPackageInfo = LookDictionaries.FindPackageInfoByPath(targetPackageName);
		if (actorPackageInfo == null)
		{
			return null;
		}
		string text = Path.Combine(gameDirectoryMain, actorPackageInfo.PsarcFile);
		if (!File.Exists(text))
		{
			Log.Warn("Psarc '" + actorPackageInfo.PsarcFile + "' not found in game directory.");
			return null;
		}
		return ExtractFileBytes(text, actorPackageInfo.PackagePath);
	}
}
