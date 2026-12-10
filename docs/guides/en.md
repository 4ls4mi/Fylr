# Get started with Fylr

[All languages](README.md) · [Fylr 0.3.79](https://github.com/4ls4mi/Fylr/releases/tag/v0.3.79) · [Fylr on GitHub](https://github.com/4ls4mi/Fylr)

## Install and update

Download and run `Fylr-0.3.79-x64-setup.exe` on Windows x64. If the PC has no .NET 10 Desktop Runtime, Setup installs it by itself; approve the Windows prompt. Launch Fylr from Start or select **Open Fylr** at the end of Setup. In Fylr, open **Main menu → Updates → Check for updates**. You can download and install updates there or enable automatic updates.

## Browse and customize

- **This PC** opens first by default. Click **Devices and drives** to collapse or expand the drives. **Home** gives you **Quick access**, **Favourites & shared**, and recent activity. To start on Home, find **Open Fylr to** under **Settings → Navigation → Tabs and workspaces**.
- The sidebar menu offers **Full**, **Icons only**, and **Hidden**. Drag the divider in Full mode to resize it. If you hide it, **Show navigation panel** beside Back brings it back. Expand **Windows** at the bottom for system tools.
- Click a breadcrumb to go to that location. Its chevron lists folders and archives directly inside it. Click an empty part of the address field for recent paths, or press **Ctrl+L** to edit a path. Use **View** to switch between icon sizes, **List**, **Details**, **Tiles**, and **Content**.
- Use **Ctrl+T** for a new tab, **Ctrl+K** for search, **Alt+↑** for the parent folder, and **Ctrl+A** to select all. **Ctrl+click** toggles individual items, **Shift+click** selects a range, and dragging from empty space selects a rectangle.

To restore the original look, choose **Fylr default** under **Settings → Appearance → Whole-app design**.

## Hide or protect items

- Right-click an item and select **Hide**. **View → Show → Hidden items** reveals ordinary hidden items in a muted style. Right-click and select **Unhide** to clear the Hidden attribute. Hiding leaves the contents readable.
- Choose **Lock with password…** to encrypt a file or folder at its existing path. Opening it in Fylr prompts for the password and restores it. Lock it again after use. **Protect copy with password…** instead creates a separate encrypted `.fylrlock` file and leaves the original readable.
- On an executable or supported shortcut, **Require password to launch in Fylr…** prompts before Fylr launches the app. A direct launch from Windows can bypass this prompt.

## Properties, Recycle Bin, and Control Panel

Select an item and press **Alt+Enter** or right-click and choose **Properties**. Tabs such as **Details**, **Security**, **Sharing**, and **Shortcut** appear when applicable. In **Recycle Bin**, use **View** to change the layout or choose **Item icons**. Select items by dragging, using Ctrl or Shift, or pressing **Ctrl+A**. **Delete permanently…** and **Empty Recycle Bin** both ask for confirmation. Open **Control Panel** from the sidebar’s **Windows** group. Its themed pages cover supported tools, and other applets can open in Windows.

## Windows replacement and file picker

In **Settings → Integrations → Windows replacement**, turn on **Use Fylr for Windows replacements**. This redirects supported folder and drive entry points, **Win+E**, and Task Manager. Windows may ask for administrator approval. Turn the switch off to restore those entry points. If setup is incomplete, turn it on to retry or choose **Turn off and restore Windows**. **Open Fylr in Windows Default apps** is for ZIP and Windows library associations.

Keep Fylr running for compatible Open, Save, and folder dialogs. Reopen apps that had a picker loaded before you enabled replacement. You can keep browsing Fylr while the picker is open. The picker has its own resizable sidebar and view preferences, and **Search this PC** searches indexed drives. **Use Windows picker** hands the request back to Windows. Custom or legacy dialogs can keep their own interface.

## Task Manager and app limits

Open **Task Manager** from the sidebar, or press **Ctrl+Shift+Esc** with replacement enabled. In **Processes**, drag the dividers to resize columns and read **Download** and **Upload** separately from the **TCP** connection count. Rates start automatically when supported. If the numbers are unavailable after a Windows approval prompt, use **Enable network rates** to retry. Open **App limits** to review or remove limits, and right-click a process to apply available CPU, memory, and network limits.
