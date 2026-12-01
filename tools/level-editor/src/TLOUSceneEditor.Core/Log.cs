#define TRACE
using System;
using System.Diagnostics;
using System.IO;

namespace TLOUSceneEditor.Core;

public static class Log
{
	private static readonly object _lock = new object();

	private static string? _logFilePath;

	public static event Action<string, bool>? StatusChanged;

	/// <summary>Every log line: (time, level INFO/WARN/ERROR, message). Raised on the logging thread.</summary>
	public static event Action<DateTime, string, string>? Logged;

	private static string? _phasePath;

	public static void InitFileLog(string directory)
	{
		try
		{
			Directory.CreateDirectory(directory);
			_logFilePath = Path.Combine(directory, "editor.log");
			_phasePath = Path.Combine(directory, "last-phase.txt");
			try
			{
				// keep the previous run's log: a crashed run is exactly the one we need to read
				if (File.Exists(_logFilePath))
				{
					File.Copy(_logFilePath, Path.Combine(directory, "editor.prev.log"), overwrite: true);
				}
				if (File.Exists(_phasePath))
				{
					File.Copy(_phasePath, Path.Combine(directory, "last-phase.prev.txt"), overwrite: true);
				}
			}
			catch
			{
			}
			File.WriteAllText(_logFilePath, $"Twelve Weeks Level Editor log - {DateTime.Now}\r\n");
		}
		catch
		{
			_logFilePath = null;
		}
	}

	/// <summary>Logs a startup/render phase and also records it as the single "last phase reached" file,
	/// written straight to disk, so a hard crash / driver reset still leaves the last step on disk.</summary>
	/// <summary>Most recent Phase text, read by the UI-hang watchdog.</summary>
	public static volatile string LastPhaseText = "";

	public static void Phase(string message)
	{
		LastPhaseText = message;
		Info("PHASE " + message);
		if (_phasePath == null)
		{
			return;
		}
		try
		{
			using FileStream fileStream = new FileStream(_phasePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.WriteThrough);
			byte[] bytes = System.Text.Encoding.UTF8.GetBytes($"{DateTime.Now:HH:mm:ss.fff} {message}\r\n");
			fileStream.Write(bytes, 0, bytes.Length);
			fileStream.Flush(flushToDisk: true);
		}
		catch
		{
		}
	}

	public static void Info(string message)
	{
		Write("INFO", message, isError: false);
	}

	public static void Warn(string message)
	{
		Write("WARN", message, isError: false);
	}

	public static void Error(string message)
	{
		Write("ERROR", message, isError: true);
	}

	private static void Write(string level, string message, bool isError)
	{
		string text = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {message}";
		Trace.WriteLine(text);
		if (_logFilePath != null)
		{
			lock (_lock)
			{
				try
				{
					File.AppendAllText(_logFilePath, text + "\r\n");
				}
				catch
				{
				}
			}
		}
		try
		{
			Log.Logged?.Invoke(DateTime.Now, level, message);
		}
		catch
		{
		}
		if (!message.StartsWith("PHASE ", StringComparison.Ordinal))
		{
			Log.StatusChanged?.Invoke(message, isError);
		}
	}
}
