using System;
using System.Collections.Generic;

namespace GhostTrace.Modules.Common;

/// <summary>
/// Folder names that sit directly under the curated leftover roots (Program Files,
/// ProgramData, AppData\Local / Roaming / LocalLow) but are shared by Windows or by many
/// unrelated products. Hunting a generic term such as "microsoft", "temp" or "common files"
/// would otherwise mark these as product-owned leftovers and make them removable
/// recursively — catastrophic for the host. They are always report-only.
/// </summary>
public static class ProtectedLocations
{
    private static readonly HashSet<string> SharedFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Windows / Microsoft platform folders
        "Microsoft", "Windows", "Microsoft.NET", "Microsoft SDKs", "Microsoft Shared",
        "Common Files", "Windows Defender", "Windows Defender Advanced Threat Protection",
        "Windows NT", "WindowsApps", "ModifiableWindowsApps", "WindowsPowerShell", "PowerShell",
        "Windows Mail", "Windows Media Player", "Windows Photo Viewer", "Windows Portable Devices",
        "Windows Security", "Windows Sidebar", "Windows Kits", "Internet Explorer",
        "Reference Assemblies", "MSBuild", "dotnet", "Uninstall Information", "Package Cache",
        "Packages", "Programs", "Temp", "Tmp", "Comms", "ConnectedDevicesPlatform",
        "D3DSCache", "CrashDumps", "History", "Publishers", "PeerDistRepub",
        "regid.1991-06.com.microsoft", "ssh", "USOPrivate", "USOShared", "SoftwareDistribution",

        // Legacy compatibility junctions / per-user shell folders
        "Application Data", "Local Settings", "Desktop", "Documents", "Start Menu",
        "Templates", "Favorites",
    };

    /// <summary>
    /// True when <paramref name="folderName"/> is a shared OS / platform folder that must
    /// never be treated as a product-owned, removable leftover.
    /// </summary>
    public static bool IsSharedFolderName(string? folderName) =>
        !string.IsNullOrWhiteSpace(folderName) && SharedFolderNames.Contains(folderName.Trim());
}
