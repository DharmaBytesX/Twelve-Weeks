using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>SDK phase 1 (re/sdk-plan/PLAN.md): Window &gt; Asset Viewer (TLOUSceneEditor.Unity/SdkAssetViewer.cs). One viewer window at a time.</summary>
public partial class MainWindow
{
	private SdkAssetViewer? _sdkViewer;

	private void OpenAssetViewer()
	{
		if (_sdkViewer != null)
		{
			_sdkViewer.Activate();
			return;
		}
		SpinPreview.GameMain = _settings.GameDirectoryMain;
		string poses = string.IsNullOrWhiteSpace(_settings.StagePosesDir) ? StagePoses.DefaultRoot : _settings.StagePosesDir;
		_sdkViewer = new SdkAssetViewer(this, _settings.GameDirectoryMain, poses, AssetPreview.MeshLoader ?? (art => TLOUSceneEditor.Viewport.ViewportHost.LoadArtMeshes(art, _settings.GameDirectoryMain)));
		_sdkViewer.Closed += (_, _) => _sdkViewer = null;
		_sdkViewer.Show();
	}
}
