using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Supplies the domain owner's explicit identity representation for a synchronous structured value operation.
/// </summary>
/// <remarks>
/// This infrastructure contract does not discover objects or select CLR types. Implementations validate their
/// owning session and current identities, borrow canonical objects and throw when a reference is unavailable.
/// The value codec never retains this resolver. Use only on the domain owner thread.
/// </remarks>
public interface IEditorValueReferences
{
    /// <summary>
    /// Resolves one owner-defined token against the already declared reference type.
    /// </summary>
    /// <param name="type">
    /// Borrowed current type from Core metadata.
    /// </param>
    /// <param name="token">
    /// Neutral token produced by this domain's representation.
    /// </param>
    /// <returns>
    /// The current canonical object; ownership remains with its domain.
    /// </returns>
    object Read(
        Type type,
        string token
    );

    /// <summary>
    /// Describes a borrowed canonical reference without traversing its properties.
    /// </summary>
    /// <param name="value">
    /// Current identity object whose owner and lifetime must be validated.
    /// </param>
    /// <returns>
    /// An immutable owner-defined token, never a CLR activation name.
    /// </returns>
    string Write(object value);
}
