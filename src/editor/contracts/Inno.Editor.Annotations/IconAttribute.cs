using System;
using System.Diagnostics;

namespace Inno.Editor.Annotations;

/// <summary>
/// Declares the default editor icon for the annotated type.
/// </summary>
/// <remarks>
/// Project icon preferences can override this declaration. The declaration
/// belongs to the exact type and is omitted from Player script assemblies.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
[Conditional("INNO_EDITOR")]
public sealed class IconAttribute : Attribute
{
    /// <summary>
    /// Selects the default editor icon for the annotated type.
    /// </summary>
    /// <param name="iconID">
    /// A stable built-in icon ID or named glyph ID configured on a font asset.
    /// </param>
    public IconAttribute(string iconID)
    {
        this.iconID = iconID;
    }

    /// <summary>
    /// Gets the identifier of the default icon.
    /// </summary>
    public string iconID { get; }
}
