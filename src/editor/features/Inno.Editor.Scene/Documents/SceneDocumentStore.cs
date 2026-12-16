using System;
using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// Tracks open scenes and saved document baselines across workspace replacements in one Edit session.
/// </summary>
internal sealed class SceneDocumentStore : IEditorDocumentStore
{
    internal Dictionary<Guid, EditorSceneWorkspace.SceneDocument> documents { get; } = [];
    internal int attachments { get; set; }
}
