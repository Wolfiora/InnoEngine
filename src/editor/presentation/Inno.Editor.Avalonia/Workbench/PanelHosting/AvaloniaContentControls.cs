using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal static class AvaloniaContentControls
{
    internal static StackPanel Create(
        EditorPanelContent content,
        IEditorInteractionHost interactions,
        Func<DragEventArgs, AssetPath?> resolveDrag,
        AssetDeploymentScope scope = AssetDeploymentScope.AuthoringOnly,
        Action<Action>? dispatch = null
    ) {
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
                ) => Dispatch(activate);
                items.Children.Add(button);
            },
            (
                label,
                type,
                owner,
                token,
                update
            ) =>
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 8 };
                row.Children.Add(new TextBlock
                {
                    Text = label,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var declaredType = new WeakReference<Type>(type);
                ComboBox picker = AvaloniaFormFields.SelectAssetReference(
                    label,
                    token,
                    () => (
                        declaredType.TryGetTarget(out Type? target)
                        && interactions.TryGetModule(out AssetEditingModule? assets) && assets is not null
                        ? assets.GetReferenceChoices(target, scope, owner)
                        : []
                    ),
                    resolveDrag,
                    value => Dispatch(() => update(value))
                );
                Grid.SetColumn(picker, 1);
                row.Children.Add(picker);
                items.Children.Add(row);
            }
        );
        return items;

        void Dispatch(Action action)
        {
            if (dispatch is null)
            {
                action();
            }
            else
            {
                dispatch(action);
            }
        }
    }
}
