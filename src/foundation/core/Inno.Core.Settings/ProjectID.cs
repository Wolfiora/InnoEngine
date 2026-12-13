using System;

namespace Inno.Core.Settings;

/// <summary>
/// Identifies one project namespace used to qualify project-authored logical names.
/// </summary>
public readonly record struct ProjectID
{
    /// <summary>
    /// Creates a portable project identifier.
    /// </summary>
    /// <param name="value">
    /// Lowercase ASCII namespace segments.
    /// </param>
    public ProjectID(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string normalized = value.Trim();
        var names = new ProjectName();
        names.ValidatePortable(normalized, "Project ID", nameof(value));
        this.value = normalized;
    }

    /// <summary>
    /// Gets the canonical identifier text.
    /// </summary>
    public string value { get; }

    /// <summary>
    /// Gets whether the value contains a usable identifier.
    /// </summary>
    public bool isValid => !string.IsNullOrEmpty(value);

    /// <summary>
    /// Qualifies a local project name beneath this project namespace.
    /// </summary>
    /// <param name="name">
    /// The portable local name.
    /// </param>
    /// <returns>
    /// The complete project-scoped identity.
    /// </returns>
    public ProjectScopedID Qualify(ProjectLocalID name) => new(this, name);

    /// <summary>
    /// Formats the canonical identifier.
    /// </summary>
    /// <returns>
    /// The canonical identifier text.
    /// </returns>
    public override string ToString() => value ?? string.Empty;
}
