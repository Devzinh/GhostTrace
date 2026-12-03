using System.Runtime.Versioning;
using GhostTrace.CLI.Commands;
using GhostTrace.Core.Localization;
using Xunit;

namespace GhostTrace.Tests.Unit.Cli;

[SupportedOSPlatform("windows")]
public class ConsoleWordingTests
{
    [Fact]
    public void ShortenMiddle_KeepsRootAndFileName()
    {
        const string path = @"C:\Program Files\Netease\MuMuPlayerGlobal-12.0\nx_main\MuMuStatisticsReporter.exe";

        string shortened = ScanCommand.ShortenMiddle(path, 60);

        Assert.True(shortened.Length <= 60, shortened);
        Assert.StartsWith(@"C:\Program Files\", shortened);
        Assert.EndsWith(@"\…\MuMuStatisticsReporter.exe", shortened);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(35)]
    [InlineData(79)]
    public void ShortenMiddle_NeverExceedsTheWidth(int max)
    {
        const string path = @"C:\Users\someone\AppData\Roaming\Netease\MuMuPlayerGlobal-12.0-backup.7z";
        Assert.True(ScanCommand.ShortenMiddle(path, max).Length <= max);
    }

    [Fact]
    public void ShortenMiddle_LeavesShortTextAlone()
    {
        Assert.Equal(@"C:\ProgramData\.MUMUNX", ScanCommand.ShortenMiddle(@"C:\ProgramData\.MUMUNX", 40));
    }

    [Fact]
    public void ShortenMiddle_CutsPlainTextAtTheEnd()
    {
        string text = new('x', 50);
        Assert.Equal(new string('x', 19) + "…", ScanCommand.ShortenMiddle(text, 20));
    }

    [Theory]
    [InlineData(0, "rastros")]
    [InlineData(1, "rastro")]
    [InlineData(2, "rastros")]
    public void Plural_PicksTheRightForm(int count, string expected)
    {
        Assert.Equal(expected, ScanCommand.Plural(count, "rastro", "rastros"));
    }

    [Fact]
    public void CategoryLabel_IsLocalizedWithFallback()
    {
        var pt = Loc.Portuguese;
        Assert.Equal("Execução", pt.CategoryLabel("ExecutionEvidence"));
        Assert.Equal("Pista no disco", pt.CategoryLabel("FilesystemTraceHint"));
        Assert.Equal("ASEP", pt.CategoryLabel("AsepWinlogon"));
        Assert.Equal("SomethingNew", pt.CategoryLabel("SomethingNew"));
        Assert.Equal("Execution", new LocaleStrings().CategoryLabel("ExecutionEvidence"));
    }
}
