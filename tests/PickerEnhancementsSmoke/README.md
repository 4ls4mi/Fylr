# Picker and settings smoke checks

Run on Windows with `dotnet run --project tests/PickerEnhancementsSmoke -c Release`.

The test uses real offscreen WPF controls and the visual-test preferences guard. It checks readable dropdown labels, lazy navigation-tree expansion, and PC-wide picker search with a controlled in-memory index. Cases include files outside the starting folder, duplicate names, caller file-type restrictions applied before result limits, clearing search, and accepting an indexed file with its exact full path. It does not change saved user preferences or open a selected file.
