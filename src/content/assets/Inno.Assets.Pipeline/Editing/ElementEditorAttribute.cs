using System;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Associates an <see cref="IElementEditor"/> with one concrete scene element or project setting.
/// Repeat on the same editor for additional targets. Each element can have only one custom editor.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ElementEditorAttribute : Attribute
{
    /// <summary>
    /// Declares an exact match for this editor.
    /// </summary>
    /// <param name="elementType">
    /// The concrete type presented by the editor.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The element type is null.
    /// </exception>
    public ElementEditorAttribute(Type elementType)
    {
        ArgumentNullException.ThrowIfNull(elementType);
        this.elementType = elementType;
    }

    /// <summary>
    /// Gets the type presented by the editor.
    /// </summary>
    public Type elementType { get; }
}
