using System;
using System.CommandLine;
using System.IO;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using GhostTrace.CLI.Runtime;
using GhostTrace.CLI.Tui;
using GhostTrace.Core.Localization;
using Spectre.Console;

namespace GhostTrace.CLI.Commands;

/// <summary>
/// <c>ghosttrace update</c>: checks GitHub Releases for a newer version and, once the
/// operator agrees, downloads the MSI, verifies its SHA-256 and runs the upgrade.
/// This is the only place GhostTrace uses the network, and only on request.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class UpdateCommand : Command
{
    public static class ExitCodes
    {
        /// <summary>Already up to date, the installer was started, or the operator declined.</summary>
        public const int Ok = 0;
        /// <summary>The check, download or verification failed.</summary>
        public const int Failure = 1;
        /// <summary>A newer version exists and was not installed (<c>--check</c>, or no console to ask).</summary>
        public const int UpdateAvailable = 2;
        public const int Cancelled = 130;
    }

    /// <summary>True once the MSI upgrade has been launched in this process.</summary>
    public static bool InstallerStarted { get; private set; }

    public UpdateCommand() : base("update", "Check GitHub Releases for a newer GhostTrace and install it (verified with SHA-256).")
    {
        var checkOption = new Option<bool>("--check")
        {
            Description = "Only report whether an update exists (exit code 2 when one does). Downloads nothing."
        };
        var yesOption = new Option<bool>("--yes", "-y")
        {
            Description = "Install without asking for confirmation."
        };

        Options.Add(checkOption);
        Options.Add(yesOption);

        SetAction((parseResult, cancellationToken) => RunAsync(
            checkOnly: parseResult.GetValue(checkOption),
            assumeYes: parseResult.GetValue(yesOption),
            cancellationToken));
    }

    public static async Task<int> RunAsync(bool checkOnly, bool assumeYes, CancellationToken cancellationToken)
    {
        var s = Loc.Current;
        bool interactive = !Console.IsInputRedirected && !Console.IsOutputRedirected;

        using var cancellation = new ConsoleCancellationScope(cancellationToken);
        var ct = cancellation.Token;
        using var http = Updater.CreateHttpClient();

        try
        {
            Info(s.UpdNetworkNote, WelcomeScreen.BrandDim);

            Updater.ReleaseInfo? release = null;
            await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .SpinnerStyle(Style.Parse(WelcomeScreen.BrandAccent))
                .StartAsync(Markup.Escape(s.UpdChecking), async _ =>
                    release = await Updater.GetLatestReleaseAsync(http, ct));

            var current = Updater.CurrentVersion;
            if (release is null)
            {
                Info(s.UpdNoRelease, WelcomeScreen.BrandWarn);
                return ExitCodes.Ok;
            }

            if (release.Version <= current)
            {
                Info(string.Format(s.UpdUpToDateFmt, current.ToString(3)), WelcomeScreen.BrandOk, "✓");
                return ExitCodes.Ok;
            }

            Info(string.Format(s.UpdAvailableFmt, release.Version.ToString(3), current.ToString(3)), WelcomeScreen.BrandAccent, "↑");
            Info($"{s.UpdReleaseNotes}: {release.PageUrl}", WelcomeScreen.BrandDim);

            if (checkOnly) return ExitCodes.UpdateAvailable;

            if (!assumeYes)
            {
                if (!interactive)
                {
                    Info(s.UpdUseYes, WelcomeScreen.BrandDim);
                    return ExitCodes.UpdateAvailable;
                }

                AnsiConsole.WriteLine();
                bool install = AnsiConsole.Prompt(
                    ScanCommand.Confirm($"[bold]{Markup.Escape(s.UpdPromptInstall)}[/]", defaultValue: true));
                if (!install) return ExitCodes.Ok;
            }

            if (release.ChecksumUrl is null)
            {
                Info(s.UpdNoChecksum, WelcomeScreen.BrandAlert, "✗");
                return ExitCodes.Failure;
            }

            string msiPath = string.Empty;
            await AnsiConsole.Progress()
                .AutoClear(false)
                .HideCompleted(false)
                .Columns(new TaskDescriptionColumn(), new ProgressBarColumn(), new PercentageColumn())
                .StartAsync(async ctx =>
                {
                    var task = ctx.AddTask(Markup.Escape(string.Format(s.UpdDownloadingFmt, release.InstallerName)), maxValue: 1.0);
                    var progress = new Progress<double>(p => task.Value = p);
                    msiPath = await Updater.DownloadVerifiedInstallerAsync(
                        http, release, Updater.DownloadDirectory(), progress, ct);
                    task.Value = 1.0;
                });

            Info(s.UpdVerified, WelcomeScreen.BrandOk, "✓");
            Info(s.UpdLaunching, WelcomeScreen.BrandAccent);
            Updater.LaunchInstaller(msiPath);
            InstallerStarted = true;
            return ExitCodes.Ok;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Info(s.UpdCancelled, WelcomeScreen.BrandDim);
            return ExitCodes.Cancelled;
        }
        catch (Exception ex) when (ex is HttpRequestException or Updater.UpdateException or IOException
                                       or TaskCanceledException or UnauthorizedAccessException
                                       or System.ComponentModel.Win32Exception)
        {
            // TaskCanceledException without our token = HttpClient timeout.
            Info(string.Format(s.UpdErrorFmt, ex.Message), WelcomeScreen.BrandAlert, "✗");
            return ExitCodes.Failure;
        }
    }

    private static void Info(string text, string color, string? icon = null)
    {
        string prefix = icon is null ? "  " : $"  [{color}]{icon}[/] ";
        AnsiConsole.MarkupLine($"{prefix}[{color}]{Markup.Escape(text)}[/]");
    }
}
