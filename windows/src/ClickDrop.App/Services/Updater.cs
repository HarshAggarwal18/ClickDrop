using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ClickDrop.App.Services;

/// <summary>
/// "Check for updates": finds the newest ClickDrop release on GitHub, downloads ClickDrop.exe, checks it against the
/// release's SHA256SUMS.txt and hands over to it. The new exe replaces the installed one in place (see <see cref="Installer"/>),
/// so there's only ever one ClickDrop and your pairing stays. This is the only internet ClickDrop uses, and nothing about you
/// or your devices is sent.
/// </summary>
public sealed class Updater
{
    public const string GitHubLatest = "https://api.github.com/repos/HarshAggarwal18/ClickDrop/releases/latest";
    private const string ExeName = "ClickDrop.exe";
    private const string SumsName = "SHA256SUMS.txt";
    private const long MaxExe = 400L * 1024 * 1024;

    public sealed record Release(string Version, string ExeUrl, string SumsUrl, long Size);

    private readonly string _latestUrl;
    private readonly HttpClient _http;

    public Updater(string latestUrl = GitHubLatest)
    {
        _latestUrl = latestUrl;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ClickDrop");
    }

    /// <summary>Where downloads wait while they're checked; the installed copy clears it on start.</summary>
    public static string Folder => Path.Combine(AppPaths.Local, "update");

    public static void Clear()
    {
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); } catch (Exception) { }
    }

    /// <summary>"1.10.0" is newer than "1.9.2"; a leading "v" is ignored.</summary>
    public static bool IsNewer(string candidate, string current) =>
        System.Version.TryParse(Normalize(candidate), out var a) && System.Version.TryParse(Normalize(current), out var b) && a > b;

    private static string Normalize(string v)
    {
        string[] parts = v.Trim().TrimStart('v', 'V').Split('-')[0].Split('.');
        return string.Join('.', parts.Concat(Enumerable.Repeat("0", 3)).Take(3));
    }

    public async Task<Release> LatestAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(_latestUrl, ct);
        if ((int)response.StatusCode is 403 or 429) throw new IOException("GitHub is busy. Try again in a few minutes.");
        if (!response.IsSuccessStatusCode) throw new IOException($"Couldn't reach GitHub ({(int)response.StatusCode}).");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
        string? exe = null, sums = null;
        long size = 0;
        foreach (JsonElement a in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            string? name = a.GetProperty("name").GetString();
            string? url = a.GetProperty("browser_download_url").GetString();
            if (name == ExeName) { exe = url; size = a.TryGetProperty("size", out var s) ? s.GetInt64() : 0; }
            else if (name == SumsName) sums = url;
        }
        if (exe is null || sums is null) throw new IOException("The latest release isn't ready yet. Try again in a few minutes.");
        return new Release(tag.TrimStart('v', 'V'), exe, sums, size);
    }

    /// <summary>Downloads the release's exe and returns its path once its SHA-256 matches SHA256SUMS.txt; otherwise deletes it and throws.</summary>
    public async Task<string> DownloadAsync(Release release, IProgress<double>? progress, CancellationToken ct = default)
    {
        string sums = await _http.GetStringAsync(release.SumsUrl, ct);
        string expected = sums.Split('\n')
            .Select(l => l.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length == 2 && p[1].TrimStart('*') == ExeName)
            .Select(p => p[0].ToLowerInvariant())
            .FirstOrDefault() ?? throw new IOException("The release has no checksum for the PC app.");

        Clear();
        Directory.CreateDirectory(Folder);
        string file = Path.Combine(Folder, ExeName);
        using (var response = await _http.GetAsync(release.ExeUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? release.Size;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                byte[] buffer = new byte[1 << 16];
                long done = 0;
                int n;
                while ((n = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                    hash.AppendData(buffer, 0, n);
                    done += n;
                    if (done > MaxExe) throw new IOException("The download is far larger than expected.");
                    if (total > 0) progress?.Report(Math.Min(1.0, (double)done / total));
                }
            }
            string actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (actual != expected)
            {
                Clear();
                throw new IOException("The download didn't match its checksum, so it was deleted. Try again.");
            }
        }
        return file;
    }

    /// <summary>Starts the checked exe. It closes this ClickDrop, replaces the installed copy and starts the new version.</summary>
    public static void HandOver(string exe)
    {
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! });
    }
}
