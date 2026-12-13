namespace Inno.Editor.Shaders;

/// <summary>
/// Defines Shader source operations independent of canvas selection and presentation.
/// </summary>
public sealed class ShaderActionIDs
{
    /// <summary>
    /// Inserts a ShaderRerouteCreation into an explicit edge and returns the new nodeID.
    /// </summary>
    public const string REROUTE = "shader/reroute";

    /// <summary>
    /// Copies a versioned Shader selection's source graph into a uniquely named project source.
    /// </summary>
    public const string COPY_TO_PROJECT = "shader/copy-to-project";

    /// <summary>
    /// Collapses explicit selected nodes into an adjacent reusable source in one reversible transaction.
    /// </summary>
    public const string COLLAPSE_SUBGRAPH = "shader/collapse-subgraph";

    /// <summary>
    /// Applies delete to an explicit ShaderGraphSelection through the shared feature.
    /// </summary>
    public const string DELETE = "shader/delete";

    /// <summary>
    /// Applies cut to an explicit ShaderGraphSelection through the shared feature.
    /// </summary>
    public const string CUT = "shader/cut";

    /// <summary>
    /// Applies copy to an explicit ShaderGraphSelection through the shared feature.
    /// </summary>
    public const string COPY = "shader/copy";

    /// <summary>
    /// Applies disconnect to an explicit ShaderGraphSelection through the shared feature.
    /// </summary>
    public const string DISCONNECT = "shader/disconnect";

    /// <summary>
    /// Applies group to an explicit ShaderGraphSelection through the shared feature.
    /// </summary>
    public const string GROUP = "shader/group";

    /// <summary>
    /// Applies ungroup to an explicit ShaderGraphSelection through the shared feature.
    /// </summary>
    public const string UNGROUP = "shader/ungroup";

    /// <summary>
    /// Applies format to an explicit ShaderGraphSelection through the shared feature.
    /// </summary>
    public const string FORMAT = "shader/format";

    /// <summary>
    /// Applies duplicate to an explicit ShaderGraphSelection through the shared feature.
    /// </summary>
    public const string DUPLICATE = "shader/duplicate";

    /// <summary>
    /// Pastes ShaderGraphPaste bytes and returns inserted node identities under ordered node/ keys.
    /// </summary>
    public const string PASTE = "shader/paste";

    /// <summary>
    /// Creates an explicit ShaderOutputCreation and returns its nodeID and stageID without changing canvas selection.
    /// </summary>
    public const string CREATE_OUTPUT = "shader/create-output";

    /// <summary>
    /// Creates a node from ShaderNodeCreation; returns nodeID and the owning asset entry without selecting a canvas.
    /// </summary>
    public const string CREATE_NODE = "shader/create-node";

    /// <summary>
    /// Applies a detached text assignment to the open ShaderSource document through shared History.
    /// </summary>
    public const string EDIT_SOURCE_TEXT = "shader/edit-source-text";

    /// <summary>
    /// Creates a Shader source from an explicit AssetCreationRequest and records its identity in shared History.
    /// </summary>
    public const string CREATE_ASSET = "shader/create-asset";

    /// <summary>
    /// Saves an explicitly targeted, open Shader source outside reversible edit transactions.
    /// </summary>
    public const string SAVE = "shader/save";

    /// <summary>
    /// Restores an explicitly targeted Shader draft from its source through shared History.
    /// </summary>
    public const string RELOAD = "shader/reload";

    /// <summary>
    /// Applies a versioned ShaderGraphEdit through shared History without saving its source.
    /// </summary>
    public const string EDIT_DRAFT = "shader/edit-draft";

    private ShaderActionIDs() {}
}
