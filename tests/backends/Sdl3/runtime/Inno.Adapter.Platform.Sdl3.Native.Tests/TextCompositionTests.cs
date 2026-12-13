using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Native.Sdl3;
using Inno.Platform;
using Inno.Testing.Sdl3;

namespace Inno.Adapter.Platform.Sdl3.Native.Tests;

public sealed unsafe class TextCompositionTests
{
    [Fact]
    public void NativeQueuePreservesCompositionAndMarksItsConfirmKey()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(TextCompositionTests) + "." + nameof(NativeQueuePreservesCompositionAndMarksItsConfirmKey)
        )) {
            return;
        }
        using var module = new Sdl3NativeModule();
        using var app = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using Sdl3PlatformWindow window = app.CreateWindow(new PlatformWindowOptions { visible = false, width = 40, height = 40 });
        while (app.PollEvent(out _)) { }
        ReadOnlySpan<byte> editing = "a😀b\0"u8;
        ReadOnlySpan<byte> committed = "你好\0"u8;
        fixed (byte* edit = editing)
        fixed (byte* text = committed)
        {
            SDLEvent evnt = default;
            evnt.Edit.Type = SDLEventType.TextEditing;
            evnt.Edit.WindowId = window.windowID;
            evnt.Edit.Text = (sbyte*)edit;
            evnt.Edit.Start = 1;
            evnt.Edit.Length = 1;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&evnt));
            evnt = default;
            evnt.Text.Type = SDLEventType.TextInput;
            evnt.Text.WindowID = window.windowID;
            evnt.Text.Text = (sbyte*)text;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&evnt));
            evnt = default;
            evnt.Key.Type = SDLEventType.KeyDown;
            evnt.Key.WindowID = window.windowID;
            evnt.Key.Key = SDL.Constants.SDLK_RETURN;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&evnt));
            evnt.Key.Type = SDLEventType.KeyUp;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&evnt));
            List<Event> events = [];
            while (app.PollEvent(out Event? translated))
            {
                if (translated is TextCompositionEvent or TextInputEvent or KeyEvent)
                {
                    events.Add(translated);
                }
            }
            TextCompositionEvent composition = Assert.IsType<TextCompositionEvent>(events[0]);
            Assert.Equal("a😀b", composition.composition!.text);
            Assert.Equal(1, composition.composition.selectionStart);
            Assert.Equal(2, composition.composition.selectionLength);
            Assert.Equal("你好", Assert.IsType<TextInputEvent>(events[1]).text);
            Assert.All(events.OfType<KeyEvent>(), key => Assert.True(key.isTextInput));
            Assert.Equal(4, events.Count);
            evnt.Key.Type = SDLEventType.KeyDown;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&evnt));
            while (app.PollEvent(out Event? translated))
            {
                if (translated is KeyPressedEvent pressed) Assert.False(pressed.isTextInput);
            }

            evnt = default;
            evnt.Window.Type = SDLEventType.WindowFocusLost;
            evnt.Window.WindowID = window.windowID;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&evnt));
            evnt = default;
            evnt.Key.Type = SDLEventType.KeyDown;
            evnt.Key.WindowID = window.windowID;
            evnt.Key.Key = SDL.Constants.SDLK_A;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&evnt));
            evnt = default;
            evnt.Window.Type = SDLEventType.WindowFocusGained;
            evnt.Window.WindowID = window.windowID;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&evnt));
            events.Clear();
            while (app.PollEvent(out Event? translated))
            {
                if (translated is WindowFocusChangedEvent or KeyEvent) events.Add(translated);
            }
            Assert.False(Assert.IsType<WindowFocusChangedEvent>(events[0]).isFocused);
            Assert.IsType<KeyPressedEvent>(events[1]);
            Assert.True(Assert.IsType<WindowFocusChangedEvent>(events[2]).isFocused);
        }
    }
}
