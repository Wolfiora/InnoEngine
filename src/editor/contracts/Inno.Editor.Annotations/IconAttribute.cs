using System;
using System.Diagnostics;

namespace Inno.Editor.Annotations;

/// <summary>
/// Declares the Editor icon ID for the annotated class.
/// </summary>
/// <remarks>
/// The declaration applies to the exact class and is omitted from Player script assemblies.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Conditional("INNO_EDITOR")]
public sealed class IconAttribute : Attribute
{
    /// <summary>
    /// Selects the Editor icon for the annotated class.
    /// </summary>
    /// <param name="iconID">
    /// A built-in ID from <see cref="IconIDs"/> or a namespaced ID for a registered font glyph.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when the ID is null, empty, or whitespace.
    /// </exception>
    public IconAttribute(string iconID)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(iconID);
        this.iconID = iconID;
    }

    /// <summary>
    /// Gets the declared icon ID.
    /// </summary>
    public string iconID { get; }
}
