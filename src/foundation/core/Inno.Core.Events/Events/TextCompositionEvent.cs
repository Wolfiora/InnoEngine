using Inno.Core.Input;

namespace Inno.Core.Events;

/// <summary>
/// Announces an input-method composition update. It never commits text or activates a shortcut.
/// </summary>
/// <param name="windowID">
/// The source window.
/// </param>
/// <param name="composition">
/// Owned uncommitted text, or null to cancel the active composition.
/// </param>
public sealed class TextCompositionEvent(
    uint windowID,
    TextComposition? composition
) : Event
{
    /// <summary>
    /// Gets the source window.
    /// </summary>
    public uint windowID { get; } = windowID;

    /// <summary>
    /// Gets the immutable composition, or null when it ended without a commit.
    /// </summary>
    public TextComposition? composition { get; } = composition;
}
