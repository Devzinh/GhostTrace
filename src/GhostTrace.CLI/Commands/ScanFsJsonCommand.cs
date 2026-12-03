using System.Collections.Generic;
using System.CommandLine;
using System.Runtime.Versioning;
using GhostTrace.Modules.Filesystem;
using GhostTrace.CLI.Runtime;

namespace GhostTrace.CLI.Commands;

/// <summary>
/// A CLI command to execute the FilesystemScanModule and output a JSON report.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ScanFsJsonCommand : Command
{
    public ScanFsJsonCommand()
        : base("scan-fs-json", "Runs a filesystem scan and outputs a JSON report.")
    {
        var targetArgument = new Argument<DirectoryInfo>("targetPath")
        {
            Description = "The target directory to scan."
        };

        var outputArgument = new Argument<FileInfo>("outputPath")
        {
            Description = "The path to the output JSON file."
        };

        Arguments.Add(targetArgument);
        Arguments.Add(outputArgument);

        SetAction(async (parseResult, cancellationToken) =>
        {
            var targetInfo = parseResult.GetRequiredValue(targetArgument);
            var outputInfo = parseResult.GetRequiredValue(outputArgument);
            return await ExecuteAsync(targetInfo, outputInfo, cancellationToken);
        });
    }

    private static async Task<int> ExecuteAsync(DirectoryInfo targetInfo, FileInfo outputInfo, CancellationToken cancellationToken)
    {
        if (!targetInfo.Exists)
        {
            Console.WriteLine($"[ERROR] Target directory does not exist: '{targetInfo.FullName}'.");
            return 1;
        }

        Console.WriteLine("[INFO] Starting filesystem scan...");
        Console.WriteLine($"[INFO] Target Directory: {targetInfo.FullName}");
        Console.WriteLine($"[INFO] Output File:      {outputInfo.FullName}");

        return await SingleModuleJsonRunner.RunAsync(
            new FilesystemScanModule(), "Filesystem Scan Report", outputInfo,
            options: new Dictionary<string, string>
            {
                ["targetPath"] = targetInfo.FullName
            },
            cancellationToken: cancellationToken);
    }
}
