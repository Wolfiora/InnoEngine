using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Declares a read-only Editor query that UI, plugins and automation discover through the active extension catalog.
/// </summary>
/// <remarks>
/// The declaring type derives from <see cref="EditorQuery"/>. Identifiers are unique within one catalog generation.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class EditorQueryAttribute : Attribute
{
    /// <summary>
    /// Declares the stable query identifier.
    /// </summary>
    /// <param name="query">
    /// Nonblank owner-qualified identifier, such as <c>scene/objects</c>.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The identifier is blank.
    /// </exception>
    public EditorQueryAttribute(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ArgumentException("An editor query name is required.", nameof(query));
        }
        this.query = query;
    }

    /// <summary>
    /// Gets the stable query identifier.
    /// </summary>
    public string query { get; }

    /// <summary>
    /// Gets or sets one English sentence that tells users and automation clients what the query does.
    /// </summary>
    /// <remarks>
    /// Catalog descriptors publish an empty string when no description is declared.
    /// </remarks>
    public string description { get; set; } = string.Empty;
}
