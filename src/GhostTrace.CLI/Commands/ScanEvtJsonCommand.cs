using System.Collections.Generic;
using System.CommandLine;
using System.Runtime.Versioning;
using GhostTrace.Modules.EventLogs;
using GhostTrace.CLI.Runtime;

namespace GhostTrace.CLI.Commands;

/// <summary>
/// A CLI command to execute the EventLogScanModule and output a JSON report.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ScanEvtJsonCommand : Command
{
    public ScanEvtJsonCommand()
        : base("scan-evt-json", "Runs a Windows Event Log scan and outputs a JSON report.")
    {
        var logArgument = new Argument<string>("logName")
        {
            Description = "The name of the event log to scan (e.g., Application, System)."
        };

        var maxEntriesArgument = new Argument<int>("maxEntries")
        {
            Description = "The maximum number of recent entries to collect."
        };

        var outputArgument = new Argument<FileInfo>("outputPath")
        {
            Description = "The path to the output JSON file."
        };

        Arguments.Add(logArgument);
        Arguments.Add(maxEntriesArgument);
        Arguments.Add(outputArgument);

        SetAction(async (parseResult, cancellationToken) =>
        {
            var logName = parseResult.GetRequiredValue(logArgument);
            var maxEntries = parseResult.GetValue(maxEntriesArgument);
            var outputInfo = parseResult.GetRequiredValue(outputArgument);
            return await ExecuteAsync(logName, maxEntries, outputInfo, cancellationToken);
        });
    }

    private static async Task<int> ExecuteAsync(string logName, int maxEntries, FileInfo outputInfo, CancellationToken cancellationToken)
    {
        if (!string.Equals(logName, "Application", StringComparison.OrdinalIgnoreCase) && 
            !string.Equals(logName, "System", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine($"[ERROR] Invalid log name: '{logName}'. Only 'Application' or 'System' are supported in v1.");
            return 1;
        }

        if (maxEntries <= 0)
        {
            Console.WriteLine($"[ERROR] Max entries must be a positive integer.");
            return 1;
        }

        Console.WriteLine("[INFO] Starting Event Log scan...");
        Console.WriteLine($"[INFO] Log:         {logName}");
        Console.WriteLine($"[INFO] Max Entries: {maxEntries}");
        Console.WriteLine($"[INFO] Output File: {outputInfo.FullName}");

        return await SingleModuleJsonRunner.RunAsync(
            new EventLogScanModule(), "Event Log Scan Report", outputInfo,
            options: new Dictionary<string, string>
            {
                ["logName"] = logName,
                ["maxEntries"] = maxEntries.ToString()
            },
            cancellationToken: cancellationToken);
    }
}
