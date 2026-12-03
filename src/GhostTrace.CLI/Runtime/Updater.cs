using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GhostTrace.CLI.Runtime;

/// <summary>
/// On-demand self-update from the project's GitHub Releases. Nothing here runs during a
/// scan: the network is only touched when the operator explicitly asks for an update.
/// <para>
/// Flow: read the latest published release → pick the x64 MSI for that version → download
/// it together with <c>SHA256SUMS.txt</c> → refuse to continue unless the hash matches →
/// hand the MSI to <c>msiexec</c>, whose MajorUpgrade replaces the installed version.
/// </para>
/// </summary>
public static class Updater
{
    public const string Repository = "Devzinh/GhostTrace";
    public const string ChecksumFileName = "SHA256SUMS.txt";

    internal static readonly Uri LatestReleaseApi = new($"https://api.github.com/repos/{Repository}/releases/latest");

    private static readonly Regex StableVersion = new(@"^v?(\d+)\.(\d+)\.(\d+)$", RegexOptions.CultureInvariant);

    /// <summary>A published release that carries an installer for this machine.</summary>
    public sealed record ReleaseInfo(
        Version Version,
        string Tag,
        string PageUrl,
        string InstallerName,
        Uri InstallerUrl,
        long InstallerSize,
        Uri? ChecksumUrl);

    public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

    /// <summary>The running version (three components, matching the release tags).</summary>
    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        }
    }

    /// <summary>Parses a stable release tag ("v1.5.1" / "1.5.1"). Pre-release tags are rejected.</summary>
    internal static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var m = StableVersion.Match(tag.Trim());
        if (!m.Success) return null;
        try
        {
            return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>Expected installer file name, exactly as the release workflow produces it.</summary>
    internal static string InstallerFileName(Version version) => $"GhostTrace-{version.ToString(3)}-x64.msi";

    /// <summary>
    /// Reads the GitHub "latest release" JSON. Returns null when the release is a draft or
    /// pre-release, has no stable tag, or carries no installer for this version.
    /// </summary>
    internal static ReleaseInfo? ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (Bool(root, "draft") || Bool(root, "prerelease")) return null;

        string tag = Str(root, "tag_name") ?? string.Empty;
        var version = ParseTag(tag);
        if (version is null) return null;

        string expectedInstaller = InstallerFileName(version);
        Uri? installerUrl = null, checksumUrl = null;
        long installerSize = 0;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                string? name = Str(asset, "name");
                string? url = Str(asset, "browser_download_url");
                if (name is null || !IsHttpsUrl(url, out var uri)) continue;

                if (string.Equals(name, expectedInstaller, StringComparison.OrdinalIgnoreCase))
                {
                    installerUrl = uri;
                    installerSize = asset.TryGetProperty("size", out var size) && size.TryGetInt64(out long n) ? n : 0;
                }
                else if (string.Equals(name, ChecksumFileName, StringComparison.OrdinalIgnoreCase))
                {
                    checksumUrl = uri;
                }
            }
        }

        if (installerUrl is null) return null;

        string page = Str(root, "html_url") ?? $"https://github.com/{Repository}/releases/tag/{tag}";
        return new ReleaseInfo(version, tag, page, expectedInstaller, installerUrl, installerSize, checksumUrl);
    }

    /// <summary>
    /// Finds the hash for <paramref name="fileName"/> in a <c>sha256sum</c>-style file
    /// ("&lt;64 hex&gt;  &lt;name&gt;", optionally with a '*' binary marker). Lower-case result.
    /// </summary>
    internal static string? FindChecksum(string sumsText, string fileName)
    {
        foreach (var rawLine in sumsText.Split('\n'))
        {
            string line = rawLine.Trim().TrimStart('﻿');
            if (line.Length < 66) continue;

            string hash = line[..64];
            if (!IsHex(hash)) continue;

            string name = line[64..].Trim().TrimStart('*');
            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
                return hash.ToLowerInvariant();
        }
        return null;
    }

    public static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GhostTrace-Updater", CurrentVersion.ToString(3)));
        return client;
    }

    /// <summary>Returns the latest published release, or null if none is installable.</summary>
    public static async Task<ReleaseInfo?> GetLatestReleaseAsync(HttpClient http, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // no published release yet
        if (!response.IsSuccessStatusCode)
            throw new UpdateException($"GitHub returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");

        string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            return ParseRelease(json);
        }
        catch (JsonException ex)
        {
            throw new UpdateException("Unexpected response from GitHub.", ex);
        }
    }

    /// <summary>
    /// Downloads the installer into <paramref name="directory"/> and verifies it against the
    /// release's SHA256SUMS.txt. On any mismatch the file is deleted and an exception thrown,
    /// so an unverified installer is never left behind to be run.
    /// </summary>
    public static async Task<string> DownloadVerifiedInstallerAsync(
        HttpClient http, ReleaseInfo release, string directory, IProgress<double>? progress, CancellationToken ct)
    {
        if (release.ChecksumUrl is null)
            throw new UpdateException($"The release has no {ChecksumFileName}.");

        string sums = await http.GetStringAsync(release.ChecksumUrl, ct).ConfigureAwait(false);
        string expected = FindChecksum(sums, release.InstallerName)
            ?? throw new UpdateException($"{ChecksumFileName} has no entry for {release.InstallerName}.");

        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, release.InstallerName);
        string partial = target + ".download";

        try
        {
            using (var response = await http.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? release.InstallerSize;

                await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    sha.AppendData(buffer, 0, n);
                    await file.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    read += n;
                    if (total > 0) progress?.Report(Math.Min(1.0, (double)read / total));
                }

                string actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                    throw new UpdateException($"SHA-256 mismatch for {release.InstallerName} (expected {expected}, got {actual}).");
            }

            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    /// <summary>
    /// Starts the MSI upgrade. The caller must exit right after, so the installer can replace
    /// the running executable.
    /// </summary>
    public static void LaunchInstaller(string msiPath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "msiexec.exe",
            UseShellExecute = true,
        };
        psi.ArgumentList.Add("/i");
        psi.ArgumentList.Add(msiPath);
        psi.ArgumentList.Add("/passive");
        psi.ArgumentList.Add("/norestart");
        Process.Start(psi);
    }

    /// <summary>Per-run scratch folder for downloaded installers.</summary>
    public static string DownloadDirectory() =>
        Path.Combine(Path.GetTempPath(), "GhostTrace-update", Guid.NewGuid().ToString("N"));

    private static bool IsHttpsUrl(string? url, out Uri uri)
    {
        uri = null!;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme != Uri.UriSchemeHttps) return false;
        uri = parsed;
        return true;
    }

    private static bool IsHex(string s)
    {
        foreach (char c in s)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
