namespace Inno.Editor.Shaders;

/// <summary>
/// Defines Shader source operations independent of canvas selection and presentation.
/// </summary>
public static class ShaderActionIDs
{
    /// <summary>
    /// Creates an explicit ShaderOutputCreation and returns its nodeID and stageID without changing canvas selection.
    /// </summary>
    public const string C_CREATE_OUTPUT = "shader/create-output";

    /// <summary>
    /// Creates a node from ShaderNodeCreation; returns nodeID and the owning asset entry without selecting a canvas.
    /// </summary>
    public const string C_CREATE_NODE = "shader/create-node";

    /// <summary>
    /// Creates a Shader source from an explicit AssetCreationRequest and records its identity in shared History.
    /// </summary>
    public const string C_CREATE_ASSET = "shader/create-asset";

    /// <summary>
    /// Saves an explicitly targeted, open Shader source outside reversible edit transactions.
    /// </summary>
    public const string C_SAVE = "shader/save";

    /// <summary>
    /// Restores an explicitly targeted Shader draft from its source through shared History.
    /// </summary>
    public const string C_RELOAD = "shader/reload";

    /// <summary>
    /// Applies a versioned ShaderGraphEdit through shared History without saving its source.
    /// </summary>
    public const string C_EDIT_DRAFT = "shader/edit-draft";
}
