using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Inno.Animation;
using Inno.Editor.Animation;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace
{
    private MenuItem TrackMenu(
        AnimationAsset asset,
        AnimationMotion motion,
        IReadOnlyList<AnimationTrackEditor> editors,
        bool canEdit
    ) {
        var menu = new MenuItem { Header = "Add Track", IsEnabled = canEdit };
        var groups = new Dictionary<(MenuItem parent, string name), MenuItem>();
        foreach (AnimationTrackEditor editor in editors)
        {
            IReadOnlyList<string> path = editor.menuPath;
            MenuItem parent = menu;
            for (int i = 0; i < path.Count - 1; i++)
            {
                string name = path[i];
                if (!groups.TryGetValue((parent, name), out MenuItem? group))
                {
                    group = new MenuItem { Header = name };
                    groups.Add((parent, name), group);
                    parent.Items.Add(group);
                }
                parent = group;
            }
            parent.Items.Add(
                AnimationMenuItem(
                    path.Count == 0 ? editor.label : path[^1],
                    () => AddRegisteredTrack(asset, motion, editor),
                    CanAddTrack(motion, editor.bindingID)
                )
            );
        }
        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(AnimationMenuItem("Scalar…", () => AddScalarTrack(asset, motion)));
        return menu;
    }

    private void AddRegisteredTrack(
        AnimationAsset asset,
        AnimationMotion motion,
        AnimationTrackEditor editor
    ) {
        if (!CanAddTrack(motion, editor.bindingID))
        {
            return;
        }
        if (editor.numericInitialValue is { } value)
        {
            AddNumericTrack(asset, motion, editor.bindingID, value);
            return;
        }
        AnimationMotion changed = Copy(motion);
        changed.extensionTracks = [..motion.extensionTracks, new AnimationExtensionTrack { bindingId = editor.bindingID, keys = [] }];
        SelectAddedTrack(asset, changed, editor.bindingID);
    }

    private MenuFlyout? TrackCommands(
        AnimationAsset asset,
        AnimationMotion motion,
        AnimationTrack? numeric,
        AnimationExtensionTrack? extension,
        bool canEdit
    ) {
        if (!canEdit || numeric is null && extension is null)
        {
            return null;
        }
        return new MenuFlyout
        {
            Items = { AnimationMenuItem("Delete Track", Delete) }
        };

        void Delete()
        {
            if (numeric is not null)
            {
                ReplaceNumericTrack(asset, motion, numeric.bindingId, numeric.interpolation, []);
            }
            else if (extension is not null)
            {
                AnimationMotion changed = Copy(motion);
                changed.extensionTracks = motion.extensionTracks.Where(track => track.bindingId != extension.bindingId).ToArray();
                ReplaceMotion(asset, changed);
            }
        }
    }

    private void SelectAddedTrack(
        AnimationAsset asset,
        AnimationMotion motion,
        string selection
    ) => QueueEdit(
        new AnimationEdit { motions = asset.motions.Select(item => item.id == motion.id ? motion : item).ToArray() },
        () =>
        {
            m_binding = selection;
            m_selectedKey = Guid.Empty;
            m_newKey = null;
        }
    );

    private bool CanAddTrack(
        AnimationMotion motion,
        string binding
    ) {
        IEnumerable<string> active = motion.tracks.Select(track => track.bindingId)
            .Concat(motion.extensionTracks.Select(track => track.bindingId));
        AnimationTrackEditor? editor = FindTrackEditor(binding);
        return !active.Any(id => (
            id == binding
            || editor?.conflictingBindings.Contains(id, StringComparer.Ordinal) == true
            || FindTrackEditor(id)?.conflictingBindings.Contains(binding, StringComparer.Ordinal) == true
        ));
    }

    private AnimationTrackEditor? FindTrackEditor(string binding)
        => m_documents?.trackEditors.FirstOrDefault(editor => editor.bindingID == binding);

    private string TrackLabel(string binding) => FindTrackEditor(binding)?.label ?? binding;
}
