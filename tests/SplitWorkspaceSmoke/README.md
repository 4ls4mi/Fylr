# Split workspace, picker persistence and sound checks

Run on Windows with the .NET 10 SDK. The fixture opens its own WPF windows offscreen, uses synthetic sample files, and enables Fylr’s visual-test guard so saved user preferences and sound playback are not changed.

```powershell
dotnet run --project tests/SplitWorkspaceSmoke -c Release
```

Checks cover independent pane navigation and view choices; divider ratio capture; dialog ownership by the visible browser; JSON round-trip and workspace restore; the ten-pane limit; closing and clearing panes; opening, resizing and reopening the real picker with Small icons; and six generated PCM sound sets, including zero-volume output. An optional first argument is a directory for an actual two-pane screenshot.

These checks do not simulate a cross-monitor mouse drag or verify audible output on a sound device.
