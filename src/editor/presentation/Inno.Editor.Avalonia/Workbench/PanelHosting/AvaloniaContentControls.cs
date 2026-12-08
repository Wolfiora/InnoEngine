using Avalonia.Controls;
using Avalonia.Media;
using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

internal static class AvaloniaContentControls
{
    internal static StackPanel Create(EditorPanelContent content)
    {
        var items = new StackPanel { Spacing = 8 };
        content.Present(
            text => items.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }),
            (
                label,
                activate
            ) =>
            {
                var button = new Button { Content = label };
                button.Click += (
                    _,
                    _
                ) => activate();
                items.Children.Add(button);
            }
        );
        return items;
    }
}
