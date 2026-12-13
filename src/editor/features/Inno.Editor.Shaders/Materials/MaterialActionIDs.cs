namespace Inno.Editor.Shaders;

/// <summary>
/// Identifies the Material feature's presentation-independent editing actions.
/// </summary>
public sealed class MaterialActionIDs
{
    /// <summary>
    /// Applies explicit native source candidates through shared history without saving their files.
    /// </summary>
    public const string EDIT_DRAFT = "material/edit-draft";

    private MaterialActionIDs() {}
}
