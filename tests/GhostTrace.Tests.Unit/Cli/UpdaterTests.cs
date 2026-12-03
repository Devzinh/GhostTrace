using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GhostTrace.CLI.Runtime;
using Xunit;

namespace GhostTrace.Tests.Unit.Cli;

public class UpdaterTests
{
    private const string MsiUrl = "https://github.com/Devzinh/GhostTrace/releases/download/v1.6.0/GhostTrace-1.6.0-x64.msi";
    private const string SumsUrl = "https://github.com/Devzinh/GhostTrace/releases/download/v1.6.0/SHA256SUMS.txt";

    private static string ReleaseJson(
        string tag = "v1.6.0", bool draft = false, bool prerelease = false,
        string msiName = "GhostTrace-1.6.0-x64.msi", string msiUrl = MsiUrl, bool withSums = true) => $$"""
        {
          "tag_name": "{{tag}}",
          "html_url": "https://github.com/Devzinh/GhostTrace/releases/tag/{{tag}}",
          "draft": {{(draft ? "true" : "false")}},
          "prerelease": {{(prerelease ? "true" : "false")}},
          "assets": [
            { "name": "{{msiName}}", "size": 4, "browser_download_url": "{{msiUrl}}" }
            {{(withSums ? $", {{ \"name\": \"SHA256SUMS.txt\", \"size\": 90, \"browser_download_url\": \"{SumsUrl}\" }}" : "")}}
          ]
        }
        """;

    [Theory]
    [InlineData("v1.5.1", "1.5.1")]
    [InlineData("1.10.0", "1.10.0")]
    [InlineData(" v2.0.3 ", "2.0.3")]
    [InlineData("v1.6.0-beta.1", null)]
    [InlineData("v1.6", null)]
    [InlineData("latest", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseTag_AcceptsOnlyStableSemver(string? tag, string? expected)
    {
        Assert.Equal(expected is null ? null : Version.Parse(expected), Updater.ParseTag(tag));
    }

    [Fact]
    public void ParseTag_ComparesNumerically()
    {
        // 1.10.0 must be newer than 1.9.0 (a string compare would say otherwise).
        Assert.True(Updater.ParseTag("v1.10.0") > Updater.ParseTag("v1.9.0"));
    }

    [Fact]
    public void ParseRelease_PicksVersionedMsiAndChecksum()
    {
        var release = Updater.ParseRelease(ReleaseJson());

        Assert.NotNull(release);
        Assert.Equal(new Version(1, 6, 0), release!.Version);
        Assert.Equal("GhostTrace-1.6.0-x64.msi", release.InstallerName);
        Assert.Equal(new Uri(MsiUrl), release.InstallerUrl);
        Assert.Equal(new Uri(SumsUrl), release.ChecksumUrl);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ParseRelease_IgnoresDraftsAndPrereleases(bool draft, bool prerelease)
    {
        Assert.Null(Updater.ParseRelease(ReleaseJson(draft: draft, prerelease: prerelease)));
    }

    [Fact]
    public void ParseRelease_RequiresTheInstallerForThatVersion()
    {
        // An MSI from another version (or with another name) is never picked.
        Assert.Null(Updater.ParseRelease(ReleaseJson(msiName: "GhostTrace-1.5.0-x64.msi")));
    }

    [Fact]
    public void ParseRelease_RejectsNonHttpsDownloads()
    {
        Assert.Null(Updater.ParseRelease(ReleaseJson(msiUrl: "http://example.com/GhostTrace-1.6.0-x64.msi")));
    }

    [Fact]
    public void ParseRelease_WithoutChecksumAsset_HasNoChecksumUrl()
    {
        var release = Updater.ParseRelease(ReleaseJson(withSums: false));
        Assert.NotNull(release);
        Assert.Null(release!.ChecksumUrl);
    }

    [Fact]
    public void FindChecksum_ReadsSha256sumFormat()
    {
        string hash = new string('a', 64);
        string other = new string('b', 64);
        string sums = $"﻿{other}  other.msi\r\n{hash.ToUpperInvariant()} *GhostTrace-1.6.0-x64.msi\r\n";

        Assert.Equal(hash, Updater.FindChecksum(sums, "GhostTrace-1.6.0-x64.msi"));
        Assert.Equal(other, Updater.FindChecksum(sums, "other.msi"));
        Assert.Null(Updater.FindChecksum(sums, "missing.msi"));
        Assert.Null(Updater.FindChecksum("not-a-hash  GhostTrace-1.6.0-x64.msi", "GhostTrace-1.6.0-x64.msi"));
    }

    [Fact]
    public async Task Download_WithMatchingHash_KeepsInstaller()
    {
        byte[] msi = Encoding.ASCII.GetBytes("fake msi payload");
        string dir = TempDir();
        try
        {
            using var http = FakeHttp(msi, Sha256(msi));
            var release = Updater.ParseRelease(ReleaseJson())!;

            string path = await Updater.DownloadVerifiedInstallerAsync(http, release, dir, progress: null, CancellationToken.None);

            Assert.Equal(Path.Combine(dir, "GhostTrace-1.6.0-x64.msi"), path);
            Assert.Equal(msi, File.ReadAllBytes(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Download_WithWrongHash_ThrowsAndLeavesNoFile()
    {
        byte[] msi = Encoding.ASCII.GetBytes("tampered payload");
        string dir = TempDir();
        try
        {
            using var http = FakeHttp(msi, new string('0', 64));
            var release = Updater.ParseRelease(ReleaseJson())!;

            await Assert.ThrowsAsync<Updater.UpdateException>(() =>
                Updater.DownloadVerifiedInstallerAsync(http, release, dir, progress: null, CancellationToken.None));

            Assert.Empty(Directory.GetFiles(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Download_WithoutChecksumFile_Refuses()
    {
        using var http = FakeHttp(Array.Empty<byte>(), new string('0', 64));
        var release = Updater.ParseRelease(ReleaseJson(withSums: false))!;

        await Assert.ThrowsAsync<Updater.UpdateException>(() =>
            Updater.DownloadVerifiedInstallerAsync(http, release, TempDir(), progress: null, CancellationToken.None));
    }

    private static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "gt-upd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static HttpClient FakeHttp(byte[] msi, string hashForMsi) => new(new FakeHandler(new Dictionary<string, byte[]>
    {
        [MsiUrl] = msi,
        [SumsUrl] = Encoding.ASCII.GetBytes($"{hashForMsi}  GhostTrace-1.6.0-x64.msi\n"),
    }));

    private sealed class FakeHandler(Dictionary<string, byte[]> responses) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = responses.TryGetValue(request.RequestUri!.ToString(), out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
            return Task.FromResult(response);
        }
    }
}
