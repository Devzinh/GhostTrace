using System;
using System.CommandLine;
using System.Linq;
using System.Text;
using GhostTrace.CLI.Commands;
using GhostTrace.CLI.Runtime;
using GhostTrace.CLI.Tui;
using GhostTrace.Core.Localization;

// Resolve the UI language from the OS, with an optional `--lang xx` override.
Loc.InitializeFromOs();
var langArg = Array.FindIndex(args, a => a.Equals("--lang", StringComparison.OrdinalIgnoreCase));
if (langArg >= 0 && langArg + 1 < args.Length)
{
    Loc.SetLanguage(args[langArg + 1]);
    args = args.Where((_, i) => i != langArg && i != langArg + 1).ToArray();
}
else
{
    var inline = Array.FindIndex(args, a => a.StartsWith("--lang=", StringComparison.OrdinalIgnoreCase));
    if (inline >= 0)
    {
        Loc.SetLanguage(args[inline]["--lang=".Length..]);
        args = args.Where((_, i) => i != inline).ToArray();
    }
}

if (!OperatingSystem.IsWindows())
{
    Console.WriteLine(Loc.Current.RequiresWindows);
    return 1;
}

// .NET defaults the console output encoding to the legacy OEM code page
// (e.g. CP850/437), which lacks glyphs like → ✓ ✗ and renders them as '?'.
// Force UTF-8 so the TUI symbols and box drawing render correctly in conhost.
try
{
    Console.OutputEncoding = Encoding.UTF8;
}
catch (System.IO.IOException)
{
    // Output redirected to a file/pipe — encoding can't be changed; ignore.
}

PrivilegeGuard.EnsureAdministrator();

if (args.Length == 0)
{
    await MainMenu.RunAsync();
    return 0;
}

var rootCommand = new RootCommand("GhostTrace — local Windows forensic trace hunter. Run without arguments for the interactive menu.")
{
    new ScanCommand(),
    ScanTasksCorrelateJsonCommand.Create(),
    new ScanPersistJsonCommand(),
    new ScanTasksJsonCommand(),
    new ScanTaskCacheJsonCommand(),
    new ScanFsJsonCommand(),
    new ScanRegJsonCommand(),
    new ScanEvtJsonCommand(),
    new ScanTestJsonCommand(),
    new UpdateCommand(),
};

// Every command handles Ctrl+C itself (cooperative cancellation, never a hard kill in
// the middle of a report write or a cleanup), so the framework's own handler — which
// terminates the process after a short grace period — is disabled.
var invocation = new InvocationConfiguration { ProcessTerminationTimeout = null };
return await rootCommand.Parse(args).InvokeAsync(invocation);
