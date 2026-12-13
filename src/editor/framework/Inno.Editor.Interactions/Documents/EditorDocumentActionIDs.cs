namespace Inno.Editor.Interactions;

/// <summary>
/// Names document operations shared by presentation, plugins and automation.
/// </summary>
public sealed class EditorDocumentActionIDs
{
    /// <summary>
    /// Saves one explicit document Guid through its current provider; this action cannot join an edit transaction.
    /// </summary>
    public const string SAVE = "editor/save-document";

    /// <summary>
    /// Restores an explicit array of document Guids as one reversible edit without writing source files.
    /// </summary>
    public const string REVERT = "editor/revert-documents";

    private EditorDocumentActionIDs() {}
}
