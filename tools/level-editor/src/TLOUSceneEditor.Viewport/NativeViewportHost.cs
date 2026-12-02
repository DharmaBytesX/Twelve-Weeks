using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace TLOUSceneEditor.Viewport;

/// <summary>
/// WPF host for a native child window. TinyFFR creates a real SDL window that owns the OpenGL/Vulkan swapchain and presents
/// straight to it (no GPU->CPU readback). That window is re-parented into this host so it sits inside the editor's viewport
/// area. Both the host and the TinyFFR window answer WM_NCHITTEST with HTTRANSPARENT, so the mouse falls through to the
/// (invisible, hit-testable) WPF TinyFfrSceneView underneath: all existing WPF mouse/keyboard input, picking and the orbit
/// camera keep working unchanged, and the native window is purely a display surface.
/// </summary>
internal sealed class NativeViewportHost : HwndHost
{
	private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

	private const uint WM_NCHITTEST = 0x0084;
	private const int HTTRANSPARENT = -1;
	private const int GWL_STYLE = -16;
	private const int GWL_EXSTYLE = -20;
	private const long WS_POPUP = 0x80000000L;
	private const long WS_CHILD = 0x40000000L;
	private const long WS_VISIBLE = 0x10000000L;
	private const long WS_CLIPSIBLINGS = 0x04000000L;
	private const long WS_CLIPCHILDREN = 0x02000000L;
	private const long WS_CAPTION = 0x00C00000L;
	private const long WS_BORDER = 0x00800000L;
	private const long WS_DLGFRAME = 0x00400000L;
	private const long WS_SYSMENU = 0x00080000L;
	private const long WS_THICKFRAME = 0x00040000L;
	private const long WS_MINIMIZEBOX = 0x00020000L;
	private const long WS_MAXIMIZEBOX = 0x00010000L;
	private const long WS_EX_APPWINDOW = 0x00040000L;
	private const long WS_EX_WINDOWEDGE = 0x00000100L;
	private const long WS_EX_CLIENTEDGE = 0x00000200L;
	private const long WS_EX_DLGMODALFRAME = 0x00000001L;
	private const long WS_EX_STATICEDGE = 0x00020000L;
	private const uint SWP_NOZORDER = 0x0004;
	private const uint SWP_NOACTIVATE = 0x0010;
	private const uint SWP_FRAMECHANGED = 0x0020;
	private const uint SWP_SHOWWINDOW = 0x0040;

	private static readonly SubclassProc _hitTransparentProc = HitTransparent;

	private IntPtr _hostHwnd;

	private IntPtr _childHwnd;

	public IntPtr HostHwnd => _hostHwnd;

	/// <summary>Second child window over the picture (game view, owned by another process): kept when docking rebuilds the host.</summary>
	public IntPtr Overlay { get; set; }

	public IntPtr ChildHwnd => _childHwnd;

	[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);

	[DllImport("user32.dll")]
	private static extern bool DestroyWindow(IntPtr hwnd);

	[DllImport("user32.dll")]
	private static extern IntPtr SetParent(IntPtr child, IntPtr newParent);

	[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
	private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

	[DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
	private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

	[DllImport("user32.dll")]
	private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);

	[DllImport("user32.dll")]
	private static extern bool ShowWindow(IntPtr hwnd, int cmd);

	[DllImport("user32.dll")]
	private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

	[DllImport("user32.dll")]
	private static extern bool IsWindowVisible(IntPtr hwnd);

	[DllImport("user32.dll")]
	private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int max);

	[DllImport("user32.dll")]
	private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

