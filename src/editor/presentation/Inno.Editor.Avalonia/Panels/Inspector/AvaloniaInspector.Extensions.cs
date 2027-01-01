using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private Control? CreateSceneInspector(
        SceneObjectSnapshot target,
        bool isTransform
    ) {
        if (target.kind is SceneObjectKind.Component or SceneObjectKind.System
            && m_interactions.TryGetModule(out SceneEdits? owner) && owner is not null
            && m_interactions.TryGetModule(out DataAssetDocuments? assets) && assets is not null
            && owner.OpenPropertyEditor(target) is { } editor
        ) {
            var view = new AvaloniaAssetEditor(editor.PresentAsync, assets.ReadImage, m_resolveAssetDrag, () => editor.revision)
            {
                groupHeadings = true
            };
            view.DetachedFromVisualTree += (
                _,
                _
            ) => editor.Dispose();
            return view;
        }
        if (!target.isEditable || target.isMissing)
        {
            return null;
        }

        if (target.kind is SceneObjectKind.Component or SceneObjectKind.System
            && m_interactions.TryGetModule(out SceneEdits? edits) && edits?.HasElementEditor(target.typeID, inspector: true) == true
            && m_interactions.TryGetModule(out DataAssetDocuments? documents) && documents is not null
        ) {
            EditorObjectReference reference = target.reference;
            Dictionary<string, ScenePropertySnapshot> bound = [];
            return new AvaloniaAssetEditor(
                PresentAsync,
                documents.ReadImage,
                m_resolveAssetDrag,
                () => edits.GetElementRevision(reference),
                name =>
                {
                    ScenePropertySnapshot row = bound[name];
                    return CreateScenePropertyRow(target, row, InspectorPropertyTitle(row, null, isTransform), isTransform, null);
                }
            ) { groupHeadings = true };

            async Task<AssetEditorPage> PresentAsync(
                AssetEditorInput input,
                CancellationToken cancellationToken
            ) {
                AssetEditorPage page = await edits.PresentElementAsync(reference, input, cancellationToken);
                if (!page.items.Any(item => item.kind == "property")) return page;
                Guid revision = edits.GetElementRevision(reference);
                SceneQueries queries = m_context.modules.Get<SceneQueries>();
                IReadOnlyList<ScenePropertySnapshot> rows = await queries.ReadPropertiesAsync(
                    reference,
                    count: 1000,
                    cancellationToken: cancellationToken
                );
                cancellationToken.ThrowIfCancellationRequested();
                if (revision != edits.GetElementRevision(reference))
                {
                    throw new InvalidOperationException("The inspected element changed.");
                }
                bound = rows.Where(row => IsInspectorPropertyVisible(target, row)).ToDictionary(row => row.inspection.name);
                return page with
                {
                    items = page.items.Where(item => item.kind != "property" || bound.ContainsKey(item.label))
                        .Select(item => item.kind == "property" ? item with { value = revision.ToString("D") } : item)
                        .ToArray()
                };
            }
        }
        ScenePropertySnapshot[]? properties = null;
        Type? ownerType = ResolveSceneInspectorType(target);
        return CreateRegisteredInspector(
            ownerType,
            new EditorInspectorTarget(reference: target.reference),
            name =>
            {
                properties ??= CaptureInspectorProperties(target.reference)
                    .Where(property => IsInspectorPropertyVisible(target, property))
                    .ToArray();
                foreach (ScenePropertySnapshot property in properties)
                {
                    if (property.inspection.name == name)
                    {
                        string title = InspectorPropertyTitle(property, ownerType, isTransform);
                        return CreateScenePropertyRow(target, property, title, isTransform, ownerType);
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
        string tooltip = "",
        Func<bool>? isCurrent = null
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
            isCurrent ?? TrackInspectorTarget(target)
        );
        if (content is null || CreateRegisteredControls(content, target) is not { } controls)
        {
            return null;
        }
        return content.isPropertySection
               ? AvaloniaInspectorControls.CreateInspectorSection(title, controls, tooltip)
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
                                     ? m_assetScopeRules.ReadReferenceScope(path)
                                     : target.reference.HasValue ? AssetDeploymentScope.Runtime : AssetDeploymentScope.AuthoringOnly;
        StackPanel controls = m_contentControls.Create(
            content,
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
            return FindSceneInspectorTarget(reference) is { isMissing: false };
        }
        return target.moduleID is { } module
               ? m_interactions.FindModule(module) is not null
               : m_interactions.documents.documents.Any(document => document.documentID == target.documentID);
    }

    private Type? ResolveSceneInspectorType(EditorObjectReference reference)
        => FindSceneInspectorTarget(reference) is { } target ? ResolveSceneInspectorType(target) : null;

    private Type? ResolveSceneInspectorType(SceneObjectSnapshot target)
        => target.isMissing ? null : m_interactions.ResolveDeclaredType(target.typeID);

    private SceneObjectSnapshot? FindSceneInspectorTarget(EditorObjectReference reference)
        => m_context.modules.TryGet(out SceneQueries? queries) ? queries.FindHierarchyTarget(reference) : null;
}
