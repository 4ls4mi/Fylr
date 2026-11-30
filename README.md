<div align="center">

# Fylr

**A native Windows file manager with a look you can make your own.**

Tabs and workspaces · Local indexed search · A themed file picker · Integrated Windows tools

[![Latest release](https://img.shields.io/github/v/release/4ls4mi/Fylr?style=flat-square&color=8b80f9)](https://github.com/4ls4mi/Fylr/releases/latest)
[![Windows x64](https://img.shields.io/badge/Windows-x64-0078D4?style=flat-square)](https://github.com/4ls4mi/Fylr/releases/latest)
[![Support on Patreon](https://img.shields.io/badge/Support-Patreon-C83740?style=flat-square&logo=patreon&logoColor=white)](https://www.patreon.com/c/Alsamii)

[**Download Fylr**](https://github.com/4ls4mi/Fylr/releases/latest) · [Release history](https://github.com/4ls4mi/Fylr/releases) · [Report an issue](https://github.com/4ls4mi/Fylr/issues)

</div>

![Fylr Home with tabs, navigation, drive capacity cards and user folders](docs/media/home.png)

Fylr brings everyday file operations, folder navigation, local search, previews, and Windows management tools into one customizable desktop app. Choose a coordinated whole-app design, mix individual appearance settings, or switch between matte and translucent window materials.

> This guide follows the current source. Use the [release notes](https://github.com/4ls4mi/Fylr/releases) to check what is included in a particular installer. Screenshots show the real Fylr interface; file demonstrations use sample data. Animated galleries below are labeled screenshot walkthroughs, not live mouse recordings.

**Explore:** [Install](#install) · [Browse](#browse-files-your-way) · [File actions](#selection-and-file-actions) · [File picker](#the-fylr-file-picker) · [Search](#local-indexed-search) · [Windows tools](#windows-integration-and-control-panel) · [Appearance](#make-fylr-your-own) · [Backups and updates](#preferences-backups-and-updates) · [Shortcuts](#keyboard-shortcuts) · [Build](#build-from-source)

## At a glance

| Area | What you can do |
| --- | --- |
| Navigation | Tabs, multiple windows, breadcrumbs, editable paths, recent paths, favourites and saved workspaces |
| File display | Eight views, sorting, grouping, folder sizes, custom icons and an optional preview pane |
| Selection | Ctrl-click, Shift-click, keyboard selection, drag selection and repeated-letter cycling |
| File actions | Copy, move, rename, recycle, permanently delete, copy paths, create links and open Windows Properties |
| Search | A persistent local index, filename/path matching, quoted phrases, extension filters and typo tolerance |
| Picker | Browse and choose files in Fylr from supported native Windows Open and Save dialogs |
| Windows tools | Control Panel, Programs and Features, Device Manager, BitLocker, networking and more |
| Appearance | Whole-app presets, independent sidebar/button/text styles, folder artwork, drive meters and window materials |
| Preferences | Export/import backups, restore previous settings, and configure startup, tray behavior and update notifications |

## Install

1. Open [the latest release](https://github.com/4ls4mi/Fylr/releases/latest) and download `Fylr-<version>-x64-setup.exe`.
2. Run Setup and choose the Windows integrations you want. Updating or repairing keeps existing integration choices unless you change them in Setup.
3. If prompted, install the x64 **.NET 10 Desktop Runtime** from [Microsoft](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
4. Select **Open Fylr** on the finish screen to open a window immediately.

Fresh installs are configured to start Fylr in the background after Setup and at Windows sign-in. Startup and tray visibility can be changed in **Settings → Navigation → Startup and system tray**. Opening Fylr from Start opens a visible browser window.

## Browse files your way

![Screenshot walkthrough of Fylr file views using sample folders and files](docs/media/views.gif)

*Screenshot walkthrough: the same sample directory in different views.*

### Home, tabs and workspaces

- **Home:** drive cards show capacity, used space and free space. User directories, favourites and recent activity keep common locations close.
- **Tabs:** keep separate locations open, switch between tabs, and choose what happens when the last tab closes.
- **Multiple windows:** open another browser window with `Ctrl+N`. Drag a Fylr title onto another window’s tab strip and release when **Drop to join windows** appears to join them.
- **Workspaces:** save a named collection of tabs and return to it later.
- **Remembered layout:** window placement, maximized state, sidebar width, and preview visibility/width can be restored. Saved folder and archive layouts keep frequently used locations familiar.

### Split workspaces

Use **Split**, beside Sort and View, to divide the workspace horizontally or vertically. Split an existing pane again to work with up to **10 independent panes**. Each pane has its own folder path and view selection. Click a pane to target the shared file commands, or use its own path, View and context menus. Drag the dividers to resize panes, and drag a pane’s header handle to move that task into a separate window for another display.

Pane locations, view choices and divider ratios are saved and restored on a normal launch. Use the pane’s Split menu to close it or return to one pane.

### Breadcrumbs and editable paths

Click any breadcrumb segment to navigate to that folder. Click blank space inside the address field to switch to editable text, or press `Ctrl+L`. Type, paste, edit or delete the path, then press Enter to navigate. Leaving the field restores clickable breadcrumbs.

The address area also offers location and recent-path menus. In the main browser, typing `cmd`, `powershell`, `pwsh`, `wt`, or `terminal` in the address field launches the available terminal in the current folder.

### Eight display modes

| View | Useful for |
| --- | --- |
| Extra large icons | Making artwork and custom folder covers easy to recognize |
| Large icons | Browsing visually with clear names and sizes beneath the artwork |
| Medium icons | Balancing artwork size with the number of visible items |
| Small icons | A compact grid with captions beneath each icon |
| List | A compact row-based file listing |
| Details | Comparing names, dates, kinds and sizes in columns |
| Tiles | Browsing with themed file and folder artwork |
| Content | Reading item information in wider rows |

Sort by name, modification date, size or type. Group items by type, show hidden items, adjust item spacing, and enable the preview pane from Settings. Folder sizes are calculated in the background; `≥` marks a partial total when scanning is limited or some files cannot be read.

## Selection and file actions

![Screenshot walkthrough showing selection in the file manager and picker](docs/media/selection.gif)

- **Click:** select a file or folder with a full-item highlight.
- **Ctrl-click:** add or remove individual items from the selection.
- **Shift-click:** select a range.
- **Drag from blank space:** draw a selection rectangle. The picker supports this when the originating dialog allows multiple files.
- **Repeat a letter:** cycle through names beginning with that letter. File-list focus is required; typing in a text field edits that field instead.
- **Keyboard navigation:** use arrows, Home/End and Page Up/Page Down in the main browser; combine selection keys with Ctrl or Shift where supported.

### Context menus

<table>
<tr><th>Selected item</th><th>Blank folder space</th></tr>
<tr><td><img src="docs/media/file-menu.png" alt="Fylr selected-folder context menu with its top action strip" width="390"></td><td><img src="docs/media/folder-menu.png" alt="Fylr empty-space context menu with New, Paste, Sort, View and folder actions" width="350"></td></tr>
</table>

The selected-item menu provides a compact action strip for **Rename, Copy, Move, and Create link**, with **Copy path** in the top strip for files. Move an item to the Recycle Bin or delete it permanently; folders can open in new tabs or windows. Available Windows shell actions are included where Windows supplies them.

**More options** includes Quick View, extraction, printing, LAN sharing, favourites, tags, ZIP creation, icon customization, Windows Properties and Terminal commands where applicable. Folder **Copy path** is available here too.

Right-click blank space for **New folder**, **New text document**, **Paste**, **Select all**, **Sort by**, **View**, **Copy folder path**, **Open in Terminal**, **Open Windows Properties**, and **Refresh**. Similar file and background actions are available in Fylr’s picker; commands depend on the current item and location.

### Previews, archives and local sharing

- Press **Space** for Quick View of a selected item.
- Use the optional preview pane for supported images, video, audio, PDFs, text and lists. Configure preview size limits, full resolution, autoplay and muting.
- Open ZIP contents in Fylr, create ZIP archives, and extract ZIP, TAR, TAR.GZ and TGZ files.
- Print supported files using Fylr’s available print actions or registered Windows handlers.
- Choose **Share over LAN** to create a private download link lasting **15 minutes**. Folders are packaged as ZIP files. Anyone on the same network with that link can download the shared item until it expires.

## The Fylr file picker

![Fylr’s actual themed picker with two sample folders selected](docs/media/file-picker.png)

Enable **Settings → Integrations → Default file manager → Use Fylr for supported Windows file dialogs**. While Fylr is running, it can provide its own interface for compatible native Windows **Open** and **Save** dialogs.

The picker remembers view choices separately for Open, Save and folder requests. Resizing or maximizing the picker is saved and restored the next time that request type opens.

The picker includes quick-access locations and drives, view choices, clickable/editable paths, location and history dropdowns, context menus, Ctrl/Shift selection, repeated-letter cycling, and visible drag selection for multi-file requests. A single-file caller remains a single-file request.

For Open, select files and confirm. For Save, choose a folder and enter a filename. The originating application remains responsible for validation and overwrite confirmation. **Cancel**, Esc or closing the picker cancels the request and returns control to the caller. **Use Windows picker** returns to the native chooser when its additional options are needed.

**Compatibility:** this works with supported native dialogs, including translated and caller-customized action labels. Application-specific custom pickers, folder-only dialogs, and dialogs Windows prevents Fylr from accessing retain their original interface. Detection requires Fylr to remain running; the setting shows the watcher’s status. **Exit Fylr** stops it.

## Local indexed search

![Screenshot walkthrough of name and extension searches against a sample index](docs/media/search.gif)

Press **Ctrl+K** or **Ctrl+F**, or use the toolbar search field. Fylr indexes accessible file and folder names and paths on ready local drives, saves the index on the device, and reuses it on later launches. Results become available while the initial scan progresses.

| Query | Meaning |
| --- | --- |
| `invoice` | Match a name; partial matching can also match paths containing the term |
| `"annual report"` | Match the phrase together |
| `report ext:pdf` | Match `report` and restrict results to PDFs |
| `ext:png;jpg` | Include either extension |
| `*.pdf` | Find PDF files |

In **Settings → Navigation → Global search**, choose files and/or folders, exact-name matching, typo tolerance, periodic refresh, excluded path patterns and result limits. Rescan drives when needed. Initial scanning, inaccessible paths, and the number of drives affect how quickly the first index fills.

## Windows integration and Control Panel

![The real Fylr Control Panel overview with themed icons and a view selector](docs/media/control-panel.png)

### Folder and desktop integration

Setup and **Settings → Integrations → Default file manager** manage supported Windows folder launch points, This PC, Control Panel and File Explorer Start menu shortcuts, and the optional **Ctrl+Alt+E** shortcut.

The desktop **Recycle Bin** can keep its native Windows icon and shell context menu—including **Empty Recycle Bin**—while its Open action launches Fylr’s Recycle Bin interface. The sidebar also provides Printers, Windows Network and Windows Libraries. ZIP and Windows library associations can be managed through the available Windows defaults settings.

### Programs and Features

![Screenshot walkthrough of the installed-program list, context menu and uninstall confirmation](docs/media/programs.gif)

*Screenshot walkthrough with fictitious sample applications. The confirmation was canceled; no program was removed.*

Search and sort the installed-program list by the available metadata, such as publisher, date, size and version. **Right-click a program** for **Uninstall, Change, or Repair**. Only actions registered by that program are enabled. Uninstall first opens a **confirmation popup**, then launches the program’s uninstaller if you approve. Install from file and Refresh remain available above the list. Related pages provide Installed updates and Windows Features.

### Integrated management pages

| Area | Included controls and information |
| --- | --- |
| Control Panel navigation | Category, Large icons and Small icons; category tasks and focused applet pages |
| Device Manager | Hardware tree, device status and properties, driver information and supported management actions |
| BitLocker | Drive encryption/protection information and supported management operations |
| Networking | Network and Sharing Center, adapter connections, advanced sharing and media streaming pages |
| Mouse | Buttons, Pointers, Pointer Options, Wheel and Hardware, including cursor schemes |
| Other settings | Keyboard, Sound, Power Options, Folder Options, Firewall, Internet Options and additional applet pages |

Some pages offer **Open additional controls in Windows** for controls outside Fylr’s interface. Features and permissions depend on the Windows edition, hardware, installed components and policy; Windows may request administrator approval for management changes.

## Make Fylr your own

![Screenshot walkthrough comparing Obsidian Studio, Porcelain Orbit and Chromatic Glass in the real app](docs/media/themes.gif)

*Actual UI captures, not the earlier design mockups.*

### Coordinated whole-app presets

Choose **Settings → Appearance → Whole-app design**. Presets coordinate sidebar icons, text, buttons, highlights, menus, window controls, folder materials and drive lighting across Fylr-owned windows, including its picker and Windows-management pages.

| Preset | Direction |
| --- | --- |
| **Obsidian Studio** | Matte obsidian surfaces, ivory icon accents and orange filled interaction states |
| **Porcelain Orbit** | Warm light surfaces, blue dimensional icon treatments and rounded pill controls |
| **Chromatic Glass** | Smoked indigo surfaces, cyan/violet icon treatments and illuminated filled controls |
| **Aurora** | Cool slate and mint; preserves the selected file/folder lighting and partition styles |
| **Mint Line** | Graphite with mint accents and contour lighting |
| **Graphite Spectrum** | Graphite with cyan and multicolor navigation accents |
| **Graphite Mint** | Neutral graphite, mint and ice-blue accents |

You can fine-tune the **sidebar**, **buttons**, and **text** independently in Advanced appearance. Adjust icon/text colors, hover and pressed colors, glow, text shadows and button shape. Independent changes can turn the active coordinated design into a custom appearance.

### Window materials

![Screenshot walkthrough of Carbon Satin, Midnight Glass, Ocean Glass and Copper Glass](docs/media/materials.gif)

Choose a smooth **Carbon Satin** finish, or the translucent **Midnight Glass**, **Ocean Glass**, and **Copper Glass** variants. Existing choices include **Graphite, Solid, Translucent, Frosted, Blur, Glass, Mica, Mica Alt, and Acrylic**, with available light/dark variants.

Transparency depends on Windows transparency settings and compositor support. The app uses a surface fallback when a system backdrop is unavailable.

### Artwork, media and typography

- Pick folder/file artwork such as Edge Light, Corner Light, Prism Light, Frostline, Signal, Afterglow, Rose Arc, Tidal Arc, Violet Echo, Solar Echo, Polar Flare or Jade Flare, alongside the newer preset materials.
- Choose among eleven drive-meter styles: Lightpipe, Pulse, Afterglow, Twin Rail, Beacon, Helix, Facet, Tideglass, Notch, Halo and Offset.
- Use a custom icon for one item or a file type, reset an override, or choose Windows fallback icons. Generic file artwork includes its extension.
- Set a background image or looping video and a separate Home banner. Adjust fit, opacity, dimming, blur, banner height and inactive-media behavior.
- Select an installed font or import a TrueType/OpenType font; adjust text size and color.
- Configure animated highlights, vivid file effects and tooltip delay.
- Under **Feedback → Interface sounds**, choose Soft, Glass, Digital, Warm, Wood or Arcade. Set a master volume, then enable/mute each available event independently and give it a separate sound set and relative volume. Preview buttons let you compare the choices. Events include hover, click, open, selection, navigation, tabs, copy, paste, trash, permanent delete, questions, cancellation, completion, errors, resizing, update notifications and splitting panes.

## Preferences, backups and updates

![Screenshot walkthrough of Fylr’s Settings sections](docs/media/settings.gif)

### Keep and restore your setup

Export a **`.fylrbackup`** under **Settings → Updates & backup → Settings backup**. It can include preferences, favourites, workspaces, tags, layouts, search exclusions, and Fylr-owned custom icons and fonts. External folder and media paths remain references.

Import takes effect after closing and reopening Fylr. **Restore previous preferences** returns to the pre-import setup. Current fresh-install appearance defaults are based on the selected custom theme; personal path history and window placement are not distributed as app defaults. Existing preference files are retained during upgrades.

### Update behavior

Use **Main menu → Updates** for release notes and manual updates. If automatic installation is enabled, Fylr downloads, verifies, installs and restarts when an update arrives while it is running. Active file operations and dialogs can defer restarting.

Fylr verifies the signed release manifest and the installer’s SHA-256 before launching it. Notification and automatic-install preferences are available in Settings. The [release history](https://github.com/4ls4mi/Fylr/releases) also provides installers for individual versions.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+K / Ctrl+F | Focus search |
| Ctrl+L | Edit the address field |
| Ctrl+T / Ctrl+W | Open / close a tab |
| Ctrl+Tab / Ctrl+Shift+Tab | Next / previous tab |
| Ctrl+N | New browser window |
| Alt+Left / Alt+Right / Alt+Up | Back / forward / parent folder |
| Ctrl+A | Select all files in the active file listing |
| Ctrl+C / Ctrl+X / Ctrl+V | Copy / cut / paste |
| Ctrl+Shift+N | New folder |
| F2 | Rename the selected item |
| F5 | Refresh |
| Space | Quick View for one selected item |
| Delete / Shift+Delete | Recycle / permanently delete the selection |
| Repeated letter or number | Cycle matching initial characters while the file listing has focus |
| Ctrl+Alt+E | Open Fylr to This PC when the Windows shortcut is enabled |

Text fields and controls retain their own editing and navigation behavior. Picker selection also respects the originating application’s single/multiple-file request.

## Build from source

Build on **x64 Windows** with the **.NET 10 SDK**, **Visual Studio Build Tools** with the MSVC x64 linker and Windows SDK, and the Rust MSVC toolchain pinned in [the Windows workflow](.github/workflows/fylr-windows.yml).

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\build.ps1
```

Output: `target\installer\Fylr Setup.exe`.

| Directory | Purpose |
| --- | --- |
| [desktop/](desktop/) | Native WPF desktop interface, picker and Windows integrations |
| [src/](src/) | Rust launcher and index scanner |
| [installer/](installer/) | Windows Setup, packaging and first-install preferences |
| [release-push/](release-push/) | Signed update publishing and delivery |
| [tests/SettingsSmoke/](tests/SettingsSmoke/) | Native Settings, appearance and interaction checks |
| [tests/FileDialogBridgeSmoke/](tests/FileDialogBridgeSmoke/README.md) | Native Windows-dialog and optional Edge integration checks |
| [docs/media/](docs/media/README.md) | Screenshots, GIF walkthroughs and capture notes |

The official workflow builds the installer, runs its required checks, and publishes GitHub releases plus the signed update feed when publishing is requested. Native UI checks require an interactive Windows desktop; compilation alone does not establish picker compatibility. See the [picker test guide](tests/FileDialogBridgeSmoke/README.md) for details.

## Support and feedback

Found a problem? [Open an issue](https://github.com/4ls4mi/Fylr/issues) with the Fylr version, Windows version, steps to reproduce it and a screenshot when useful. For picker issues, include the calling application and whether it was an Open or Save request. Remove private file names and paths before posting.

If you would like to support development, visit [Patreon](https://www.patreon.com/c/Alsamii).
