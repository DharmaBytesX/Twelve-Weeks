namespace TLOUSceneEditor.Core;

public enum NdarcResult
{
	Success = 0,
	FileNotFound = 1,
	InvalidArchive = 2,
	InsufficientSpace = 3,
	CompressionFailed = 4,
	ExtractionFailed = 5,
	InvalidParams = 6,
	Memory = 7,
	Unknown = 99
}
