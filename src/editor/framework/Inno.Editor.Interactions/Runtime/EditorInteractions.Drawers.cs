using System;
using Inno.Assets;
using Inno.Editor.Core;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorInteractions
{
    /// <inheritdoc/>
    public Type? ResolveDeclaredType(Guid typeID)
    {
        using ActionInvocation invocation = EnterActionScope();
        return m_catalog?.ResolveDeclaredType(typeID);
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
