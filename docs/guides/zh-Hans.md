# Fylr 快速入门

[所有语言](README.md) · [Fylr 0.3.79](https://github.com/4ls4mi/Fylr/releases/tag/v0.3.79) · [GitHub 项目](https://github.com/4ls4mi/Fylr)

## 安装和更新

在 Windows x64 上下载并运行 `Fylr-0.3.79-x64-setup.exe`。如果电脑上没有 .NET 10 Desktop Runtime，安装程序会自动安装；请在 Windows 提示中选择允许。从“开始”菜单启动 Fylr，或在安装结束时选择 **Open Fylr**。在应用内打开 **Main menu → Updates → Check for updates**。你可以在此下载并安装更新，也可以启用自动更新。

## 浏览和自定义

- Fylr 默认打开 **This PC**（此电脑）。点击 **Devices and drives** 可折叠或展开驱动器列表。**Home** 提供 **Quick access**、**Favourites & shared** 和最近活动。想在启动时打开 Home，请在 **Settings → Navigation → Tabs and workspaces** 中找到 **Open Fylr to**。
- 侧栏菜单提供 **Full**、**Icons only** 和 **Hidden** 三种模式。在 Full 模式下，拖动分隔线可调整宽度。隐藏后，点击后退按钮旁的 **Show navigation panel** 可恢复侧栏。展开侧栏底部的 **Windows** 分组可查看系统工具。
- 点击地址栏中的任一路径段即可跳转到对应位置。段旁的小箭头会显示该位置下的直接子文件夹和压缩包。点击地址栏空白处可查看最近访问的路径，按 **Ctrl+L** 可编辑路径。通过 **View** 更改图标大小，或切换到 **List**、**Details**、**Tiles** 和 **Content**。
- 按 **Ctrl+T** 新建标签页，按 **Ctrl+K** 搜索，按 **Alt+↑** 返回上一级文件夹，按 **Ctrl+A** 全选。按住 Ctrl 点击可添加或取消单个选项，按住 Shift 点击可选择一段范围。也可以从空白处拖动鼠标框选。

要恢复初始外观，请在 **Settings → Appearance → Whole-app design** 中选择 **Fylr default**。

## 隐藏或保护项目

- 右键点击项目并选择 **Hide**。通过 **View → Show → Hidden items** 可查看普通隐藏项目，它们会以半透明样式显示。右键选择 **Unhide** 可清除隐藏属性。隐藏后仍可读取内容。
- 选择 **Lock with password…**，可在当前路径加密文件或文件夹。通过 Fylr 打开时，输入密码即可恢复该项目。使用完毕后请重新加锁。**Protect copy with password…** 会另建一个加密的 `.fylrlock` 文件，原件仍然可读。
- 对可执行文件或受支持的快捷方式使用 **Require password to launch in Fylr…**，可让 Fylr 在启动应用时先要求输入密码。直接通过 Windows 启动应用时可以绕过这一提示。

## 属性、回收站和控制面板

选中项目后按 **Alt+Enter**，或右键选择 **Properties**。根据项目类型，可看到 **Details**、**Security**、**Sharing** 和 **Shortcut** 等选项卡。在 **Recycle Bin** 中，通过 **View** 更改布局或选择 **Item icons**。支持框选、Ctrl 或 Shift 多选，以及 **Ctrl+A** 全选。使用 **Delete permanently…** 或 **Empty Recycle Bin** 时，Fylr 会要求确认。通过侧栏的 **Windows** 分组打开 **Control Panel**。受支持的工具使用 Fylr 的主题，其余小程序可以在 Windows 中打开。

## Windows 集成和文件选择器

在 **Settings → Integrations → Windows replacement** 中打开 **Use Fylr for Windows replacements**。受支持的文件夹和驱动器入口、**Win+E** 和任务管理器会转到 Fylr。Windows 可能要求管理员批准。关闭此选项可还原这些入口。如果设置未完成，请开启开关重试，或选择 **Turn off and restore Windows**。**Open Fylr in Windows Default apps** 用于设置 ZIP 和 Windows 库文件的关联。

保持 Fylr 运行，才能接管兼容的打开、保存和选择文件夹对话框。启用集成前已经加载选择器的应用需要重新打开。文件选择器打开时，仍可继续在 Fylr 中浏览。选择器有独立的可调侧栏和视图设置。**Search this PC** 可搜索已建立索引的驱动器。选择 **Use Windows picker** 会将请求交回 Windows 自带的选择器。自定义或旧版对话框可能继续使用自己的界面。

## 任务管理器和应用限制

从侧栏打开 **Task Manager**，或在集成开启时按 **Ctrl+Shift+Esc**。在 **Processes** 中拖动列分隔线即可调整列宽。**Download** 和 **Upload** 分别显示下载与上传速度，**TCP** 显示连接数。支持测速时会自动开始测量。如果 Windows 请求授权后仍未显示速率，可以点击 **Enable network rates** 重试。在 **App limits** 中可查看或移除限制。右键点击进程可应用可用的 CPU、内存和网络限制。