	[DllImport("comctl32.dll")]
	private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);

	[DllImport("comctl32.dll")]
	private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

	private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

	[StructLayout(LayoutKind.Sequential)]
	private struct RECT
	{
		public int Left, Top, Right, Bottom;
	}

	private static IntPtr HitTransparent(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
	{
		if (msg == WM_NCHITTEST)
		{
			return (IntPtr)HTTRANSPARENT;
		}
		return DefSubclassProc(hWnd, msg, wParam, lParam);
	}

	/// <summary>Finds a top-level window of this process by exact title (used to get the HWND of the TinyFFR/SDL window).</summary>
	public static IntPtr FindOwnWindowByTitle(string title)
	{
		IntPtr found = IntPtr.Zero;
		uint myPid = (uint)Environment.ProcessId;
		EnumWindows((IntPtr h, IntPtr _) =>
		{
			GetWindowThreadProcessId(h, out uint pid);
			if (pid != myPid)
			{
				return true;
			}
			StringBuilder sb = new StringBuilder(256);
			GetWindowTextW(h, sb, 256);
			if (sb.ToString() == title)
			{
				found = h;
				return false;
			}
			return true;
		}, IntPtr.Zero);
		return found;
	}

	public static void HideWindow(IntPtr hwnd)
	{
		ShowWindow(hwnd, 0);
	}

	protected override HandleRef BuildWindowCore(HandleRef hwndParent)
	{
		_hostHwnd = CreateWindowExW(0, "STATIC", "", (uint)(WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS), 0, 0, 1, 1, hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
		if (_hostHwnd != IntPtr.Zero)
		{
			SetWindowSubclass(_hostHwnd, _hitTransparentProc, (UIntPtr)1, UIntPtr.Zero);
			// Docking moves the scene pane between visual parents: WPF then destroys and rebuilds this host window.
			// The renderer window was parked on DestroyWindowCore; adopt it again so rendering continues.
			if (_childHwnd != IntPtr.Zero)
			{
				IntPtr child = _childHwnd;
				_childHwnd = IntPtr.Zero;
				Adopt(child);
			}
			if (Overlay != IntPtr.Zero)
			{
				SetParent(Overlay, _hostHwnd);
				SetWindowPos(Overlay, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | SWP_NOACTIVATE | SWP_SHOWWINDOW);
			}
		}
		return new HandleRef(this, _hostHwnd);
	}

	protected override void DestroyWindowCore(HandleRef hwnd)
	{
		if (_childHwnd != IntPtr.Zero)
		{
			// never let DestroyWindow take the renderer window (a child) with it: park it hidden at the desktop
			ShowWindow(_childHwnd, 0);
			SetParent(_childHwnd, IntPtr.Zero);
		}
		if (Overlay != IntPtr.Zero)
		{
			ShowWindow(Overlay, 0);
			SetParent(Overlay, IntPtr.Zero);
		}
		DestroyWindow(hwnd.Handle);
		_hostHwnd = IntPtr.Zero;
	}

	protected override void OnWindowPositionChanged(Rect rcBoundingBox)
	{
		base.OnWindowPositionChanged(rcBoundingBox);
		ResizeChild();
	}

	private void ResizeChild()
	{
		if (_childHwnd != IntPtr.Zero && _hostHwnd != IntPtr.Zero && GetClientRect(_hostHwnd, out RECT r))
		{
			SetWindowPos(_childHwnd, IntPtr.Zero, 0, 0, Math.Max(1, r.Right - r.Left), Math.Max(1, r.Bottom - r.Top), SWP_NOZORDER | SWP_NOACTIVATE);
		}
	}

	/// <summary>Turns the (top-level) TinyFFR window into a borderless, click-through child of this host and shows it.</summary>
	public bool Adopt(IntPtr child)
	{
		if (_hostHwnd == IntPtr.Zero || child == IntPtr.Zero)
		{
			return false;
		}
		long style = (long)GetWindowLongPtr(child, GWL_STYLE);
		style &= ~(WS_POPUP | WS_CAPTION | WS_BORDER | WS_DLGFRAME | WS_SYSMENU | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
		style |= WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS;
		SetWindowLongPtr(child, GWL_STYLE, (IntPtr)style);
		long ex = (long)GetWindowLongPtr(child, GWL_EXSTYLE);
		ex &= ~(WS_EX_APPWINDOW | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_DLGMODALFRAME | WS_EX_STATICEDGE);
		SetWindowLongPtr(child, GWL_EXSTYLE, (IntPtr)ex);
		SetParent(child, _hostHwnd);
		SetWindowSubclass(child, _hitTransparentProc, (UIntPtr)2, UIntPtr.Zero);
		_childHwnd = child;
		GetClientRect(_hostHwnd, out RECT r);
		SetWindowPos(child, IntPtr.Zero, 0, 0, Math.Max(1, r.Right - r.Left), Math.Max(1, r.Bottom - r.Top), SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
		return true;
	}

	public string Describe()
	{
		if (_childHwnd == IntPtr.Zero || _hostHwnd == IntPtr.Zero)
		{
			return "not attached";
		}
		GetClientRect(_childHwnd, out RECT r);
		return $"child HWND 0x{_childHwnd.ToInt64():X} in host 0x{_hostHwnd.ToInt64():X}, client {r.Right - r.Left}x{r.Bottom - r.Top}, visible={IsWindowVisible(_childHwnd)}";
	}
}
