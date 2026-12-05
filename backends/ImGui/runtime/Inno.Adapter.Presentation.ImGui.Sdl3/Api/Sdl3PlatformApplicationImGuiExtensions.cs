using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Inno.Adapter.Platform.Sdl3;
using Inno.Native.Sdl3;
using Inno.Platform;

namespace Inno.Adapter.Presentation.ImGui;

/// <summary>
/// Extension APIs that add ImGui integration on top of <see cref="Sdl3PlatformApplication"/>.
/// </summary>
public static class Sdl3PlatformApplicationImGuiExtensions
{
    private static readonly ConditionalWeakTable<Sdl3PlatformApplication, ImGuiState> STATES = new();

    /// <summary>
    /// Creates SDL3 input and viewport integration for an ImGui presentation context.
    /// </summary>
    /// <param name="application">
    /// SDL3 application that owns the window and delivers its events.
    /// </param>
    /// <param name="window">
    /// Live primary SDL3 window borrowed by the context.
    /// </param>
    /// <param name="flags">
    /// ImGui features requested for this window.
    /// </param>
    /// <param name="interaction">
    /// Input conventions selected by the editor product.
    /// </param>
    /// <param name="renderer">
    /// Renderer transferred to the context on success. The caller retains ownership on failure.
    /// </param>
    /// <returns>
    /// The context that manages SDL3 callbacks and retires its renderer and detached windows.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The SDL3 application does not own the supplied SDL3 window.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The renderer or interaction options are null.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The application or window does not use SDL3.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The application is retiring, the window is closed or the window already owns an ImGui context.
    /// </exception>
    public static IPlatformImGuiContext CreatePresentationContext(
        IPlatformApplication application,
        IPlatformWindow window,
        ImGuiContextFlags flags,
        ImGuiInteractionOptions interaction,
        IPlatformImGuiRenderer renderer
    ) {
        ArgumentNullException.ThrowIfNull(renderer);
        if (application is not Sdl3PlatformApplication sdlApplication || window is not Sdl3PlatformWindow sdlWindow)
        {
            throw new NotSupportedException("SDL3 ImGui integration requires an SDL3 application and window.");
        }
        return sdlApplication.CreateImGuiContext(sdlWindow, flags, interaction, renderer);
    }

    /// <summary>
    /// Creates one ImGui context and transfers the supplied renderer ownership only after successful creation.
    /// </summary>
    /// <param name="application">
    /// Target platform application instance.
    /// </param>
    /// <param name="window">
    /// Target platform window.
    /// </param>
    /// <param name="contextFlags">
    /// ImGui context feature flags.
    /// </param>
    /// <param name="interaction">
    /// Explicit immutable keyboard and wheel conventions supplied by the product.
    /// </param>
    /// <param name="renderer">
    /// Optional presentation backend; ownership transfers on success and remains with the caller on failure.
    /// </param>
    /// <returns>
    /// The newly created context, which owns its renderer until complete retirement and disposal.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// An application, window, or interaction configuration is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The window does not belong to the supplied application.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The window is closed or already owns an ImGui context.
    /// </exception>
    public static PlatformImGuiContext CreateImGuiContext(
        this Sdl3PlatformApplication application,
        Sdl3PlatformWindow window,
        ImGuiContextFlags contextFlags,
        ImGuiInteractionOptions interaction,
        IPlatformImGuiRenderer? renderer = null
    ) {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(interaction);

        if (window.isClosed)
        {
            throw new InvalidOperationException("Cannot create an ImGui context for a closed window.");
        }
        bool registered = false;
        foreach (Sdl3PlatformWindow candidate in application.GetWindows())
        {
            registered |= ReferenceEquals(candidate, window);
        }
        if (!registered)
        {
            throw new ArgumentException("The window must belong to the supplied SDL application.", nameof(window));
        }

        ImGuiState state = STATES.GetValue(application, CreateState);
        if (state.isRetiring)
        {
            throw new InvalidOperationException("The application presentation state is retiring and cannot create another context.");
        }
        if (state.contexts.ContainsKey(window.windowID))
        {
            throw new InvalidOperationException("This window already owns an ImGui context.");
        }

        uint windowID = window.windowID;
        var context = new PlatformImGuiContext(
            application,
            window,
            contextFlags,
            interaction,
            renderer,
            retired => state.Release(windowID, retired)
        );
        state.contexts[windowID] = context;
        return context;
    }

    /// <summary>
    /// Retires and disposes the window's context, retaining its application registration if retirement fails.
    /// </summary>
    /// <param name="application">
    /// Target platform application instance.
    /// </param>
    /// <param name="window">
    /// Target platform window.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The application or window is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Retirement cannot complete at the current owner-thread safe point; the context remains owned.
    /// </exception>
    public static void DestroyImGuiContext(
        this Sdl3PlatformApplication application,
        Sdl3PlatformWindow window
    ) {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(window);

        if (!STATES.TryGetValue(application, out ImGuiState? state))
        {
            return;
        }
        if (!state.contexts.TryGetValue(window.windowID, out PlatformImGuiContext? context))
        {
            return;
        }
        context.Dispose();
    }

    private static ImGuiState CreateState(Sdl3PlatformApplication application)
    {
        var state = new ImGuiState(application);
        state.Register();
        return state;
    }

    private sealed class ImGuiState : ISdl3ApplicationExtension
    {
        private readonly Sdl3PlatformApplication m_application;
        private IDisposable? m_registration;
        private bool m_isRetiring;

        internal ImGuiState(Sdl3PlatformApplication application)
        {
            m_application = application;
        }

        void ISdl3ApplicationExtension.ProcessNativeEvent(
            Sdl3PlatformApplication application,
            scoped ReadOnlySpan<byte> nativeEventData
        ) {
            if (nativeEventData.Length < Marshal.SizeOf<SDLEvent>())
            {
                return;
            }

            SDLEvent sdlEvent = MemoryMarshal.Read<SDLEvent>(nativeEventData);
            foreach (PlatformImGuiContext context in contexts.Values)
            {
                context.ProcessEvent(ref sdlEvent);
            }
        }

        void ISdl3ApplicationExtension.PrepareLiveResizeWindow(
            Sdl3PlatformApplication application,
            uint windowID
        ) {
            foreach (PlatformImGuiContext context in contexts.Values)
            {
                context.PrepareLiveResizeWindow(windowID);
            }
        }

        void ISdl3ApplicationExtension.OnApplicationDisposing(Sdl3PlatformApplication application)
        {
            m_isRetiring = true;
            var retiring = new PlatformImGuiContext[contexts.Count];
            contexts.Values.CopyTo(retiring, 0);
            foreach (PlatformImGuiContext context in retiring)
            {
                context.Dispose();
            }
            STATES.Remove(application);
            m_registration?.Dispose();
            m_registration = null;
        }

        internal Dictionary<uint, PlatformImGuiContext> contexts { get; } = [];
        internal bool isRetiring => m_isRetiring;

        internal void Register() => m_registration = m_application.RegisterExtension(this);

        internal void Release(
            uint windowID,
            PlatformImGuiContext context
        ) {
            if (!contexts.TryGetValue(windowID, out PlatformImGuiContext? registered) || !ReferenceEquals(registered, context))
            {
                throw new InvalidOperationException("The retired ImGui context no longer owns its application registration.");
            }
            contexts.Remove(windowID);
        }
    }
}
