namespace Inno.Editor.Core;

/// <summary>
/// Tracks external analysis inputs shared by an Editor text language's capabilities.
/// </summary>
/// <remarks>
/// Implement <see cref="IEditorTextLanguage"/>, <see cref="IEditorTextSemanticLanguage"/>, or both
/// to supply analysis. This interface alone does not provide a language capability.
/// </remarks>
public interface IEditorTextLanguageProvider
{
    /// <summary>
    /// Gets a detached revision for analysis inputs outside the text snapshot.
    /// Providers that only analyze the snapshot may leave it at zero.
    /// </summary>
    long inputRevision => 0;
}
