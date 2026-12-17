using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

using DockEdge = Avalonia.Controls.Dock;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaContentControls(IEditorInteractionHost interactions)
{
    internal static readonly Thickness PANEL_CONTENT_INSET = new(12);

    internal StackPanel Create(
        EditorPanelContent content,
        Func<DragEventArgs, Guid?> resolveDrag,
        AssetDeploymentScope scope = AssetDeploymentScope.AuthoringOnly,
        Action<Action>? dispatch = null,
        Func<string, Control?>? createPropertyRow = null
    ) {
        var items = new StackPanel { Spacing = 8 };
        Populate(items, content, resolveDrag, scope, dispatch, createPropertyRow);
        return items;
    }

    internal Control CreateWorkspace(
        EditorPanelContent content,
        Func<DragEventArgs, Guid?> resolveDrag
    ) {
        var workspace = new DockPanel { LastChildFill = true };
        Populate(workspace, content, resolveDrag, AssetDeploymentScope.AuthoringOnly, null, null);
        return workspace;
    }

    private void Populate(
        Panel items,
        EditorPanelContent content,
        Func<DragEventArgs, Guid?> resolveDrag,
        AssetDeploymentScope scope,
        Action<Action>? dispatch,
        Func<string, Control?>? createPropertyRow
    ) {
        if (content.assetEditorTypeID != Guid.Empty)
        {
            items.Children.Add(new AvaloniaAssetWorkspace(interactions, content.assetEditorTypeID, resolveDrag));
        }
        content.Present(
            text => Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }),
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
                Add(button);
            },
            (
                label,
                type,
                owner,
                token,
                update
            ) =>
            {
                var declaredType = new WeakReference<Type>(type);
                ComboBox picker = new AvaloniaFormFields(resolveDrag).SelectAssetReference(
                    label,
                    token,
                    () => (
                        declaredType.TryGetTarget(out Type? target)
                        && interactions.TryGetModule(out AssetEditingModule? assets) && assets is not null
                        ? assets.GetReferenceChoices(target, scope, owner)
                        : []
                    ),
                    value => Dispatch(() => update(value))
                );
                Add(AvaloniaInspectorControls.CreatePropertyRow(label, picker));
            },
            (
                type,
                create,
                queue
            ) =>
            {
                if (!typeof(Control).IsAssignableFrom(type))
                {
                    return null;
                }
                if (!interactions.TryGetModule(out AvaloniaViewRetirement? retirement) || retirement is null)
                {
                    throw new InvalidOperationException("The presentation generation is unavailable.");
                }
                retirement.TrackRetirement(type.Assembly);
                Control view = (Control)(create(action => Dispatch(() => queue(action)))
                                         ?? throw new InvalidOperationException("An editor view factory returned null."));
                if (view.Parent is not null || TopLevel.GetTopLevel(view) is not null)
                {
                    throw new InvalidOperationException("An editor view factory must return an unparented control.");
                }
                var host = new Decorator();
                try
                {
                    retirement.TrackRetirement(view.GetType().Assembly);
                    host.Child = view;
                    Add(host, hostedView: true);
                }
                catch
                {
                    host.Child = null;
                    (view as IDisposable)?.Dispose();
                    throw;
                }
                return () =>
                {
                    try
                    {
                        host.Child = null;
                        _ = items.Children.Remove(host);
                    }
                    finally
                    {
                        (view as IDisposable)?.Dispose();
                    }
                };
            },
            name =>
            {
                if (createPropertyRow?.Invoke(name) is { } row)
                {
                    Add(row);
                }
            }
        );

        void Add(
            Control control,
            bool hostedView = false
        ) {
            if (items is DockPanel)
            {
                DockPanel.SetDock(control, DockEdge.Top);
                if (!hostedView)
                {
                    control.Margin = PANEL_CONTENT_INSET;
                }
            }
            items.Children.Add(control);
        }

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
