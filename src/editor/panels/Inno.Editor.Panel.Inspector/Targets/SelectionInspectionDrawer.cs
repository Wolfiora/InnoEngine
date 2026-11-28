using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Editor.ImGui;
using Inno.Editor.ImGui.ImGuiWidget;
using Inno.Editor.Inspection;
using Inno.Editor.Inspection.ImGui;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Scene.Components;

using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.Inspector;

[InspectionDrawer(typeof(EditorSelectionSnapshot))]
internal sealed class SelectionInspectionDrawer(
    SceneEdits edits,
    SerializationRegistry serialization,
    SceneProjectSettingsModule settings
) : InspectionDrawer<EditorSelectionSnapshot>
{
    private readonly GameObjectTagSelector m_tags = new(settings);
    private readonly GameObjectLayerSelector m_layers = new(settings);
    private string m_componentSearch = string.Empty;

    /// <inheritdoc/>
    public override string icon => ImGuiIcon.C_LAYER_GROUP;

    /// <inheritdoc/>
    protected override (string name, Action<string>? setter) BindName(
        InspectionDrawContext context,
        EditorSelectionSnapshot target
    ) => ($"{target.identities.Count} Selected", null);

    /// <inheritdoc/>
    protected override void Draw(
        InspectionDrawContext context,
        EditorSelectionSnapshot target
    ) {
        var values = new List<EngineObject>(target.identities.Count);
        target.CopyTargets(context.interactions, values);
        if (values.Count != target.identities.Count)
        {
            EditorUISession.current.widgets.Hint(
                "The selection includes unavailable or different content. Select compatible scene objects or assets to edit common values."
            );
            return;
        }

        if (values.Count == 0)
        {
            return;
        }
        int primaryIndex = values.FindIndex(value => value.identity.runtimeIdentity == target.primary);
        if (primaryIndex > 0)
        {
            EngineObject primary = values[primaryIndex];
            values.RemoveAt(primaryIndex);
            values.Insert(0, primary);
        }
        bool readOnly = values.Any(value => !edits.CanEdit(value));
        if (readOnly)
        {
            EditorUISession.current.widgets.HelpBox(
                "The selection includes a read-only owner. No batch changes will be applied.",
                ImGuiIcon.C_LOCK,
                EditorPalette.warning
            );
        }
        EditorUISession.current.widgets.Disabled(readOnly, () =>
        {
            if (values.All(value => value is GameObject))
            {
                DrawGameObjects(context, target, values.Cast<GameObject>().ToArray());
            }
            else
            {
                DrawCommon(context, target, values, "selection");
            }
        });
    }

    private void DrawGameObjects(
        InspectionDrawContext context,
        EditorSelectionSnapshot state,
        IReadOnlyList<GameObject> targets
    ) {
        bool active = targets[0].activeSelf;
        bool mixed = targets.Any(value => value.activeSelf != active);
        EditorUISession.current.widgets.MixedValue(mixed, () =>
        {
            if (!EditorUISession.current.widgets.CompactCheckbox(
                "selection.active",
                ref active,
                tooltip: "Set the active state of every selected object."
            )) {
                return;
            }
            EditorActionRequest request = context.interactions.CreateRequest(
                SceneActionIDs.C_SET_OBJECT_ACTIVE,
                active,
                targets.Select(EditorObjectReference.Capture).ToArray()
            );
            _ = context.interactions.Execute(request);
        });
        EditorUISession.current.widgets.Hint(mixed ? "Active \u00b7 Mixed values" : "Active");
        float width = MathF.Max(1, Gui.GetContentRegionAvailable().X);
        m_tags.Draw(targets, context.interactions, width);
        m_layers.Draw(targets, context.interactions, width);
        IReadOnlyList<GameComponent> primary = targets[0].GetComponents();
        var occurrences = new Dictionary<Type, int>();
        foreach (GameComponent component in primary)
        {
            Type type = component.GetType();
            int occurrence = occurrences.GetValueOrDefault(type);
            occurrences[type] = occurrence + 1;
            GameComponent? [] matches = targets
                .Select(value => value.GetComponents().Where(candidate => candidate.GetType() == type).Skip(occurrence).FirstOrDefault())
                .ToArray();
            if (matches.Any(value => value is null))
            {
                continue;
            }
            if (EditorUISession.current.widgets.SectionHeader(
                $"{type.Name} ({occurrence + 1})",
                "Common component values. Changes apply atomically to the entire selection."
            )) {
                string id = $"selection.{type.FullName}.{occurrence}";
                DrawCommon(context, state, matches.Cast<EngineObject>().ToArray(), id);
                if (Gui.Button("Reset Selected##" + id))
                {
                    var request = new EditorActionRequest(
                        SceneActionIDs.C_RESET_COMPONENT,
                        matches.Cast<GameComponent>().Select(EditorObjectReference.Capture).ToArray()
                    );
                    _ = context.interactions.Execute(request);
                }

                if (matches.All(value => value is not Transform))
                {
                    Gui.SameLine(0, -1);
                    if (Gui.Button("Remove Selected##" + id))
                    {
                        var request = new EditorActionRequest(
                            SceneActionIDs.C_REMOVE_COMPONENT,
                            matches.Cast<GameComponent>().Select(EditorObjectReference.Capture).ToArray()
                        );
                        _ = context.interactions.Execute(request);
                        return;
                    }
                }
            }
        }

        DrawAddComponents(context, targets[0]);
    }

    private void DrawAddComponents(
        InspectionDrawContext context,
        GameObject primary
    ) {
        ImGuiWidget widgets = EditorUISession.current.widgets;
        if (widgets.CenteredButton("Add Component to Selection", widgets.style.addButtonTopPadding))
        {
            m_componentSearch = string.Empty;
            Gui.OpenPopup("selection.add-component");
        }

        if (!widgets.BeginSearchPopup("selection.add-component", ref m_componentSearch, "Search components...", 256))
        {
            return;
        }
        try
        {
            EditorInteraction interaction = context.interactions.ForSelection(InspectorInteractionIDs.C_COMPONENT_AREA, primary);
            if (EditorUISession.current.menus.DrawSearchItems(interaction, interaction.BuildMenu().items, m_componentSearch))
            {
                Gui.CloseCurrentPopup();
            }
        }
        finally
        {
            widgets.EndSearchPopup();
        }
    }

    private void DrawCommon(
        InspectionDrawContext context,
        EditorSelectionSnapshot state,
        IReadOnlyList<EngineObject> targets,
        string path
    ) {
        if (targets.Any(value => value is not ISerializable))
        {
            EditorUISession.current.widgets.Hint("These objects expose no common serialized properties.");
            return;
        }

        IReadOnlyList<SerializedProperty>[] properties = targets
            .Select(value => serialization.GetProperties((ISerializable)value))
            .ToArray();
        int common = 0;
        foreach (SerializedProperty property in properties[0])
        {
            if (properties.Any(values => !values.Any(value => value.name == property.name && value.propertyType == property.propertyType)))
            {
                continue;
            }
            InspectionPropertyState[] availability = properties.Select((
                values,
                index
            ) => InspectionMetadata.Describe(
                targets[index],
                property.name,
                (values.Single(value => value.name == property.name && value.propertyType == property.propertyType).visibility
                 & PropertyVisibility.RuntimeSet) == 0
            )).ToArray();
            if (availability.Any(value => !value.isVisible))
            {
                continue;
            }
            bool readOnly = availability.Any(value => value.isReadOnly);
            common++;
            bool mixed = !edits.HaveSamePropertyValues(targets, property.name);
            EditorUISession.current.widgets.MixedValue(
                mixed,
                () => context.properties.Draw(
                    context.editorContext,
                    targets[0],
                    path,
                    property,
                    new SelectionEdits(edits, context.interactions, targets),
                    readOnly
                )
            );
            if (mixed)
            {
                EditorUISession.current.widgets.Hint("Mixed values");
            }
        }

        if (common == 0)
        {
            EditorUISession.current.widgets.Hint("No common editable properties.");
        }
    }

    private sealed class SelectionEdits(
        SceneEdits edits,
        EditorInteractions interactions,
        IReadOnlyList<EngineObject> targets
    ) : IInspectionPropertyEditService
    {
        /// <inheritdoc/>
        public object? CreateDraft(
            object owner,
            string propertyName,
            object? value
        ) => edits.CapturePropertyValue(targets[0], propertyName);

        /// <inheritdoc/>
        public bool ChangeProperty(
            object owner,
            string propertyName,
            object? value,
            string historyName,
            string? mergeKey,
            string? componentName
        ) {
            ScenePropertyAssignment assignment = edits.CreatePropertyAssignment(targets[0], propertyName, value, componentName);
            EditorActionRequest request = interactions.CreateRequest(
                SceneActionIDs.C_SET_PROPERTY,
                assignment,
                targets.Select(EditorObjectReference.Capture).ToArray()
            );
            EditorActionResult result = EditorUISession.current.widgets.ExecuteEdit(interactions, request);
            if (!result.succeeded)
            {
                throw new InvalidOperationException(result.message);
            }
            return true;
        }
    }
}
