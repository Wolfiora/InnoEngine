namespace Inno.Editor.Assets;

/// <summary>
/// Defines stable asset authoring actions independent of browser presentation.
/// </summary>
public sealed class AssetActionIDs
{
    /// <summary>
    /// Applies AssetImportSettingsRequest to an explicit source; imported reports compilation success separately from persistence.
    /// </summary>
    public const string IMPORT_SETTINGS = "assets/apply-import-settings";

    /// <summary>
    /// Renames an explicit asset entry using a string containing its editable name.
    /// </summary>
    public const string RENAME = "file-browser/rename";

    /// <summary>
    /// Creates an asset from a declared template and destination carried by AssetCreationRequest.
    /// </summary>
    public const string CREATE_ASSET = "file-browser/create-asset";

    /// <summary>
    /// Creates a uniquely named folder in the source-relative directory supplied as a string argument.
    /// </summary>
    public const string CREATE_FOLDER = "file-browser/create-folder";

    /// <summary>
    /// Deletes explicitly supplied source identities in one reversible transaction.
    /// </summary>
    public const string DELETE = "file-browser/delete";

    /// <summary>
    /// Moves explicitly supplied source identities into the directory supplied as a string argument.
    /// </summary>
    public const string MOVE = "file-browser/move";

    /// <summary>
    /// Imports an explicitly selected installed sample into the writable project source.
    /// </summary>
    public const string IMPORT_SAMPLE = "file-browser/import-sample";

    /// <summary>
    /// Opens an explicit source or imported asset through its owning document feature.
    /// </summary>
    public const string OPEN = "editor/open";

    /// <summary>
    /// Replaces one serialized native data asset property in an open draft.
    /// </summary>
    public const string EDIT_DATA_PROPERTY = "assets/edit-data-property";

    /// <summary>
    /// Reassigns one stable binding slot in an open Input Action Profile draft.
    /// </summary>
    public const string EDIT_INPUT_BINDING = "input/edit-binding";

    private AssetActionIDs() {}
}
