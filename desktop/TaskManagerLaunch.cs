using System;
using System.Collections.Generic;

namespace Fylr;

sealed partial class FylrWindow
{
    const string FylrTaskManager = "Fylr.TaskManager";
    static readonly string TaskManagerLocation = AppletLocation(FylrTaskManager);
    bool standaloneTaskManager;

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
