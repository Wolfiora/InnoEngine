using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaItemActions(
    IEditorInteractionHost interactions,
    Action<EditorActionRequest> enqueue
) {
    private readonly AvaloniaRenameGesture m_rename = new();

    internal void Bind(
        Control target,
        Func<Selection> selected,
        Func<Control?> selectedRow
    ) => target.AddHandler(
        InputElement.KeyDownEvent,
        (
            _,
            args
        ) =>
        {
            if (m_rename.IsEditingSource(args.Source))
            {
                return;
            }
            if (m_rename.Matches(args))
            {
                args.Handled = Rename(FindCaption(selectedRow()), selected());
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
        InlineEditableCaption caption,
        Func<Selection> selected
    ) => caption.BindRename(() => Rename(caption, selected()));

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
            ) => Rename(FindCaption(target), selection);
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
        InlineEditableCaption? caption,
        Selection selection
    ) => caption is not null && selection.rename is { } rename && interactions.Query(rename(selection.name)).canExecute
         && caption.BeginEdit(selection.name, value =>
         {
             EditorActionRequest request = rename(value);
             EditorActionAvailability availability = interactions.Query(request);
             if (!availability.canExecute)
             {
                 return availability.reason ?? "This name is unavailable.";
             }
             enqueue(request);
             return null;
         });

    private InlineEditableCaption? FindCaption(Control? row)
    {
        if (row is TreeViewItem { Header: Panel header })
        {
            return header.Children.OfType<InlineEditableCaption>().FirstOrDefault();
        }
        return row?.FindDescendantOfType<InlineEditableCaption>();
    }

    private KeyModifiers PrimaryModifier(Control target)
        => target.GetPlatformSettings()?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

    internal readonly record struct Selection(
        string name,
        Func<string, EditorActionRequest>? rename,
        EditorActionRequest? delete
    );
}
