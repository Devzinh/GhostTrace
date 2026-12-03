namespace GhostTrace.CLI.Runtime;

/// <summary>
/// Turns Ctrl+C into cooperative cancellation for the lifetime of a command, instead of
/// letting the runtime kill the process mid-operation (which could leave a half-written
/// report or interrupt a cleanup in progress). Set <see cref="Protect"/> to <c>false</c>
/// to restore the default Ctrl+C behaviour while only harmless prompts are on screen.
/// </summary>
internal sealed class ConsoleCancellationScope : IDisposable
{
    private readonly CancellationTokenSource _cts;

    public ConsoleCancellationScope(CancellationToken outer = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        Console.CancelKeyPress += OnCancelKeyPress;
    }

    public CancellationToken Token => _cts.Token;

    /// <summary>When true (default), Ctrl+C requests cancellation instead of exiting.</summary>
    public bool Protect { get; set; } = true;

    private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
    {
        if (!Protect) return;
        e.Cancel = true;
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        Console.CancelKeyPress -= OnCancelKeyPress;
        _cts.Dispose();
    }
}
