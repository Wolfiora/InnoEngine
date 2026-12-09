using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

using SceneTransform = Inno.Scene.Components.Transform;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private void AddBatchInspector(SceneObjectSnapshot[] selection)
    {
        string fallback = selection[0].kind == SceneObjectKind.Scene ? IconIDs.SCENE : IconIDs.OBJECT;
        m_inspectorHeader.Content = CreateInspectorTitleHeader(
            CreateTypeIcon(selection[0].typeID, fallback),
            $"{selection.Length} selected"
        );
        var header = new StackPanel { Classes = { "inspector-fields" } };
        m_inspectorProperties.Children.Add(header);
        if (selection.Any(item => item.kind != selection[0].kind))
        {
            header.Children.Add(InspectorLabel("Select items of the same kind to edit common properties."));
            return;
        }

        AddBatchPropertyRows(header, selection, isTransform: false);
        if (selection[0].kind != SceneObjectKind.Object)
        {
            return;
        }
        ILookup<Guid, SceneObjectSnapshot>[] components = selection.Select(item => AvaloniaPanelQuery.Capture<SceneObjectSnapshot>(
            m_interactions,
            m_reportStatus,
            "scene/components",
            [item.reference]
        ).ToLookup(component => component.typeID)).ToArray();
        foreach (IGrouping<Guid, SceneObjectSnapshot> group in components[0])
        {
            if (components.Any(owner => owner[group.Key].Count() != 1))
            {
                continue;
            }
            SceneObjectSnapshot[] peers = components.Select(owner => owner[group.Key].Single()).ToArray();
            if (peers.Any(item => item.isMissing))
            {
                continue;
            }
            var section = new StackPanel { Classes = { "inspector-fields" } };
            bool isTransform = peers[0].typeName == typeof(SceneTransform).FullName;
            AddBatchPropertyRows(section, peers, isTransform);
            if (section.Children.Count != 0)
            {
                m_inspectorProperties.Children.Add(CreateInspectorSection(peers[0], section));
            }
        }
    }

    private void AddBatchPropertyRows(
        StackPanel rows,
        SceneObjectSnapshot[] selection,
        bool isTransform
    ) {
        EditorObjectReference[] targets = selection.Select(item => item.reference).ToArray();
        var properties = new List<Dictionary<string, ScenePropertySnapshot>>(targets.Length);
        foreach (EditorObjectReference target in targets)
        {
            properties.Add(
                CaptureInspectorProperties(target)
                    .Where(property => property.inspection.isVisible)
                    .ToDictionary(property => property.inspection.name, StringComparer.Ordinal)
            );
        }
        bool editable = selection.All(item => item.isEditable);
        IEnumerable<ScenePropertySnapshot> common = properties[0].Values;
        if (isTransform)
        {
            common = common.OrderBy(property => TransformOrder(property.inspection.name));
        }
        foreach (ScenePropertySnapshot property in common)
        {
            string name = property.inspection.name;
            if ((selection[0].kind is SceneObjectKind.Scene or SceneObjectKind.Object
                 && name.Equals("name", StringComparison.OrdinalIgnoreCase))
                || properties.Skip(1).Any(set => !set.ContainsKey(name))
            ) {
                continue;
            }
            ScenePropertySnapshot[] peers = properties.Skip(1).Select(set => set[name]).ToArray();
            string? contract = property.contracts.FirstOrDefault()?.contract;
            if (contract is not null
                && peers.Any(peer => peer.contracts.Count != 0 && peer.contracts[0].contract != contract)
            ) {
                continue;
            }
            bool rotation = isTransform && name == "localRotation";
            string title = rotation ? "Rotation (XYZ)" : InspectorPropertyTitle(property, isTransform);
            Control field = CreatePropertyField(
                targets,
                property,
                title,
                rotation,
                editable && peers.All(peer => !peer.inspection.isReadOnly),
                peers
            );
            rows.Children.Add(CreateInspectorPropertyRow(property, title, field));
        }
    }

    private static string InspectorPropertyTitle(
        ScenePropertySnapshot property,
        bool isTransform
    ) => isTransform
         ? TransformOrder(property.inspection.name) switch
         {
             0 => "Position",
             1 => "Rotation",
             2 => "Scale",
             _ => property.inspection.label
         }
         : property.inspection.label;

    private static Grid CreateInspectorPropertyRow(
        ScenePropertySnapshot property,
        string title,
        Control field
    ) => CreateInspectorPropertyRow(title, field, property.inspection.tooltip);

    private static Grid CreateInspectorPropertyRow(
        string title,
        Control field,
        string tooltip = ""
    ) {
        TextBlock label = InspectorLabel(title);
        label.TextWrapping = TextWrapping.Wrap;
        if (tooltip.Length != 0)
        {
            ToolTip.SetTip(label, tooltip);
        }
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("2*,3*"),
            ColumnSpacing = 5,
            RowDefinitions = new RowDefinitions("Auto,Auto")
        };
        AddInspectorCell(row, label, 0);
        AddInspectorCell(row, field, 1);
        row.SizeChanged += (
            _,
            args
        ) =>
        {
            bool narrow = args.NewSize.Width < 208;
            row.ColumnDefinitions[0].Width = narrow ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
            Grid.SetColumn(label, narrow ? 1 : 0);
            Grid.SetRow(field, narrow ? 1 : 0);
        };
        return row;
    }
}
