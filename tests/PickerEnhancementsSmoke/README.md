# Picker and settings smoke checks

Run on Windows with `dotnet run --project tests/PickerEnhancementsSmoke -c Release`.

The test uses real offscreen WPF controls and the visual-test preferences guard. It checks readable selected/dropdown labels, lazy expansion and collapse of This PC and nested folders, and live picker search against a disposable sample directory with more entries than the first page. It does not change saved user preferences or open a selected file.
