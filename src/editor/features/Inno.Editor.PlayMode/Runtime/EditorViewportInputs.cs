using System;
using System.Collections.Generic;
using System.Numerics;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Input;
using Inno.Rendering.Runtime;

using EngineVector2 = Inno.Core.Mathematics.Vector2;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Owns focus arbitration for the product's game and isolated-preview input endpoints.
/// </summary>
/// <remarks>
/// This host contract is not a script API. All calls belong to the creating thread. Registrations borrow
/// their event sinks and text readers until disposed; dispose them before their input sources.
/// </remarks>
public sealed class EditorViewportInputs : IDisposable
{
    /// <summary>
    /// The rendering identity of the Play Mode game view.
    /// </summary>
    public const string C_GAME_VIEW = "game-view";

    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private readonly Func<uint, uint?> m_resolveWindow;
    private readonly Dictionary<string, Endpoint> m_endpoints = new(StringComparer.Ordinal);
    private bool m_disposed;

    /// <summary>
    /// Creates the product's input arbitration using its focused-window resolver.
    /// </summary>
    /// <param name="resolveWindow">
    /// Resolves a presentation viewport to its focused platform window, or null.
    /// </param>
    public EditorViewportInputs(Func<uint, uint?> resolveWindow)
    {
        ArgumentNullException.ThrowIfNull(resolveWindow);
        m_resolveWindow = resolveWindow;
    }

