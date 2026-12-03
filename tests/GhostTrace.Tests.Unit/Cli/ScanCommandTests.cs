using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using GhostTrace.CLI.Commands;
using GhostTrace.Core.Abstractions;
using GhostTrace.Core.Enums;
using GhostTrace.Core.Models;
using GhostTrace.Modules.Common;
using Xunit;

namespace GhostTrace.Tests.Unit.Cli;

[SupportedOSPlatform("windows")]
public class ScanCommandTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("\"\"", null)]
    [InlineData("  nvidia ", "nvidia")]
    [InlineData("\"Adobe Reader\"", "Adobe Reader")]
    public void NormalizeFilter_TrimsAndMapsBlankToFullTriage(string? input, string? expected)
    {
        Assert.Equal(expected, ScanCommand.NormalizeFilter(input));
    }

    [Fact]
    public void IsMatch_EmptyFilter_NeverMatches()
    {
        // An empty filter used to match every finding ("x".Contains("") is true),
        // which turned a blank --name into "everything is a trace".
        var f = new ScanFinding("Cat", "anything", "anywhere", RawValue: "raw");
        Assert.False(ScanCommand.IsMatch(f, string.Empty));
        Assert.True(ScanCommand.IsMatch(f, "ANY"));
    }

    [Theory]
    [InlineData(ScanStatus.Success, 0)]
    [InlineData(ScanStatus.Skipped, 0)]
    [InlineData(ScanStatus.PartialSuccess, 1)]
    [InlineData(ScanStatus.Failure, 2)]
    public void ExitCodeFor_MapsDocumentedCodes(ScanStatus status, int expected)
    {
        Assert.Equal(expected, ScanCommand.ExitCodeFor(status));
    }

    [Theory]
    [InlineData("SIM", "SIM", true)]
    [InlineData("sim", "SIM", true)]
    [InlineData(" si ", "SÍ", true)]   // keyboard without accents
    [InlineData("SÍ", "SÍ", true)]
    [InlineData("yes", "SIM", false)]
    [InlineData("", "YES", false)]
    [InlineData(null, "YES", false)]
    public void IsConfirmation_IgnoresCaseAndDiacritics(string? typed, string word, bool expected)
    {
        Assert.Equal(expected, ScanCommand.IsConfirmation(typed, word));
    }

    [Fact]
    public void DisplayName_StripsModuleSuffix()
    {
        Assert.Equal("Persistence", ScanCommand.DisplayName("PersistenceScanModule"));
        Assert.Equal("EchoModule", ScanCommand.DisplayName("EchoModule"));
    }

    [Fact]
    public void Parse_ReadsNameAliasOutputAndQuiet()
    {
        var command = new ScanCommand();
        var result = command.Parse(new[] { "--filter", "steam", "--output", "C:\\Cases", "--quiet" });

        Assert.Empty(result.Errors);
        Assert.Equal("steam", result.GetValue<string?>("--name"));
        Assert.Equal("C:\\Cases", result.GetValue<string>("--output"));
        Assert.True(result.GetValue<bool>("--quiet"));
    }

    [Fact]
    public void Parse_OutputDefaultsToCurrentDirectory()
    {
        var result = new ScanCommand().Parse(Array.Empty<string>());

        Assert.Empty(result.Errors);
        Assert.Null(result.GetValue<string?>("--name"));
        Assert.Equal(Environment.CurrentDirectory, result.GetValue<string>("--output"));
    }

    [Fact]
    public void CorrelateCommand_RequiresOutput()
    {
        var command = ScanTasksCorrelateJsonCommand.Create();
        Assert.NotEmpty(command.Parse(Array.Empty<string>()).Errors);
        Assert.Empty(command.Parse(new[] { "--output", "report.json" }).Errors);
    }

    [Fact]
    public async Task RunModuleSafely_ModuleThatThrows_BecomesFailureResult()
    {
        var result = await ScanCommand.RunModuleSafelyAsync(new ThrowingModule(), new TestContext(), CancellationToken.None);

        Assert.Equal(ScanStatus.Failure, result.Status);
        Assert.Contains("boom", result.Errors[0]);
    }

    [Fact]
    public async Task RunModuleSafely_ModuleThatSwallowsCancellation_StillCancelsTheHunt()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ScanCommand.RunModuleSafelyAsync(new SwallowingModule(), new TestContext(), cts.Token));
    }

    private sealed class ThrowingModule : IScanModule
    {
        public string Name => "ThrowingModule";
        public Task<IScanResult> RunAsync(IScanContext context, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("boom");
    }

    /// <summary>Simulates a module whose catch-all handler eats the cancellation.</summary>
    private sealed class SwallowingModule : IScanModule
    {
        public string Name => "SwallowingModule";
        public Task<IScanResult> RunAsync(IScanContext context, CancellationToken cancellationToken = default)
        {
            var builder = new ScanResultBuilder(Name);
            try { cancellationToken.ThrowIfCancellationRequested(); }
            catch (Exception ex) { builder.AddError(ex.Message); }
            return Task.FromResult(builder.Build());
        }
    }

    private sealed class TestContext : IScanContext
    {
        public string ModuleName => "Test";
        public Guid ScanId { get; } = Guid.NewGuid();
        public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;
        public string? GetOption(string key) => null;
    }
}
