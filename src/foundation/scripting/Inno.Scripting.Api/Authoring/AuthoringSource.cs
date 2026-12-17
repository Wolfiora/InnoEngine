using System;

namespace Inno.Scripting.Api;

/// <summary>
/// Contains a detached source obtained from the project's asset catalog.
/// </summary>
/// <param name="persistentID">
/// Stable identity of the imported asset.
/// </param>
/// <param name="path">
/// Host-relative path.
/// </param>
/// <param name="content">
/// Original source bytes.
/// </param>
/// <param name="dependencies">
/// Declared asset inputs captured from the same import transaction.
/// </param>
public sealed record AuthoringSource(
    Guid persistentID,
    string path,
    byte[] content,
    AuthoringDependency[]? dependencies = null
);

/// <summary>
/// Describes a referenced asset without transferring its owner or a live instance.
/// </summary>
/// <param name="persistentID">
/// Persistent identity of the referenced asset.
/// </param>
/// <param name="typeID">
/// Stable identity of the concrete asset type.
/// </param>
/// <param name="path">
/// Current logical asset path within its mount.
/// </param>
/// <param name="properties">
/// Serialized asset properties for the worker to restore.
/// </param>
/// <param name="content">
/// Optional source bytes for importers that bake their inputs.
/// </param>
public sealed record AuthoringDependency(
    Guid persistentID,
    Guid typeID,
    string path,
    byte[] properties,
    byte[]? content = null
);
