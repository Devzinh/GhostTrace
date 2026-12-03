using System.Collections.Generic;
using System.CommandLine;
using System.Runtime.Versioning;
using Microsoft.Win32;
using GhostTrace.Modules.Registry;
using GhostTrace.CLI.Runtime;

namespace GhostTrace.CLI.Commands;

/// <summary>
/// A CLI command to execute the RegistryScanModule and output a JSON report.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ScanRegJsonCommand : Command
{
    public ScanRegJsonCommand()
        : base("scan-reg-json", "Runs a registry scan on a specific subkey and outputs a JSON report.")
    {
        var hiveArgument = new Argument<string>("registryHive")
        {
            Description = "The base registry hive (e.g., CurrentUser, LocalMachine)."
        };

        var subKeyArgument = new Argument<string>("subKeyPath")
        {
            Description = "The subkey path to scan (e.g., Software\\Microsoft\\Windows\\CurrentVersion\\Run)."
        };

        var outputArgument = new Argument<FileInfo>("outputPath")
        {
            Description = "The path to the output JSON file."
        };

        Arguments.Add(hiveArgument);
        Arguments.Add(subKeyArgument);
        Arguments.Add(outputArgument);

        SetAction(async (parseResult, cancellationToken) =>
        {
            var hiveName = parseResult.GetRequiredValue(hiveArgument);
            var subKeyPath = parseResult.GetRequiredValue(subKeyArgument);
            var outputInfo = parseResult.GetRequiredValue(outputArgument);
            return await ExecuteAsync(hiveName, subKeyPath, outputInfo, cancellationToken);
        });
    }

    private static async Task<int> ExecuteAsync(string hiveName, string subKeyPath, FileInfo outputInfo, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<RegistryHive>(hiveName, true, out _))
        {
            Console.WriteLine($"[ERROR] Invalid registry hive: '{hiveName}'. Use values like CurrentUser or LocalMachine.");
            return 1;
        }

        if (string.IsNullOrWhiteSpace(subKeyPath))
        {
            Console.WriteLine($"[ERROR] Subkey path cannot be empty.");
            return 1;
        }

        Console.WriteLine("[INFO] Starting registry scan...");
        Console.WriteLine($"[INFO] Hive:        {hiveName}");
        Console.WriteLine($"[INFO] SubKey:      {subKeyPath}");
        Console.WriteLine($"[INFO] Output File: {outputInfo.FullName}");

        return await SingleModuleJsonRunner.RunAsync(
            new RegistryScanModule(), "Registry Scan Report", outputInfo,
            options: new Dictionary<string, string>
            {
                ["registryHive"] = hiveName,
                ["subKeyPath"] = subKeyPath
            },
            cancellationToken: cancellationToken);
    }
}
