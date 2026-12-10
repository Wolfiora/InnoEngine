using System;
using Inno.Assets;

namespace Inno.Editor.Assets;

/// <summary>
/// Describes a scoped candidate for an editor asset reference field.
/// </summary>
/// <param name="path">
/// The real source path, shared by a primary and its children.
/// </param>
/// <param name="persistentID">
/// The unique reference target identity.
/// </param>
/// <param name="label">
/// The display label distinguishing the target from other assets at that source.
/// </param>
/// <param name="token">
/// The serialized editor asset reference token.
/// </param>
public readonly record struct AssetReferenceChoice(
    AssetPath path,
    Guid persistentID,
    string label,
    string token
);
