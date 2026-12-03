using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using GhostTrace.Core.Enums;
using GhostTrace.Core.Localization;
using GhostTrace.Core.Models;
using GhostTrace.Core.Reports;
using GhostTrace.Core.Reporting;
using Xunit;

namespace GhostTrace.Tests.Unit.Core.Reporting;

[Collection(LocalizationCollection.Name)]
[SupportedOSPlatform("windows")]
public class TxtReportWriterQaTests
{
    private static string WriteAndRead(FullScanReport report)
    {
        Loc.SetLanguage("en");
        string path = Path.Combine(Path.GetTempPath(), $"gt-{Guid.NewGuid():N}.txt");
        try
        {
            TxtReportWriter.Write(report, path);
            return File.ReadAllText(path);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void FullTriage_ListsEveryFinding_AndErrors()
    {
        var report = new FullScanReport
        {
            MachineName = "HOST",
            ModuleResults = new[]
            {
                new ModuleScanResult
                {
                    ModuleName = "UninstallEntriesScanModule",
                    Status = ScanStatus.PartialSuccess,
                    TotalFindings = 1,
                    Findings = new[] { new ScanFinding("InstalledProgram", "Contoso App", @"HKLM\...\Uninstall\Contoso") },
                    Errors = new[] { "Access denied to key X" },
                }
            }
        };

        string content = WriteAndRead(report);

        Assert.Contains("All findings", content);
        Assert.Contains("Contoso App", content);
        Assert.Contains("InstalledProgram", content);
        Assert.Contains("Errors", content);
        Assert.Contains("[UninstallEntriesScanModule] Access denied to key X", content);
    }

    [Fact]
    public void NoErrors_SaysSoExplicitly()
    {
        var report = new FullScanReport
        {
            ModuleResults = new[] { new ModuleScanResult { ModuleName = "A", Status = ScanStatus.Success } }
        };

        Assert.Contains("No errors.", WriteAndRead(report));
    }

    [Fact]
    public void ModuleTable_StaysAlignedForLongModuleNames()
    {
        var report = new FullScanReport
        {
            ModuleResults = new[]
            {
                new ModuleScanResult { ModuleName = "PowerShellHistoryScanModule", Status = ScanStatus.Success },
                new ModuleScanResult { ModuleName = "BamScanModule", Status = ScanStatus.Failure },
            }
        };

        var lines = WriteAndRead(report).Split('\n');
        string longRow = lines.First(l => l.StartsWith("PowerShellHistoryScanModule"));
        string shortRow = lines.First(l => l.StartsWith("BamScanModule"));

        // The status column starts at the same offset for every row.
        Assert.Equal(longRow.IndexOf("Success", StringComparison.Ordinal), shortRow.IndexOf("Failure", StringComparison.Ordinal));
    }
}