    /// <summary>
    /// Registers one session endpoint without acquiring ownership of its input source.
    /// </summary>
    /// <param name="viewportID">
    /// The rendering identity owned by this session.
    /// </param>
    /// <param name="deliver">
    /// Receives admitted neutral events synchronously on the owner thread.
    /// </param>
    /// <param name="readTextInput">
    /// Reads the session's current text-entry lease.
    /// </param>
    /// <returns>
    /// A lease that removes routing and releases held input before returning.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The identity is already registered or the calling thread is wrong.
    /// </exception>
    public IDisposable Register(
        string viewportID,
        Action<Event> deliver,
        Func<TextInputRequest?> readTextInput
    ) {
        EnsureOwner();
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportID);
        ArgumentNullException.ThrowIfNull(deliver);
        ArgumentNullException.ThrowIfNull(readTextInput);
        if (m_endpoints.ContainsKey(viewportID))
        {
            throw new InvalidOperationException("The viewport already owns an input endpoint.");
        }
        var endpoint = new Endpoint(this, viewportID, new EditorViewportInputCapture(m_resolveWindow), deliver, readTextInput);
        deliver(new WindowFocusChangedEvent(0, false));
        m_endpoints.Add(viewportID, endpoint);
        return endpoint;
    }

    /// <summary>
    /// Checks whether a rendered image belongs to a registered runtime session.
    /// </summary>
    /// <param name="viewportID">
    /// The rendering identity.
    /// </param>
    /// <returns>
    /// Whether this product currently owns an endpoint for the image.
    /// </returns>
    public bool Contains(string viewportID)
    {
        EnsureOwner();
        return m_endpoints.ContainsKey(viewportID);
    }

    /// <summary>
    /// Releases focus and held controls before replacing the runtime using an existing product endpoint.
    /// </summary>
    /// <param name="viewportID">
    /// Registered rendering identity.
    /// </param>
    public void ReleaseFocus(string viewportID)
    {
        EnsureOwner();
        if (m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint)) Reset(endpoint);
    }

    /// <summary>
    /// Begins reporting the next completed presentation frame.
    /// </summary>
    public void BeginFrame()
    {
        EnsureOwner();
        foreach (Endpoint endpoint in m_endpoints.Values)
        {
            endpoint.reported = false;
            endpoint.capture.BeginFrame();
        }
    }

    /// <summary>
    /// Reports one image's final focus state after all presentation controls have been evaluated.
    /// </summary>
    /// <param name="viewportID">
    /// Registered rendering identity; unregistered images are ignored.
    /// </param>
    /// <param name="presentationViewportID">
    /// The presentation viewport containing the image.
    /// </param>
    /// <param name="origin">
    /// Window-local image origin in logical pixels.
    /// </param>
    /// <param name="size">
    /// Image size in logical pixels.
    /// </param>
    /// <param name="focused">
    /// Whether this specific image control owns keyboard focus.
    /// </param>
    /// <param name="hovered">
    /// Whether this image admits pointer interaction.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The image is reported twice or the calling thread is wrong.
    /// </exception>
    public void Report(
        string viewportID,
        uint presentationViewportID,
        Vector2 origin,
        Vector2 size,
        bool focused,
        bool hovered
    ) {
        EnsureOwner();
        if (!m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint)) return;
        if (endpoint.reported)
        {
            throw new InvalidOperationException("A session viewport must have one interactive presentation per frame.");
        }
        if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || size.X <= 0f || size.Y <= 0f
            || !float.IsFinite(origin.X) || !float.IsFinite(origin.Y)
        ) {
            throw new ArgumentOutOfRangeException(nameof(size));
        }
        endpoint.reported = true;
        endpoint.size = size;
        endpoint.hovered = hovered;
        endpoint.capture.Report(presentationViewportID, origin, size, focused, hovered);
    }

    /// <summary>
    /// Commits unique focus, releasing previous owners before admitting a new owner.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Multiple images claim focus; all endpoints are reset before rejection.
    /// </exception>
    public void CompleteFrame()
    {
        EnsureOwner();
        int focused = 0;
        foreach (Endpoint endpoint in m_endpoints.Values)
        {
            _ = endpoint.capture.CompleteFrame();
            if (endpoint.capture.focusedWindowID != 0) focused++;
        }
        if (focused > 1)
        {
            foreach (Endpoint endpoint in m_endpoints.Values)
            {
                Reset(endpoint);
            }
            throw new InvalidOperationException("Multiple session viewports claimed keyboard focus in the same presentation frame.");
        }
        if (focused == 1)
        {
            foreach (Endpoint endpoint in m_endpoints.Values)
            {
                if (!endpoint.automationFocused) continue;
                endpoint.automationFocused = false;
                if (endpoint.capture.focusedWindowID == 0) endpoint.deliver(new WindowFocusChangedEvent(0, false));
            }
        }
        foreach (Endpoint endpoint in m_endpoints.Values)
        {
            if (endpoint.windowID != 0 && endpoint.windowID != endpoint.capture.focusedWindowID)
            {
                endpoint.deliver(new WindowFocusChangedEvent(endpoint.windowID, false));
                endpoint.windowID = 0;
            }
        }
        foreach (Endpoint endpoint in m_endpoints.Values)
        {
            uint windowID = endpoint.capture.focusedWindowID;
            if (windowID != 0 && endpoint.windowID != windowID)
            {
                endpoint.deliver(new WindowFocusChangedEvent(windowID, true));
                endpoint.windowID = windowID;
            }
        }
    }

    /// <summary>
    /// Delivers an automation event to one registered session endpoint in session-local viewport coordinates.
    /// </summary>
    /// <param name="viewportID">
    /// The rendering identity of the target session.
    /// </param>
    /// <param name="evnt">
    /// The neutral input event; the session consumes it at its next frame boundary.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the identity is registered and received the event.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The calling thread is wrong.
    /// </exception>
    /// <remarks>
    /// An endpoint without presentation focus first receives automation focus, which lasts until another endpoint
    /// claims presentation focus or the endpoint is reset.
    /// </remarks>
    public bool Deliver(
        string viewportID,
        Event evnt
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportID);
        ArgumentNullException.ThrowIfNull(evnt);
        EnsureOwner();
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint))
        {
            return false;
        }
        if (endpoint.windowID == 0 && !endpoint.automationFocused)
        {
            endpoint.deliver(new WindowFocusChangedEvent(0, true));
            endpoint.automationFocused = true;
        }
        endpoint.deliver(evnt);
        return true;
    }

    /// <summary>
    /// Routes a platform event through the existing per-viewport capture policy.
    /// </summary>
    /// <param name="evnt">
    /// The borrowed event after Editor consumption has been decided.
    /// </param>
    public void ProcessEvent(Event evnt)
    {
        EnsureOwner();
        ArgumentNullException.ThrowIfNull(evnt);
        foreach (Endpoint endpoint in m_endpoints.Values)
        {
            if (endpoint.capture.Route(evnt) is not { } routed) continue;
            endpoint.deliver(routed);
            if (routed is WindowFocusChangedEvent { isFocused: false }
                or ApplicationSuspensionChangedEvent { isSuspended: true }
            ) {
                endpoint.windowID = 0;
            }
        }
    }

    /// <summary>
    /// Maps the focused endpoint's current text request into its platform window.
    /// </summary>
    /// <param name="windowID">
    /// Receives the focused platform window, or zero.
    /// </param>
    /// <param name="request">
    /// Receives copied window-local caret data, or null.
    /// </param>
    /// <returns>
    /// Whether a focused endpoint currently requests text entry.
    /// </returns>
    public bool TryGetTextInput(
        out uint windowID,
        out TextInputRequest? request
    ) {
        EnsureOwner();
        foreach (Endpoint endpoint in m_endpoints.Values)
        {
            if (endpoint.capture.focusedWindowID == 0 || endpoint.readTextInput() is not { } current) continue;
            if (endpoint.capture.MapTextInput(current.area) is not { } area) continue;
            windowID = endpoint.capture.focusedWindowID;
            request = new TextInputRequest(current.owner, area);
            return true;
        }
        windowID = 0;
        request = null;
        return false;
    }

    /// <summary>
    /// Maps presented input into physical output pixels. Without a presentation, automation uses output pixels directly.
    /// </summary>
    /// <param name="viewportID">
    /// Registered rendering identity.
    /// </param>
    /// <param name="snapshot">
    /// The owning session's current immutable frame.
    /// </param>
    /// <param name="pixelWidth">
    /// Positive render-target width.
    /// </param>
    /// <param name="pixelHeight">
    /// Positive render-target height.
    /// </param>
    /// <returns>
    /// Admitted output input, or suspended input when neither presentation nor automation holds focus.
    /// </returns>
    public RenderOutputInput GetOutputInput(
        string viewportID,
        InputSnapshot snapshot,
        int pixelWidth,
        int pixelHeight
    ) {
        EnsureOwner();
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelHeight);
        if (!m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint))
        {
            return RenderOutputInput.suspended;
        }
        EngineVector2 pointer = snapshot.mousePosition;
        if (endpoint.capture.focusedWindowID == 0)
        {
            if (!endpoint.automationFocused)
            {
                return RenderOutputInput.suspended;
            }
            bool insideOutput = pointer.x >= 0f && pointer.y >= 0f && pointer.x < pixelWidth && pointer.y < pixelHeight;
            return new RenderOutputInput(pointer, insideOutput, snapshot);
        }
        bool inside = endpoint.hovered && pointer.x >= 0f && pointer.y >= 0f
                      && pointer.x < endpoint.size.X && pointer.y < endpoint.size.Y;
        return new RenderOutputInput(
            new EngineVector2(pointer.x * pixelWidth / endpoint.size.X, pointer.y * pixelHeight / endpoint.size.Y),
            inside,
            snapshot
        );
    }

    /// <summary>
    /// Releases every endpoint on the owner thread; sources remain owned by their original lifetimes.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed) return;
        EnsureOwner();
        foreach (Endpoint endpoint in m_endpoints.Values)
        {
            Reset(endpoint);
        }
        m_endpoints.Clear();
        m_disposed = true;
    }

    private void Remove(Endpoint endpoint)
    {
        if (m_disposed) return;
        EnsureOwner();
        if (!m_endpoints.TryGetValue(endpoint.id, out Endpoint? current) || !ReferenceEquals(current, endpoint)) return;
        Reset(endpoint);
        m_endpoints.Remove(endpoint.id);
    }

    private void EnsureOwner()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (Environment.CurrentManagedThreadId != m_ownerThread)
        {
            throw new InvalidOperationException("Viewport input belongs to the Editor owner thread.");
        }
    }

    private static void Reset(Endpoint endpoint)
    {
        endpoint.capture.BeginFrame();
        _ = endpoint.capture.CompleteFrame();
        if (endpoint.windowID != 0 || endpoint.automationFocused)
        {
            endpoint.deliver(new WindowFocusChangedEvent(endpoint.windowID, false));
        }
        endpoint.windowID = 0;
        endpoint.automationFocused = false;
    }

    private sealed class Endpoint(
        EditorViewportInputs owner,
        string id,
        EditorViewportInputCapture capture,
        Action<Event> deliver,
        Func<TextInputRequest?> readTextInput
    ) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose() => owner.Remove(this);

        internal string id { get; } = id;
        internal EditorViewportInputCapture capture { get; } = capture;
        internal Action<Event> deliver { get; } = deliver;
        internal Func<TextInputRequest?> readTextInput { get; } = readTextInput;
        internal uint windowID { get; set; }
        internal bool automationFocused { get; set; }
        internal Vector2 size { get; set; }
        internal bool reported { get; set; }
        internal bool hovered { get; set; }
    }
}
