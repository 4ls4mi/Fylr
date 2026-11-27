using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fylr;

sealed record FylrRelease(string Version, Uri Download, byte[] Sha256, long Size, string Notes);

sealed class UpdateChannel(Uri origin, string publicKey)
{
    const int ManifestLimit = 64 * 1024;
    const long InstallerLimit = 256L * 1024 * 1024;
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public static readonly Version CurrentVersion = typeof(UpdateChannel).Assembly.GetName().Version ?? new(0, 0, 0);

    public static UpdateChannel? Open()
    {
        using var resource = typeof(UpdateChannel).Assembly.GetManifestResourceStream("Fylr.UpdateChannel");
        if (resource == null) return null;
        using var config = new StreamReader(resource);
        if (!Uri.TryCreate(config.ReadLine(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            url.AbsolutePath != "/" || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
            return null;
        var key = config.ReadToEnd();
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(key);
            return rsa.KeySize >= 2048 ? new(url, key) : null;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return null;
        }
    }

    public async Task<FylrRelease?> Latest(CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await Http.GetAsync(new Uri(origin, "/latest"), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > ManifestLimit)
            throw new InvalidDataException("The release manifest exceeds the size limit.");
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        var buffer = new byte[ManifestLimit + 1];
        var count = await body.ReadAtLeastAsync(buffer, buffer.Length, false, timeout.Token);
        if (count > ManifestLimit) throw new InvalidDataException("The release manifest exceeds the size limit.");
        return VerifyRelease(buffer.AsMemory(0, count));
    }

    internal FylrRelease? VerifyRelease(ReadOnlyMemory<byte> signedManifest)
    {
        using var envelope = JsonDocument.Parse(signedManifest);
        var manifest = envelope.RootElement.GetProperty("manifest").GetBytesFromBase64();
        var signature = envelope.RootElement.GetProperty("signature").GetBytesFromBase64();
        using var rsa = RSA.Create();
        rsa.ImportFromPem(publicKey);
        if (!rsa.VerifyData(manifest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("The release signature could not be verified.");

        using var document = JsonDocument.Parse(manifest);
        var fields = document.RootElement;
        var versionText = fields.GetProperty("version").GetString() ?? "";
        if (!Version.TryParse(versionText, out var version) || version.Build < 0 || version.Revision >= 0 ||
            version.ToString(3) != versionText)
            throw new InvalidDataException("The release version is invalid.");
        var installed = new Version(CurrentVersion.Major, CurrentVersion.Minor, Math.Max(0, CurrentVersion.Build));
        if (version <= installed) return null;
        var hashText = fields.GetProperty("sha256").GetString() ?? "";
        var size = fields.GetProperty("size").GetInt64();
        if (hashText.Length != 64 || size is <= 0 or > InstallerLimit ||
            !Uri.TryCreate(fields.GetProperty("url").GetString(), UriKind.Absolute, out var url) ||
            !string.Equals(url.GetLeftPart(UriPartial.Authority), origin.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase) ||
            url.UserInfo.Length != 0 || url.Fragment.Length != 0 || url.Query.Length != 0 ||
            url.AbsolutePath != $"/downloads/Fylr-{versionText}-{hashText}-x64-setup.exe")
            throw new InvalidDataException("The release download is invalid.");
        var notes = fields.TryGetProperty("notes", out var note) && note.ValueKind == JsonValueKind.String ? note.GetString() ?? "" : "";
        return new(versionText, url, Convert.FromHexString(hashText), size, notes);
    }

    public async Task Download(FylrRelease release, string destination, Action<double> progress, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        using var response = await Http.GetAsync(release.Download, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long announced && announced != release.Size)
            throw new InvalidDataException("The installer size differs from the signed release.");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        await using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long total = 0;
        int lastReported = -1, read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(), timeout.Token)) != 0)
        {
            total += read;
            if (total > release.Size) throw new InvalidDataException("The installer is larger than the signed release.");
            sha256.AppendData(buffer, 0, read);
            await file.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
            var percent = (int)(100 * total / release.Size);
            if (percent != lastReported)
            {
                lastReported = percent;
                progress(percent);
            }
        }
        if (total != release.Size || !CryptographicOperations.FixedTimeEquals(sha256.GetHashAndReset(), release.Sha256))
            throw new InvalidDataException("The installer checksum could not be verified.");
    }

    public async Task Listen(Func<Task> changed, CancellationToken cancellation)
    {
        var endpoint = new UriBuilder(new Uri(origin, "/events")) { Scheme = "wss" }.Uri;
        var delay = TimeSpan.FromSeconds(5);
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                using var socket = new ClientWebSocket();
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
                using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                connectTimeout.CancelAfter(TimeSpan.FromSeconds(20));
                await socket.ConnectAsync(endpoint, connectTimeout.Token);
                await changed();
                var buffer = new byte[4096];
                var connectedAt = DateTime.UtcNow;
                while (socket.State == WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellation);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    if (!result.EndOfMessage || result.MessageType != WebSocketMessageType.Text) break;
                    using var signal = JsonDocument.Parse(buffer.AsMemory(0, result.Count));
                    if (signal.RootElement.ValueKind == JsonValueKind.Object &&
                        signal.RootElement.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
                        type.GetString() == "release")
                        await changed();
                }
                if (DateTime.UtcNow - connectedAt > TimeSpan.FromMinutes(1)) delay = TimeSpan.FromSeconds(5);
            }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException or JsonException or OperationCanceledException)
            {
                if (cancellation.IsCancellationRequested) return;
            }
            await Task.Delay(delay + TimeSpan.FromMilliseconds(Random.Shared.Next(1000)), cancellation);
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 300));
        }
    }
}
