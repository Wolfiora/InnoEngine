namespace Inno.Editor.Shaders;

/// <summary>
/// Defines Shader source operations independent of canvas selection and presentation.
/// </summary>
public static class ShaderActionIDs
{
    /// <summary>
    /// Applies a versioned ShaderGraphEdit through shared History without saving its source.
    /// </summary>
    public const string C_EDIT_DRAFT = "shader/edit-draft";
}
