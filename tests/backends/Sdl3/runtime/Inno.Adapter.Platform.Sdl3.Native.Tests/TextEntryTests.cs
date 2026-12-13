using Xunit;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Native.Sdl3;
using Inno.Platform;
using Inno.Testing.Sdl3;

namespace Inno.Adapter.Platform.Sdl3.Native.Tests;

public sealed unsafe class TextEntryTests
{
    [Fact]
    public void HostOwnsNativeActivationCaretReplacementAndFocusLoss()
    {
        if (NativeWindowTestHost.RunIfRequired(nameof(TextEntryTests) + "." + nameof(HostOwnsNativeActivationCaretReplacementAndFocusLoss)))
        {
            return;
        }
        using var module = new Sdl3NativeModule();
        using var app = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using Sdl3PlatformWindow first = app.CreateWindow(new PlatformWindowOptions { visible = false, width = 40, height = 40 });
        using Sdl3PlatformWindow second = app.CreateWindow(new PlatformWindowOptions { visible = false, width = 40, height = 40 });
        while (app.PollEvent(out _)) { }
        ObserveWindow(module, app, first, SDLEventType.WindowShown);
        ObserveWindow(module, app, first, SDLEventType.WindowFocusGained);
        var identities = new IdentityAllocator();
        var firstOwner = new TextOwner();
        var secondOwner = new TextOwner();
        identities.Register(firstOwner);
        identities.Register(secondOwner);
        RuntimeIdentity firstID = firstOwner.identity.runtimeIdentity!.Value;
        RuntimeIdentity secondID = secondOwner.identity.runtimeIdentity!.Value;
        var request = new PlatformTextInputRequest(first.windowID, firstID, new TextInputArea(10f, 12f, 1f, 18f));
        app.SetTextInput(request);
        Assert.NotEqual(0, module.context.Raw.TextInputActive((SDLWindow*)first.sdlWindowHandle));
        SDLRect rectangle = default;
        int cursor = -1;
        Assert.NotEqual(0, module.context.Raw.GetTextInputArea((SDLWindow*)first.sdlWindowHandle, &rectangle, &cursor));
        Assert.Equal(10, rectangle.X);
        Assert.Equal(12, rectangle.Y);
        Assert.Equal(18, rectangle.H);
        Assert.Equal(0, cursor);
        while (app.PollEvent(out _)) { }
        fixed (byte* text = "draft\0"u8)
        {
            SDLEvent editing = default;
            editing.Edit.Type = SDLEventType.TextEditing;
            editing.Edit.WindowId = first.windowID;
            editing.Edit.Text = (sbyte*)text;
            editing.Edit.Start = 0;
            editing.Edit.Length = 5;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&editing));
            bool composing = false;
            while (app.PollEvent(out Event? evnt))
            {
                composing |= evnt is TextCompositionEvent { composition: not null };
            }
            Assert.True(composing);
            app.SetTextInput(new PlatformTextInputRequest(first.windowID, firstID, new TextInputArea(11f, 12f, 1f, 18f)));
            while (app.PollEvent(out Event? evnt))
            {
                Assert.False(evnt is TextCompositionEvent { composition: null });
            }
            app.SetTextInput(new PlatformTextInputRequest(first.windowID, secondID, request.area));
            bool canceled = false;
            while (app.PollEvent(out Event? evnt))
            {
                canceled |= evnt is TextCompositionEvent { composition: null };
            }
            Assert.True(canceled);
            Assert.NotEqual(0, module.context.Raw.TextInputActive((SDLWindow*)first.sdlWindowHandle));
        }
        ObserveWindow(module, app, second, SDLEventType.WindowShown);
        ObserveWindow(module, app, second, SDLEventType.WindowFocusGained);
        app.SetTextInput(new PlatformTextInputRequest(second.windowID, secondID, new TextInputArea(4f, 5f, 1f, 12f)));
        Assert.Equal(0, module.context.Raw.TextInputActive((SDLWindow*)first.sdlWindowHandle));
        Assert.NotEqual(0, module.context.Raw.TextInputActive((SDLWindow*)second.sdlWindowHandle));
        ObserveWindow(module, app, second, SDLEventType.WindowFocusLost);
        Assert.Equal(0, module.context.Raw.TextInputActive((SDLWindow*)second.sdlWindowHandle));
        app.SetTextInput(new PlatformTextInputRequest(second.windowID, secondID, request.area));
        Assert.Equal(0, module.context.Raw.TextInputActive((SDLWindow*)second.sdlWindowHandle));
        app.SetTextInput(null);
    }

    private static void ObserveWindow(
        Sdl3NativeModule module,
        Sdl3PlatformApplication app,
        Sdl3PlatformWindow window,
        SDLEventType type
    ) {
        SDLEvent evnt = default;
        evnt.Window.Type = type;
        evnt.Window.WindowID = window.windowID;
        Assert.NotEqual(0, module.context.Raw.PushEvent(&evnt));
        while (app.PollEvent(out _)) { }
    }

    private sealed class TextOwner : IdentityObject;
}
