using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using GhostTrace.CLI.Runtime;
using GhostTrace.Core.Models;
using GhostTrace.Core.Reports;
using GhostTrace.Modules.Common;
using Xunit;

namespace GhostTrace.Tests.Unit.Cli;

[SupportedOSPlatform("windows")]
public class TraceCleanerTests
{
    private static ModuleScanResult Module(params ScanFinding[] matched) => new()
    {
        ModuleName = "Test",
        MatchedFindings = matched,
        TotalMatches = matched.Length,
        TotalFindings = matched.Length,
    };

    [Theory]
    [InlineData("Microsoft")]
    [InlineData("microsoft")]
    [InlineData("Common Files")]
    [InlineData("Temp")]
    [InlineData("Packages")]
    [InlineData("WindowsApps")]
    public void SharedSystemFolders_AreNeverTrustedForRemoval(string folderName)
    {
        // Even when the hunted name equals a shared OS folder (e.g. "microsoft"), the
        // cleaner must refuse to delete it recursively. The parent is a trusted leftover
        // root (ProgramData), so only the shared-name rule can reject it.
        string root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        Assert.True(ProtectedLocations.IsSharedFolderName(folderName));
        Assert.False(TraceCleaner.IsTrustedRemovableDirectory(Path.Combine(root, folderName)));
        Assert.True(TraceCleaner.IsTrustedRemovableDirectory(Path.Combine(root, "GhostTraceProductX")));
    }

    [Theory]
    [InlineData("nvidia")]
    [InlineData("Steam")]
    [InlineData("")]
    [InlineData(null)]
    public void ProductFolders_AreNotShared(string? folderName)
    {
        Assert.False(ProtectedLocations.IsSharedFolderName(folderName));
    }

    [Fact]
    public void Collect_StartupShortcut_MatchesOnFileStem()
    {
        string lnk = Path.Combine(Path.GetTempPath(), "Startup", "NVIDIA.lnk");
        var finding = new ScanFinding("PersistenceStartupFile", "NVIDIA.lnk", lnk);

        var removable = TraceCleaner.Collect(new[] { Module(finding) }, "nvidia");

        var trace = Assert.Single(removable);
        Assert.Equal(lnk, trace.Target);
        Assert.False(trace.IsRegistry);
    }

    [Fact]
    public void Collect_PartialFolderName_IsNotRemovable()
    {
        string folder = Path.Combine(Path.GetTempPath(), "NVIDIA Corporation");
        var finding = new ScanFinding("FilesystemTrace", folder, folder);

        Assert.Empty(TraceCleaner.Collect(new[] { Module(finding) }, "nvidia"));
    }

    [Fact]
    public void Collect_ExecutionEvidence_IsNeverRemovable()
    {
        var finding = new ScanFinding("ExecutionEvidence", "nvidia", @"C:\Windows\Prefetch\NVIDIA.EXE-1234.pf");

        Assert.Empty(TraceCleaner.Collect(new[] { Module(finding) }, "nvidia"));
    }

    [Fact]
    public void Collect_RunValue_UsesValueNameAndDeduplicates()
    {
        var run = new ScanFinding("PersistenceRegistryRun", "NvBackend", @"LocalMachine\Software\Microsoft\Windows\CurrentVersion\Run");

        var removable = TraceCleaner.Collect(new[] { Module(run, run) }, "nvbackend");

        var trace = Assert.Single(removable);
        Assert.True(trace.IsRegistry);
        Assert.Equal("NvBackend", trace.ValueName);
    }

    [Fact]
    public void Collect_BlankTarget_YieldsNothing()
    {
        string folder = Path.Combine(Path.GetTempPath(), "x");
        var finding = new ScanFinding("FilesystemTrace", folder, folder);

        Assert.Empty(TraceCleaner.Collect(new[] { Module(finding) }, "  "));
    }
}
