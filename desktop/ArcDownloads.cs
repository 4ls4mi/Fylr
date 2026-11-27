using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using FylrBrowserBridge;

namespace Fylr;

sealed partial class FylrWindow
{
    StackPanel ArcDownloadOptions()
    {
        var options = new StackPanel();
        bool available = InstalledForUpdates && !visualTest && File.Exists(Path.Combine(ArcDownloadBridge.ExtensionDirectory, "manifest.json"));
        bool registered = available && ArcDownloadBridge.HasRegistration();
        var statusText = Text(available ? (registered ? "Windows companion registered." : "Windows companion is off.") :
            "Install Fylr to set up Arc downloads.", 12, Muted);
        statusText.TextWrapping = TextWrapping.Wrap;
        statusText.Margin = new Thickness(0, 0, 0, 7);
        options.Children.Add(statusText);

        var actions = new WrapPanel();
        var setup = Capsule("\uE896", "Set up Arc downloads", () => { });
        AutomationProperties.SetName(setup, "Set up Arc downloads");
        setup.IsEnabled = available;
        var copy = Capsule("\uE8C8", "Copy extension folder", () => CopyText(ArcDownloadBridge.ExtensionDirectory));
        AutomationProperties.SetName(copy, "Copy extension folder");
        copy.IsEnabled = available;
        var disable = Capsule("\uE711", "Disable companion", () => { });
        AutomationProperties.SetName(disable, "Disable Arc downloads");
        disable.Visibility = registered ? Visibility.Visible : Visibility.Collapsed;
        actions.Children.Add(setup);
        actions.Children.Add(copy);
        actions.Children.Add(disable);
        options.Children.Add(actions);

        var instructions = Text("In Arc, press Ctrl+T and open Manage Extensions. Enable Developer mode, choose Load unpacked, and paste the extension folder into the folder picker. In Arc’s download settings, turn off Ask where to save each file before downloading.", 12, Muted);
        instructions.TextWrapping = TextWrapping.Wrap;
        instructions.Margin = new Thickness(0, 4, 0, 0);
        options.Children.Add(instructions);

        var migration = Text("If you loaded Fylr from the standalone ZIP, finish pending downloads and remove that copy in Arc before loading the bundled extension.", 12, Muted);
        migration.TextWrapping = TextWrapping.Wrap;
        migration.Margin = new Thickness(0, 5, 0, 0);
        options.Children.Add(migration);

        setup.Click += async (_, _) =>
        {
            setup.IsEnabled = disable.IsEnabled = false;
            statusText.Text = "Registering the Windows companion…";
            try
            {
                await Task.Run(() => ArcDownloadBridge.Register(onlyIfRegistered: false));
                bool copied = CopyArcExtensionDirectory();
                bool launched = ArcDownloadBridge.TryOpenArcExtensions();
                string clipboardStatus = copied ? " Extension folder copied." : " Use Copy extension folder when the clipboard is available.";
                statusText.Text = "Windows companion registered." + clipboardStatus + (launched ? " Finish in Arc." : " Open Arc to finish setup.");
            }
            catch (Exception error) when (ArcDownloadBridge.IsSetupError(error))
            {
                statusText.Text = "Could not set up Arc downloads. " + error.Message;
            }
            finally
            {
                disable.Visibility = ArcDownloadBridge.HasRegistration() ? Visibility.Visible : Visibility.Collapsed;
                setup.IsEnabled = disable.IsEnabled = true;
            }
        };
        disable.Click += async (_, _) =>
        {
            setup.IsEnabled = disable.IsEnabled = false;
            try
            {
                await Task.Run(BridgeRegistration.Unregister);
                statusText.Text = "Windows companion disabled. Remove the extension in Arc to finish.";
            }
            catch (Exception error) when (ArcDownloadBridge.IsSetupError(error))
            {
                statusText.Text = "Could not disable the Windows companion. " + error.Message;
            }
            finally
            {
                disable.Visibility = ArcDownloadBridge.HasRegistration() ? Visibility.Visible : Visibility.Collapsed;
                setup.IsEnabled = disable.IsEnabled = true;
            }
        };
        return options;
    }

    static bool CopyArcExtensionDirectory()
    {
        try { Clipboard.SetText(ArcDownloadBridge.ExtensionDirectory); return true; }
        catch (Exception error) when (error is ExternalException or UnauthorizedAccessException) { return false; }
    }

    void RefreshArcBridge()
    {
        if (!InstalledForUpdates) return;
        _ = Task.Run(() =>
        {
            try { ArcDownloadBridge.Register(onlyIfRegistered: true); }
            catch (Exception error) when (ArcDownloadBridge.IsSetupError(error)) { }
        });
    }
}

