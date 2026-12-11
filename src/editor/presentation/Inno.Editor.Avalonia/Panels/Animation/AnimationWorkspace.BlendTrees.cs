using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Inno.Animation;
using Inno.Editor.Animation;

using DockEdge = Avalonia.Controls.Dock;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace
{
    private Guid m_treeID;

    private Control BlendTrees(
        AnimationAsset asset,
        bool canEdit
    ) {
        AnimationBlendTree? tree = asset.FindBlendTree(m_treeID) ?? asset.blendTrees.FirstOrDefault();
        m_treeID = tree?.id ?? Guid.Empty;
        ComboBox trees = Picker(asset.blendTrees.Select(item => new Choice<Guid>(item.id, item.name)), m_treeID);
        trees.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (trees.SelectedItem is Choice<Guid> selected)
            {
                m_treeID = selected.id;
                m_refresh = true;
            }
        };
        Button add = Button("New Blend Tree", () =>
        {
            var added = new AnimationBlendTree();
            m_treeID = added.id;
            QueueEdit(new AnimationEdit { blendTrees = [..asset.blendTrees, added] });
        });
        add.IsEnabled = canEdit;
        WrapPanel toolbar = Row(trees, add);
        toolbar.Margin = INSET;
        SetDock(toolbar, DockEdge.Top);

        StackPanel properties = Column();
        if (tree is not null)
        {
            properties.Children.Add(AvaloniaInspectorControls.CreateSection("Blend Tree", BlendTreeFields(asset, tree, canEdit)));
        }
        properties.Children.Add(AvaloniaInspectorControls.CreateSection("Parameters", Parameters(asset, canEdit)));
        var scroll = new ScrollViewer
        {
            Content = properties,
            Padding = INSET,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        return new DockPanel { Children = { toolbar, scroll } };
    }

    private Control BlendTreeFields(
        AnimationAsset asset,
        AnimationBlendTree tree,
        bool canEdit
    ) {
        var name = new TextBox { Text = tree.name };
        ComboBox parameter = Picker(
            new[] { new Choice<Guid>(Guid.Empty, "None") }
                .Concat(asset.parameters.Where(static item => item.isFloat).Select(item => new Choice<Guid>(item.id, item.name))),
            tree.parameterID
        );
        Choice<Guid>[] motions = asset.motions.Select(item => new Choice<Guid>(item.id, item.name)).ToArray();
        List<(ComboBox motion, NumericUpDown threshold)> rows = [];
        StackPanel children = Column();
        foreach (AnimationBlendChild child in tree.children)
        {
            AddChild(child);
        }
        Button add = Button("Add Child", () =>
        {
            Guid motionID = motions.FirstOrDefault()?.id ?? Guid.Empty;
            float threshold = rows.Count > 0 ? (float)(rows[^1].threshold.Value ?? 0m) + 1f : 0f;
            AddChild(new AnimationBlendChild { motionID = motionID, threshold = threshold });
        });
        add.IsEnabled = motions.Length > 0;
        StackPanel fields = Column(
            Field("Name", name),
            Field("Float Parameter", parameter),
            children,
            Row(add, Button("Apply Blend Tree", Apply), Button("Delete Blend Tree", Delete))
        );
        fields.IsEnabled = canEdit;
        return fields;

        void AddChild(AnimationBlendChild child)
        {
            ComboBox motion = Picker(motions, child.motionID);
            NumericUpDown threshold = NumberField(child.threshold);
            (ComboBox motion, NumericUpDown threshold) pair = (motion, threshold);
            rows.Add(pair);
            WrapPanel row = Row(motion, threshold);
            row.Children.Add(
                Button("Remove", () =>
                {
                    _ = children.Children.Remove(row);
                    _ = rows.Remove(pair);
                })
            );
            children.Children.Add(row);
        }

        void Apply()
        {
            var changed = new AnimationBlendTree
            {
                id = tree.id,
                name = NameOr(name, tree.name),
                parameterID = (parameter.SelectedItem as Choice<Guid>)?.id ?? Guid.Empty,
                children = rows.Select(row => new AnimationBlendChild
                {
                    motionID = (row.motion.SelectedItem as Choice<Guid>)?.id ?? Guid.Empty,
                    threshold = (float)(row.threshold.Value ?? 0m)
                }).OrderBy(static child => child.threshold).ToArray()
            };
            QueueEdit(new AnimationEdit { blendTrees = asset.blendTrees.Select(item => item.id == tree.id ? changed : item).ToArray() });
        }

        void Delete()
        {
            AnimationState[] states = asset.states.Select(state =>
            {
                if (state.motionID == tree.id)
                {
                    state.motionID = Guid.Empty;
                }
                return state;
            }).ToArray();
            QueueEdit(new AnimationEdit
            {
                states = states,
                blendTrees = asset.blendTrees.Where(item => item.id != tree.id).ToArray()
            });
        }
    }
}
