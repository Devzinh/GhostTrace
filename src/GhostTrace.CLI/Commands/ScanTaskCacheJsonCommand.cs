using System.CommandLine;
using System.Runtime.Versioning;
using GhostTrace.Modules.ScheduledTasks;
using GhostTrace.CLI.Runtime;

namespace GhostTrace.CLI.Commands;

/// <summary>
/// A CLI command to execute the TaskCacheScanModule and output a JSON report.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ScanTaskCacheJsonCommand : Command
{
    public ScanTaskCacheJsonCommand()
        : base("scan-taskcache-json", "Runs a Windows Task Cache Registry scan and outputs a JSON report.")
    {
        var outputArgument = new Argument<FileInfo>("outputPath")
        {
            Description = "The path to the output JSON file."
        };

        Arguments.Add(outputArgument);

        SetAction(async (parseResult, cancellationToken) =>
        {
            var outputInfo = parseResult.GetRequiredValue(outputArgument);
            return await ExecuteAsync(outputInfo, cancellationToken);
        });
    }

    private static async Task<int> ExecuteAsync(FileInfo outputInfo, CancellationToken cancellationToken)
    {
        Console.WriteLine("[INFO] Starting Task Cache scan...");
        Console.WriteLine("[INFO] Targets:     HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Schedule\\TaskCache\\Tree");
        Console.WriteLine($"[INFO] Output File: {outputInfo.FullName}");

        return await SingleModuleJsonRunner.RunAsync(
            new TaskCacheScanModule(), "Task Cache Scan Report", outputInfo,
            cancellationToken: cancellationToken);
    }
}
