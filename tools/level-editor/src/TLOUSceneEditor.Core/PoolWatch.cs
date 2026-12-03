using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Tracing;

namespace TLOUSceneEditor.Core;

/// <summary>T2R_EDITOR_POOLWATCH=1: names the code that gives an array back to the shared array pool twice. WPF keeps its drawing data in that pool,
/// so a double return makes two texts share one buffer (unreadable drawings, then a dead render thread).</summary>
internal sealed class PoolWatch : EventListener
{
	private static PoolWatch? _instance;
	private readonly Dictionary<(int Pool, int Buffer), string?> _state = new Dictionary<(int, int), string?>();      // null = rented, else the stack that returned it
	private readonly HashSet<string> _said = new HashSet<string>();

	public static void Start()
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_POOLWATCH") == "1")
		{
			_instance = new PoolWatch();
		}
	}

	protected override void OnEventSourceCreated(EventSource source)
	{
		if (source.Name == "System.Buffers.ArrayPoolEventSource")
		{
			EnableEvents(source, EventLevel.Verbose);
		}
	}

	protected override void OnEventWritten(EventWrittenEventArgs e)
	{
		if (e.EventName is not ("BufferRented" or "BufferReturned") || e.Payload is not { Count: >= 3 } p || (int)p[1]! > 4096 || _said == null)
		{
			return;
		}
		(int, int) key = ((int)p[2]!, (int)p[0]!);
		string? stack = e.EventName == "BufferReturned" ? new StackTrace(1, false).ToString() : null;
		string? first;
		lock (_state)
		{
			bool known = _state.TryGetValue(key, out first);
			_state[key] = stack;
			if (stack == null || !known || first == null || !_said.Add(stack))
			{
				return;
			}
		}
		Log.Warn($"poolwatch: array of {p[1]} returned twice\nSECOND{stack}\nFIRST{first}");
	}
}
