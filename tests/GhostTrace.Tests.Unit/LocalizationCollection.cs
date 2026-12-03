namespace GhostTrace.Tests.Unit;

/// <summary>
/// <see cref="GhostTrace.Core.Localization.Loc"/> holds the active language in static
/// state. Tests that switch it, or that assert on localized output, share this collection
/// so xUnit never runs them in parallel with each other.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LocalizationCollection
{
    public const string Name = "Localization (static state)";
}
