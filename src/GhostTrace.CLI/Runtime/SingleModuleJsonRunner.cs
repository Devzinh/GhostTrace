using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GhostTrace.Core.Abstractions;
using GhostTrace.Core.Enums;
using GhostTrace.Core.Models;
using GhostTrace.Core.Pipeline;

namespace GhostTrace.CLI.Runtime;

/// <summary>
/// Centralises the boilerplate shared by every <c>scan-*-json</c> command: build a
/// single-module context, run it through the pipeline, and write the JSON report.
/// </summary>
internal static class SingleModuleJsonRunner
{
    /// <summary>
    /// Returns the process exit code: 0 when the JSON report was written, 1 when it could
    /// not be written, 130 when the operator cancelled with Ctrl+C.
    /// </summary>
    public static async Task<int> RunAsync(
        IScanModule module,
        string reportTitle,
        FileInfo outputInfo,
        IReadOnlyDictionary<string, string>? options = null,
        CancellationToken cancellationToken = default)
    {
        var scanId = Guid.NewGuid();

        var context = new CliScanContext(
            ModuleName: module.Name,
            ScanId: scanId,
            StartedAtUtc: DateTimeOffset.UtcNow,
            Options: options is null
                ? null
                : new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(options)));

        using var cancellation = new ConsoleCancellationScope(cancellationToken);

        IReadOnlyList<IScanResult> results;
        try
        {
            var pipeline = new ScanPipeline(new[] { module });
            results = await pipeline.ExecuteAsync(context, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("[INFO] Scan cancelled by user. No report was written.");
            return 130;
        }

        Console.WriteLine("[INFO] Scan completed. Generating JSON report...");

        var descriptor = new ReportDescriptor(
            Format: ReportFormat.Json,
            Title: reportTitle,
            ScanId: scanId,
            GeneratedAtUtc: DateTimeOffset.UtcNow);

        // The report is written without the cancellation token: once the evidence is
        // collected, a late Ctrl+C must not discard it.
        bool ok = await JsonReportHelper.TryWriteReportAsync(outputInfo, descriptor, results);
        return ok ? 0 : 1;
    }
}
