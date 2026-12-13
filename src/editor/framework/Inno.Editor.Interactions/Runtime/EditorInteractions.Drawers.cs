using System;
using Inno.Assets;
using Inno.Editor.Core;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorInteractions
{
    /// <summary>
    /// Builds the registered Inspector controls for a visible and editable property on the Editor owner thread.
    /// </summary>
    /// <param name="target">
    /// The exact target reference captured by the Inspector.
    /// </param>
    /// <param name="property">
    /// The serialized property key.
    /// </param>
    /// <param name="valueJson">
    /// The captured property value in the shared Editor value format.
    /// </param>
    /// <returns>
    /// The visible interval's controls, or null when no applicable drawer is active.
    /// </returns>
    /// <remarks>
    /// The presentation owns closing the returned content when it stops displaying the field.
    /// </remarks>
    [ScriptingApiIgnore]
    public EditorPanelContent? OpenPropertyDrawer(
        EditorObjectReference target,
        string property,
        string valueJson
    ) {
        using ActionInvocation invocation = EnterActionScope();
        return m_catalog?.OpenPropertyDrawer(target, property, valueJson);
    }

    /// <inheritdoc/>
    public EditorPanelContent? OpenPropertyDrawer(
        Type targetType,
        EditorInspectorTarget target,
        string property,
        string valueJson,
        Action<string> setValue,
        Func<bool> isCurrent
    ) {
        using ActionInvocation invocation = EnterActionScope();
        return m_catalog?.OpenPropertyDrawer(targetType, target, property, valueJson, setValue, isCurrent);
    }

    /// <inheritdoc/>
    public EditorPanelContent? OpenInspector(
        Type targetType,
        EditorInspectorTarget target,
        Func<bool> isCurrent
    ) {
        using ActionInvocation invocation = EnterActionScope();
        return m_catalog?.OpenInspector(targetType, target, isCurrent);
    }

    /// <inheritdoc/>
    public (EditorPanelContent content, Guid documentID)? OpenDocumentInspector(
        Type targetType,
        AssetPath path,
        Guid assetID,
        Func<bool> isCurrent
    ) {
        using ActionInvocation invocation = EnterActionScope();
        if (
            !path.isValid || string.IsNullOrWhiteSpace(path.localPath) || assetID == Guid.Empty
            || m_catalog is not { } catalog || !catalog.HasInspector(targetType, assetID) || !isCurrent()
        ) {
            return null;
        }
        if (path.source != AssetSourceID.project)
        {
            var readOnlyTarget = new EditorInspectorTarget(assetPath: path, assetID: assetID);
            EditorPanelContent? readOnlyContent = catalog.OpenInspector(targetType, readOnlyTarget, isCurrent);
            return readOnlyContent is null ? null : (readOnlyContent, Guid.Empty);
        }
        if (m_documents.OpenDocument(path.localPath, assetID, requireActiveProvider: true) is not { } document)
        {
            return null;
        }
        string source = document.assetPath;
        var target = new EditorInspectorTarget(assetPath: path, documentID: document.documentID, assetID: assetID);
        EditorPanelContent? content = catalog.OpenInspector(
            targetType,
            target,
            () => isCurrent() && m_documents.IsOpenForInspection(document, source)
        );
        return content is null ? null : (content, document.documentID);
    }

    /// <summary>
    /// Advances a visible drawer on the Editor owner thread.
    /// </summary>
    /// <param name="content">
    /// The current presentation's drawer content.
    /// </param>
    /// <returns>
    /// True while the target and drawer remain active.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The content is null.
    /// </exception>
    [ScriptingApiIgnore]
    public bool AdvancePropertyDrawer(EditorPanelContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        using ActionInvocation invocation = EnterActionScope();
        return m_catalog?.AdvancePropertyDrawer(content) == true;
    }

    /// <summary>
    /// Releases an Inspector field's controls and queued activations on the Editor owner thread.
    /// </summary>
    /// <param name="content">
    /// The visible interval's content, including content already retired by a generation change.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The content is null.
    /// </exception>
    [ScriptingApiIgnore]
    public void ClosePropertyDrawer(EditorPanelContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        EnsureOwnerThread();
        m_catalog?.ClosePropertyDrawer(content);
    }
}
