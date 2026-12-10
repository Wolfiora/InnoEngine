using System;
using System.Reflection;
using System.Threading;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

/// <summary>
/// Dispatches detached source analysis to a module in the current Editor generation.
/// </summary>
public static class EditorTextLanguages
{
    /// <summary>
    /// Checks whether a completed language query still belongs to the current document and provider inputs.
    /// </summary>
    /// <param name="interactions">
    /// The workspace that owns the active provider generation.
    /// </param>
    /// <param name="current">
    /// The current document snapshot, or null when no document is active.
    /// </param>
    /// <param name="requested">
    /// The source snapshot from which the query started.
    /// </param>
    /// <param name="provider">
    /// The provider that started the query.
    /// </param>
    /// <param name="inputRevision">
    /// The provider's external input revision when the query started.
    /// </param>
    /// <returns>
    /// True only if the source revision and the registered provider inputs still match.
    /// </returns>
    public static bool IsCurrent(
        IEditorInteractionHost interactions,
        EditorTextSnapshot? current,
        EditorTextSnapshot requested,
        IEditorTextLanguage provider,
        long inputRevision
    ) => current is not null
         && current.documentID == requested.documentID
         && current.revision == requested.revision
         && string.Equals(current.languageID, requested.languageID, StringComparison.Ordinal)
         && ReferenceEquals(provider, Find(interactions, requested.languageID))
         && provider.inputRevision == inputRevision;

    /// <summary>
    /// Analyzes an open source revision synchronously on the workspace owner thread.
    /// </summary>
    /// <param name="interactions">
    /// The workspace that owns the active provider generation.
    /// </param>
    /// <param name="snapshot">
    /// The detached source revision.
    /// </param>
    /// <param name="cancellationToken">
    /// A token that cancels analysis.
    /// </param>
    /// <returns>
    /// The detached analysis, or null when no provider is available.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// More than one active module declared the language.
    /// </exception>
    public static EditorTextAnalysis? Analyze(
        IEditorInteractionHost interactions,
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(snapshot);
        return Find(interactions, snapshot.languageID)?.Analyze(snapshot, cancellationToken);
    }

    /// <summary>
    /// Finds the provider registered in the active Editor generation.
    /// </summary>
    /// <param name="interactions">
    /// The workspace owning the generation.
    /// </param>
    /// <param name="languageID">
    /// The stable language identifier.
    /// </param>
    /// <returns>
    /// The active provider, or null if none is registered.
    /// </returns>
    public static IEditorTextLanguage? Find(
        IEditorInteractionHost interactions,
        string languageID
    ) => Find(interactions, languageID, out _);

    /// <summary>
    /// Finds the provider and its presentation name in the active Editor generation.
    /// </summary>
    /// <param name="interactions">
    /// The workspace owning the generation.
    /// </param>
    /// <param name="languageID">
    /// The stable language identifier.
    /// </param>
    /// <param name="displayName">
    /// The declared presentation name, or null when no provider matches.
    /// </param>
    /// <returns>
    /// The active provider, or null if none is registered.
    /// </returns>
    public static IEditorTextLanguage? Find(
        IEditorInteractionHost interactions,
        string languageID,
        out string? displayName
    ) {
        displayName = null;
        if (string.IsNullOrEmpty(languageID))
        {
            return null;
        }

        IEditorTextLanguage? selected = null;
        foreach ((string id, _, _, _) in interactions.GetModuleDeclarations())
        {
            if (interactions.FindModule(id) is not IEditorTextLanguage language
                || language.GetType().GetCustomAttribute<EditorTextLanguageAttribute>() is not { } declaration
                || !string.Equals(declaration.languageID, languageID, StringComparison.Ordinal)
            ) {
                continue;
            }
            if (selected is not null)
            {
                throw new InvalidOperationException($"Multiple Editor modules declared language '{languageID}'.");
            }
            selected = language;
            displayName = declaration.displayName;
        }
        return selected;
    }
}
