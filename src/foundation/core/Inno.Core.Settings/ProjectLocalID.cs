using System;

namespace Inno.Core.Settings;

/// <summary>
/// Stores the project-independent portion of one project-scoped identity.
/// </summary>
public readonly record struct ProjectLocalID
{
    /// <summary>
    /// Creates a portable local identity.
    /// </summary>
    /// <param name="value">
    /// Lowercase ASCII local namespace segments.
    /// </param>
    public ProjectLocalID(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string normalized = value.Trim();
        var names = new ProjectName();
        names.ValidatePortable(normalized, "Project-local ID", nameof(value));
        this.value = normalized;
    }

    /// <summary>
    /// Gets the canonical local identity text.
    /// </summary>
    public string value { get; }

    /// <summary>
    /// Formats the canonical local identity.
    /// </summary>
    /// <returns>
    /// The canonical local identity text.
    /// </returns>
    public override string ToString() => value ?? string.Empty;
}
