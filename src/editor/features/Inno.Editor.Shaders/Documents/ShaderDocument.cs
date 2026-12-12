using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Core.Collections;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

/// <summary>
/// Borrows one active Shader document's identity and neutral persistence status on the workspace owner thread.
/// </summary>
/// <remarks>
/// This handle does not own the document. After closing or retirement its last scalar status remains readable,
/// but the owner rejects further operations. Presentation state and device artifacts are not stored here.
/// </remarks>
public sealed class ShaderDocument
{
    internal readonly Dictionary<GraphNodeID, ShaderNodePort[]> ports = [];
    internal readonly Dictionary<GraphNodeID, ShaderPortSnapshot[]> portSnapshots = [];
    internal readonly HashSet<GraphEndpoint> missingPorts = [];
    internal readonly Dictionary<GraphNodeID, string> nodeErrors = [];
    internal string hash;
    internal bool hasSourceConflict;
    internal ulong observedRevision;
    internal ulong tokenRevision = ulong.MaxValue;
    internal Guid token;
    internal ulong portRevision = ulong.MaxValue;
    internal long assetRevision = long.MinValue;
    internal long typeRevision = long.MinValue;

    internal ShaderDocument(
        Guid id,
        Guid documentID,
        AssetPath path,
        string hash,
        bool readOnly
    ) {
        this.id = id;
        this.documentID = documentID;
        this.path = path;
        this.hash = hash;
        this.readOnly = readOnly;
    }

    /// <summary>
    /// Gets the persistent asset identity.
    /// </summary>
    public Guid id { get; }

    /// <summary>
    /// Gets the current open-document identity.
    /// </summary>
    public Guid documentID { get; }

    /// <summary>
    /// Gets the current source path.
    /// </summary>
    public AssetPath path { get; internal set; }

    /// <summary>
    /// Gets whether the source cannot currently be written.
    /// </summary>
    public bool readOnly { get; internal set; }

    /// <summary>
    /// Gets the current persistence or import failure, or empty text.
    /// </summary>
    public string error { get; internal set; } = string.Empty;

    /// <summary>
    /// Gets the current persistence status.
    /// </summary>
    public string status { get; internal set; } = "Saved";
}
