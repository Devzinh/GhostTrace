using System;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using GhostTrace.CLI.Commands;
using GhostTrace.Core.Localization;
using Spectre.Console;

namespace GhostTrace.CLI.Tui;

[SupportedOSPlatform("windows")]
public static class MainMenu
{
    private enum MenuChoice
    {
        HuntTraces,
        Update,
        About,
        Exit
    }

    private sealed record MenuItem(MenuChoice Choice, string Icon, string Title, string Description);

    private static MenuItem[] BuildItems()
    {
        var s = Loc.Current;
        return new[]
        {
            new MenuItem(MenuChoice.HuntTraces, "◎", s.MenuHuntTitle, s.MenuHuntDesc),
            new MenuItem(MenuChoice.Update,     "↻", s.MenuUpdateTitle, s.MenuUpdateDesc),
            new MenuItem(MenuChoice.About,      "ⓘ", s.MenuAboutTitle, s.MenuAboutDesc),
            new MenuItem(MenuChoice.Exit,       "⏻", s.MenuExitTitle, s.MenuExitDesc),
        };
    }

    public static async Task RunAsync()
    {
        while (true)
        {
            var s = Loc.Current;
            AnsiConsole.Clear();
            WelcomeScreen.Show();

            var selected = AnsiConsole.Prompt(
                new SelectionPrompt<MenuItem>()
                    .Title($"  [bold]{Markup.Escape(s.MenuMainTitle)}[/]  [{WelcomeScreen.BrandDim}]· {Markup.Escape(s.MenuChooseAction)}[/]")
                    .WrapAround()
                    .PageSize(10)
                    .HighlightStyle(Style.Parse($"black on {WelcomeScreen.BrandAccent}"))
                    .UseConverter(item =>
                        $"  [{WelcomeScreen.BrandAccent}]{item.Icon}[/]  " +
                        $"[bold]{Markup.Escape(item.Title.PadRight(28))}[/] " +
                        $"[{WelcomeScreen.BrandDim}]{Markup.Escape(item.Description)}[/]")
                    .AddChoices(BuildItems()));

            AnsiConsole.WriteLine();

            if (selected.Choice == MenuChoice.Exit)
            {
                Goodbye();
                return;
            }

            if (selected.Choice == MenuChoice.Update)
            {
                int result = await UpdateCommand.RunAsync(checkOnly: false, assumeYes: false, CancellationToken.None);
                // The installer was started: close so it can replace this executable.
                if (result == UpdateCommand.ExitCodes.Ok && UpdateCommand.InstallerStarted) return;

                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandDim}]{Markup.Escape(s.PressAnyKey)}[/]");
                Console.ReadKey(intercept: true);
                continue;
            }

            if (selected.Choice == MenuChoice.About)
            {
                AboutScreen.Show();
                continue;
            }

            await HuntTracesAsync();

            AnsiConsole.WriteLine();
            bool another = AnsiConsole.Prompt(
                ScanCommand.Confirm($"[bold]{Markup.Escape(s.PromptAnotherSearch)}[/]", defaultValue: true));

            if (!another)
            {
                Goodbye();
                return;
            }
        }
    }

    private static async Task HuntTracesAsync()
    {
        var s = Loc.Current;
        string term = AnsiConsole.Prompt(
            new TextPrompt<string>(
                $"[bold]{Markup.Escape(s.PromptSoftwareName)}[/] [{WelcomeScreen.BrandDim}]({Markup.Escape(s.PromptSoftwareNameHint)})[/]:")
                .Validate(v => ScanCommand.NormalizeFilter(v) is not null
                    ? ValidationResult.Success()
                    : ValidationResult.Error($"  [{WelcomeScreen.BrandAlert}]✗ {Markup.Escape(s.ErrorEmptyName)}[/]")));

        string outputDir = PromptOutputDir();

        // Start the hunt on a clean screen (the scan draws its own header).
        AnsiConsole.Clear();

        // The scan shows the traces, then offers interactive removal + an optional report.
        await ScanCommand.ExecuteScanAsync(
            filterTerm: term,
            outputDir: outputDir,
            quiet: false);
    }

    private static string PromptOutputDir()
    {
        var s = Loc.Current;
        // Default to a user-writable reports folder rather than the install directory
        // (the Start-Menu shortcut runs with CWD = Program Files\GhostTrace).
        string defaultDir = DefaultReportsDirectory();
        return AnsiConsole.Prompt(
            new TextPrompt<string>(
                $"[bold]{Markup.Escape(s.PromptOutputDir)}[/] [{WelcomeScreen.BrandDim}]({Markup.Escape(s.EnterEquals)} {Markup.Escape(defaultDir)})[/]:")
                .AllowEmpty()
                .DefaultValue(defaultDir)
                .HideDefaultValue());
    }

    private static string DefaultReportsDirectory()
    {
        try
        {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (!string.IsNullOrEmpty(docs))
                return System.IO.Path.Combine(docs, "GhostTrace");
        }
        catch { /* fall through */ }
        return Environment.CurrentDirectory;
    }

    private static void Goodbye()
    {
        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Rule().RuleStyle(WelcomeScreen.BrandAccent));
        AnsiConsole.MarkupLine($"  [{WelcomeScreen.BrandMuted}]{Markup.Escape(Loc.Current.Goodbye)}[/]");
    }
}
