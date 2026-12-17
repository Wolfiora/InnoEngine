using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Xunit;
using Inno.Adapter.Platform;
using Inno.Core.Events;
using Inno.Platform;

namespace Inno.Editor.Avalonia.Tests;

public sealed class AvaloniaWindowTests
{
    [Fact]
    public async Task FirstClickReportsWindowPositionBeforeEachButtonEdgeEvenWhenTheControlHandlesIt()
    {
        using HeadlessUnitTestSession session = HeadlessUnitTestSession.StartNew(typeof(Application));
        await session.Dispatch(ExerciseFirstClick, CancellationToken.None);
    }

    [Fact]
    public async Task InputMethodOwnsProcessedKeysUntilReleaseAfterCommit()
    {
        using HeadlessUnitTestSession session = HeadlessUnitTestSession.StartNew(typeof(Application));
        await session.Dispatch(ExerciseInputMethod, CancellationToken.None);
    }

    [Fact]
    public async Task ReusedWindowIDRejectsRetiredInputCloseAndRedrawWhileAnotherApplicationKeepsItsRoute()
    {
        using HeadlessUnitTestSession session = HeadlessUnitTestSession.StartNew(typeof(Application));
        await session.Dispatch(ExerciseWindows, CancellationToken.None);
    }

    private void ExerciseFirstClick()
    {
        List<Window> hosts = [];
        var provider = new AvaloniaPlatformProvider(host =>
        {
            hosts.Add(host);
            return (new PlatformNativeHandles(hosts.Count), null);
        });
        using IPlatformApplication application = provider.CreateApplication();
        using IPlatformWindow window = application.CreateWindow(new PlatformWindowOptions());
        Window host = Assert.Single(hosts);
        var surface = new Border { Background = Brushes.Black, Focusable = true, Margin = new Thickness(10) };
        host.Content = surface;
        surface.PointerPressed += (
            _,
            args
        ) =>
        {
            surface.Focus();
            args.Handled = true;
        };
        Dispatcher.UIThread.RunJobs();
        Drain(application);

        host.MouseDown(new Point(45, 70), MouseButton.Left, RawInputModifiers.None);
        host.MouseUp(new Point(46, 71), MouseButton.Left, RawInputModifiers.None);

        Assert.True(surface.IsFocused);
        List<Event> events = Drain(application);
        MouseButtonPressedEvent press = Assert.Single(events.OfType<MouseButtonPressedEvent>());
        MouseButtonReleasedEvent release = Assert.Single(events.OfType<MouseButtonReleasedEvent>());
        Assert.Equal(window.windowID, press.windowID);
        Assert.Equal(window.windowID, release.windowID);
        Assert.True(events.IndexOf(press) < events.IndexOf(release));
        MouseMovedEvent down = Assert.IsType<MouseMovedEvent>(events[events.IndexOf(press) - 1]);
        MouseMovedEvent up = Assert.IsType<MouseMovedEvent>(events[events.IndexOf(release) - 1]);
        Assert.Equal((45f, 70f), (down.x, down.y));
        Assert.Equal((46f, 71f), (up.x, up.y));
    }

    private void ExerciseInputMethod()
    {
        List<Window> hosts = [];
        var provider = new AvaloniaPlatformProvider(host =>
        {
            hosts.Add(host);
            return (new PlatformNativeHandles(hosts.Count), null);
        });
        using IPlatformApplication application = provider.CreateApplication();
        using IPlatformWindow window = application.CreateWindow(new PlatformWindowOptions());
        Dispatcher.UIThread.RunJobs();
        Window host = Assert.Single(hosts);
        Drain(application);

        SendText(host, "你好");
        host.KeyPress(Key.ImeProcessed, RawInputModifiers.None, PhysicalKey.Space, null);
        host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);

        List<Event> events = Drain(application);
        Assert.Equal("你好", Assert.Single(events.OfType<TextInputEvent>()).text);
        Assert.Equal(new[] { true, true, false, false }, events.OfType<KeyEvent>().Select(key => key.isTextInput));
        Assert.All(events.OfType<KeyPressedEvent>(), key => Assert.False(key.repeat));
    }

    private void ExerciseWindows()
    {
        List<Window> hosts = [];
        var provider = new AvaloniaPlatformProvider(host =>
        {
            hosts.Add(host);
            return (new PlatformNativeHandles(hosts.Count), null);
        });
        using IPlatformApplication first = provider.CreateApplication();
        using IPlatformApplication other = provider.CreateApplication();
        using IPlatformWindow original = first.CreateWindow(new PlatformWindowOptions());
        using IPlatformWindow independent = other.CreateWindow(new PlatformWindowOptions());
        Assert.Equal(original.windowID, independent.windowID);
        Dispatcher.UIThread.RunJobs();
        Drain(first);
        Drain(other);
        List<uint> redraws = [];
        first.redrawRequested += redraws.Add;

        SendText(hosts[0], "first");
        SendText(hosts[1], "other");
        Assert.Equal("first", Assert.Single(Drain(first).OfType<TextInputEvent>()).text);
        hosts[0].SetRenderScaling(2);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(original.windowID, Assert.Single(redraws));
        Assert.Contains(Drain(first), static evnt => evnt is WindowResizeEvent);
        redraws.Clear();

        hosts[0].Hide();
        SendText(hosts[0], "hidden");
        List<Event> hidden = Drain(first);
        Assert.Contains(hidden, static evnt => evnt is WindowVisibilityChangedEvent { isVisible: false });
        Assert.Empty(hidden.OfType<TextInputEvent>());
        hosts[0].Show();
        hosts[0].Width += 80;
        hosts[0].UpdateLayout();
        SendText(hosts[0], "queued");
        original.RequestClose();
        original.Dispose();

        using IPlatformWindow replacement = first.CreateWindow(new PlatformWindowOptions { visible = false });
        Assert.Equal(original.windowID, replacement.windowID);
        Assert.Same(replacement, Assert.Single(first.GetWindows()));
        SendText(hosts[0], "late");
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(redraws);
        Assert.Empty(Drain(first));
        hosts[2].Show();
        SendText(hosts[2], "replacement");
        Assert.Equal("replacement", Assert.Single(Drain(first).OfType<TextInputEvent>()).text);
        Assert.Equal("other", Assert.Single(Drain(other).OfType<TextInputEvent>()).text);
    }

    private void SendText(
        Window host,
        string text
    ) => host.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = text });

    private List<Event> Drain(IPlatformApplication application)
    {
        List<Event> events = [];
        while (application.PollEvent(out Event? evnt))
        {
            events.Add(Assert.IsAssignableFrom<Event>(evnt));
        }
        return events;
    }
}
