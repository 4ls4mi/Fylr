using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using FormsScreen = System.Windows.Forms.Screen;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed record ExplorerFullScreenState(NativeWindowPlacement Placement, WindowLayoutSnapshot? Layout,
        WindowChrome? Chrome, ResizeMode ResizeMode, double MinimumWidth, double MinimumHeight, GridLength TitleHeight);

    ExplorerFullScreenState? explorerFullScreen;

    bool ToggleExplorerFullScreen()
    {
        var window = splitOwner ?? this;
        if (window != this) return window.ToggleExplorerFullScreen();
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || workspace.RowDefinitions.Count < 2) return false;
        if (explorerFullScreen != null)
        {
            RestoreExplorerWindow(handle);
            return true;
        }
        if (ToolWindowActive) return false;

        var placement = new NativeWindowPlacement { Length = Marshal.SizeOf<NativeWindowPlacement>() };
        if (!GetWindowPlacement(handle, ref placement)) return false;
        var screen = FormsScreen.FromHandle(handle).Bounds;
        if (screen.Width <= 0 || screen.Height <= 0) return false;

        FlushPendingWindowLayout();
        explorerFullScreen = new(placement, ReadWindowLayout(), WindowChrome.GetWindowChrome(this), ResizeMode,
            MinWidth, MinHeight, workspace.RowDefinitions[0].Height);
        WindowState = WindowState.Normal;
        WindowChrome.SetWindowChrome(this, null);
        ResizeMode = ResizeMode.NoResize;
        MinWidth = 0;
        MinHeight = 0;
        if (!Native.SetWindowPos(handle, IntPtr.Zero, screen.Left, screen.Top, screen.Width, screen.Height, 0x0034))
        {
            RestoreExplorerWindow(handle);
            return false;
        }

        MarkExplorerFullScreen(handle, true);
        if (chrome.IsKeyboardFocusWithin) ActiveSplitBrowser.FocusExplorerListing();
        SetFullScreenTitleVisible(false);
        root.PreviewMouseMove += RevealFullScreenTitle;
        return true;
    }

    void RestoreExplorerWindow(IntPtr handle)
    {
        if (explorerFullScreen is not { } state) return;
        root.PreviewMouseMove -= RevealFullScreenTitle;
        SetFullScreenTitleVisible(true);
        WindowChrome.SetWindowChrome(this, state.Chrome);
        ResizeMode = state.ResizeMode;
        MinWidth = state.MinimumWidth;
        MinHeight = state.MinimumHeight;
        var placement = state.Placement;
        SetWindowPlacement(handle, ref placement);
        MarkExplorerFullScreen(handle, false);
        explorerFullScreen = null;
        QueueWindowLayoutCapture();
    }

    void RevealFullScreenTitle(object sender, MouseEventArgs args)
    {
        var y = args.GetPosition(root).Y;
        if (y <= 4) SetFullScreenTitleVisible(true);
        else if (y > workspace.RowDefinitions[0].ActualHeight && !chrome.IsKeyboardFocusWithin) SetFullScreenTitleVisible(false);
    }

    void SetFullScreenTitleVisible(bool visible)
    {
        if (explorerFullScreen is not { } state) return;
        workspace.RowDefinitions[0].Height = visible ? state.TitleHeight : new GridLength(3);
        chrome.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    [ComImport, Guid("602D4995-B13A-429b-A66E-1935E44F4317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ExplorerTaskbarList
    {
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(IntPtr window);
        [PreserveSig] int DeleteTab(IntPtr window);
        [PreserveSig] int ActivateTab(IntPtr window);
        [PreserveSig] int SetActiveAlt(IntPtr window);
        [PreserveSig] int MarkFullscreenWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool fullScreen);
    }

    static void MarkExplorerFullScreen(IntPtr handle, bool entered)
    {
        object? instance = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"));
            if (type != null && (instance = Activator.CreateInstance(type)) is ExplorerTaskbarList taskbar && taskbar.HrInit() >= 0)
                _ = taskbar.MarkFullscreenWindow(handle, entered);
        }
        catch (COMException) { }
        finally { if (instance != null) Marshal.ReleaseComObject(instance); }
    }
}
