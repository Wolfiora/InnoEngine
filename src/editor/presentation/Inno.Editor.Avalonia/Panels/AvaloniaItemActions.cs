using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaItemActions(
    IEditorInteractionHost interactions,
    Action<EditorActionRequest> enqueue,
    Action<Window, Window> showModal
) {
    internal void Bind(
        Control target,
        Func<Selection> selected
    ) => target.AddHandler(
        InputElement.KeyDownEvent,
        (
            _,
            args
        ) =>
        {
            if (args.Source is Visual source && source.FindAncestorOfType<TextBox>(includeSelf: true) is not null)
            {
                return;
            }
            if (AvaloniaRenameGesture.Matches(args))
            {
                args.Handled = Rename(target, selected());
            }
            else if (args.Key == Key.Delete && args.KeyModifiers == KeyModifiers.None
                     || args.Key == Key.Back && args.KeyModifiers == PrimaryModifier(target)
            ) {
                args.Handled = Delete(selected());
            }
        },
        RoutingStrategies.Tunnel
    );

    internal void BindRename(
        TextBlock caption,
        Func<Selection> selected
    ) => AvaloniaRenameGesture.Bind(caption, () => Rename(caption, selected()));

    internal void AddMenu(
        ContextMenu menu,
        Control target,
        Selection selection
    ) {
        if (selection.rename is { } rename)
        {
            var entry = new MenuItem
            {
                Header = "Rename",
                IsEnabled = interactions.Query(rename(selection.name)).canExecute,
                InputGesture = new KeyGesture(AvaloniaRenameGesture.KEY)
            };
            entry.Click += (
                _,
                _
            ) => Rename(target, selection);
            menu.Items.Add(entry);
        }

        if (selection.delete is { } delete)
        {
            var entry = new MenuItem
            {
                Header = "Delete",
                IsEnabled = interactions.Query(delete).canExecute,
                InputGesture = new KeyGesture(Key.Delete)
            };
            entry.Click += (
                _,
                _
            ) => Delete(selection);
            menu.Items.Add(entry);
        }
    }

    private bool Delete(Selection selection)
    {
        if (selection.delete is not { } request || !interactions.Query(request).canExecute)
        {
            return false;
        }
        enqueue(request);
        return true;
    }

    private bool Rename(
        Control target,
        Selection selection
    ) {
        if (selection.rename is not { } rename || !interactions.Query(rename(selection.name)).canExecute
            || TopLevel.GetTopLevel(target) is not Window owner
        ) {
            return false;
        }

        var name = new TextBox { Text = selection.name };
        AutomationProperties.SetName(name, "Name");
        var validation = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var accept = new Button { Content = "Rename", IsDefault = true };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancel, accept }
        };
        var dialog = new Window
        {
            Title = "Rename",
            Width = 360,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(16), Spacing = 12, Children = { name, validation, buttons } }
        };
        dialog.Opened += (
            _,
            _
        ) =>
        {
            name.Focus();
            name.SelectAll();
        };
        cancel.Click += (
            _,
            _
        ) => dialog.Close();
        accept.Click += (
            _,
            _
        ) =>
        {
            string value = (name.Text ?? string.Empty).Trim();
            if (string.Equals(value, selection.name, StringComparison.Ordinal))
            {
                dialog.Close();
                return;
            }
            EditorActionRequest request = rename(value);
            EditorActionAvailability availability = interactions.Query(request);
            if (!availability.canExecute)
            {
                validation.Text = availability.reason;
                validation.IsVisible = true;
                name.Focus();
                return;
            }
            dialog.Close();
            enqueue(request);
        };
        showModal(dialog, owner);
        return true;
    }

    private static KeyModifiers PrimaryModifier(Control target)
        => target.GetPlatformSettings()?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

    internal readonly record struct Selection(
        string name,
        Func<string, EditorActionRequest>? rename,
        EditorActionRequest? delete
    );
}
