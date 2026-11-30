using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Xunit;
using Inno.Adapter.Platform.Sdl3;
using Inno.Adapter.Presentation;
using Inno.Adapter.Presentation.ImGui;
using Inno.Native.ImGui;
using Inno.Platform;
using Inno.Testing.Sdl3;

using NativeImGui = Inno.Native.ImGui.ImGui;

namespace Inno.Editor.ImGui.Native.Tests;

public sealed unsafe partial class ViewportMetricsTests
{
    [Fact]
    public void RuntimeImagesResolveFinalControlFocusAndPopupAdmission()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(ViewportMetricsTests) + "." + nameof(RuntimeImagesResolveFinalControlFocusAndPopupAdmission)
        )) {
            return;
        }
        using var app = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using Sdl3PlatformWindow window = app.CreateWindow(new PlatformWindowOptions { visible = false, width = 640, height = 480 });
        using PlatformImGuiContext context = app.CreateImGuiContext(
            window,
            ImGuiContextFlags.None,
            new ImGuiInteractionOptions(false, 1),
            new FixtureRenderer()
        );
        context.SetIniFile(null);
        Vector2 first = default;
        Vector2 second = default;
        bool popup = false;
        bool hideSecond = false;
        void Draw()
        {
            NativeImGui.SetNextWindowPos(new Vector2(0, 0));
            NativeImGui.SetNextWindowSize(new Vector2(400, 350));
            bool open = true;
            NativeImGui.Begin("Runtime previews", ref open);
            first = NativeImGui.GetCursorScreenPos() + new Vector2(25);
            context.DrawViewport("first", new ImGuiTextureHandle(1), new Vector2(150, 90));
            Assert.Throws<InvalidOperationException>(() => context.CaptureViewportInput());
            if (!hideSecond)
            {
                second = NativeImGui.GetCursorScreenPos() + new Vector2(25);
                context.DrawViewport("second", new ImGuiTextureHandle(1), new Vector2(150, 90));
            }
            if (popup) NativeImGui.OpenPopup("Preview popup");
            if (NativeImGui.BeginPopup("Preview popup"))
            {
                NativeImGui.TextUnformatted("Preview input is suspended.");
                NativeImGui.EndPopup();
            }
            NativeImGui.End();
        }
        void Frame(
            Vector2? mouse = null,
            bool? down = null
        ) => context.RenderFrame(Draw, () =>
        {
            ImGuiIO* io = NativeImGui.Raw.GetIO();
            if (mouse is { } position) NativeImGui.Raw.AddMousePosEvent(io, position.X, position.Y);
            if (down is { } pressed) NativeImGui.Raw.AddMouseButtonEvent(io, 0, pressed ? (byte)1 : (byte)0);
        });
        Frame();
        Frame();
        Frame(first, true);
        Frame(first, false);
        IReadOnlyList<PresentationViewportInput> previous = context.CaptureViewportInput();
        Assert.Equal("first", Assert.Single(previous.Where(value => value.focused)).id);
        Frame(second, true);
        Frame(second, false);
        Assert.Equal("second", Assert.Single(context.CaptureViewportInput().Where(value => value.focused)).id);
        Assert.Equal("first", Assert.Single(previous.Where(value => value.focused)).id);
        popup = true;
        Frame();
        Assert.DoesNotContain(context.CaptureViewportInput(), value => value.focused || value.hovered);
        hideSecond = true;
        Frame();
        Assert.Equal("first", Assert.Single(context.CaptureViewportInput()).id);
        Assert.Equal(2, previous.Count);
        Assert.Throws<InvalidOperationException>(() => context.RenderFrame(() =>
        {
            Draw();
            throw new InvalidOperationException("Rejected presentation frame.");
        }));
        Assert.Empty(context.CaptureViewportInput());
        Assert.Equal(2, previous.Count);
    }
}
