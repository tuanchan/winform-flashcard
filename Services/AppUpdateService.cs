using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using TocflQuiz.Forms;

namespace TocflQuiz.Services;

internal static class AppUpdateService
{
    internal const string Repository = "tuanchan/flashcards-winform-hybrid-webview";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = true })
    { Timeout = TimeSpan.FromMinutes(30) };
    private static int checkedThisLaunch;

    internal sealed record Release(Version Version, string Name, string Notes, string Url, string AssetName,
        string DownloadUrl, long Size, string Digest);

    internal static async Task CheckOnStartupAsync(Form owner)
    {
        if (Interlocked.Exchange(ref checkedThisLaunch, 1) != 0) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var request = Request($"https://api.github.com/repos/{Repository}/releases/latest");
            using var response = await Client.SendAsync(request, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return;
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            var row = document.RootElement;
            if (row.GetProperty("draft").GetBoolean() || row.GetProperty("prerelease").GetBoolean()) return;
            var tag = row.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return;
            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            if (Normalize(version) <= Normalize(current)) return;
            var expected = $"FlashCards_Setup_v{version}.exe";
            var assets = row.GetProperty("assets").EnumerateArray().Where(asset =>
                string.Equals(asset.GetProperty("name").GetString(), expected, StringComparison.OrdinalIgnoreCase)).ToList();
            if (assets.Count != 1) return;
            var asset = assets[0];
            var download = asset.GetProperty("browser_download_url").GetString() ?? "";
            if (!Uri.TryCreate(download, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                uri.Host != "github.com" || !uri.AbsolutePath.StartsWith($"/{Repository}/releases/download/", StringComparison.OrdinalIgnoreCase)) return;
            var release = new Release(version, row.GetProperty("name").GetString() ?? tag,
                row.GetProperty("body").GetString() ?? "", row.GetProperty("html_url").GetString() ?? "",
                expected, download, asset.GetProperty("size").GetInt64(),
                asset.TryGetProperty("digest", out var digest) ? digest.GetString() ?? "" : "");
            if (owner.IsDisposed || owner.Disposing) return;
            using var dialog = new AppUpdateForm(release);
            dialog.ShowDialog(owner);
        }
        catch (Exception error)
        {
            // Offline/rate-limited GitHub must never block access to study data.
            ServerLogService.Log($"Kiểm tra cập nhật chưa hoàn tất: {error.GetType().Name}. Sẽ thử lại khi mở app lần sau.");
        }
    }

    private static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
    private static HttpRequestMessage Request(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("FlashCards-Updater/2.0.11");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        return request;
    }

    internal static async Task<string> DownloadAsync(Release release, IProgress<(long Received, long Total)> progress, CancellationToken token)
    {
        if (release.Size <= 0) throw new InvalidDataException("Bản Setup trên GitHub không hợp lệ.");
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlashCards", "Updates", release.Version.ToString());
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, release.AssetName);
        var partial = target + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            using var request = Request(release.DownloadUrl);
            request.Headers.Accept.Clear();
            request.Headers.Accept.ParseAdd("application/octet-stream");
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(token);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long received = 0;
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int count;
                while ((count = await input.ReadAsync(buffer, token)) > 0)
                {
                    received += count;
                    if (received > release.Size) throw new InvalidDataException("Kích thước Setup không khớp GitHub Release.");
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    hash.AppendData(buffer, 0, count);
                    progress.Report((received, release.Size));
                }
            }
            if (received != release.Size) throw new InvalidDataException("Setup chưa tải đủ. Hãy thử lại.");
            var actualHash = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.IsNullOrWhiteSpace(release.Digest) &&
                !string.Equals(release.Digest, "sha256:" + actualHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Checksum Setup không khớp GitHub Release.");
            token.ThrowIfCancellationRequested();
            File.Move(partial, target, true);
            return target;
        }
        finally { if (File.Exists(partial)) File.Delete(partial); }
    }
}
