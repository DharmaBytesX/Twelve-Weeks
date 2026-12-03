using System;

namespace TLOUSceneEditor.Viewport;

public partial class ViewportHost
{
	/// <summary>The 3D window (for a picture of the open scene); zero while it is not attached.</summary>
	public IntPtr PictureHwnd => _windowAttached ? _nativeHwnd : IntPtr.Zero;
}
