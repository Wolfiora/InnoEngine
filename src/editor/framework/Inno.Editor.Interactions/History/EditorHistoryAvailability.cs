using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes whether a history change can currently move in one direction.
/// </summary>
public readonly record struct EditorHistoryAvailability
{
    /// <summary>
    /// Creates an available transition result.
    /// </summary>
    public EditorHistoryAvailability()
        : this(true, string.Empty) {}

    /// <summary>
    /// Creates an unavailable transition result.
    /// </summary>
    /// <param name="message">
    /// The non-empty diagnostic explaining why the transition is unavailable.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="message"/> is empty.
    /// </exception>
    public EditorHistoryAvailability(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        this = new EditorHistoryAvailability(false, message);
    }

    private EditorHistoryAvailability(
        bool isAvailable,
        string message
    ) {
        this.isAvailable = isAvailable;
        this.message = message;
    }

    /// <summary>
    /// Gets whether the requested transition is currently available.
    /// </summary>
    public bool isAvailable { get; }

    /// <summary>
    /// Gets the diagnostic explaining why the transition is unavailable, or an empty string when available.
    /// </summary>
    public string message { get; }
}
