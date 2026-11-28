using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

internal enum InstallerText
{
    Language,
    Install,
    DesktopShortcut,
    StartShortcut,
    TaskbarHelp,
    OpenAfterSetup,
    Finish,
    Cancel,
    Uninstall,
    DeleteData,
    PinInstructions,
    Installed,
    Uninstalled,
    DesktopRuntime,
    OperationFailed,
    DefaultFileManager,
    StartAtSignIn,
    StartControlPanel,
    StartFileExplorer,
    BrowserHotkey,
    IntegrationUnavailable,
    IntegrationIncomplete,
    StartHiddenAfterSetupHelp,
    InitialPreferences
}

internal sealed class InstallerLanguage
{
    internal static readonly InstallerLanguage[] All = ReadCatalog();
    internal readonly string Culture;
    internal readonly bool IsRightToLeft;
    readonly string nativeName;
    readonly string[] text;

    InstallerLanguage(string[] fields)
    {
        Culture = fields[0];
        nativeName = fields[1];
        IsRightToLeft = fields[2] == "rtl";
        text = fields.Skip(3).ToArray();
    }

    internal string this[InstallerText key]
    {
        get { return (int)key < text.Length ? text[(int)key] : All[0].text[(int)key]; }
    }
    internal MessageBoxOptions DialogDirection
    {
        get { return IsRightToLeft ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : 0; }
    }

    public override string ToString() { return nativeName; }

    internal static InstallerLanguage BestMatch(params string[] names)
    {
        foreach (var name in names)
        {
            if (string.IsNullOrEmpty(name)) continue;
            try
            {
                for (var culture = CultureInfo.GetCultureInfo(name); culture.Name != ""; culture = culture.Parent)
                {
                    string locale = culture.Name;
                    if (locale == "zh-Hans") locale = "zh-CN";
                    if (locale == "zh-Hant") locale = "zh-TW";
                    var match = All.FirstOrDefault(language => locale.Equals(language.Culture, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match;
                    var related = All.Where(language => language.Culture.StartsWith(culture.Name + "-", StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (related.Length == 1 || culture.IsNeutralCulture && related.Length > 0) return related[0];
                }
            }
            catch (CultureNotFoundException) { }
        }
        return All[0];
    }

    static InstallerLanguage[] ReadCatalog()
    {
        var result = new List<InstallerLanguage>();
        var cultures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int columns = Enum.GetValues(typeof(InstallerText)).Length + 3;
        int existingColumns = (int)InstallerText.DefaultFileManager + 4;
        using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("installer-languages.psv"))
        using (var reader = new StreamReader(resource, new UTF8Encoding(false, true)))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                var fields = line.Split('|');
                if ((fields.Length != columns && (fields.Length != existingColumns || fields[0] == "en-US")) ||
                    fields.Any(string.IsNullOrWhiteSpace) || !cultures.Add(fields[0]) ||
                    (fields[2] != "ltr" && fields[2] != "rtl")) throw new FormatException("Invalid Fylr installer locale: " + fields[0]);
                result.Add(new InstallerLanguage(fields));
            }
        }
        if (result.Count != 86 || result[0].Culture != "en-US") throw new FormatException("Expected 86 Fylr installer locales including English.");
        return result.ToArray();
    }
}
