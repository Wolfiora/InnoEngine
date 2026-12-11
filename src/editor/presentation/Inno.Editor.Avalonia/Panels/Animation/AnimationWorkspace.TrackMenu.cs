using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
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
        return AnimationMenuItem("Add Track…", Open, canEdit);

        void Open()
        {
            if (m_timeline?.GetView<Control>() is { } anchor)
            {
                IReadOnlyList<AnimationTrackEditor> available = m_documents is { } documents
                                                                ? [.. editors, .. documents.GetSelectedPropertyTracks(m_context)]
                                                                : editors;
                ShowTrackPicker(anchor, TrackChoices(asset, motion, available));
            }
        }
    }

    private List<TrackChoice> TrackChoices(
        AnimationAsset asset,
        AnimationMotion motion,
        IReadOnlyList<AnimationTrackEditor> editors
    ) {
        List<TrackChoice> choices = [];
        foreach (AnimationTrackEditor editor in editors.DistinctBy(item => item.bindingID, StringComparer.Ordinal))
        {
            if (!CanAddTrack(motion, editor.bindingID))
            {
                continue;
            }
            IReadOnlyList<string> path = editor.menuPath;
            string category = path.Count > 1 ? string.Join(" / ", path.Take(path.Count - 1)) : string.Empty;
            choices.Add(
                new TrackChoice(
                    path.Count == 0 ? editor.label : path[^1],
                    category,
                    editor.bindingID,
                    () => AddRegisteredTrack(asset, motion, editor)
                )
            );
        }
        choices.Sort(static (
            left,
            right
        ) => StringComparer.CurrentCultureIgnoreCase.Compare(left.category, right.category));
        choices.Add(new TrackChoice("Scalar…", "Custom binding", string.Empty, () => AddScalarTrack(asset, motion)));
        return choices;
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
                ReplaceNumericTrack(asset, motion, numeric.bindingId, []);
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

    private AnimationTrackEditor? FindTrackEditor(string binding) => m_documents?.FindTrackEditor(m_context, binding);

    private string TrackLabel(string binding) => FindTrackEditor(binding)?.label ?? binding;

    private static void ShowTrackPicker(
        Control anchor,
        IReadOnlyList<TrackChoice> choices
    ) {
        var search = new TextBox { PlaceholderText = "Search tracks", Classes = { "inspector-input" } };
        AutomationProperties.SetName(search, "Search tracks");
        var results = new ListBox
        {
            MaxHeight = 320,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            ItemTemplate = new FuncDataTemplate<TrackChoice>(static (
                choice,
                _
            ) => TrackChoiceView(choice))
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(results, "Matching tracks");
        var empty = new TextBlock { Text = "No matching tracks", Classes = { "secondary" }, Margin = new Thickness(8, 4) };
        var content = new StackPanel { Width = 310, Spacing = 6, Children = { search, results, empty } };
        var flyout = new Flyout { Placement = PlacementMode.Pointer, Content = content };
        flyout.Opened += (
            _,
            _
        ) => search.Focus();
        search.TextChanged += (
            _,
            _
        ) => Filter();
        results.Tapped += (
            _,
            args
        ) =>
        {
            ListBoxItem? row = (args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (row?.DataContext is TrackChoice choice)
            {
                Choose(choice);
            }
        };
        content.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Filter();
        flyout.ShowAt(anchor);

        void Filter()
        {
            string[] terms = (search.Text ?? string.Empty).Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            );
            TrackChoice[] matches = choices
                .Where(choice => terms.All(term => choice.searchText.Contains(term, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            results.ItemsSource = matches;
            results.SelectedIndex = matches.Length == 0 ? -1 : 0;
            empty.IsVisible = matches.Length == 0;
            results.IsVisible = !empty.IsVisible;
        }

        void Choose(TrackChoice choice)
        {
            flyout.Hide();
            choice.execute();
        }

        void OnKeyDown(
            object? sender,
            KeyEventArgs args
        ) {
            switch (args.Key)
            {
                case Key.Escape:
                    flyout.Hide();
                    break;
                case Key.Enter when results.SelectedItem is TrackChoice choice:
                    Choose(choice);
                    break;
                case Key.Down when search.IsFocused && results.SelectedIndex >= 0:
                    (results.ContainerFromIndex(results.SelectedIndex) ?? results).Focus(NavigationMethod.Directional);
                    break;
                case Key.Up when !search.IsFocused && results.SelectedIndex == 0:
                    search.Focus();
                    break;
                default:
                    return;
            }
            args.Handled = true;
        }
    }

    private static Control TrackChoiceView(TrackChoice? choice)
    {
        var name = new TextBlock { Text = choice?.label, TextTrimming = TextTrimming.CharacterEllipsis };
        var category = new TextBlock
        {
            Text = choice?.category,
            Classes = { "secondary" },
            FontSize = 11,
            IsVisible = !string.IsNullOrEmpty(choice?.category),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        return new StackPanel { Spacing = 1, Children = { name, category } };
    }

    private sealed record TrackChoice(
        string label,
        string category,
        string binding,
        Action execute
    ) {
        internal string searchText { get; } = $"{category} {label} {binding}";
    }
}
