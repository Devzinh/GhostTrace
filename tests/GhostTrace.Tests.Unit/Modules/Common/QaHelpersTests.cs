using System;
using System.IO;
using System.Runtime.Versioning;
using GhostTrace.Core.Models;
using GhostTrace.Core.Reports;
using GhostTrace.Core.Reporting;
using GhostTrace.Modules.Persistence;
using Xunit;

namespace GhostTrace.Tests.Unit.Modules.Common;

[SupportedOSPlatform("windows")]
public class QaHelpersTests
{
    [Theory]
    [InlineData(new byte[] { 0x02, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0x06, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0x03, 0, 0, 0 }, false)]
    [InlineData(new byte[] { 0x01, 0, 0, 0 }, false)]
    [InlineData(new byte[] { 0x07, 0, 0, 0 }, false)]
    [InlineData(new byte[0], true)]
    public void StartupApproved_OddFlagMeansDisabled(byte[] data, bool expectedEnabled)
    {
        Assert.Equal(expectedEnabled, StartupApprovedScanModule.IsEnabled(data));
    }

    [Theory]
    [InlineData("\t=cmd|' /C calc'!A0")]
    [InlineData("\r=1+1")]
    public void Csv_NeutralisesTabAndCarriageReturnFormulaPrefixes(string payload)
    {
        string path = Path.Combine(Path.GetTempPath(), $"gt-{Guid.NewGuid():N}.csv");
        try
        {
            var report = new FullScanReport
            {
                ModuleResults = new[]
                {
                    new ModuleScanResult
                    {
                        ModuleName = "M",
                        Findings = new[] { new ScanFinding("C", payload, "S") },
                        TotalFindings = 1
                    }
                }
            };
            CsvReportWriter.Write(report, path);
            string content = File.ReadAllText(path);
            Assert.Contains("'" + payload.Replace("\"", "\"\"")[..1], content);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
