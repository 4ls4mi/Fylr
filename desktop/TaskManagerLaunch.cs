using System;
using System.Collections.Generic;

namespace Fylr;

sealed partial class FylrWindow
{
    const string FylrTaskManager = "Fylr.TaskManager";
    static readonly string TaskManagerLocation = AppletLocation(FylrTaskManager);
    bool standaloneTaskManager;
    // While Task Manager shows "Fewer details", its small window size is not remembered as the Task Manager's layout.
    bool taskManagerCompactWindow;
    const double TaskManagerDefaultWidth = 1000, TaskManagerDefaultHeight = 640;

    // Task Manager opens at a compact default size: always the first time (this also replaces the big size older
    // versions remembered), and whenever no size of its own is saved. Later resizes are remembered as usual.
    bool UseTaskManagerDefaultSize(WindowLayoutSnapshot? saved)
    {
        if (!IsTaskManagerLocation(windowLayoutTarget) || (saved != null && prefs.TaskManagerDefaultSizeApplied)) return false;
        prefs.TaskManagerDefaultSizeApplied = true;
        Width = TaskManagerDefaultWidth;
        Height = TaskManagerDefaultHeight;
        WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen;
        return true;
    }

    static bool IsTaskManagerLocation(string? location) => string.Equals(location, TaskManagerLocation, StringComparison.OrdinalIgnoreCase);

    void OpenTaskManager()
    {
        if (!standaloneTaskManager) OpenBrowserWindow(TaskManagerLocation);
    }

    // Preserve the selected file tab when migrating sessions that saved a Task Manager tab.
    static (List<string> Locations, int Active) BrowserTabsForRestore(IReadOnlyList<string> saved, int active)
    {
        var locations = new List<string>(saved.Count);
        var index = 0;
        for (var i = 0; i < saved.Count; i++)
        {
            var location = saved[i];
            if (IsTaskManagerLocation(location) || !IsFolderOrPage(location)) continue;
            if (i <= active) index = locations.Count;
            locations.Add(location);
        }
        return (locations, index);
    }
}
