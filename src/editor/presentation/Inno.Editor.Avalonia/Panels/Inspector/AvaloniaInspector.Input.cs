using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Inno.Core.Input;
using Inno.Editor.Assets;
using Inno.Input;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private void AddInputProfileFields(
        StackPanel content,
        DataAssetDocuments documents,
        Guid assetID,
        Guid revision
    ) {
        InputActionProfile profile = documents.ReadInputProfile(assetID);
        var tools = new StackPanel { Classes = { "inspector-fields" } };
        content.Children.Add(AvaloniaInspectorControls.CreateInspectorSection("Bindings", tools));
        try
        {
            profile.Validate();
        }
        catch (InvalidOperationException error)
        {
            tools.Children.Add(InspectorLabel(error.Message));
            return;
        }

        foreach (string conflict in documents.GetInputConflicts(assetID))
        {
            tools.Children.Add(new TextBlock { Text = conflict, TextWrapping = TextWrapping.Wrap });
        }

        var capture = new InputBindingCapture();
        (Button button, string caption)? listening = null;
        IDisposable? gamepadCapture = null;
        foreach (InputActionMap map in profile.maps)
        {
        foreach (InputActionDefinition action in map.actions)
        {
        foreach (InputActionBinding binding in action.bindings)
        {
            string control = binding.deviceID.Length == 0 ? "Unassigned" : binding.controlID;
            string caption = $"Capture {control}";
            var start = new Button { Content = caption, HorizontalAlignment = HorizontalAlignment.Stretch };
            tools.Children.Add(CreateInspectorPropertyRow($"{map.id}/{action.id}/{binding.id}", start));
            start.Click += (
                _,
                _
            ) =>
            {
                Cancel();
                if (!start.Focus())
                {
                    return;
                }
                capture.Begin(assetID, revision, action.id, binding.id);
                listening = (start, caption);
                start.SetValue(AvaloniaWindowInput.CAPTURES_KEYBOARD, true);
                keyboardCaptureChanged?.Invoke(true);
                start.Content = "Press a key, mouse button or gamepad control";
                if (m_interactions.TryGetModule(out AvaloniaViewportSession? viewport) && viewport is not null)
                {
                    gamepadCapture = viewport.CaptureNextGamepadControl(
                        gamepadControl => Submit(Gamepad.TYPE_ID, gamepadControl.ToString(), KeyModifier.None)
                    );
                }
            };
            start.LostFocus += (
                _,
                _
            ) => Cancel();
            start.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
            start.AddHandler(InputElement.PointerPressedEvent, OnPointer, RoutingStrategies.Tunnel);
        }
        }
        }

        Window? window = null;
        tools.AttachedToVisualTree += (
            _,
            _
        ) =>
        {
            window = TopLevel.GetTopLevel(tools) as Window;
            if (window is not null) window.Deactivated += OnDeactivated;
        };
        tools.DetachedFromVisualTree += (
            _,
            _
        ) =>
        {
            if (window is not null) window.Deactivated -= OnDeactivated;
            window = null;
            Cancel();
        };
        AddInputMonitor(tools);

        void OnDeactivated(
            object? sender,
            EventArgs args
        ) => Cancel();

        void Cancel()
        {
            gamepadCapture?.Dispose();
            gamepadCapture = null;
            capture.Cancel();
            if (listening is { } current)
            {
                current.button.ClearValue(AvaloniaWindowInput.CAPTURES_KEYBOARD);
                current.button.Content = current.caption;
                listening = null;
                keyboardCaptureChanged?.Invoke(false);
            }
        }

        void OnKey(
            object? sender,
            KeyEventArgs args
        ) {
            if (!ReferenceEquals(listening?.button, sender))
            {
                return;
            }
            args.Handled = true;
            KeyCode key = AvaloniaWindowInput.GetPhysicalKey(args.PhysicalKey);
            switch (key)
            {
                case KeyCode.Escape:
                    Cancel();
                    break;
                case KeyCode.Unknown or KeyCode.LeftCtrl or KeyCode.RightCtrl or KeyCode.LeftShift or KeyCode.RightShift
                     or KeyCode.LeftAlt or KeyCode.RightAlt or KeyCode.LeftSuper or KeyCode.RightSuper:
                    break;
                default:
                    Submit(InputActionBinding.KEYBOARD_ID, key.ToString(), AvaloniaWindowInput.GetModifiers(args.KeyModifiers));
                    break;
            }
        }

        void OnPointer(
            object? sender,
            PointerPressedEventArgs args
        ) {
            if (sender is Button target && ReferenceEquals(listening?.button, target)
                && AvaloniaWindowInput.GetButton(args.GetCurrentPoint(target).Properties.PointerUpdateKind) is { } button
            ) {
                args.Handled = true;
                Submit(InputActionBinding.POINTER_ID, button.ToString(), AvaloniaWindowInput.GetModifiers(args.KeyModifiers));
            }
        }

        void Submit(
            string device,
            string control,
            KeyModifier modifiers
        ) {
            InputBindingEdit? edit = capture.Complete(device, control, modifiers);
            Cancel();
            if (edit is not null)
            {
                ExecuteDataAssetRequest(m_interactions.CreateRequest(AssetActionIDs.EDIT_INPUT_BINDING, edit));
            }
        }
    }

    private void AddInputMonitor(StackPanel tools)
    {
        var monitor = new TextBlock { TextWrapping = TextWrapping.Wrap };
        tools.Children.Add(monitor);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (
            _,
            _
        ) => Refresh();
        monitor.AttachedToVisualTree += (
            _,
            _
        ) =>
        {
            Refresh();
            timer.Start();
        };
        monitor.DetachedFromVisualTree += (
            _,
            _
        ) => timer.Stop();

        void Refresh()
        {
            if (!m_interactions.TryGetModule(out AvaloniaViewportSession? viewport)
                || viewport is null || viewport.inputSnapshot == InputSnapshot.empty
            ) {
                monitor.Text = "Start Play to monitor devices and actions.";
                return;
            }
            InputSnapshot raw = viewport.inputSnapshot;
            InputActionFrame actions = viewport.inputActions;
            IEnumerable<string> devices = raw.devices.Select(device => (
                $"{device.typeID}: "
                + string.Join(", ", device.controls.Where(value => value.Value != 0).Select(value => $"{value.Key} {value.Value:0.##}"))
            ));
            IEnumerable<string> values = actions.actions.Select(action => (
                $"{action.Key}: {action.Value.value}, "
                + $"pressed {action.Value.pressed}, released {action.Value.released}"
            ));
            monitor.Text = string.Join(
                Environment.NewLine,
                new[]
                    {
                        $"Input frame {raw.frameIndex}",
                        $"Keys: {string.Join(", ", raw.keysPressed)}",
                        $"Pointer: {raw.mousePosition} · {string.Join(", ", raw.mouseButtonsPressed)}"
                    }
                    .Concat(devices)
                    .Concat(values)
                    .Concat(viewport.usesPlayWorker ? ["Action readings are unavailable for isolated Play."] : Array.Empty<string>())
                    .Concat(actions.diagnostics)
            );
        }
    }
}
