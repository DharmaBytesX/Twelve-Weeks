namespace TLOUSceneEditor.Editing;

public interface IEditorCommand
{
	string Description { get; }

	void Apply();

	void Revert();
}
