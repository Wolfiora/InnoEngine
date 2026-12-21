namespace Inno.Editor.Interactions;

/// <summary>
/// Names document operations shared by presentation, plugins and automation.
/// </summary>
public static class EditorDocumentActionIDs
{
    /// <summary>
    /// Replaces open text drafts through the document provider and shared history.
    /// </summary>
    public const string EDIT_TEXT = "documents/edit-text";

    /// <summary>
    /// Saves one explicit document Guid through its current provider; this action cannot join an edit transaction.
    /// </summary>
    public const string SAVE = "documents/save";

    /// <summary>
    /// Restores an explicit array of document Guids as one reversible edit without writing source files.
    /// </summary>
    public const string REVERT = "documents/revert";
}
