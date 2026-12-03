using System;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using GhostTrace.Core.Abstractions;
using GhostTrace.Modules.Common;
using Microsoft.Win32;

namespace GhostTrace.Modules.Persistence;

/// <summary>
/// Reads the StartupApproved state — the enabled/disabled flag that Task Manager and
/// Settings write for each autostart entry. Correlating this with the Run keys reveals
/// items a user (or attacker) explicitly enabled, and disabled-but-still-present entries.
///
///   HKCU\...\Explorer\StartupApproved\{Run,Run32,StartupFolder}
///   HKLM\...\Explorer\StartupApproved\{Run,Run32,StartupFolder}
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class StartupApprovedScanModule : IScanModule
{
    public string Name => "StartupApprovedScanModule";

    private const string Base = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";
    private static readonly string[] SubKeys = { "Run", "Run32", "StartupFolder" };

    public Task<IScanResult> RunAsync(IScanContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var builder = new ScanResultBuilder(Name);
        int enabled = 0, disabled = 0;

        foreach (var (hive, label) in new[] { (RegistryHive.CurrentUser, "HKCU"), (RegistryHive.LocalMachine, "HKLM") })
        {
            foreach (var sub in SubKeys)
            {
                cancellationToken.ThrowIfCancellationRequested();

                using var key = RegistryReader.OpenReadOnly(hive, $@"{Base}\{sub}");
                if (key == null) continue;

                foreach (var valueName in key.GetValueNames())
                {
                    if (string.IsNullOrEmpty(valueName)) continue;

                    var data = RegistryReader.TryGetBytes(key, valueName);
                    bool isEnabled = IsEnabled(data);
                    if (isEnabled) enabled++; else disabled++;

                    // When an item is disabled, bytes 4..11 hold the FILETIME of the change.
                    DateTimeOffset? disabledAt = !isEnabled && data is { Length: >= 12 }
                        ? ForensicTime.FromFileTimeBytes(data.AsSpan(4, 8))
                        : null;

                    builder.AddFinding(
                        category: "StartupApproved",
                        description: valueName,
                        source: $"{label}\\...\\StartupApproved\\{sub}",
                        timestampUtc: disabledAt,
                        rawValue: $"State: {(isEnabled ? "ENABLED" : "DISABLED")} | Location: {sub}" +
                                  (disabledAt.HasValue ? $" | DisabledAt: {disabledAt.Value:o}" : string.Empty));
                }
            }
        }

        builder.SetMetadata("Enabled", enabled).SetMetadata("Disabled", disabled);
        return Task.FromResult(builder.Build());
    }

    // Byte 0 is a flag field: an even value (0x02, 0x06) means enabled, an odd value
    // (0x01, 0x03, 0x07) means the user disabled the item. Bytes 4..11 carry the FILETIME
    // of the disable action.
    internal static bool IsEnabled(byte[]? data)
    {
        if (data == null || data.Length == 0) return true;
        return (data[0] & 0x01) == 0;
    }
}
