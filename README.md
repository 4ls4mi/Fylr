<div align="center">

# Fylr

**A customizable Windows file manager with split workspaces, themed Open and Save dialogs, and integrated Windows tools.**

[![Latest release](https://img.shields.io/github/v/release/4ls4mi/Fylr?style=flat-square&color=8b80f9)](https://github.com/4ls4mi/Fylr/releases/latest)
[![Windows x64](https://img.shields.io/badge/Windows-x64-0078D4?style=flat-square)](https://github.com/4ls4mi/Fylr/releases/latest)
[![Donate on Patreon](https://img.shields.io/badge/Donate-Patreon-C83740?style=flat-square&logo=patreon&logoColor=white)](https://www.patreon.com/c/Alsamii)

[**Download Fylr**](https://github.com/4ls4mi/Fylr/releases/latest) · [User guides and languages](docs/guides/README.md) · [Release history](https://github.com/4ls4mi/Fylr/releases) · [Report an issue](https://github.com/4ls4mi/Fylr/issues)

</div>

Fylr is a native Windows file manager that brings folder browsing, file previews, multiple tasks, a themed file picker, and Windows management into one customizable app. Its right panel can act as a second place to work with files, while split workspaces let you arrange up to ten independent folder views.

![Fylr 0.3.79 browsing a sample workspace in Acrylic dark with Corner Light folders and the Donate heart beside Minimize](docs/media/current-files.webp)

The screenshots and walkthroughs use sample data in the published **Fylr 0.3.79**, with Acrylic dark and Corner Light selected. [Capture notes and media archive](docs/media/README.md)

| Find a feature | Jump to the details |
| --- | --- |
| Browse and organize | [File views](#browse-files-your-way) · [Preview pane](#a-right-panel-you-can-work-in) · [Split workspaces](#up-to-ten-tasks-in-one-workspace) · [Search](#local-indexed-search) |
| Work with files | [Hide and reveal](#hide-and-reveal-files-folders-and-apps) · [Password locks](#password-locks) · [Properties](#compact-file-and-folder-properties) · [Actions and context menus](#selection-and-file-actions) · [Recycle Bin](#recycle-bin-views-and-icons) |
| Windows tools | [Task Manager](#task-manager) · [Control Panel and Network](#windows-integration-and-control-panel) · [File picker](#the-fylr-file-picker) |
| Set up Fylr | [Install](#install) · [Appearance](#make-fylr-your-own) · [Preferences and updates](#preferences-backups-and-updates) · [Shortcuts](#keyboard-shortcuts) · [Build](#build-from-source) |

## Hide and reveal files, folders, and apps

Right-click a file, folder, executable, or shortcut and choose **Hide**. To see it again, enable **View → Show → Hidden items**. Fylr dims hidden artwork and text so you can identify it in the listing. Right-click it and choose **Unhide** to restore normal visibility. Hide changes the item's Windows Hidden attribute.

![A sample folder before hiding, after it disappears, and dimmed with Hidden items enabled](docs/media/current-hide.gif)

## Password locks

Right-click a file or folder and choose **Lock with password…** to encrypt the item at its existing path. Opening it in Fylr prompts for the password. Unlocking restores the item at that path, where it stays accessible until you lock it again. Keep the password somewhere you can retrieve it. Use **Protect copy with password…** when you want a separate encrypted copy and an open original.

![Fylr prompts for a password when opening a sample file locked at its original location](docs/media/current-unlock-password-prompt.webp)

[Set a password](docs/media/current-lock-password-prompt.webp) · [See the locked file in its original folder](docs/media/current-locked-file.webp)

For an executable or a shortcut to an executable, **Require password to launch in Fylr…** prompts each time Fylr launches it. The executable remains available to launch directly from Windows.

## Compact file and folder Properties

Open **Properties** from an item’s menu or press **Alt+Enter**. General keeps the name, location, size, dates and attributes together. Other tabs appear when relevant, including Details, Security, Sharing, Shortcut, Previous versions, and Customize.

Security and Sharing use selectable Windows accounts, permission presets, and inheritance scopes. Use **Find account** to look up a specific user or group. The Shortcut tab lets you edit the target and working directory, select the starting window mode, and choose a replacement icon. Details exposes editable metadata where the file type supports it.

![Fylr Properties walkthrough showing General attributes, editable image metadata, and the Shortcut settings](docs/media/current-properties.gif)

## Recycle Bin views and icons

Open the Recycle Bin in Fylr and choose **View** for Details, Tiles, Content, List, or the four icon sizes. Details shows each item's original location, deletion date, type, and size. Use **Item icons** to choose Fylr artwork or Windows icons, or customize the location icon and item-type icons separately.

Drag a selection rectangle, use **Ctrl** or **Shift** to select several items, or press **Ctrl+A** to select the whole bin. **Empty Recycle Bin** and permanent deletion of selected items both ask for confirmation in Fylr.

![Fylr Recycle Bin showing Details, Tiles, and Large icons with sample deleted files](docs/media/current-recycle-bin.gif)

## A right panel you can work in

Select a folder and its contents appear on the right **without leaving the folder you are browsing in the main view**. Open a subfolder inside that panel, go back up, and keep the main listing in place.

![Fylr’s right pane showing image and text preview for sample files](docs/media/current-preview.gif)

| In the right panel | What you can do |
| --- | --- |
| Browse a selected folder | See its child folders and files, names, and sizes without opening it in the main listing |
| Explore subfolders | Double-click a folder to browse deeper inside the panel; use its Up control to return toward the selected folder |
| Select and open items | Use Ctrl/Shift selection; open a selected file with its associated app |
| Work with files | Copy or cut selected items, paste into the displayed folder, and move selected items to the Recycle Bin |
| Drag and drop | Drag items out of the contents panel, or drop files into the displayed folder or a folder row |
| Keep contents current | The panel watches the displayed folder and refreshes when its files change |
| Preview a file | View supported images, text, PDFs, audio and video instead of a folder listing |
| Control loading | Choose automatic or on-demand loading, original image resolution and size limits for large previews |

For a video, **Quick view in the right panel plays it inline**, muted by default. **Play video** opens it in your selected player. In Settings, detect installed players, add a player executable, choose the playback application, and enable sound in thumbnail/Quick View videos if you want it. Resize the panel or hide it when you need more space.

<details>
<summary>See the image preview and media-player settings</summary>

Inline video uses the Windows Media Player control when installed, with a Windows preview fallback. The selected external player is used by Play; selecting a player does not embed that application's own interface. Supported formats depend on the installed playback components and codecs.

</details>

## Up to ten tasks in one workspace

Use **Split**, beside Sort and View, to add side-by-side or stacked panes. Split a pane again to arrange up to **10 independent tasks** inside one window.

![Two independent file panes in Fylr’s split workspace](docs/media/current-split-workspace.webp)

- Give each pane its own folder and view: for example, artwork in one pane, a Details listing in another, and documents below it.
- Mix horizontal and vertical splits, then drag the dividers to give each task the space it needs.
- Click a pane to target the shared file commands; use its own path, View menu and context menus for local navigation and actions.
- Drag a pane's header handle into a new window, including onto another display, or choose **Move this pane to a new window**.
- Open the Split menu to restore saved pane locations, views and divider proportions, close one pane, or return to a single view.

The walkthrough shows two and three panes for readability; the workspace supports up to ten.

## Your file picker in the same theme

Fylr can replace supported Windows **Open and Save** dialogs with its own themed chooser while the originating app keeps validation and overwrite checks.

Use Ctrl-click, Shift-click and drag selection for multi-file requests; right-click for file and folder actions; click breadcrumbs or blank address-field space to navigate or edit a path. The picker remembers its view, dimensions and maximized state separately for Open, Save and folder requests. [Read about compatibility and cancellation](#the-fylr-file-picker).

## One appearance across the app

Whole-app presets coordinate navigation icons, buttons, menus, selection highlights and window controls across Fylr-owned windows, including the picker and Windows-management pages. You can fine-tune the sidebar, buttons, text, accent colors, folder artwork and drive meters, then export your setup as a preference backup.

Choose Acrylic, Mica, frosted and glass finishes, or a solid material. Add a still or video background, a separate Home banner, custom item/file-type icons and imported fonts. [Explore the appearance options](#make-fylr-your-own).

## Windows tools alongside your files

Open Fylr's Control Panel pages, Programs and Features, Device Manager, BitLocker and network tools from the app. Programs and Features puts available **Uninstall / Change / Repair** actions in the program's context menu, with a confirmation popup before uninstall starts.

Keep the desktop Recycle Bin's native Windows icon (with a small Fylr badge) and context menu—including Empty Recycle Bin—while opening its contents in Fylr. Supported Network Connections shell launches can also open Fylr's connections page. [See integration details](#windows-integration-and-control-panel).

## Navigation and feedback that adapt to you

Switch the **left navigation panel** between Full, Icons only and Hidden. Icons-only mode keeps drive-letter badges so partitions remain distinguishable. Window placement, pane sizes, picker views and workspace choices are remembered.

![Fylr switching between Full, Icons only, and Hidden navigation modes](docs/media/current-navigation.gif)

Under **Feedback**, choose from six sound sets, set a master volume, and independently mute or configure the available events—from selecting, opening and copying files to questions, completion, errors, tab changes, resizing and split panes.

<details>
<summary>See per-event sound controls</summary>

</details>

## At a glance

| Area | What you can do |
| --- | --- |
| Right panel | Browse folder contents independently, navigate nested folders, select, copy/cut/paste, recycle, drag/drop, and preview files |
| Split workspace | Up to ten independent panes, mixed horizontal/vertical splits, draggable dividers, detaching panes and saved layouts |
| Navigation | Tabs, multiple windows, breadcrumbs, editable paths, recent paths, favourites, saved workspaces and Full / Icons only / Hidden sidebar modes |
| File display | Eight views, sorting, grouping, background folder-size calculation, extension-labelled artwork and custom item/file-type icons |
| Media | Muted inline video Quick View, external player selection, installed-player detection, custom players and optional preview sound |
| Selection | Ctrl-click, Shift-click, keyboard selection, drag selection and repeated-letter cycling |
| File actions | Copy, move, rename, recycle, permanently delete, copy paths, create links and open Fylr Properties |
| Search | A persistent local index, filename/path matching, quoted phrases, extension filters and typo tolerance |
| Picker | Browse and choose files or folders in Fylr from supported native Windows Open, Save and folder dialogs |
| Windows tools | Control Panel, Programs and Features, Device Manager, BitLocker, networking and more |
| Appearance | Whole-app presets, independent sidebar/button/text styles, folder artwork, drive meters and window materials |
| Feedback | Six sound sets, master volume, per-event mute/sound/volume controls and sound previews |
| Preferences | Saved browser/picker/split layouts, export/import backups, previous-settings restore, startup, tray behavior and update notifications |

## Install

1. Open [the latest release](https://github.com/4ls4mi/Fylr/releases/latest) and download `Fylr-<version>-x64-setup.exe`.
2. Run Setup and choose the Windows integrations you want. Updating or repairing keeps existing integration choices unless you change them in Setup.
3. If prompted, install the x64 **.NET 10 Desktop Runtime** from [Microsoft](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
4. Select **Open Fylr** on the finish screen to open a window immediately.

Fresh installs are configured to start Fylr in the background after Setup and at Windows sign-in. Startup and tray visibility can be changed in **Settings → Navigation → Startup and system tray**. Opening Fylr from Start opens a visible browser window.

## Browse files your way

![Fylr displaying a sample workspace in Details, Tiles, and Large icons](docs/media/current-views.gif)

*Screenshot walkthrough: the same sample directory in different views.*

### Home, tabs and workspaces

- **This PC** is the default start page, with a collapsible drives group and horizontal capacity bars. The bars use blue below 85% usage, amber from 85% and red from 95%. Choose Home instead in Settings under Tabs. Previously open tabs can reopen alongside the start page. A folder shortcut opens the requested folder.
- **Home:** Quick access combines known Windows folders, folders from Windows Quick access, and Fylr pins. Favourites and active Fylr LAN shares are available under Favourites & shared. Recent activity, user directories and the original storage cards have their own sections.
- **Tabs:** middle-click a folder or breadcrumb to open it in the background. Right-click a tab to duplicate it, or middle-click a tab to close it.
- **Multiple windows:** open another browser window with `Ctrl+N`. Drag a Fylr title onto another window’s tab strip and release when **Drop to join windows** appears to join them.
- **Workspaces:** save a named collection of tabs and return to it later.
- **Remembered layout:** window placement, maximized state, sidebar width, and preview visibility/width can be restored. Saved folder and archive layouts keep frequently used locations familiar.

### Split workspaces

Use **Split**, beside Sort and View, to divide the workspace horizontally or vertically. Split an existing pane again to work with up to **10 independent panes**. Each pane has its own folder path and view selection. Click a pane to target the shared file commands, or use its own path, View and context menus. Drag the dividers to resize panes, and drag a pane’s header handle to move that task into a separate window for another display.

Fylr saves pane locations, view choices and divider ratios. Choose **Split → Restore saved split panes** to continue working in the saved layout.

### Breadcrumbs and editable paths

Click any breadcrumb segment to navigate to that folder. Click blank space inside the address field to switch to editable text, or press `Ctrl+L`. Type, paste, edit or delete the path, then press Enter to navigate. Leaving the field restores clickable breadcrumbs.

The address area also offers location and recent-path menus. In the main browser, typing `cmd`, `powershell`, `pwsh`, `wt`, or `terminal` in the address field launches the available terminal in the current folder.

### Eight display modes

| View | Useful for |
| --- | --- |
| Extra large icons | 256-pixel artwork, the same size and spacing as File Explorer |
| Large icons | 96-pixel artwork with the name beneath, as in File Explorer |
| Medium icons | 48-pixel artwork with the name beneath, as in File Explorer |
| Small icons | A compact grid of 16-pixel icons with the name beside each one |
| List | A compact row-based file listing |
| Details | Comparing names, dates, kinds and sizes in columns |
| Tiles | 48-pixel artwork with the name, type and size beside it |
| Content | Reading item information in wider rows |

Folders remember their view, sort direction, and grouping by name, date modified, size, or type. Use the View menu to reset a folder or make its current view the default. Split panes keep their own view selections.

Drive icon views use capacity cards with horizontal bars. Choose a larger size to give each card more room and wrap drives onto additional rows. Details and List use compact rows.

Show ordinary hidden items from View. Protected operating system files have a separate control in Settings. File names respect Windows association rules for suffixes that are always shown or hidden, including `.lnk` shortcuts. Folder sizes are calculated in the background, and `≥` marks a partial total when scanning is limited or some files cannot be read.

Use **View → Show** to manage file name extensions, hidden items, and selection check boxes. When extensions are hidden, renaming a file keeps its extension.

## Selection and file actions

- **Click:** select a file or folder with a full-item highlight.
- **Ctrl-click:** add or remove individual items from the selection.
- **Shift-click:** select a range.
- **Drag from blank space:** draw a selection rectangle. The picker supports this when the originating dialog allows multiple files.
- **Repeat a letter:** cycle through names beginning with that letter. File-list focus is required; typing in a text field edits that field instead.
- **Keyboard navigation:** use arrows, Home/End and Page Up/Page Down in the main browser; combine selection keys with Ctrl or Shift where supported.

### Context menus

The selected-item menu provides a compact action strip for **Rename, Copy, Move, and Create link**, with **Copy path** in the top strip for files. Move an item to the Recycle Bin or delete it permanently; folders can open in new tabs or windows. Available Windows shell actions are included where Windows supplies them.

### Batch rename

Rename many files in one go.

1. Select the files. Press **F2** (or **Rename**).
2. Pick a card. Each card is one way to rename, with an example: `IMG_4821.jpg → Holiday 001.jpg`.
3. Fill in the small boxes, if the card has any.
4. Check the list. It shows each old name and its new name.
5. Press **Rename**.

Good to know:

- Nothing changes until you press **Rename**. **Ctrl+Z** brings every old name back.
- A line with ✕ is a name that cannot be used (two files with one name, a name already in the folder, a sign Windows does not allow). **Rename** stays off until it is fixed.
- Point at a card to watch a small demo of what it does. **How it works** (or **F1**) opens a short guide with a demo for every card.
- The cards: number them, add text, replace or remove text, swap two parts, capital and small letters, spaces and tidy up, dates, file ending, photos (taken date), TV episodes and music (track, title and artist from the song file).
- **Save as my preset** keeps your set-up under **My presets**. Delete one with its ✕.
- **Advanced** combines several steps, one after the other, and starts from the card you picked.

**Properties** or **Alt+Enter** opens Fylr's item details and available settings. **More options** includes Quick View, extraction, printing, LAN sharing, favourites, tags, ZIP creation, and Terminal commands where applicable. Folder **Copy path** is available here too.

See the steps for [hiding items](#hide-and-reveal-files-folders-and-apps) and [using password locks](#password-locks).

Right-click blank space for **New folder**, **New text document**, **Paste**, **Select all**, **Sort by**, **View**, **Copy folder path**, **Open in Terminal**, **Properties**, and **Refresh**. Similar file and background actions are available in Fylr’s picker. Commands depend on the current item and location.

### Previews, archives and local sharing

- Press **Space** for Quick View of a selected item.
- Use the optional right panel as an interactive folder-contents view or a preview for supported images, video, audio, PDFs and text. Browse subfolders, copy/cut/paste and drag files without changing the main folder.
- Play video Quick View inline, muted by default, or use **Play video** to open your selected player. Detect installed players, add an executable, and choose thumbnail sound in **Settings → Files & folders → Media player**. Configure preview size limits, full resolution and autoplay separately.
- Open ZIP contents in Fylr, create ZIP archives, and extract ZIP, TAR, TAR.GZ and TGZ files.
- Print supported files using Fylr’s available print actions or registered Windows handlers.
- Choose **Share over LAN** to create a private download link lasting **15 minutes**. Folders are packaged as ZIP files. Anyone on the same network with that link can download the shared item until it expires.

## The Fylr file picker

Enable **Settings → Integrations → Windows replacement → Use Fylr for Windows replacements**. While Fylr is running, compatible Windows **Open**, **Save**, and **Select Folder** requests go straight to the Fylr picker. Reopen applications that already had a chooser loaded when you changed the switch.

The picker remembers view choices separately for Open, Save and folder requests. Resizing or maximizing the picker is saved and restored the next time that request type opens.

You can keep using the file manager while a picker is open. Choose **Full**, **Icons only**, or **Hidden** from the control next to the navigation panel. Drag the divider to resize the panel in Full mode. The picker remembers its panel width separately from the file manager.

The picker's **Search this PC** field uses Fylr's index across its indexed drives, so results can come from folders beyond the one you are viewing. It supports the main search query syntax and respects the calling app's file-type restrictions. Select a result to see its full path; accepting it returns that file's actual location. Use **Ctrl+F** or **Ctrl+K** to focus search, clear it to restore the current folder, or use **Refresh PC search index** to rescan. Progress appears while indexing, and results update as the index changes. Expand or collapse **This PC**, drives and nested folders in the navigation tree; subfolders load when expanded.

Click the address field for scrollable recent paths. Each breadcrumb chevron shows its direct folders and archives. The picker also includes quick-access locations, view choices, context menus, Ctrl/Shift selection, repeated-letter cycling, and visible drag selection for multi-file requests. A single-file caller remains a single-file request.

For Open, select files and confirm. For Save, choose a folder and enter a filename. For a folder request, such as an app's **Select Folder** dialog, choose one folder and confirm. The originating application remains responsible for validation and overwrite confirmation. **Cancel**, Esc or closing the picker cancels the request and returns control to the caller. **Use Windows picker** returns to the native chooser when its additional options are needed.

Custom pickers, older tree-style folder browsers, and other callers that bypass the registered dialog keep their own interfaces. **Exit Fylr** pauses the direct service until the next launch.

## Local indexed search

![Fylr searches a sample file index by name and by file extension](docs/media/current-search.gif)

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

The themed Control Panel supports Category, Large icons, Small icons, and Details views where applicable. Search for an applet and right-click its entry to change its icon. The Network page separates locally hosted SMB shares from temporary Fylr sharing links and offers quick actions to open a share, copy its path, or see its folder properties.

![Fylr Control Panel in Large icons view](docs/media/current-control-panel.webp)

![Fylr Network showing three sample SMB shares and the separate Fylr sharing links section](docs/media/current-network.webp)

### Folder and desktop integration

The **Windows replacement** switch in **Settings → Integrations** controls supported Windows folder launch points, This PC, the Control Panel and File Explorer Start shortcuts, **Win+E**, **Ctrl+Alt+E**, Recycle Bin, Network Connections, file dialogs, and Task Manager together. **Win+E** opens Fylr’s selected start page while the installed app is running. Windows can request administrator approval for Task Manager.

**Open Fylr in Windows Default apps** opens Fylr’s ZIP and Windows library file associations in Settings. The separate File Explorer entry in Windows Default apps lists its Burn, Erase and Zip command handlers. Use Fylr’s **Windows replacement** switch to route folder browsing.

The menu at the top of the sidebar switches between **Full**, **Icons only**, and **Hidden**. When the sidebar is hidden, use **Show navigation panel** next to Back to restore it. The **Windows** group at the bottom expands to reveal Windows tools and network sharing.

The desktop **Recycle Bin** can keep its native Windows icon and shell context menu—including **Empty Recycle Bin**—while its Open action launches Fylr’s Recycle Bin interface. The sidebar also provides Printers, Windows Network and Windows Libraries. ZIP and Windows library associations can be managed through the available Windows defaults settings.

Supported **Network Connections** shell Open actions can be routed to Fylr, with a **View network connections (Fylr)** Start shortcut. Its adapter page defaults to **All connections**, including disabled, disconnected and virtual connections, while hiding driver/filter duplicates. Choose Connected, Disconnected or Connected physical adapters to narrow the list; the choice is remembered. The integration is reversible in Settings. Direct `control.exe` / `ncpa.cpl` launches remain Windows dialogs.

Windows items that Fylr opens keep their native icon with a small Fylr badge in the corner. These include ZIP archives, Windows libraries, the desktop Recycle Bin (empty and full), Network Connections and its Start shortcut, and the redirected Control Panel and File Explorer Start shortcuts. Turning the switch off restores the original icons for redirected Windows items. Change ZIP and library associations from **Windows defaults for ZIP and library files**.

### Task Manager

Open **Task Manager** from the Fylr sidebar, or use **Ctrl+Shift+Esc** while Windows replacement is enabled. Task Manager opens in its own window. It has top tabs, live CPU, memory, disk, network and GPU cards, and a side inspector for the PC or selected processes.

![The packaged Fylr Task Manager showing Processes, Details, and Connections with fictional data](docs/media/current-task-manager.gif)

[Open the full-resolution Processes screenshot](docs/media/current-task-manager-processes.webp)

The built-in manager offers **Apps**, **Process tree**, and **List** views, multiple process selection, priority and efficiency controls, and a **Find window** tool. **Resource history** records resource use while Task Manager is open and lets you select a time to inspect the busiest apps. **Connections** lists local TCP and UDP endpoints. Drop a file or folder into Task Manager to check **File locks**. **Startup apps** includes scheduled tasks triggered at boot or sign-in.

Fylr implements its Task Manager in C# and WPF using Windows APIs. Its process views and tools take inspiration from Argus, a separate app built with Rust and GPUI. Fylr uses Rust for its launcher, file index scanner, and Windows file-dialog bridge. [Argus project](https://github.com/Ray-lea/Argus)

Drag a column divider in **Processes** or **Details** to resize a column. **Processes** shows separate **Download**, **Upload**, and **TCP** columns. Task Manager starts monitoring automatically and asks for approval if Windows requires it. Use **Enable network rates** to try again after declining the prompt.

Use **App limits** for Fylr’s CPU and memory caps, download limiter, and per-app network controls. You can also open Task Manager directly with `Fylr.exe --fylr-taskmgr`.

From **Performance → Mini monitor**, open a floating window with live CPU, memory, GPU, disk and network graphs. It stays visible while Task Manager is minimized and shares Task Manager’s update and pause settings.

In **Task Manager → Settings**, you can allow local MCP clients to read Fylr’s Task Manager data. **Copy MCP configuration** sets up a client to run `Fylr.exe --mcp` over standard input and output. Access starts off and exposes read-only resource, process, service, startup and history tools when enabled.

### Programs and Features

Search and sort the installed-program list by the available metadata, such as publisher, date, size and version. **Right-click a program** for **Uninstall, Change, or Repair**. Only actions registered by that program are enabled. Uninstall first opens a **confirmation popup**, then launches the program’s uninstaller if you approve. Install from file and Refresh remain available above the list. Related pages provide Installed updates and Windows Features.

### Integrated management pages

| Area | Included controls and information |
| --- | --- |
| Control Panel navigation | Category, Large icons, Small icons and Details, with searchable applets and custom icons |
| Device Manager | Hardware tree, device status and properties, driver information and supported management actions |
| BitLocker | Drive encryption/protection information and supported management operations |
| Networking | Network and Sharing Center, adapter connections, advanced sharing and media streaming pages |
| Mouse | Buttons, Pointers, Pointer Options, Wheel and Hardware, including cursor schemes |
| Other settings | Keyboard, Sound, Power Options, Folder Options, Firewall, Internet Options and additional applet pages |

Some pages offer **Open additional controls in Windows** for controls outside Fylr’s interface. Features and permissions depend on the Windows edition, hardware, installed components and policy; Windows may request administrator approval for management changes.

## Make Fylr your own

### Coordinated whole-app presets

Choose **Settings → Appearance → Whole-app design**. Presets coordinate sidebar icons, text, buttons, highlights, menus, window controls, folder materials and drive lighting across Fylr-owned windows, including its picker and Windows-management pages.

Choose **Fylr default** to restore the appearance that ships with Fylr. **Restore previous appearance** brings back the design you were using before applying the default.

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

Enable **Settings → Appearance → Whole-app design → Follow Windows appearance** to use Windows light or dark mode, accent color, system text font, and shell artwork for files, folders, and drives. Turn it off to return to your selected Fylr design.

### Window materials

Choose a smooth **Carbon Satin** finish, or the translucent **Midnight Glass**, **Ocean Glass**, and **Copper Glass** variants. Existing choices include **Graphite, Solid, Translucent, Frosted, Blur, Glass, Mica, Mica Alt, and Acrylic**, with available light/dark variants.

Transparency depends on Windows transparency settings and compositor support. The app uses a surface fallback when a system backdrop is unavailable.

### Artwork, media and typography

- Pick folder/file artwork such as Edge Light, Corner Light, Prism Light, Frostline, Signal, Afterglow, Rose Arc, Tidal Arc, Violet Echo, Solar Echo, Polar Flare or Jade Flare, alongside the newer preset materials.
- Choose among eleven drive-meter styles, including segmented Pulse, inset Afterglow, Twin Rail and the rounded Halo. Each style retains an accurate horizontal capacity bar.
- Use a custom icon for one item or a file type, reset an override, or choose Windows fallback icons. Generic file artwork includes its extension.
- Set a background image or looping video and a separate Home banner. Adjust fit, opacity, dimming, blur, banner height and inactive-media behavior.
- Select an installed font or import a TrueType/OpenType font; adjust text size and color.
- Configure animated highlights, vivid file effects and tooltip delay.
- Under **Feedback → Interface sounds**, choose Soft, Glass, Digital, Warm, Wood or Arcade. Set a master volume, then enable/mute each available event independently and give it a separate sound set and relative volume. Preview buttons let you compare the choices. Events include hover, click, open, selection, navigation, tabs, copy, paste, trash, permanent delete, questions, cancellation, completion, errors, resizing, update notifications and splitting panes.

## Preferences, backups and updates

![Fylr Settings showing Appearance, Feedback, and Updates & backup](docs/media/current-settings.gif)

### Keep and restore your setup

Export a **`.fylrbackup`** under **Settings → Updates & backup → Settings backup**. It can include preferences, favourites, workspaces, tags, layouts, search exclusions, and Fylr-owned custom icons and fonts. External folder and media paths remain references.

Import takes effect after closing and reopening Fylr. **Restore previous preferences** returns to the pre-import setup.

Fresh installs use Acrylic dark, Corner Light artwork, Lightpipe drive bars, and Janna LT at 105% when that font is installed. Home, This PC, ordinary folders, and folder pickers start in Medium icons. Save dialogs start in List, and Control Panel opens in Large icons. The full sidebar starts with Windows tools expanded, and you can open the right preview pane as needed.

### Update behavior

Use **Main menu → Updates** for release notes and manual updates. If automatic installation is enabled, Fylr downloads, verifies, installs and restarts when an update arrives while it is running. Active file operations and dialogs can defer restarting.

Fylr verifies the signed release manifest and the installer’s SHA-256 before launching it. Notification and automatic-install preferences are available in Settings. The [release history](https://github.com/4ls4mi/Fylr/releases) also provides installers for individual versions.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+K / Ctrl+F / Ctrl+E / F3 | Focus search |
| Ctrl+L / Alt+D | Edit the address field |
| F4 | Open the address history |
| Ctrl+T / Ctrl+W | Open / close a tab |
| Ctrl+Tab / Ctrl+Shift+Tab / Ctrl+1 to 9 | Next tab, previous tab, or go to a numbered tab |
| Ctrl+N | New browser window |
| Alt+Left / Alt+Right / Alt+Up | Back / forward / parent folder |
| Mouse Back / Forward buttons | Previous / next folder |
| Backspace | Back |
| Ctrl+A | Select all files in the active file listing |
| Ctrl+C / Ctrl+X / Ctrl+V | Copy / cut / paste (Ctrl+Insert and Shift+Insert also work) |
| Ctrl+Z / Ctrl+Y | Undo / redo the last copy, move, rename, new item or delete to the Recycle Bin |
| Ctrl+Shift+C | Copy the selection's full paths |
| Ctrl+Shift+N | New folder |
| F2 | Rename the selected item; with several selected, open Batch rename |
| Alt+Enter | Open Fylr Properties for the selected item |
| Ctrl+Shift+1 to 8 | Extra large, Large, Medium, Small, List, Details, Tiles and Content views |
| Ctrl+Num + | Fit all Details columns to their contents |
| Ctrl+Shift+E | Reveal the current folder in the navigation tree |
| Ctrl+mouse wheel | Step through the view sizes |
| F5 / Ctrl+R | Refresh |
| F6 / Shift+F6 | Cycle forward or backward through the browser regions |
| F11 | Enter or exit full screen |
| Home / End | Move to the first or last item, including across loaded pages |
| Alt+P / Alt+Shift+P | Toggle the preview or details pane |
| Shift+F10 / Menu key | Open the context menu for the focused item |
| Space | Quick View for one selected item |
| Delete / Ctrl+D / Shift+Delete | Recycle / recycle / permanently delete the selection |
| Type a name or repeat its first character | Select a matching prefix or cycle through items with the same initial |
| Ctrl+Alt+E | Open Fylr to This PC when the Windows shortcut is enabled |

### Copying, moving and undo

Copy, Move and Delete run in Fylr's own transfer window, which shows progress, speed, time left and the current file, with **Pause** and **Cancel**. Quick jobs finish before the window opens. When a file with the same name is already in the destination, Fylr asks **Replace**, **Skip** or **Keep both**, with a "Do this for all conflicts" option; a folder with the same name is merged. Problems such as a locked file offer **Try again**, **Skip** or **Cancel** instead of failing silently. Pasting into the folder an item came from makes **name - Copy**, as Explorer does. Dragging moves within a drive and copies to another drive; hold **Ctrl** to copy or **Shift** to move. Drag files onto **Recycle Bin** in the left panel to recycle them, or hold them over a tab to open it, then drop them in its folder.

When a copy, paste or rename finishes, the new items are selected and scrolled into view. **Ctrl+Z** and **Ctrl+Y** undo and redo the last action in any Fylr window. Undoing a copy sends the copies to the Recycle Bin, and undoing a delete restores the items. A copy that replaced an existing file cannot restore the original, so it is not added to the undo list. Permanent deletion cannot be undone. **Open file location** in the item menu of Search, Recent, Favourites and Tags results opens the real folder with the item selected, and launching Fylr with `/select,<path>` or `--select <path>` does the same.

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
| [tests/MediaNetworkSmoke/](tests/MediaNetworkSmoke/README.md) | Adapter filtering, shell aliases, panel modes, player discovery and muted inline playback checks |
| [tests/SplitWorkspaceSmoke/](tests/SplitWorkspaceSmoke/README.md) | Split layouts, independent pane navigation and saved picker views |
| [tests/FileDialogBridgeSmoke/](tests/FileDialogBridgeSmoke/README.md) | Native Windows-dialog and optional Edge integration checks |
| [docs/media/](docs/media/README.md) | Screenshots, GIF walkthroughs and capture notes |

The official workflow builds the installer, runs its required checks, and publishes GitHub releases plus the signed update feed when publishing is requested. Native UI checks require an interactive Windows desktop; compilation alone does not establish picker compatibility. See the [picker test guide](tests/FileDialogBridgeSmoke/README.md) for details.

## Support and feedback

Found a problem? [Open an issue](https://github.com/4ls4mi/Fylr/issues) with the Fylr version, Windows version, steps to reproduce it and a screenshot when useful. For picker issues, include the calling application and whether it was an Open or Save request. Remove private file names and paths before posting.

Use the heart icon next to Minimize or **Settings → Updates & backup → Support Fylr** to help fund development. [Donate on Patreon](https://www.patreon.com/c/Alsamii)
