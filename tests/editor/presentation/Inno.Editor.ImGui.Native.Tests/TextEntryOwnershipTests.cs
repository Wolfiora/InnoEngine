using Xunit;
using Inno.Adapter.Platform.Sdl3;
using Inno.Adapter.Presentation.ImGui;
using Inno.Core.Input;
using Inno.Native.ImGui;
using Inno.Native.Sdl3;
using Inno.Platform;
using Inno.Testing.Sdl3;

using NativeImGui = Inno.Native.ImGui.ImGui;

namespace Inno.Editor.ImGui.Native.Tests;

public sealed unsafe class TextEntryOwnershipTests
{
    [Fact]
    public void NativeImeCallbackPublishesCaretWithoutActivatingThePlatform()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(TextEntryOwnershipTests) + "." + nameof(NativeImeCallbackPublishesCaretWithoutActivatingThePlatform)
        )) {
            return;
        }
        using var app = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using Sdl3PlatformWindow window = app.CreateWindow(new PlatformWindowOptions { visible = false, width = 320, height = 240 });
        using PlatformImGuiContext context = app.CreateImGuiContext(window, ImGuiContextFlags.None, new ImGuiInteractionOptions(false, 1));
        context.SetIniFile(null);
        ImGuiNativeContext* nativeContext = NativeImGui.Raw.GetCurrentContext();
        ImGuiViewport* viewport = NativeImGui.Raw.GetMainViewport();
        ImGuiPlatformIO* platform = NativeImGui.Raw.GetPlatformIO();
        Assert.True(platform->PlatformSetImeDataFn != null);
        var data = new ImGuiPlatformImeData()
        {
            WantTextInput = 1,
            WantVisible = 1,
            InputPos = new ImVec2C { X = viewport->Pos.X + 12f, Y = viewport->Pos.Y + 24f },
            InputLineHeight = 18f,
            ViewportId = viewport->ID
        };
        platform->PlatformSetImeDataFn(nativeContext, viewport, &data);
        PlatformTextInputRequest request = Assert.IsType<PlatformTextInputRequest>(context.textInputRequest);
        Assert.Equal(window.windowID, request.windowID);
        Assert.Equal(new TextInputArea(12f, 24f, 1f, 18f), request.area);
        Assert.Equal(0, SDL.Raw.TextInputActive((SDLWindow*)window.sdlWindowHandle));
        data.WantTextInput = 0;
        platform->PlatformSetImeDataFn(nativeContext, viewport, &data);
        Assert.Null(context.textInputRequest);
        data.WantTextInput = 1;
        platform->PlatformSetImeDataFn(nativeContext, viewport, &data);
        Assert.NotEqual(request.owner, context.textInputRequest!.owner);
    }
}
