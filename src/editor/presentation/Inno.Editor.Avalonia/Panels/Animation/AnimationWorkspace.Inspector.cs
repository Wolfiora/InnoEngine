using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Animation;
using Inno.Editor.Animation;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace
{
    private readonly List<TrackInspectorContent> m_pinnedTrackContent = [];
    private AnimationInspectionTarget? m_pinnedTarget;
    private AnimationInspection? m_pinnedInspection;
    private Guid m_pinnedRevision;
    private Action? m_advancePinnedPreview;
    private string? m_pinnedBlendChild;

    internal AnimationInspection? ResolvePinnedInspection(AnimationInspectionTarget target)
    {
        if (m_document is not { } document || document.documentID != target.document || m_asset is not { } asset
            || m_documents is not { } documents
        ) {
            ClearPinnedInspection();
            return null;
        }
        if (m_pinnedTarget == target && m_pinnedRevision == m_revision)
        {
            return m_pinnedInspection;
        }
        string? blendChild = m_pinnedTarget == target ? m_pinnedBlendChild : null;
        ClearPinnedInspection();
        m_pinnedTarget = target;
        m_pinnedBlendChild = blendChild;
        m_pinnedRevision = m_revision;
        bool canEdit = !documents.drafts.GetDraft(document.assetID).readOnly;
        m_pinnedInspection = target.mode switch
        {
            AnimationEditorMode.StateMachine => PinnedStateInspection(asset, target, canEdit),
            AnimationEditorMode.BlendTree => PinnedBlendInspection(asset, target, canEdit),
            _ => PinnedClipInspection(asset, target, canEdit)
        };
        return m_pinnedInspection;
    }

    internal void ClearPinnedInspection()
    {
        foreach (TrackInspectorContent content in m_pinnedTrackContent)
        {
            content.Dispose();
        }
        m_pinnedTrackContent.Clear();
        m_pinnedTarget = null;
        m_pinnedInspection = null;
        m_pinnedBlendChild = null;
        m_advancePinnedPreview = null;
    }

    private void RebindPinnedBlendChild(
        AnimationAsset? previous,
        AnimationAsset asset
    ) {
        if (m_pinnedTarget is { mode: AnimationEditorMode.BlendTree, track: not null } target
            && ChangedBlendChild(previous?.FindBlendTree(target.item), asset.FindBlendTree(target.item)) is { } changed
            && changed.before.value == (m_pinnedBlendChild ?? target.track)
        ) {
            m_pinnedBlendChild = changed.after.value;
        }
    }

    private AnimationInspection PinnedStateInspection(
        AnimationAsset asset,
        AnimationInspectionTarget target,
        bool canEdit
    ) {
        var edits = new InspectionEdits();
        Control? fields = StateSelectionFields(asset, target, edits);
        if (fields is not null)
        {
            fields.IsEnabled = canEdit;
        }
        var (transport, preview, status, parameters, advance) = StatePreview(asset, null, canEdit, edits, pinned: true);
        m_advancePinnedPreview = advance;
        Control section = InspectorSection("Parameters", parameters);
        return CreateInspection(canEdit ? edits : null, transport, preview, status, fields is null ? [section] : [section, fields]);
    }

    private AnimationInspection? PinnedBlendInspection(
        AnimationAsset asset,
        AnimationInspectionTarget target,
        bool canEdit
    ) {
        if (asset.FindBlendTree(target.item) is not { } tree)
        {
            return null;
        }
        string? child = m_pinnedBlendChild ?? target.track;
        int index = Array.FindIndex(tree.children, item => BlendLeaf(item.threshold).value == child);
        var preview = new BlendTreePreview(asset, tree, 1f);
        m_advancePinnedPreview = preview.Advance;
        var edits = new InspectionEdits();
        return CreateInspection(
            canEdit ? edits : null,
            PlaybackToggle(() => preview.isPlaying, preview.Play, preview.Stop),
            BlendPreviewSurface(asset, tree, preview, pinned: true),
            null,
            InspectorSection(
                "Parameters",
                Parameters(asset, canEdit, edits, parameter => preview.SetValue(parameter.defaultFloat), tree.parameterID)
            ),
            index >= 0
            ? InspectorSection("Motion", BlendChildFields(asset, tree, index, canEdit, edits))
            : InspectorSection("Blend Tree", BlendTreeFields(asset, tree, canEdit, edits))
        );
    }

    private AnimationInspection? PinnedClipInspection(
        AnimationAsset asset,
        AnimationInspectionTarget target,
        bool canEdit
    ) {
        if (!asset.TryGetMotion(target.item, out AnimationMotion? motion))
        {
            return null;
        }
        int frame = Math.Clamp(target.frame, 0, motion.frameCount - 1);
        AnimationTrackEditor? editor = m_documents?.trackEditors.FirstOrDefault(item => item.bindingID == target.track);
        AnimationExtensionTrack? extension = motion.extensionTracks.FirstOrDefault(track => track.bindingId == target.track);
        AnimationTrack? numeric = motion.tracks.FirstOrDefault(track => NUMERIC_PREFIX + track.bindingId == target.track);
        Control preview = editor is null
                          ? PreviewMessage("No visual track selected")
                          : ClipTrackPreview(editor, () => extension?.Sample(frame), pinned: true);
        Control? fields = null;
        var edits = new InspectionEdits();
        if (numeric is not null)
        {
            fields = InspectorSection(
                numeric.bindingId,
                PinnedNumericProperties(asset, motion, numeric, target.edge, frame, canEdit, edits)
            );
        }
        else if (editor is not null && canEdit)
        {
            fields = InspectorSection(
                editor.label,
                HostTrackContent(content => editor.BuildKeyPicker(content, value =>
                {
                    AnimationExtensionKey[] keys = extension?.keys ?? [];
                    AnimationExtensionKey? key = keys.FirstOrDefault(item => item.id == target.edge);
                    if (key is not null)
                    {
                        ReplaceExtensionTrack(
                            asset,
                            motion,
                            editor.bindingID,
                            keys.Select(item => (
                                item.id == key.id
                                ? new AnimationExtensionKey { id = key.id, frame = key.frame, value = value }
                                : item
                            )).ToArray()
                        );
                    }
                }), pinned: true)
            );
        }
        Control settings = InspectorSection("Clip Settings", ClipProperties(asset, motion, canEdit, edits));
        return CreateInspection(canEdit ? edits : null, null, preview, null, fields is null ? [settings] : [fields, settings]);
    }

    private Control Parameters(
        AnimationAsset asset,
        bool canEdit,
        InspectionEdits edits,
        Action<AnimationParameter> updatePreview,
        Guid? previewParameter = null
    ) {
        StackPanel list = Column();
        for (int index = 0; index < asset.parameters.Length; index++)
        {
            int row = index;
            AnimationParameter parameter = asset.parameters[row];
            bool previews = previewParameter is null || previewParameter == parameter.id;
            Control value;
            Func<AnimationParameter> read;
            if (parameter.isFloat)
            {
                NumericUpDown number = NumberField(parameter.defaultFloat);
                value = number;
                read = () => parameter with { defaultFloat = NumberOr(number, parameter.defaultFloat) };
                number.ValueChanged += (
                    _,
                    _
                ) => UpdatePreview();
            }
            else
            {
                var toggle = new CheckBox { IsChecked = parameter.defaultBool };
                value = toggle;
                read = () => parameter with { defaultBool = toggle.IsChecked == true };
                toggle.IsCheckedChanged += (
                    _,
                    _
                ) => UpdatePreview();
            }

            value.IsEnabled = canEdit || previews;
            string name = parameter.name;
            Control field = AvaloniaInspectorControls.CreatePropertyRow(
                name,
                value,
                configureLabel: label =>
                {
                    if (canEdit)
                    {
                        ConfigureParameterMenu(label, asset, parameter, changed => name = changed);
                    }
                }
            );
            list.Children.Add(field);
            edits.fields.Add(edit =>
            {
                AnimationParameter changed = read() with { name = name };
                if (!changed.Equals(parameter))
                {
                    edit.parameters ??= asset.parameters.ToArray();
                    edit.parameters[row] = changed;
                }
            });

            void UpdatePreview()
            {
                if (previews)
                {
                    updatePreview(read());
                }
            }
        }
        if (canEdit)
        {
            var menu = new MenuFlyout();
            foreach (string kind in new[] { "Bool", "Float" })
            {
                var item = new MenuItem { Header = kind };
                item.Click += (
                    _,
                    _
                ) => AddParameter(asset, kind);
                menu.Items.Add(item);
            }
            list.Children.Add(new Button
            {
                Classes = { "inspector-add" },
                Content = "Add Parameter",
                Flyout = menu,
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        return list;
    }

    private void ConfigureParameterMenu(
        TextBlock label,
        AnimationAsset asset,
        AnimationParameter parameter,
        Action<string> rename
    ) {
        var name = new TextBox { MinWidth = 180, PlaceholderText = "Name" };
        var editor = new Flyout { Content = name };
        editor.Opened += (
            _,
            _
        ) =>
        {
            name.Focus();
            name.SelectAll();
        };
        name.TextChanged += (
            _,
            _
        ) =>
        {
            string changed = NameOr(name, parameter.name);
            label.Text = changed;
            rename(changed);
        };
        MenuItem renameItem = AnimationMenuItem("Rename…", () =>
        {
            name.Text = label.Text;
            editor.ShowAt(label);
        });
        MenuItem deleteItem = AnimationMenuItem("Delete Parameter", () => DeleteParameter(asset, parameter.id));
        label.ContextMenu = new ContextMenu { Items = { renameItem, deleteItem } };
    }

    private MenuItem ParameterMenu(
        AnimationAsset asset,
        bool canEdit
    ) {
        var menu = new MenuItem { Header = "Add Parameter", IsEnabled = canEdit };
        menu.Items.Add(AnimationMenuItem("Bool", () => AddParameter(asset, "Bool")));
        menu.Items.Add(AnimationMenuItem("Float", () => AddParameter(asset, "Float")));
        return menu;
    }

    private void AddParameter(
        AnimationAsset asset,
        string kind
    ) => QueueEdit(new AnimationEdit
    {
        parameters = [..asset.parameters, new AnimationParameter { name = kind, isFloat = kind == "Float" }]
    });

    private void DeleteParameter(
        AnimationAsset asset,
        Guid parameter
    ) => QueueEdit(new AnimationEdit
    {
        parameters = asset.parameters.Where(item => item.id != parameter).ToArray(),
        blendTrees = asset.blendTrees.Select(tree => (
            tree.parameterID == parameter
            ? new AnimationBlendTree { id = tree.id, name = tree.name }
            : tree
        )).ToArray(),
        transitions = asset.transitions.Select(transition =>
        {
            transition.conditions = transition.conditions.Where(condition => condition.parameterID != parameter).ToArray();
            return transition;
        }).ToArray()
    });

    private void SetInspection(
        AnimationInspectionTarget? target,
        AnimationInspection? content,
        bool publish
    ) {
        AnimationInspectionTarget? previous = inspectionTarget;
        // Selection stores plain objects weakly. Keep the same instance across refreshes.
        inspectionTarget = previous == target ? previous : target;
        inspectionContent = content;
        m_updateInspection(this, previous, publish);
    }

    private void PresentInspection(
        AnimationInspectionTarget target,
        InspectionEdits? edits,
        Control? previewTools,
        Control? preview,
        Control? previewOptions,
        params Control[] sections
    ) => SetInspection(target, CreateInspection(edits, previewTools, preview, previewOptions, sections), m_inspectOnRefresh);

    private AnimationInspection CreateInspection(
        InspectionEdits? edits,
        Control? previewTools,
        Control? preview,
        Control? previewOptions,
        params Control[] sections
    ) {
        var body = new StackPanel { Classes = { "document-inspector" } };
        if (previewTools is not null || preview is not null)
        {
            var previewSection = new StackPanel { Classes = { "document-inspector-section" } };
            var heading = new WrapPanel { ItemSpacing = 8, LineSpacing = 4 };
            heading.Children.Add(InspectorHeading("Preview"));
            if (previewTools is not null)
            {
                heading.Children.Add(previewTools);
            }
            previewSection.Children.Add(heading);
            if (preview is not null)
            {
                previewSection.Children.Add(new Border { Classes = { "document-inspector-preview" }, Child = preview });
            }
            if (previewOptions is not null)
            {
                previewSection.Children.Add(previewOptions);
            }
            body.Children.Add(previewSection);
            body.Children.Add(new Border { Classes = { "document-inspector-divider" } });
        }
        foreach (Control section in sections)
        {
            body.Children.Add(section);
        }
        Guid revision = m_revision;
        Guid document = m_document!.documentID;
        return new AnimationInspection(body, edits is null ? null : Apply);

        void Apply()
        {
            if (m_document?.documentID != document || m_revision != revision)
            {
                return;
            }
            var edit = new AnimationEdit();
            edits!.Stage(edit);
            if (edit.motions is not null || edit.states is not null || edit.transitions is not null
                || edit.parameters is not null || edit.blendTrees is not null
            ) {
                QueueEdit(edit, keepFieldsOnFailure: true);
            }
        }
    }

    private void InspectCurrentView()
    {
        if (inspectionTarget is { } target)
        {
            SetInspection(
                target.mode == AnimationEditorMode.Timeline ? target with { edge = m_selectedKey, frame = m_playhead } : target,
                inspectionContent,
                true
            );
        }
    }

    private static Control InspectorSection(
        string title,
        Control content
    ) => new StackPanel
    {
        Classes = { "document-inspector-section" },
        Children = { InspectorHeading(title), content }
    };

    private static TextBlock InspectorHeading(string title)
        => new() { Text = title, Classes = { "document-inspector-heading" } };

    private static Control PreviewMessage(string text)
        => new Border
    {
        MinHeight = 136,
        Padding = new Thickness(12),
        Child = new TextBlock
        {
            Text = text,
            Classes = { "secondary" },
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        }
    };

    internal sealed record AnimationInspection(
        Control content,
        Action? apply
    );

    private sealed class InspectionEdits
    {
        internal readonly List<Action<AnimationEdit>> fields = [];
        internal InspectionEdits? selection;

        internal void Stage(AnimationEdit edit)
        {
            foreach (Action<AnimationEdit> stage in fields)
            {
                stage(edit);
            }
            selection?.Stage(edit);
        }
    }
}
