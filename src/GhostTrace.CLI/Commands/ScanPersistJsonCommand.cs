using System.CommandLine;
using System.Runtime.Versioning;
using GhostTrace.Modules.Persistence;
using GhostTrace.CLI.Runtime;

namespace GhostTrace.CLI.Commands;

/// <summary>
/// A CLI command to execute the PersistenceScanModule and output a JSON report.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ScanPersistJsonCommand : Command
{
    public ScanPersistJsonCommand()
        : base("scan-persist-json", "Runs a basic persistence scan (Run keys, Startup folders) and outputs a JSON report.")
    {
        var outputArgument = new Argument<FileInfo>("outputPath")
        {
            Description = "The path to the output JSON file."
        };

        Arguments.Add(outputArgument);

        SetAction((parseResult, cancellationToken) =>
            ExecuteAsync(parseResult.GetRequiredValue(outputArgument), cancellationToken));
    }

    private static async Task<int> ExecuteAsync(FileInfo outputInfo, CancellationToken cancellationToken)
    {
        Console.WriteLine("[INFO] Starting Persistence scan...");
        Console.WriteLine("[INFO] Targets:     HKCU & HKLM Run/RunOnce keys, User & Common Startup folders");
        Console.WriteLine($"[INFO] Output File: {outputInfo.FullName}");

        return await SingleModuleJsonRunner.RunAsync(
            new PersistenceScanModule(), "Persistence Scan Report", outputInfo, cancellationToken: cancellationToken);
    }
}
