using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private readonly List<PropertySection> m_playSections = [];
    private readonly List<EditorObjectReference> m_changedTargets = [];
    private bool m_refreshFields;
    private bool m_playPaused;

    internal bool hasPlayProjection => m_propertyProjection is not null && m_playSections.Count != 0;

    internal void UpdatePropertyProjection(
        SceneQueries? queries,
        bool selectionIsCurrent = false
    ) {
        if (m_propertyCommit?.completion is { } pending)
        {
            if (!pending.IsCompleted)
            {
                return;
            }
            m_propertyCommit = null;
            if (!pending.IsCompletedSuccessfully || !pending.Result.succeeded)
            {
                m_reportStatus(
                    pending.Exception?.GetBaseException().Message ?? (pending.IsCanceled ? "Property edit canceled." : pending.Result.message)
                );
            }
        }
        if (queries is null || !IsInspectorVisible() || m_propertyProjectionTargets.Count == 0)
        {
            m_propertyProjection?.Dispose();
            m_propertyProjection = null;
            m_refreshFields = true;
            return;
        }
        m_propertyProjection ??= queries.ObserveProperties();
        // Request the first expanded Transform before optional object fields on a fresh presentation.
        if (m_refreshFields && m_playSections is [_, { isTransform: true, targets: [var transform] }, ..])
        {
            m_propertyProjection.SetTargets(m_propertyProjectionTargets.OrderByDescending(target => target == transform).ToArray());
        }
        else
        {
            m_propertyProjection.SetTargets(m_propertyProjectionTargets);
        }
        if (queries.playPropertyVersion is null)
        {
            if (selectionIsCurrent && m_inspectorGesture is null)
            {
                m_propertyProjection.ReadChanges(m_changedTargets);
                if (m_changedTargets.Count != 0) m_requestRefresh();
            }
            return;
        }
        if (!selectionIsCurrent || m_playSections.Count == 0)
        {
            return;
        }
        bool paused = m_context.modules.Get<IEditorPlayMode>().isPaused;
        if (paused != m_playPaused)
        {
            FinishInspectorEdit(cancel: true);
            m_colorFlyout?.Hide();
            m_requestRefresh();
            return;
        }
        if (m_inspectorEditInput is not null || m_colorFlyout is not null) return;
        m_propertyProjection.ReadChanges(m_changedTargets);
        if (m_changedTargets.Count == 0 && !m_refreshFields) return;

        // Consume one publication across all displayed targets, including mixed selections.
        foreach (PropertySection section in m_playSections)
        {
            if (!m_refreshFields && !section.targets.Any(m_changedTargets.Contains)) continue;
            RefreshPropertySection(section, queries);
        }
        m_refreshFields = false;
    }

    private bool InvalidatePlayInput(TextBox input)
    {
        foreach (PropertySection section in m_playSections)
        {
            foreach (PropertyField field in section.fields)
            {
                if (field.row?.IsVisualAncestorOf(input) == true)
                {
                    field.reset = true;
                    m_refreshFields = true;
                    return true;
                }
            }
        }
        return false;
    }

    private bool InvalidatePlayProperty(ScenePropertySnapshot property)
    {
        // A control can already display a proposed value even if the worker rejects it or reports no change.
        bool found = false;
        foreach (PropertySection section in m_playSections)
        {
            foreach (PropertyField field in section.fields)
            {
                if (field.property.target == property.target && field.property.inspection.name == property.inspection.name)
                {
                    field.reset = true;
                    m_refreshFields = true;
                    found = true;
                }
            }
        }
        return found;
    }

    private void ClearPropertyProjectionTargets()
    {
        m_propertyProjectionTargets.Clear();
        m_changedTargets.Clear();
        m_playSections.Clear();
        m_refreshFields = true;
    }

    private void AddPropertyRows(
        StackPanel rows,
        SceneObjectSnapshot[] selection,
        bool isTransform
    ) {
        SceneQueries queries = m_context.modules.Get<SceneQueries>();
        var section = new PropertySection(rows, selection, isTransform);
        if (queries.IsCurrentPlayReference(selection[0].reference))
        {
            m_playPaused = m_context.modules.Get<IEditorPlayMode>().isPaused;
            m_playSections.Add(section);
        }
        RefreshPropertySection(section, queries);
    }

    private void RefreshPropertySection(
        PropertySection section,
        SceneQueries queries
    ) {
        string? status = null;
        foreach (EditorObjectReference reference in section.targets)
        {
            m_propertyProjectionTargets.Add(reference);
            status ??= queries.GetPropertyProjectionState(reference) switch
            {
                ScenePropertyProjectionState.Pending or ScenePropertyProjectionState.NotRequested => "Waiting for Play properties…",
                ScenePropertyProjectionState.Capacity => "Too many observed targets. Reduce the selection.",
                ScenePropertyProjectionState.Unavailable => "Play properties unavailable.",
                ScenePropertyProjectionState.Retired => "This Play target has retired.",
                _ => null
            };
        }
        List<PropertyField> fields = status is null ? CaptureFields(section) : [];
        if (section.selection[0].kind is SceneObjectKind.Object or SceneObjectKind.Scene)
        {
            // Keep observing empty headers so a later publication can reveal fields or a status.
            section.rows.IsVisible = status is not null || fields.Count != 0;
        }
        if (section.status != status || fields.Count != section.fields.Count
            || !fields.Zip(section.fields).All(pair => pair.First.HasSameLayout(pair.Second))
        ) {
            foreach (PropertyField old in section.fields)
            {
                ReleasePropertyRow(old);
            }
            section.rows.Children.Clear();
            section.status = status;
            section.fields = fields;
            if (status is not null)
            {
                section.rows.Children.Add(new TextBlock { Text = status });
            }
            else
            {
                BuildPropertyRows(section);
            }
            return;
        }

        for (int index = 0; index < fields.Count; index++)
        {
            PropertyField field = section.fields[index];
            if (field.row is not { Parent: StackPanel parent } row || field.TryUpdate(fields[index]))
            {
                continue;
            }
            int position = parent.Children.IndexOf(row);
            ReleasePropertyRow(field);
            section.fields[index] = fields[index];
            parent.Children[position] = CreateFieldRow(section, fields[index]);
        }
    }

    private List<PropertyField> CaptureFields(PropertySection section)
    {
        SceneObjectSnapshot target = section.selection[0];
        IEnumerable<ScenePropertySnapshot> properties = CaptureInspectorProperties(target.reference);
        if (section.isTransform)
        {
            properties = properties.OrderBy(property => TransformOrder(property.inspection.name));
        }
        Dictionary<string, ScenePropertySnapshot>[] others = section.selection.Skip(1).Select(item => (
            CaptureInspectorProperties(item.reference)
                .Where(property => IsInspectorPropertyVisible(item, property))
                .ToDictionary(property => property.inspection.name, StringComparer.Ordinal)
        )).ToArray();
        List<PropertyField> fields = [];
        foreach (ScenePropertySnapshot property in properties)
        {
            string name = property.inspection.name;
            if (!IsInspectorPropertyVisible(target, property) || others.Any(set => !set.ContainsKey(name)))
            {
                continue;
            }
            ScenePropertySnapshot[]? peers = others.Length == 0 ? null : others.Select(set => set[name]).ToArray();
            string? contract = property.contracts.FirstOrDefault()?.contract;
            if (contract is not null && peers?.Any(peer => peer.contracts.Count != 0 && peer.contracts[0].contract != contract) == true)
            {
                continue;
            }
            fields.Add(new PropertyField(section.targets, property, peers, section.editable));
        }
        return fields;
    }

    private void BuildPropertyRows(PropertySection section)
    {
        SceneObjectSnapshot target = section.selection[0];
        Type? ownerType = ResolveSceneInspectorType(target);
        StackPanel rows = section.rows;
        StackPanel group = rows;
        foreach (PropertyField field in section.fields)
        {
            string name = field.property.inspection.name;
            if (field.peers is null)
            {
                IEnumerable<KeyValuePair<string, string>> headers = field.property.headers;
                if (ownerType is not null && m_inspectionMetadata.Resolve(ownerType, name) is { } member)
                {
                    headers = m_inspectionMetadata.GetAttributes(member)
                        .OfType<HeaderAttribute>()
                        .Select(header => KeyValuePair.Create(header.title, header.description));
                }
                foreach ((string title, string description) in headers)
                {
                    var body = new StackPanel { Classes = { "inspector-group-fields" } };
                    (EditorObjectReference, string, string) key = (target.reference, name, title);
                    rows.Children.Add(
                        AvaloniaInspectorControls.CreateInspectorSection(
                            title,
                            body,
                            description,
                            !m_collapsedPropertyGroups.Contains(key),
                            expanded =>
                            {
                                if (expanded)
                                {
                                    _ = m_collapsedPropertyGroups.Remove(key);
                                }
                                else
                                {
                                    _ = m_collapsedPropertyGroups.Add(key);
                                }
                                m_requestRefresh();
                            },
                            fullWidth: false,
                            propertyGroup: true
                        )
                    );
                    group = body;
                }
            }
            if (group.IsVisible)
            {
                group.Children.Add(CreateFieldRow(section, field));
            }
        }
    }

    private Control CreateFieldRow(
        PropertySection section,
        PropertyField field
    ) {
        SceneObjectSnapshot target = section.selection[0];
        Type? ownerType = ResolveSceneInspectorType(target);
        string title = InspectorPropertyTitle(field.property, ownerType, section.isTransform, field.peers is not null);
        field.row = CreateScenePropertyRow(
            target,
            field.property,
            title,
            section.isTransform,
            field.peers is null ? ownerType : null,
            field
        );
        return field.row;
    }

    private void ReleasePropertyRow(PropertyField field)
    {
        if (field.row is not { } row)
        {
            return;
        }
        foreach (var key in m_inspectorInputs.Keys.Where(key => (
            key.target == field.property.target && key.property == field.property.inspection.name
        )).ToArray()
        ) {
            m_inspectorInputs.Remove(key);
        }
        foreach ((EditorPanelContent content, StackPanel controls) in m_propertyDrawers.ToArray())
        {
            if (row.IsVisualAncestorOf(controls))
            {
                m_propertyDrawers.Remove(content);
                m_interactions.ClosePropertyDrawer(content);
                controls.Children.Clear();
            }
        }
    }

    private sealed class PropertySection(
        StackPanel rows,
        SceneObjectSnapshot[] selection,
        bool isTransform
    ) {
        internal StackPanel rows { get; } = rows;

        internal SceneObjectSnapshot[] selection { get; } = selection;

        internal EditorObjectReference[] targets { get; } = selection.Select(item => item.reference).ToArray();

        internal bool isTransform { get; } = isTransform;

        internal bool editable { get; } = selection.All(item => item.isEditable);

        internal string? status { get; set; }

        internal List<PropertyField> fields { get; set; } = [];
    }

    private sealed class PropertyField(
        EditorObjectReference[] targets,
        ScenePropertySnapshot property,
        ScenePropertySnapshot[]? peers,
        bool editable
    ) {
        internal EditorObjectReference[] targets { get; } = targets;

        internal ScenePropertySnapshot property { get; private set; } = property;

        internal ScenePropertySnapshot[]? peers { get; private set; } = peers;

        internal bool editable { get; } = (property.isProjected || editable)
                                          && peers?.Any(peer => (
                                              peer.inspection.isReadOnly || peer.isProjected != property.isProjected
                                          )) != true;

        internal Control? row { get; set; }

        internal bool reset { get; set; }

        internal Action<JsonElement, bool, ScenePropertySnapshot[]?>? update { get; set; }

        internal bool HasSameLayout(PropertyField other)
            => property.inspection.name == other.property.inspection.name
               && property.contracts.FirstOrDefault()?.contract == other.property.contracts.FirstOrDefault()?.contract
               && property.readOnlyReason == other.property.readOnlyReason
               && property.unavailableReason == other.property.unavailableReason
               && property.inspection.isReadOnly == other.property.inspection.isReadOnly
               && property.inspection.minimum == other.property.inspection.minimum
               && property.inspection.maximum == other.property.inspection.maximum
               && editable == other.editable;

        internal bool TryUpdate(PropertyField next)
        {
            if (!reset && property.json == next.property.json
                && (peers is null || peers.Zip(next.peers!).All(pair => pair.First.json == pair.Second.json))
            ) {
                return true;
            }
            if (update is null || next.property.json is not { } json
                || next.peers?.Any(peer => peer.json is null || peer.contracts.Count == 0) == true
            ) {
                return false;
            }
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement value = document.RootElement;
            bool mixed = next.peers?.Any(peer => !MatchesJson(value, peer.json!)) == true;
            update(value, mixed, next.peers);
            reset = false;
            property = next.property;
            peers = next.peers;
            return true;
        }
    }
}