internal static class ArcDownloadBridge
{
    const string HostExecutable = "Fylr.DownloadHost.exe";
    const string ConfigName = "fylr-host-config.json";
    const string ArcPackageFamily = "TheBrowserCompany.Arc_ttt1ap7aakyb4";
    static readonly string[] HostFiles = [HostExecutable, "Fylr.DownloadHost.dll", "Fylr.DownloadHost.deps.json", "Fylr.DownloadHost.runtimeconfig.json"];
    static readonly string Bundle = Path.Combine(AppContext.BaseDirectory, "browser");

    internal static string ExtensionDirectory => Path.Combine(Bundle, "extension");

    internal static bool IsSetupError(Exception error) => error is IOException or UnauthorizedAccessException or SecurityException
        or InvalidDataException or FormatException or InvalidOperationException or JsonException or ArgumentException;

    internal static bool HasRegistration()
    {
        try { return BridgeRegistration.HasRegistration(); }
        catch (Exception error) when (IsSetupError(error)) { return false; }
    }

    internal static void Register(bool onlyIfRegistered)
    {
        BridgeRegistration.Configure(() =>
        {
            ValidateExtension(ExtensionDirectory);
            return PrepareHost(Path.Combine(Bundle, "host"), BridgeRegistration.HostRoot,
                Path.Combine(AppContext.BaseDirectory, "Fylr.exe"));
        }, onlyIfRegistered);
    }

    internal static void ValidateExtension(string extensionDirectory)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(extensionDirectory, "manifest.json")));
        if (!manifest.RootElement.TryGetProperty("key", out var keyProperty) || keyProperty.GetString() is not { } key)
            throw new InvalidDataException("The bundled Arc extension has no signing identity.");

        var digest = SHA256.HashData(Convert.FromBase64String(key));
        var id = string.Create(32, digest, (characters, hash) =>
        {
            for (int index = 0; index < characters.Length; index += 2)
            {
                var value = hash[index / 2];
                characters[index] = (char)('a' + (value >> 4));
                characters[index + 1] = (char)('a' + (value & 15));
            }
        });
        if (!string.Equals($"chrome-extension://{id}/", BridgeRegistration.ExtensionOrigin, StringComparison.Ordinal))
            throw new InvalidDataException("The bundled Arc extension has an unexpected ID.");
    }

    internal static string PrepareHost(string source, string root, string fylrExe)
    {
        if (!Path.IsPathFullyQualified(fylrExe) || !File.Exists(fylrExe))
            throw new FileNotFoundException("The installed Fylr executable could not be found.");

        var files = HostFiles.Select(name => (Name: name, Bytes: File.ReadAllBytes(Path.Combine(source, name)))).ToList();
        files.Add((ConfigName, JsonSerializer.SerializeToUtf8Bytes(new { fylrExe })));
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(files.SelectMany(file => SHA256.HashData(file.Bytes)).ToArray()));
        var target = Path.Combine(root, fingerprint);
        Directory.CreateDirectory(target);
        foreach (var file in files) WriteNewOrVerify(Path.Combine(target, file.Name), file.Bytes);

        var manifest = Path.Combine(target, BridgeRegistration.ManifestName);
        WriteNewOrVerify(manifest, JsonSerializer.SerializeToUtf8Bytes(new
        {
            name = BridgeRegistration.HostName,
            description = "Fylr browser bridge",
            path = Path.Combine(target, HostExecutable),
            type = "stdio",
            allowed_origins = new[] { BridgeRegistration.ExtensionOrigin }
        }));
        return manifest;
    }

    static void WriteNewOrVerify(string path, byte[] contents)
    {
        if (File.Exists(path))
        {
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(contents))
                throw new IOException("An existing Fylr browser bridge file differs from the installed bundle.");
            return;
        }

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }

    internal static bool TryOpenArcExtensions()
    {
        var aliases = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps");
        foreach (var alias in new[] { Path.Combine(aliases, ArcPackageFamily, "Arc.exe"), Path.Combine(aliases, "Arc.exe") })
        {
            if (!File.Exists(alias)) continue;
            try
            {
                var start = new ProcessStartInfo(alias) { UseShellExecute = false };
                start.ArgumentList.Add("arc://extensions/");
                using var process = Process.Start(start);
                if (process != null) return true;
            }
            catch (Exception error) when (error is Win32Exception || IsSetupError(error)) { }
        }
        return false;
    }
}
