using System;
using System.Linq;
using Avalonia.Controls;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private Control? CreateSceneInspector(SceneObjectSnapshot target)
        => target.isEditable && !target.isMissing
           ? CreateRegisteredInspector(
               ResolveSceneInspectorType(target.reference),
               new EditorInspectorTarget(reference: target.reference)
           )
           : null;

    private Control? CreateRegisteredInspector(
        Type? targetType,
        EditorInspectorTarget target
    ) {
        if (targetType is null || !IsInspectorVisible())
        {
            return null;
        }

        ulong version = m_interactions.selection.version;
        EditorPanelContent? content = m_interactions.OpenInspector(targetType, target, () => IsInspectorTargetCurrent(target, version));
        return CreateRegisteredControls(content, target);
    }

    private Control? CreateRegisteredField(
        Type? targetType,
        EditorInspectorTarget target,
        string property,
        string valueJson,
        Action<string> submit
    ) {
        if (targetType is null || !IsInspectorVisible())
        {
            return null;
        }

        ulong version = m_interactions.selection.version;
        EditorPanelContent? content = m_interactions.OpenPropertyDrawer(
            targetType,
            target,
            property,
            valueJson,
            submit,
            () => IsInspectorTargetCurrent(target, version)
        );
        return CreateRegisteredControls(content, target);
    }

    private Control? CreateRegisteredControls(
        EditorPanelContent? content,
        EditorInspectorTarget target
    ) {
        if (content is null)
        {
            return null;
        }
        AssetDeploymentScope scope = target.assetPath is { } path
                                     ? AssetScopeRules.ReadPathScope(path)
                                     : target.reference.HasValue ? AssetDeploymentScope.Runtime : AssetDeploymentScope.AuthoringOnly;
        StackPanel controls = AvaloniaContentControls.Create(content, m_interactions, m_resolveAssetDrag, scope);
        m_propertyDrawers.Add(content, controls);
        return controls;
    }

    private bool IsInspectorTargetCurrent(
        EditorInspectorTarget target,
        ulong version
    ) {
        if (m_interactions.selection.version != version)
        {
            return false;
        }
        if (target.reference is { } reference)
        {
            return ResolveSceneInspectorType(reference) is not null;
        }
        return target.moduleID is { } module
               ? m_interactions.FindModule(module) is not null
               : m_interactions.documents.documents.Any(document => document.documentID == target.documentID);
    }

    private Type? ResolveSceneInspectorType(EditorObjectReference reference)
        => m_interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? target)
           && target?.identity.persistentID == reference.persistentID ? target.GetType() : null;
}
