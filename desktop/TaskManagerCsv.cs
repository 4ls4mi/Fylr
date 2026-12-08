using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Fylr;

internal static class TaskManagerCsv
{
    internal static string Serialize(IEnumerable<string> headers, IEnumerable<string[]> rows, int columns)
    {
        var csv = new StringBuilder();
        Write(headers);
        foreach (var row in rows)
            Write(Enumerable.Range(0, columns).Select(index => index < row.Length ? row[index] : ""));
        return csv.ToString();

        void Write(IEnumerable<string> cells) => csv.AppendJoin(',', cells.Select(Cell)).Append("\r\n");
    }

    static string Cell(string text)
    {
        var trimmed = text.AsSpan().TrimStart();
        // A process or startup command is data even when a spreadsheet recognizes its prefix as a formula.
        if (!trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@') text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        TmTable? ExportableTable() => tab switch
        {
            "Processes" => processTable,
            "Details" => detailsTable,
            "Connections" => connectionsTable,
            "Services" => servicesTable,
            "Startup" => startupTable,
            _ => null
        };

        async Task ExportTaskTable()
        {
            if (ExportableTable() is not { } table) return;
            var payload = table.ExportCsv();
            var name = $"Fylr-{tab}-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.csv";
            var path = w.ChoosePickerPath("Export Task Manager list", null, [("CSV files", [".csv"])], name);
            if (path == null) return;
            try
            {
                await File.WriteAllTextAsync(path, payload, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                w.Notify("Task Manager list exported.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { w.Notify("Windows could not save the Task Manager list. " + error.Message); }
        }
    }
}
