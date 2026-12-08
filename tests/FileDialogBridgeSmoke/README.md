# Windows file-picker integration checks

These interactive fixtures exercise the legacy visible-dialog bridge and recovery guard. The installed app now routes compatible Open and Save requests through its direct listener. Run `dotnet run --project tests/SettingsSmoke -- --windows-replacement` for the headless direct-listener and single-switch checks.

Run these checks on an **interactive Windows desktop** with Microsoft Edge installed and the .NET 10 SDK / Windows Desktop runtime available. Exit other Fylr instances first so only the test watcher handles its own fixture dialogs. A headless browser or a Windows service session without an interactive desktop cannot exercise this integration.

From the repository root, in PowerShell:

```powershell
dotnet build tests/FileDialogBridgeSmoke/FileDialogBridgeSmoke.csproj -c Release -r win-x64 --no-self-contained -o artifacts/picker-smoke
& ./artifacts/picker-smoke/FileDialogBridgeSmoke.exe
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& ./artifacts/picker-smoke/FileDialogBridgeSmoke.exe --edge
exit $LASTEXITCODE
```

Use a 10-minute CI step timeout as an outer guard. Native fixture waits are bounded at 7 seconds; Edge state waits and individual browser protocol requests are bounded at 15 seconds. The program fails with a nonzero exit code when a required control, browser result, cancellation, or recovery check fails. Windows tests must actually run before reporting native or Edge verification; cross-compilation alone does not verify these scenarios.

## Folder-picker label rules

Before any dialog opens, the default mode checks `WindowsOpenDialog.LooksLikeFolderPicker` against a table of labels. A non-blank file-name label decides alone: `Folder:` is a folder picker, while `File name:`, `File or folder:` and labels that name neither are not. A blank label falls back to the accept-button caption, such as **Select Folder**, and then to the window title. These checks need no desktop.

## Native caller checks

The default mode starts separate native-dialog fixture processes and exercises the legacy detector and submission bridge. Every recognized file dialog must report `FolderOnly = false`, and the folder picker must report `true`:

1. A localized Open caption.
2. A caller-defined Upload caption.
3. A native Open dialog without a file-type filter.
4. A legacy Windows Open dialog.
5. Multiple files, including spaces and Unicode in filenames.
6. A new Save filename, without creating the file prematurely.
7. An existing Save filename whose overwrite confirmation stays with the native caller; the test declines the overwrite.
8. Recovery of a temporarily hidden native dialog by the independent restore guard.
9. Rejection of an ordinary OK/Cancel message box as a file picker.
10. A standard Windows folder picker (`FolderBrowserDialog`, which uses `FOS_PICKFOLDERS`), recognized as folder-only and returning exactly the submitted folder.

The native cases deliberately use the bridge directly to isolate caller validation. They do not claim to test the watcher or the Fylr interface.

## Real Edge checks

`--edge` launches a separate Edge process with a new temporary profile and a local HTML page. It does not reuse an existing browser profile, install an extension, change browser security settings, or upload files to a website.

The test clicks real HTML file inputs using browser input events. It then waits for the fixture's legacy window watcher to recognize Edge's native chooser and for the Fylr picker to open. It operates Fylr's path, selection and confirmation controls through Windows UI Automation, and verifies the names in the original HTML input's `FileList` afterward. It never assigns files through the browser protocol or a JavaScript file-list shortcut.

The four cases are unfiltered single-file selection, `.txt`-filtered selection, unfiltered multiple selection, and Cancel. The watcher records the originating native dialog's handle before hiding it. Both acceptance and cancellation must destroy that original dialog; merely hiding it cannot pass the check. Cancel must also leave the browser's file input empty.

If Windows declines a foreground request, run the fixture with `--edge --wait-for-focus`. It waits up to 90 seconds for you to switch to the isolated Edge window before a case that needs focus, then automates the picker checks. The fixture accepts a chooser only if its owner chain leads to that browser window and its process runs the same Edge executable. This includes chooser windows hosted by an Edge utility process.

Only files and processes created for the fixture are used. Temporary fixture names are synthetic; the watcher status records only the recognized application, stage, and exception type. Failure output includes the latest path-free watcher status. The isolated browser, test host and temporary profile are cleaned up on completion or failure.

## Compatibility boundary

These checks cover standard native file choosers and the standard Windows folder picker. Older tree-style folder browsers, browser downloads that do not show a native Save dialog, elevated processes that Windows prevents Fylr from automating, and application-specific nonstandard pickers are outside this suite. They keep their original interface. Filters, Open/Save validation, and overwrite confirmation remain the originating application's responsibility.

The detector accepts the actual filename Edit under its standard filename ComboBox, without requiring that the Edit duplicate the ComboBox's ID. A file-type combo and one particular accessible list-provider location are optional metadata. Native shell-view evidence, the editable filename control, and native confirm/cancel actions are still required. A late inspection must revalidate the original runtime/control identity before any window is hidden. A stalled automation provider leaves the original picker available and cannot start an unlimited number of background inspection threads.
