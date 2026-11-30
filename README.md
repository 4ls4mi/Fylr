# Fylr

[![Donate on Patreon](https://img.shields.io/badge/Donate%20on-Patreon-C83740?style=for-the-badge&logo=patreon&logoColor=white)](https://www.patreon.com/c/Alsamii)

Fylr is a native file manager for Windows with tabbed browsing, indexed search, a customizable interface, and an integrated Control Panel.

[Download the Windows installer](https://github.com/4ls4mi/Fylr/releases/latest) · [Browse releases and changelogs](https://github.com/4ls4mi/Fylr/releases)

This README describes the current source tree. The changelog for each release lists the features included in its installer.

![Fylr Home with its tabs, sidebar, address field, and drive cards](docs/media/home.png)

## Install

1. Download `Fylr-<version>-x64-setup.exe` from [GitHub Releases](https://github.com/4ls4mi/Fylr/releases/latest).
2. Run Setup and choose which Windows integrations to enable. Existing choices are kept during an update or repair unless you change them in Setup.
3. If Setup asks for a runtime, install the x64 **.NET Desktop Runtime** from the [.NET 10 download page](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).

Fresh installations start Fylr in the background after setup, with no window or tray icon. Select **Open Fylr** on the finish screen to open a window immediately.

## Files and windows

- **Home and navigation.** See drives, storage usage, user folders, favourites, and recent items. Use clickable address breadcrumbs, the locations menu, or recent-path menu to navigate; edit the address field to jump to a typed path. Copy or paste a path beside the address field. The main folder toolbar holds New, Paste, Sort, and View.
- **Eight file views.** Switch between Extra large icons, Large icons, Medium icons, Small icons, List, Details, Tiles, and Content. Icon rows use the available width. Use the Details view to compare file names and metadata in columns.
- **File actions.** Drag across empty space to select multiple items, or use Ctrl and Shift to adjust the selection. Right-click empty space for folder, paste, sort, view, refresh, and selection actions. Copy, move, rename, recycle, or delete items. **Copy path** is beside **Copy** in the first group of the file context menu. The menu also offers shortcuts, tags, favourites, Terminal for folders, and available Windows shell commands.
- **Fylr file picker.** Browse Home, Desktop, user folders, favourites, recent folders, and drives in the side panel. Use breadcrumb navigation, location and recent-path dropdowns, Ctrl/Shift multi-selection, and the empty-space context menu for quick folder, sort, view, paste, and refresh actions.
- **Tabs and workspaces.** Keep locations in separate tabs or browser windows, save named workspaces, and optionally reopen the last tabs at launch. To join two windows, drag the Fylr title onto the other window’s tab strip and release when **Drop to join windows** appears.
- **Window layout.** Fylr remembers window size, position, maximized state, sidebar width, and preview pane visibility and width. Reopen a known folder or archive to recover its saved layout. A plain launch uses the last edited layout, including after an update.
- **Quick View and archives.** Press Space to open Quick View for a selected item. Browse ZIP contents in Fylr, create ZIP archives, and extract ZIP, TAR, TAR.GZ, and TGZ files. Use the available Windows print commands to print files.
- **Network locations and sharing.** Open a Windows network path from the Network page. Use **Share over LAN** to make a file or folder available through a local download link that expires after 15 minutes.

## Indexed search

Use the search box from any page or press **Ctrl+K** or **Ctrl+F**. Fylr indexes file and folder names and paths on ready local drives, keeps the index on the device, and surfaces entries as scanning progresses. It reuses the saved index on later launches.

![Fylr global search filtering an indexed file listing](docs/media/search.gif)

| Example | What it searches |
| --- | --- |
| `invoice` | A file or folder name. With partial matching enabled, it also matches paths containing the term. |
| `"annual report"` | The words together as one phrase. |
| `report ext:pdf` | Results matching `report` with a `.pdf` extension. |
| `ext:png;jpg` | Files with either extension. |
| `*.pdf` | Files with the `.pdf` extension. |

In **Settings → Global search**, choose whether to include files and folders, require exact names, allow small typos, or refresh the index periodically. You can exclude matching path patterns, change the result limit, and rescan the drives on demand.

On a Windows test with one million synthetic paths in an already loaded index, median exact-name matching dropped from 48.6 ms to 0.13 ms, and a common partial query dropped from 64.2 ms to 0.15 ms. These numbers measure matching inside the search worker. Time to show results also includes the typing delay, file metadata reads, and rendering. The first index is built in the background from accessible directories.

## Windows integration and Control Panel

Fylr can open folders and This PC from supported Windows launch points. Setup and the **Default file manager** settings let you manage the Start menu shortcuts for Control Panel and File Explorer and the **Ctrl+Alt+E** shortcut. On a fresh install, Fylr starts in the background at Windows sign-in. Set the sign-in behavior, including whether to show a tray icon, in **Settings → Startup and system tray**. Opening Fylr from Start opens a visible window.

The sidebar includes the Recycle Bin, Printers, Windows Network, and Windows Libraries. Use **Choose ZIP and Windows library defaults** to manage those two file types in Windows Settings. Apps with explicit Fylr integration can open its themed save picker.

Enable **Use Fylr for supported Windows file dialogs** under **Settings → Default file manager**. Fylr watches for compatible native Windows Open and Save dialogs, including translated or app-customized action labels. Choose an existing file or enter a new filename in Fylr; the original app performs its own validation and overwrite confirmation. Close the picker, choose **Cancel**, or press Esc to cancel the request. Choose **Use Windows picker** for the native dialog and its additional options. Custom application pickers, folder-only dialogs, and dialogs Fylr cannot access (such as those in elevated apps) remain with Windows. Fylr must be running; enable launch at sign-in to start detection after restarting Windows. The setting displays the current watcher status. Choose **Exit Fylr** in the main menu to stop it.

![The Fylr Control Panel with its own applet icons and view selector](docs/media/control-panel.png)

- **Control Panel views.** Browse by Category, Large icons, or Small icons. Category links take you to focused lists of related applets.
- **Programs and Features.** Search installed programs and sort by publisher, install date, size, and version. Details stay in the list. Run a chosen installer or use the uninstall, change, and repair actions registered by a program. Browse Installed updates and Windows Features from the same page.
- **Device Manager and BitLocker.** Inspect hardware, status, and properties, and use management actions where Windows supports them. View drive encryption and protection status and manage supported BitLocker actions.
- **Other Windows settings.** Fylr includes themed controls for Mouse, Keyboard, Sound, Power Options, Folder Options, Firewall, and Internet Options, among others. Mouse Properties includes Buttons, Pointers, Pointer Options, Wheel, and Hardware. Other applet actions offer an **Open Windows controls** command where supported. Some actions require administrator approval, and availability depends on the Windows edition, hardware, or policy.

## Appearance and preferences

![Fylr Settings showing Export preferences and Import preferences](docs/media/preferences.png)

The Aurora whole-app design uses cool slate surfaces, mint accents, restrained highlights, and smaller file rows. It leaves folder artwork and partition-meter styles unchanged.

- **Materials and accent.** Choose Solid, Translucent, Mica, Acrylic, Blur, Glass, or an available variant. Set a custom accent or choose a neutral one. Transparent materials depend on Windows transparency settings and compositor support.
- **Media and typography.** Choose a separate image or looping video for the background and Home banner. Adjust media fit, background opacity, dimming, and blur. Choose an installed font or import a TrueType or OpenType font, then adjust text size and color.
- **Icons and previews.** Choose Fylr or Windows icons independently for folders and files, or assign a custom icon to an item or file type. Fylr’s generic file artwork displays the file extension, such as EXE or PDF. Set tooltip timing and choose which media, documents, and lists show in the optional preview pane.
- **Settings backup.** Export a `.fylrbackup` file from **Settings → Settings backup**. It carries preferences, favourites, workspaces, tags, layouts, search exclusions, and Fylr-owned custom icons and fonts. Folder paths and external media are saved as references. Import applies after you close and reopen Fylr. Use **Restore previous preferences** to return to the pre-import settings.
- **Updates.** Enable **Install updates and restart Fylr automatically** in Settings to have Fylr download, verify, install, and restart when a release arrives while it is running. An active file operation or dialog can briefly delay the restart. Fylr checks the release manifest signature and the installer’s SHA-256 before running it. Open **Main menu → Updates** for release notes and manual updates.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+K or Ctrl+F | Focus search |
| Ctrl+L | Focus the address field |
| Ctrl+T / Ctrl+W | Open or close a tab |
| Ctrl+Tab / Ctrl+Shift+Tab | Select the next or previous tab |
| Ctrl+N | Open a new browser window |
| Alt+Left / Alt+Right / Alt+Up | Navigate back, forward, or to the parent folder |
| Ctrl+C / Ctrl+X / Ctrl+V | Copy, cut, or paste files and folders |
| Ctrl+Shift+N | Create a folder |
| F2 | Rename the selected item |
| F5 | Refresh |
| Space | Open Quick View for one selected item |
| Delete / Shift+Delete | Recycle or permanently delete the selection |
| Ctrl+Alt+E | Open Fylr to This PC when the Windows shortcut is enabled |

## Build from source

Build on x64 Windows with the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), Visual Studio Build Tools with the MSVC x64 linker and Windows SDK, and the Rust MSVC toolchain listed in the [Windows workflow](.github/workflows/fylr-windows.yml). The WPF desktop app is in [desktop/](desktop/) and the Rust launcher and index scanner are in [src/](src/).

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\build.ps1
```

The packaging script builds and writes `target\installer\Fylr Setup.exe`. The official release workflow publishes the verified installer and signs the update feed. See [release-push/](release-push/) for how the update feed is served.
