using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GhostTrace.CLI.Runtime;
using GhostTrace.CLI.Tui;
using GhostTrace.Core.Abstractions;
using GhostTrace.Core.Enums;
using GhostTrace.Core.Localization;
using GhostTrace.Core.Models;
using GhostTrace.Core.Reports;
using GhostTrace.Modules.Activity;
using GhostTrace.Modules.EventLogs;
using GhostTrace.Modules.Execution;
using GhostTrace.Modules.Filesystem;
using GhostTrace.Modules.Persistence;
using GhostTrace.Modules.Prefetch;
using GhostTrace.Modules.Registry;
using GhostTrace.Modules.ScheduledTasks;
using GhostTrace.Modules.Shimcache;
using GhostTrace.Modules.SystemArtifacts;
using GhostTrace.Modules.WmiPersistence;
using Spectre.Console;

namespace GhostTrace.CLI.Commands;

[SupportedOSPlatform("windows")]
public class ScanCommand : Command
{
    /// <summary>Exit codes of the <c>scan</c> command (documented in the README).</summary>
    public static class ExitCodes
    {
        public const int Success = 0;
        public const int PartialSuccess = 1;
        public const int Failure = 2;
        public const int Cancelled = 130;
    }

    public ScanCommand() : base("scan", "Hunt every forensic trace of a piece of software across the whole system.")
    {
        var nameOption = new Option<string?>("--name", "--filter")
        {
            Description = "Name of the software whose traces to hunt (e.g. 'nvidia'). Omit for a full triage."
        };

        var outputOption = new Option<string>("--output")
        {
            Description = "Directory where the .txt report and the cleanup log are written.",
            DefaultValueFactory = _ => Environment.CurrentDirectory
        };

        var quietOption = new Option<bool>("--quiet")
        {
            Description = "Suppresses the interactive UI and writes a .txt report (for scripting)."
        };

        Options.Add(nameOption);
        Options.Add(outputOption);
        Options.Add(quietOption);

        SetAction((parseResult, cancellationToken) => ExecuteScanAsync(
            parseResult.GetValue(nameOption),
            parseResult.GetValue(outputOption) ?? Environment.CurrentDirectory,
            parseResult.GetValue(quietOption),
            cancellationToken));
    }

    /// <summary>Product version read from the entry assembly (single source of truth).</summary>
    private static string AppVersion =>
        System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    /// <summary>
    /// Modules that require a per-run target (a path / key / log name) and therefore are
    /// not part of the standardised, all-techniques trace hunt. They remain reachable
    /// through their dedicated CLI commands.
    /// </summary>
    private static IScanModule[] CreateHuntModules() =>
    [
        // Persistence
        new PersistenceScanModule(),
        new ServicesScanModule(),
        new AsepScanModule(),
        new ScheduledTasksScanModule(),
        new TaskCacheScanModule(),
        new WmiPersistenceScanModule(),

        // Execution evidence
        new ShimcacheScanModule(),
        new PrefetchScanModule(),
        new BamScanModule(),
        new UserAssistScanModule(),
        new MuiCacheScanModule(),

        // User activity & system artifacts
        new PowerShellHistoryScanModule(),
        new RdpConnectionScanModule(),
        new RecentDocsScanModule(),
        new UsbDeviceScanModule(),
        new NetworkArtifactsScanModule(),

        // Installed software & on-disk leftovers (find_trash core)
        new UninstallEntriesScanModule(),
        new StartupApprovedScanModule(),
        new FileSystemTraceScanModule()
    ];

    /// <summary>Total number of forensic modules shipped (hunt + per-target collectors).</summary>
    internal static int TotalModuleCount => CreateHuntModules().Length + 3; // + Filesystem, Registry, EventLog

