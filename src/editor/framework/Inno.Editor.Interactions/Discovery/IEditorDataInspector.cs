using System;
using System.Collections.Generic;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Projects native data property declarations through the host document owner.
/// </summary>
public interface IEditorDataInspector
{
    /// <summary>
    /// Resolves the stable asset type for an inspected source.
    /// </summary>
    /// <param name="assetID">
    /// The persistent source identity.
    /// </param>
    /// <returns>
    /// The stable type, or an empty identity for an unavailable asset.
    /// </returns>
    Guid GetDataType(Guid assetID);

    /// <summary>
    /// Builds controls backed by document revisions and shared actions.
    /// </summary>
    /// <param name="content">
    /// The new visible interval.
    /// </param>
    /// <param name="target">
    /// The current host asset and document.
    /// </param>
    /// <param name="properties">
    /// Validated property declarations.
    /// </param>
    /// <returns>
    /// Whether the Inspector matches the current draft.
    /// </returns>
    bool Build(
        EditorPanelContent content,
        EditorInspectorTarget target,
        IReadOnlyList<AuthoringInspector> properties
    );
}
