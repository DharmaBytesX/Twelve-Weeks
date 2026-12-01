using System;

namespace TLOUSceneEditor.Core;

public class NdarcException : Exception
{
	public NdarcResult Result { get; }

	public NdarcException(NdarcResult result, string message) : base(message)
	{
		Result = result;
	}
}