    /// <summary>
    /// Normalises the hunted name: trims surrounding whitespace/quotes and maps an empty
    /// value to <c>null</c> (full triage). An empty filter would otherwise "match" every
    /// finding, since every string contains the empty string.
    /// </summary>
    internal static string? NormalizeFilter(string? filterTerm)
    {
        if (filterTerm is null) return null;
        string trimmed = filterTerm.Trim().Trim('"', '\'').Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    /// <summary>Normalises a user-typed directory (trims whitespace and pasted quotes).</summary>
    internal static string NormalizeDirectory(string? dir)
    {
        string trimmed = (dir ?? string.Empty).Trim().Trim('"').Trim();
        return trimmed.Length == 0 ? Environment.CurrentDirectory : trimmed;
    }

    /// <summary>"PersistenceScanModule" → "Persistence".</summary>
    internal static string DisplayName(string moduleName) =>
        moduleName.EndsWith("ScanModule", StringComparison.Ordinal)
            ? moduleName[..^"ScanModule".Length]
            : moduleName;

    /// <summary>Maps the overall module status to the documented process exit code.</summary>
    internal static int ExitCodeFor(ScanStatus worstStatus) => worstStatus switch
    {
        ScanStatus.Success or ScanStatus.Skipped => ExitCodes.Success,
        ScanStatus.PartialSuccess => ExitCodes.PartialSuccess,
        _ => ExitCodes.Failure
    };

    /// <summary>
    /// Runs the standardised forensic trace hunt across every self-sufficient module.
    /// In interactive mode it offers an opt-in, confirmed in-app removal of the leftovers
    /// and an optional .txt report; in quiet mode it just writes the .txt report.
    /// </summary>
    /// <param name="filterTerm">Software name to hunt; when null/blank, a full triage runs.</param>
    /// <param name="outputDir">Where the optional .txt report and cleanup log are written.</param>
    /// <param name="quiet">Suppress the interactive UI (scripting mode).</param>
    public static async Task<int> ExecuteScanAsync(
        string? filterTerm,
        string outputDir,
        bool quiet,
        CancellationToken cancellationToken = default)
    {
        var s = Loc.Current;
        filterTerm = NormalizeFilter(filterTerm);
        outputDir = NormalizeDirectory(outputDir);

        // Prompts cannot work without an interactive console (redirected stdin / CI):
        // degrade to the scripting behaviour instead of crashing on the first prompt.
        if (!quiet && !AnsiConsole.Profile.Capabilities.Interactive)
        {
            quiet = true;
            Console.Error.WriteLine("[INFO] " + s.NonInteractiveFallback);
        }

        using var cancellation = new ConsoleCancellationScope(cancellationToken);
        var ct = cancellation.Token;

        try
        {
            IScanModule[] modules = CreateHuntModules();

            var startedAt = DateTimeOffset.UtcNow;
            var machineName = Environment.MachineName;
            var osVersion = Environment.OSVersion.VersionString;

            string sanitized = filterTerm is null ? "" : "-" + Regex.Replace(filterTerm.ToLowerInvariant(), "[^a-z0-9]", "");
            if (sanitized == "-") sanitized = "-target"; // non-ASCII names still get a readable file name
            string stamp = startedAt.ToLocalTime().ToString("yyyyMMdd-HHmmss");

            try
            {
                outputDir = Path.GetFullPath(outputDir);
                Directory.CreateDirectory(outputDir);
            }
            catch (Exception ex)
            {
                string msg = string.Format(s.OutputDirErrorFmt, outputDir, ex.Message);
                if (quiet) Console.Error.WriteLine("[ERROR] " + msg);
                else AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandAlert}]✗ {Markup.Escape(msg)}[/]");
                return ExitCodes.Failure;
            }

            string txtFilePath = Path.Combine(outputDir, $"ghosttrace-report{sanitized}-{stamp}.txt");

            if (!quiet)
            {
                RenderIntro(machineName, osVersion, startedAt, filterTerm, outputDir);
            }

            var context = new HuntScanContext(startedAt, filterTerm);
            var moduleResults = quiet
                ? await RunQuietAsync(modules, context, filterTerm, ct)
                : await RunWithProgressAsync(modules, context, filterTerm, ct);

            var finishedAt = DateTimeOffset.UtcNow;

            var fullReport = new FullScanReport
            {
                ScanStartedAt = startedAt,
                ScanFinishedAt = finishedAt,
                MachineName = machineName,
                OsVersion = osVersion,
                FilterTerm = filterTerm,
                TotalFindings = moduleResults.Sum(m => m.TotalFindings),
                TotalMatches = moduleResults.Sum(m => m.TotalMatches),
                ModuleResults = moduleResults.AsReadOnly()
            };

            // Canonical worst-status (Skipped never worsens) lives on the report.
            var worstStatus = fullReport.WorstStatus;

            if (quiet)
            {
                // Non-interactive (scripting): always write the .txt record, no cleanup.
                if (!TryWriteReport(fullReport, txtFilePath, quiet: true))
                {
                    return ExitCodes.Failure;
                }
                Console.WriteLine(txtFilePath);
                return ExitCodeFor(worstStatus);
            }

            // From here on only prompts are on screen: Ctrl+C may end the session normally.
            cancellation.Protect = false;

            if (filterTerm != null)
            {
                RenderMatchesTable(moduleResults, filterTerm, fullReport.TotalMatches);
            }

            RenderSummary(fullReport, modules.Length);

            // Interactive, opt-in, confirmed & logged removal — the find_trash payoff.
            // (Only meaningful when the hunt actually found traces of the target.)
            if (filterTerm != null && fullReport.TotalMatches > 0)
            {
                RunInteractiveCleanup(moduleResults, outputDir, stamp, filterTerm, cancellation);
            }

            AnsiConsole.WriteLine();
            bool exportReport = AnsiConsole.Prompt(
                Confirm($"[bold]{Markup.Escape(s.PromptExportReport)}[/]", defaultValue: false));
            if (exportReport)
            {
                if (!TryWriteReport(fullReport, txtFilePath, quiet: false))
                {
                    // The operator asked for a report that does not exist: that is a failure.
                    return ExitCodes.Failure;
                }
                AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandOk}]✓[/] [{WelcomeScreen.BrandDim}]{Markup.Escape(s.LblReport)}:[/] {Markup.Escape(txtFilePath)}");
            }

            return ExitCodeFor(worstStatus);
        }
        catch (OperationCanceledException)
        {
            if (quiet) Console.Error.WriteLine("[INFO] " + s.ScanCancelled);
            else
            {
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandWarn}]{Markup.Escape(s.ScanCancelled)}[/]");
            }
            return ExitCodes.Cancelled;
        }
    }

    /// <summary>A yes/no prompt whose keys follow the UI language (e.g. s/n in Portuguese).</summary>
    internal static ConfirmationPrompt Confirm(string markup, bool defaultValue)
    {
        var s = Loc.Current;
        return new ConfirmationPrompt(markup)
        {
            DefaultValue = defaultValue,
            Yes = char.ToLowerInvariant(s.AffirmativeKey[0]),
            No = char.ToLowerInvariant(s.NegativeKey[0]),
            InvalidChoiceMessage = $"[{WelcomeScreen.BrandAlert}]{Markup.Escape(s.InvalidChoice)}[/]",
        };
    }

    private static void RenderIntro(string machineName, string osVersion, DateTimeOffset startedAt, string? filterTerm, string outputDir)
    {
        var s = Loc.Current;
        WelcomeScreen.Show();

        // Every value here is machine/user supplied (host names, paths, the hunted name)
        // and may contain '[' or ']': it must be escaped before reaching Spectre markup.
        var grid = new Grid()
            .AddColumn(new GridColumn().NoWrap().PadRight(2))
            .AddColumn();

        void Row(string label, string value, string style = "white") =>
            grid.AddRow($"[{WelcomeScreen.BrandMuted}]{Markup.Escape(label)}[/]", $"[{style}]{Markup.Escape(value)}[/]");

        Row(s.LblTarget, filterTerm ?? s.FullTriage, filterTerm is null ? WelcomeScreen.BrandMuted : $"bold {WelcomeScreen.BrandAccent}");
        Row(s.LblHost, machineName);
        Row(s.LblOs, osVersion);
        Row(s.LblStart, startedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz"));
        Row(s.LblOutput, outputDir);

        AnsiConsole.Write(new Panel(grid)
        {
            Header = new PanelHeader($" [bold {WelcomeScreen.BrandAccent}]{Markup.Escape(string.Format(s.PanelHeaderHunter, AppVersion))}[/] "),
            Border = BoxBorder.Rounded,
            BorderStyle = Style.Parse(WelcomeScreen.BrandAccent),
            Padding = new Padding(2, 0, 2, 0),
        }.Expand());
        AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandDim}]{Markup.Escape(s.CtrlCHint)}[/]");
        AnsiConsole.WriteLine();
    }

    private static async Task<List<ModuleScanResult>> RunQuietAsync(
        IScanModule[] modules, IScanContext context, string? filterTerm, CancellationToken ct)
    {
        var results = new List<ModuleScanResult>(modules.Length);
        foreach (var module in modules)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            var result = await RunModuleSafelyAsync(module, context, ct);
            sw.Stop();
            results.Add(ProcessModuleResult(module.Name, result, sw.Elapsed, filterTerm));
        }
        return results;
    }

    private static async Task<List<ModuleScanResult>> RunWithProgressAsync(
        IScanModule[] modules, IScanContext context, string? filterTerm, CancellationToken ct)
    {
        var s = Loc.Current;
        var results = new List<ModuleScanResult>(modules.Length);
        int nameWidth = modules.Max(m => DisplayName(m.Name).Length) + 2;

        await AnsiConsole.Progress()
            .AutoClear(true)          // the per-module result lines stay; the bar goes away
            .HideCompleted(true)
            .Columns(
                new SpinnerColumn(),
                new TaskDescriptionColumn { Alignment = Justify.Left },
                new ProgressBarColumn { CompletedStyle = Style.Parse(WelcomeScreen.BrandAccent) },
                new PercentageColumn(),
                new ElapsedTimeColumn())
            .StartAsync(async ctx =>
            {
                string Describe(int index) =>
                    $"[{WelcomeScreen.BrandMuted}]{Markup.Escape(string.Format(s.ScanningFmt, index + 1, modules.Length, DisplayName(modules[index].Name)))}[/]";

                var task = ctx.AddTask(Describe(0), maxValue: modules.Length);

                for (int i = 0; i < modules.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var module = modules[i];
                    task.Description = Describe(i);

                    var sw = Stopwatch.StartNew();
                    var result = await RunModuleSafelyAsync(module, context, ct);
                    sw.Stop();

                    var modResult = ProcessModuleResult(module.Name, result, sw.Elapsed, filterTerm);
                    results.Add(modResult);
                    task.Increment(1);

                    AnsiConsole.MarkupLine(FormatModuleLine(modResult, filterTerm != null, nameWidth));
                }
            });

        return results;
    }

    private static string FormatModuleLine(ModuleScanResult m, bool hunting, int nameWidth)
    {
        var s = Loc.Current;
        string icon = m.Status switch
        {
            ScanStatus.Success => $"[{WelcomeScreen.BrandOk}]✓[/]",
            ScanStatus.PartialSuccess => $"[{WelcomeScreen.BrandWarn}]⚠[/]",
            ScanStatus.Failure => $"[{WelcomeScreen.BrandAlert}]✗[/]",
            _ => $"[{WelcomeScreen.BrandDim}]–[/]"
        };

        string name = Markup.Escape(DisplayName(m.ModuleName).PadRight(nameWidth));
        // Pad both words to the plural's width so the columns stay aligned.
        int findingsWidth = Math.Max(s.FindingOne.Length, s.FindingMany.Length);
        int tracesWidth = Math.Max(s.TraceOne.Length, s.TraceMany.Length);
        string findingsWord = Plural(m.TotalFindings, s.FindingOne, s.FindingMany).PadRight(findingsWidth);
        string collected = $"[{WelcomeScreen.BrandDim}]{m.TotalFindings,6} {Markup.Escape(findingsWord)}[/]";
        string traces = hunting
            ? (m.TotalMatches > 0
                ? $"  [bold {WelcomeScreen.BrandAccent}]{m.TotalMatches,4} {Markup.Escape(Plural(m.TotalMatches, s.TraceOne, s.TraceMany).PadRight(tracesWidth))}[/]"
                : $"  [{WelcomeScreen.BrandDim}]{"·",4} {new string(' ', tracesWidth)}[/]")
            : string.Empty;
        string errors = m.Errors.Count > 0
            ? $"  [{WelcomeScreen.BrandWarn}]{Markup.Escape(string.Format(s.ErrorsCountFmt, m.Errors.Count))}[/]"
            : string.Empty;
        string time = $"  [{WelcomeScreen.BrandDim}]{m.ModuleDuration.TotalSeconds,5:F1}s[/]";

        return $"  {icon}  {name}{collected}{traces}{time}{errors}";
    }

    /// <summary>
    /// Executes a module, converting any unhandled exception into a Failure result so a
    /// single faulty module can never abort the whole hunt. Cancellation still propagates —
    /// including when a module swallowed it internally and returned normally.
    /// </summary>
    internal static async Task<IScanResult> RunModuleSafelyAsync(IScanModule module, IScanContext context, CancellationToken ct)
    {
        IScanResult result;
        try
        {
            result = await module.RunAsync(context, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result = new FaultedScanResult(module.Name, $"Module crashed: {ex.GetType().Name}: {ex.Message}");
        }

        ct.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Minimal Failure result used when a module throws unexpectedly.</summary>
    private sealed class FaultedScanResult : IScanResult
    {
        public FaultedScanResult(string moduleName, string error)
        {
            ModuleName = moduleName;
            Errors = new[] { error };
        }

        public string ModuleName { get; }
        public ScanStatus Status => ScanStatus.Failure;
        public DateTimeOffset CompletedAtUtc { get; } = DateTimeOffset.UtcNow;
        public IReadOnlyList<ScanFinding> Findings { get; } = Array.Empty<ScanFinding>();
        public IReadOnlyList<string> Errors { get; }
        public IReadOnlyDictionary<string, string> Metadata { get; } =
            new Dictionary<string, string>();
    }

    /// <summary>
    /// Renders the matched traces as a compact Spectre table — the find_trash payoff.
    /// </summary>
    private static void RenderMatchesTable(IReadOnlyList<ModuleScanResult> moduleResults, string filterTerm, int totalMatches)
    {
        var s = Loc.Current;
        AnsiConsole.WriteLine();
        if (totalMatches == 0)
        {
            AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandMuted}]{Markup.Escape(string.Format(s.NoTracesFoundFmt, filterTerm))}[/]");
            return;
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey39)
            .Expand()
            .Title($"[bold {WelcomeScreen.BrandAccent}]{Markup.Escape(string.Format(s.MatchesTitleFmt, filterTerm))}[/]")
            .AddColumn(new TableColumn($"[{WelcomeScreen.BrandAccent}]{Markup.Escape(s.ColTechnique)}[/]").NoWrap())
            .AddColumn(new TableColumn($"[{WelcomeScreen.BrandAccent}]{Markup.Escape(s.ColCategory)}[/]").NoWrap())
            .AddColumn(new TableColumn($"[{WelcomeScreen.BrandAccent}]{Markup.Escape(s.ColArtifact)}[/]").NoWrap())
            .AddColumn(new TableColumn($"[{WelcomeScreen.BrandAccent}]{Markup.Escape(s.ColWhen)}[/]").NoWrap());

        const int maxRows = 60; // keep the console readable; the .txt has the full set
        var rows = moduleResults
            .SelectMany(m => m.MatchedFindings.Select(f => (Technique: DisplayName(m.ModuleName), Finding: f)))
            .Take(maxRows)
            .Select(r => (r.Technique, Category: s.CategoryLabel(r.Finding.Category), r.Finding))
            .ToList();
        int shown = rows.Count;

        // Paths never wrap mid-word: they are shortened in the middle instead, so the drive
        // and the file name both stay visible. 13 = table borders + cell padding.
        const int whenWidth = 16;
        int techniqueWidth = Math.Max(s.ColTechnique.Length, rows.Max(r => r.Technique.Length));
        int categoryWidth = Math.Max(s.ColCategory.Length, rows.Max(r => r.Category.Length));
        int artifactWidth = Math.Max(30, AnsiConsole.Profile.Width - techniqueWidth - categoryWidth - whenWidth - 13);

        foreach (var (technique, category, f) in rows)
        {
            string when = f.TimestampUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "-";
            bool suspicious = f.RawValue?.Contains("SUSPICIOUS", StringComparison.Ordinal) == true;
            string artifact = ShortenMiddle(f.Description, suspicious ? artifactWidth - 2 : artifactWidth);

            table.AddRow(
                Markup.Escape(technique),
                $"[{WelcomeScreen.BrandMuted}]{Markup.Escape(category)}[/]",
                suspicious
                    ? $"[{WelcomeScreen.BrandWarn}]⚑ {Markup.Escape(artifact)}[/]"
                    : Markup.Escape(artifact),
                $"[{WelcomeScreen.BrandDim}]{when}[/]");
        }

        AnsiConsole.Write(table);
        if (totalMatches > shown)
        {
            AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandDim}]{Markup.Escape(string.Format(s.MoreTracesFmt, totalMatches - shown))}[/]");
        }
    }

    internal static string Plural(int count, string one, string many) => count == 1 ? one : many;

    /// <summary>
    /// Fits <paramref name="text"/> into <paramref name="max"/> characters. Paths lose their
    /// middle folders ("C:\Program Files\…\app.exe") so the root and the file name survive;
    /// other text is cut at the end.
    /// </summary>
    internal static string ShortenMiddle(string text, int max)
    {
        if (text.Length <= max) return text;
        if (max < 8) return text[..Math.Max(0, max - 1)] + "…";

        int lastSep = text.LastIndexOf('\\');
        string tail = lastSep >= 0 ? text[(lastSep + 1)..] : string.Empty;
        if (lastSep < 1 || tail.Length == 0 || tail.Length > max - 6)
            return text[..(max - 1)] + "…";

        // Keep as many leading folders as fit, cutting the head on a separator.
        int headRoom = max - tail.Length - 2; // "…\"
        int cut = text.LastIndexOf('\\', Math.Min(headRoom - 1, lastSep - 1));
        string head = cut >= 2 ? text[..(cut + 1)] : text[..headRoom];
        return head + "…\\" + tail;
    }

    /// <summary>Why nothing was offered for removal, grouped so the operator knows what to do.</summary>
    private static void ExplainNothingRemovable(IReadOnlyList<ModuleScanResult> moduleResults)
    {
        var s = Loc.Current;
        var matched = moduleResults.SelectMany(m => m.MatchedFindings).ToList();
        int execution = matched.Count(f => f.Category == "ExecutionEvidence");
        int hints = matched.Count(f => f.Category is "FilesystemTraceHint" or "FilesystemTrace" or "File");
        int other = matched.Count - execution - hints;

        AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandMuted}]{Markup.Escape(s.NothingRemovableHeader)}[/]");
        if (execution > 0)
            AnsiConsole.MarkupLine($"    [{WelcomeScreen.BrandDim}]· {Markup.Escape(string.Format(s.KeptExecutionFmt, execution))}[/]");
        if (hints > 0)
            AnsiConsole.MarkupLine($"    [{WelcomeScreen.BrandWarn}]· {Markup.Escape(string.Format(s.KeptHintFmt, hints))}[/]");
        if (other > 0)
            AnsiConsole.MarkupLine($"    [{WelcomeScreen.BrandDim}]· {Markup.Escape(string.Format(s.KeptOtherFmt, other))}[/]");
    }

    private static void RenderSummary(FullScanReport report, int techniques)
    {
        var s = Loc.Current;
        var worstStatus = report.WorstStatus;
        string color = worstStatus switch
        {
            ScanStatus.Success => WelcomeScreen.BrandOk,
            ScanStatus.PartialSuccess => WelcomeScreen.BrandWarn,
            ScanStatus.Failure => WelcomeScreen.BrandAlert,
            _ => WelcomeScreen.BrandDim
        };

        int errors = report.ModuleResults.Sum(m => m.Errors.Count);

        var summary = new Grid().AddColumn(new GridColumn().NoWrap().PadRight(2)).AddColumn();
        summary.AddRow($"[{WelcomeScreen.BrandMuted}]{Markup.Escape(s.LblTechniques)}[/]",
            $"{techniques}  [{WelcomeScreen.BrandDim}]·[/]  {report.Duration.TotalSeconds:F1}s");
        summary.AddRow($"[{WelcomeScreen.BrandMuted}]{Markup.Escape(s.RptFindings)}[/]", $"{report.TotalFindings}");
        if (report.FilterTerm != null)
        {
            summary.AddRow($"[{WelcomeScreen.BrandMuted}]{Markup.Escape(s.LblTraces)}[/]", report.TotalMatches > 0
                ? string.Format(Markup.Escape(s.TracesOfFmt), $"[bold {WelcomeScreen.BrandAccent}]{report.TotalMatches}[/]", $"[white]{Markup.Escape(report.FilterTerm)}[/]")
                : $"[{WelcomeScreen.BrandMuted}]{Markup.Escape(string.Format(s.NoTracesOfFmt, report.FilterTerm))}[/]");
        }
        summary.AddRow($"[{WelcomeScreen.BrandMuted}]{Markup.Escape(s.LblStatus)}[/]",
            $"[bold {color}]{LocalizedStatus(worstStatus)}[/]" +
            (errors > 0 ? $"  [{WelcomeScreen.BrandDim}]({Markup.Escape(string.Format(s.ErrorsCountFmt, errors))})[/]" : string.Empty));

        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Panel(summary)
        {
            Header = new PanelHeader($" [bold {WelcomeScreen.BrandAccent}]{Markup.Escape(s.SummaryHeader)}[/] "),
            Border = BoxBorder.Rounded,
            BorderStyle = Style.Parse(WelcomeScreen.BrandAccent),
            Padding = new Padding(2, 1, 2, 1),
        });

        if (worstStatus is ScanStatus.PartialSuccess or ScanStatus.Failure)
        {
            AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandDim}]{Markup.Escape(s.PartialHint)}[/]");
        }
    }

    private static string LocalizedStatus(ScanStatus status)
    {
        var s = Loc.Current;
        return Markup.Escape(status switch
        {
            ScanStatus.Success => s.StatusSuccess,
            ScanStatus.PartialSuccess => s.StatusPartial,
            ScanStatus.Failure => s.StatusFailure,
            _ => s.StatusSkipped
        });
    }

    private static bool TryWriteReport(FullScanReport report, string txtFilePath, bool quiet)
    {
        try
        {
            GhostTrace.Core.Reporting.TxtReportWriter.Write(report, txtFilePath);
            return true;
        }
        catch (Exception ex)
        {
            string msg = string.Format(Loc.Current.ReportWriteWarnFmt, ex.Message);
            if (quiet) Console.Error.WriteLine("[ERROR] " + msg);
            else AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandWarn}]{Markup.Escape(msg)}[/]");
            return false;
        }
    }

    /// <summary>
    /// Interactive, opt-in, confirmed in-app removal of the leftover traces, with a
    /// written action log. Replaces the old generated cleanup .ps1.
    /// </summary>
    private static void RunInteractiveCleanup(
        IReadOnlyList<ModuleScanResult> moduleResults,
        string outputDir,
        string stamp,
        string filterTerm,
        ConsoleCancellationScope cancellation)
    {
        var s = Loc.Current;
        var removable = TraceCleaner.Collect(moduleResults, filterTerm);

        AnsiConsole.WriteLine();
        if (removable.Count == 0)
        {
            ExplainNothingRemovable(moduleResults);
            return;
        }

        bool wantRemove = AnsiConsole.Prompt(
            Confirm($"[bold]{Markup.Escape(string.Format(s.PromptRemoveFmt, filterTerm))}[/] [{WelcomeScreen.BrandDim}]{Markup.Escape(string.Format(s.RemovableCountFmt, removable.Count))}[/]",
                defaultValue: false));
        if (!wantRemove) return;

        var prompt = new MultiSelectionPrompt<TraceCleaner.RemovableTrace>()
            .Title($"  [bold]{Markup.Escape(s.SelectToRemove)}[/] [{WelcomeScreen.BrandDim}]({Markup.Escape(s.SelectHint)})[/]")
            .NotRequired()
            .PageSize(15)
            .HighlightStyle(Style.Parse($"black on {WelcomeScreen.BrandAccent}"))
            .MoreChoicesText($"  [{WelcomeScreen.BrandDim}]{Markup.Escape(s.MoreChoices)}[/]")
            .InstructionsText($"  [{WelcomeScreen.BrandDim}]{Markup.Escape(s.MultiSelectInstr)}[/]")
            .UseConverter(t =>
            {
                string kindColor = t.IsRegistry ? WelcomeScreen.BrandWarn : WelcomeScreen.BrandAccent;
                string kind = LocalizedKind(t, s);
                return $"[{kindColor}]{Markup.Escape(kind.PadRight(9))}[/] {Markup.Escape(t.Display)}";
            });

        foreach (var t in removable) prompt.AddChoice(t); // nothing pre-selected (destructive)

        var selected = AnsiConsole.Prompt(prompt);
        if (selected.Count == 0)
        {
            AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandDim}]{Markup.Escape(s.NothingSelected)}[/]");
            return;
        }

        // Recap exactly what will be deleted before asking for the typed confirmation.
        AnsiConsole.WriteLine();
        foreach (var t in selected)
        {
            AnsiConsole.MarkupLine($"    [{WelcomeScreen.BrandAlert}]−[/] [{WelcomeScreen.BrandDim}]{Markup.Escape(LocalizedKind(t, s).PadRight(9))}[/] {Markup.Escape(t.Display)}");
        }
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"  [bold {WelcomeScreen.BrandAlert}]{Markup.Escape(s.Warning)}[/] {Markup.Escape(string.Format(s.WarnDeleteFmt, selected.Count))}");
        string confirm = AnsiConsole.Prompt(
            new TextPrompt<string>($"  {Markup.Escape(string.Format(s.TypeToConfirmFmt, s.ConfirmWord))}")
                .AllowEmpty());
        if (!IsConfirmation(confirm, s.ConfirmWord))
        {
            AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandDim}]{Markup.Escape(s.Cancelled)}[/]");
            return;
        }

        int removed = 0, skipped = 0, errored = 0;
        var log = new List<string>();
        string logPath = Path.Combine(outputDir, $"ghosttrace-cleanup-log-{stamp}.txt");
        AnsiConsole.WriteLine();

        // Deletions must never be interrupted half-way: Ctrl+C is ignored until they end.
        cancellation.Protect = true;
        try
        {
            foreach (var t in selected)
            {
                var outcome = TraceCleaner.Remove(t);
                (string tag, string color) = outcome.Status switch
                {
                    TraceCleaner.CleanupStatus.Removed => (s.TagRemoved, WelcomeScreen.BrandOk),
                    TraceCleaner.CleanupStatus.Skipped => (s.TagSkipped, WelcomeScreen.BrandDim),
                    _ => (s.TagError, WelcomeScreen.BrandAlert)
                };
                if (outcome.Status == TraceCleaner.CleanupStatus.Removed) removed++;
                else if (outcome.Status == TraceCleaner.CleanupStatus.Skipped) skipped++;
                else errored++;

                AnsiConsole.MarkupLine($"  [{color}][[{Markup.Escape(tag)}]][/] {Markup.Escape(outcome.Message)}");
                log.Add($"[{tag}] {outcome.Message}");
            }

            // Always record what was actually done — accountability for a destructive
            // action. Still protected: Ctrl+C must not lose the log of completed deletions.
            try
            {
                Directory.CreateDirectory(outputDir);
                var header = new[]
                {
                    s.LogTitle,
                    $"{s.LogGenerated} : {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}",
                    $"{s.LogHost} : {Environment.MachineName}",
                    $"{s.LogTarget} : {filterTerm}",
                    string.Format(s.LogCounts, removed, skipped, errored),
                    new string('=', 60),
                };
                File.WriteAllLines(logPath, header.Concat(log));
            }
            catch (Exception ex)
            {
                AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandWarn}]{Markup.Escape(string.Format(s.ReportWriteWarnFmt, ex.Message))}[/]");
                logPath = string.Empty;
            }
        }
        finally
        {
            cancellation.Protect = false;
        }

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"  [white]{Markup.Escape(string.Format(s.CleanupSummaryFmt, removed, skipped, errored))}[/]");
        if (!string.IsNullOrEmpty(logPath))
            AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandDim}]{Markup.Escape(s.LblLog)}:[/] {Markup.Escape(logPath)}");
    }

    /// <summary>
    /// Typed confirmation check. Accepts the localized word with or without diacritics
    /// (e.g. "SÍ" or "SI") so a keyboard without accents can still confirm.
    /// </summary>
    internal static bool IsConfirmation(string? typed, string confirmWord)
    {
        if (string.IsNullOrWhiteSpace(typed)) return false;
        static string Fold(string v) => new string(v.Trim().Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .ToArray()).ToUpperInvariant();
        return Fold(typed) == Fold(confirmWord);
    }

    private static string LocalizedKind(TraceCleaner.RemovableTrace t, LocaleStrings s)
    {
        if (t.IsRegistry) return s.KindRegistry;
        return t.IsDirectory ? s.KindFolder : s.KindFile;
    }

    internal static ModuleScanResult ProcessModuleResult(string moduleName, IScanResult result, TimeSpan duration, string? filterTerm)
    {
        var unmatched = new List<ScanFinding>();
        var matched = new List<ScanFinding>();

        foreach (var f in result.Findings)
        {
            if (filterTerm != null && IsMatch(f, filterTerm))
            {
                matched.Add(f);
            }
            else
            {
                unmatched.Add(f);
            }
        }

        return new ModuleScanResult
        {
            ModuleName = moduleName,
            Status = result.Status,
            TotalFindings = result.Findings.Count,
            TotalMatches = matched.Count,
            ModuleDuration = duration,
            Findings = unmatched.AsReadOnly(),
            MatchedFindings = matched.AsReadOnly(),
            Errors = result.Errors
        };
    }

    internal static bool IsMatch(ScanFinding f, string filter)
    {
        if (string.IsNullOrEmpty(filter)) return false;
        return (!string.IsNullOrEmpty(f.Description) && f.Description.Contains(filter, StringComparison.OrdinalIgnoreCase)) ||
               (!string.IsNullOrEmpty(f.Source) && f.Source.Contains(filter, StringComparison.OrdinalIgnoreCase)) ||
               (!string.IsNullOrEmpty(f.RawValue) && f.RawValue.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Context for the standardised hunt. Exposes the hunted software name via
    /// <c>GetOption("targetName")</c> so name-aware modules (e.g. the filesystem trace
    /// search) can target their work instead of enumerating the entire disk.
    /// </summary>
    private sealed class HuntScanContext : IScanContext
    {
        private readonly string? _targetName;

        public HuntScanContext(DateTimeOffset startedAtUtc, string? targetName)
        {
            StartedAtUtc = startedAtUtc;
            _targetName = targetName;
        }

        public string ModuleName => "ScanCommand";
        public Guid ScanId { get; } = Guid.NewGuid();
        public DateTimeOffset StartedAtUtc { get; }

        public string? GetOption(string key) =>
            string.Equals(key, "targetName", StringComparison.OrdinalIgnoreCase) ? _targetName : null;
    }
}
