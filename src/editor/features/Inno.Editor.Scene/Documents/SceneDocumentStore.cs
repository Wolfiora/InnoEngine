using System;
using System.Collections.Generic;

namespace Inno.Editor.Scene;

/// <summary>
/// Tracks open scenes and saved document baselines across workspace replacements in one Edit session.
/// </summary>
public sealed class SceneDocumentStore
{
    internal Dictionary<Guid, EditorSceneWorkspace.SceneDocument> documents { get; } = [];
    internal int attachments { get; set; }
}
