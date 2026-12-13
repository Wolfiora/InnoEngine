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
    private Control? CreateSceneInspector(
        SceneObjectSnapshot target,
        bool isTransform
    ) {
        if (!target.isEditable || target.isMissing)
        {
            return null;
        }

        SceneQueries queries = m_context.modules.Get<SceneQueries>();
        ScenePropertySnapshot[]? properties = null;
        Type? ownerType = ResolveSceneInspectorType(target.reference);
        return CreateRegisteredInspector(
            ownerType,
            new EditorInspectorTarget(reference: target.reference),
            name =>
            {
                properties ??= CaptureInspectorProperties(target.reference)
                    .Where(property => queries.IsInspectorPropertyRowVisible(
                        target.kind,
                        target.isEnabled is not null,
                        property.inspection
                    ))
                    .ToArray();
                foreach (ScenePropertySnapshot property in properties)
                {
                    if (property.inspection.name == name)
                    {
                        string title = InspectorPropertyTitle(property, ownerType, isTransform);
                        return CreateScenePropertyRow(target, property, title, isTransform, allowDrawers: true);
                    }
                }
                return null;
            }
        );
    }

    private Control? CreateRegisteredInspector(
        Type? targetType,
        EditorInspectorTarget target,
        Func<string, Control?>? createPropertyRow = null
    ) {
        if (targetType is null || !IsInspectorVisible())
        {
            return null;
        }

        EditorPanelContent? content = m_interactions.OpenInspector(targetType, target, TrackInspectorTarget(target));
        return CreateRegisteredControls(content, target, createPropertyRow);
    }

    private Control? CreateRegisteredField(
        Type? targetType,
        EditorInspectorTarget target,
        string property,
        string valueJson,
        Action<string> submit,
        string title,
        string tooltip = ""
    ) {
        if (targetType is null || !IsInspectorVisible())
        {
            return null;
        }

        EditorPanelContent? content = m_interactions.OpenPropertyDrawer(
            targetType,
            target,
            property,
            valueJson,
            submit,
            TrackInspectorTarget(target)
        );
        if (content is null || CreateRegisteredControls(content, target) is not { } controls)
        {
            return null;
        }
        return content.isPropertySection
               ? m_inspectorControls.CreateInspectorSection(title, controls, tooltip)
               : CreateInspectorPropertyRow(title, controls, tooltip);
    }

    private Control? CreateRegisteredControls(
        EditorPanelContent? content,
        EditorInspectorTarget target,
        Func<string, Control?>? createPropertyRow = null
    ) {
        if (content is null)
        {
            return null;
        }
        AssetDeploymentScope scope = target.assetPath is { } path
                                     ? m_assetScopeRules.ReadPathScope(path)
                                     : target.reference.HasValue ? AssetDeploymentScope.Runtime : AssetDeploymentScope.AuthoringOnly;
        StackPanel controls = m_contentControls.Create(
            content,
            m_interactions,
            m_resolveAssetDrag,
            scope,
            createPropertyRow: createPropertyRow
        );
        controls.Classes.Add("inspector-extension-content");
        m_propertyDrawers.Add(content, controls);
        return controls;
    }

    private Func<bool> TrackInspectorTarget(EditorInspectorTarget target)
    {
        Func<bool> isCurrent = TrackInspectorSelection();
        return () => isCurrent() && IsInspectorTargetAvailable(target);
    }

    private Func<bool> TrackInspectorSelection()
    {
        ulong lockVersion = m_lockVersion;
        ulong selectionVersion = m_interactions.selection.version;
        return () => m_lockVersion == lockVersion && (isSelectionLocked || m_interactions.selection.version == selectionVersion);
    }

    private bool IsInspectorTargetAvailable(EditorInspectorTarget target)
    {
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
