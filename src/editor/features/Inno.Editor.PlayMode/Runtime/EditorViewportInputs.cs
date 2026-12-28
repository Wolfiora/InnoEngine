using System;
using System.Collections.Generic;
using System.Linq;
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
    public const string GAME_VIEW = "game-view";

    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private readonly Func<uint, uint?> m_resolveWindow;
    private readonly Dictionary<string, Endpoint> m_endpoints = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_transitioning = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> m_physicalGamepads = [];
    private GamepadCapture? m_gamepadCapture;
    private string? m_presentationFocusedEndpointID;
    private uint m_presentationFocusedWindowID;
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
    /// Registers a borrowed endpoint and reports connected physical gamepads without replaying held controls.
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
    /// <param name="readConnectedGamepads">
    /// Reads devices already connected to the source so virtual input cannot claim a physical device identity.
    /// </param>
    /// <returns>
    /// A lease that removes routing and releases held input before returning.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The identity is registered, being registered or retiring, or the calling thread is wrong.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The host has disposed its input endpoints.
    /// </exception>
    public IDisposable Register(
        string viewportID,
        Action<Event> deliver,
        Func<TextInputRequest?> readTextInput,
        Func<IReadOnlyList<Guid>>? readConnectedGamepads = null
    ) {
        EnsureOwner();
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportID);
        ArgumentNullException.ThrowIfNull(deliver);
        ArgumentNullException.ThrowIfNull(readTextInput);

        if (m_endpoints.ContainsKey(viewportID) || !m_transitioning.Add(viewportID))
        {
            throw new InvalidOperationException($"The viewport '{viewportID}' already owns an input endpoint.");
        }

        // Reserve the identity while calling borrowed sources, but admit input only after initialization.
        try
        {
            var endpoint = new Endpoint(
                this,
                viewportID,
                new EditorViewportInputCapture(m_resolveWindow),
                deliver,
                readTextInput,
                readConnectedGamepads
            );
            Guid[]? connectedGamepads = readConnectedGamepads?.Invoke().ToArray();
            deliver(new WindowFocusChangedEvent(0, false));
            ObjectDisposedException.ThrowIf(m_disposed, this);
            foreach (Guid connection in m_physicalGamepads.Except(connectedGamepads ?? []).ToArray())
            {
                deliver(new GamepadEvent(connection, GamepadEventKind.Connected));
                ObjectDisposedException.ThrowIf(m_disposed, this);
            }

            if (connectedGamepads is not null)
            {
                m_physicalGamepads.UnionWith(connectedGamepads);
            }
            m_endpoints.Add(viewportID, endpoint);
            return endpoint.registration;
        }
        finally
        {
            m_transitioning.Remove(viewportID);
        }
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
    /// Captures the next physical gamepad activation for the focused Editor binding view.
    /// </summary>
    /// <param name="assign">
    /// Receives the control once, on the owner thread, before delivery to a game view.
    /// </param>
    /// <returns>
    /// A lease to cancel the capture when the binding view loses focus or closes.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// A view is already listening, or the calling thread is wrong.
    /// </exception>
    public IDisposable CaptureNextGamepadControl(Action<GamepadControl> assign)
    {
        EnsureOwner();
        ArgumentNullException.ThrowIfNull(assign);
        if (m_gamepadCapture is not null)
        {
            throw new InvalidOperationException("An Editor view is already capturing a gamepad control.");
        }
        return m_gamepadCapture = new GamepadCapture(this, assign);
    }

    /// <summary>
    /// Reports the renderer-owned output generation and target size for a registered endpoint.
    /// </summary>
    /// <param name="viewportID">
    /// The rendering identity owned by the endpoint.
    /// </param>
    /// <param name="generation">
    /// The resident output generation, or zero while unavailable.
    /// </param>
    /// <param name="pixelWidth">
    /// The current target width, or zero when unavailable.
    /// </param>
    /// <param name="pixelHeight">
    /// The current target height, or zero when unavailable.
    /// </param>
    /// <param name="unavailableReason">
    /// Why the presentation owner cannot produce an output, or <see langword="null"/> while one is resident or pending.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A resident output also states a reason for being unavailable.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The target dimensions are negative or a resident output has no size.
    /// </exception>
    public void ReportOutput(
        string viewportID,
        ulong generation,
        int pixelWidth,
        int pixelHeight,
        string? unavailableReason = null
    ) {
        EnsureOwner();
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportID);
        if (generation != 0 && unavailableReason is not null)
        {
            throw new ArgumentException("A resident output cannot be unavailable.", nameof(unavailableReason));
        }
        ArgumentOutOfRangeException.ThrowIfNegative(pixelWidth);
        ArgumentOutOfRangeException.ThrowIfNegative(pixelHeight);
        if (generation != 0 && pixelWidth == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pixelWidth));
        }
        if (generation != 0 && pixelHeight == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pixelHeight));
        }
        if (!m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint)) return;
        if (endpoint.outputGeneration != generation)
        {
            ReleaseVirtualFocus(endpoint);
            endpoint.outputGeneration = generation;
        }
        endpoint.outputPixelWidth = pixelWidth;
        endpoint.outputPixelHeight = pixelHeight;
        endpoint.outputUnavailableReason = unavailableReason;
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
    /// Grants virtual focus only for the current resident output generation.
    /// </summary>
    /// <param name="viewportID">
    /// The registered Play or Preview endpoint.
    /// </param>
    /// <param name="clientID">
    /// The non-empty action client identity requesting focus.
    /// </param>
    /// <param name="generation">
    /// The generation obtained from the target query.
    /// </param>
    /// <returns>
    /// Whether the client acquired focus for the current output.
    /// </returns>
    public bool TryAcquireVirtualFocus(
        string viewportID,
        Guid clientID,
        ulong generation
    ) => ValidateVirtualInput(viewportID, generation) == InputValidation.Valid
         && TryAcquireVirtualFocus(viewportID, clientID);

    /// <summary>
    /// Checks whether one action client owns an endpoint's virtual focus.
    /// </summary>
    /// <param name="viewportID">
    /// The registered endpoint.
    /// </param>
    /// <param name="clientID">
    /// The action client identity to check.
    /// </param>
    /// <returns>
    /// Whether this client owns virtual focus.
    /// </returns>
    public bool OwnsVirtualFocus(
        string viewportID,
        Guid clientID
    ) {
        EnsureOwner();
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportID);
        return clientID != Guid.Empty
               && m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint)
               && endpoint.virtualFocusClient == clientID;
    }

    /// <summary>
    /// Releases virtual focus from a host-owned endpoint, such as when Play stops.
    /// </summary>
    /// <param name="viewportID">
    /// The host-owned endpoint to release.
    /// </param>
    public void ReleaseVirtualFocus(string viewportID)
    {
        EnsureOwner();
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportID);
        if (m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint)) ReleaseVirtualFocus(endpoint);
    }

    /// <summary>
    /// Releases virtual focus when it belongs to the calling client; repeated release is harmless.
    /// </summary>
    /// <param name="viewportID">
    /// The registered endpoint.
    /// </param>
    /// <param name="clientID">
    /// The action client identity releasing focus.
    /// </param>
    /// <returns>
    /// Whether the endpoint had no owner or was released by this client.
    /// </returns>
    public bool ReleaseVirtualFocus(
        string viewportID,
        Guid clientID
    ) {
        EnsureOwner();
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportID);
        if (clientID == Guid.Empty || !m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint)) return false;
        if (endpoint.virtualFocusClient is Guid owner && owner != clientID) return false;
        ReleaseVirtualFocus(endpoint);
        return true;
    }

    /// <summary>
    /// Releases every endpoint held by a retiring action client.
    /// </summary>
    /// <param name="clientID">
    /// The retiring action client identity.
    /// </param>
    public void ReleaseClientVirtualFocus(Guid clientID)
    {
        EnsureOwner();
        if (clientID == Guid.Empty) return;
        foreach (Endpoint endpoint in m_endpoints.Values)
        {
            if (endpoint.virtualFocusClient == clientID) ReleaseVirtualFocus(endpoint);
        }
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
        Endpoint? focusedEndpoint = m_endpoints.Values.FirstOrDefault(
            endpoint => endpoint.capture.focusedWindowID != 0
        );
        if (focusedEndpoint is not null
            && (!StringComparer.Ordinal.Equals(m_presentationFocusedEndpointID, focusedEndpoint.id)
                || m_presentationFocusedWindowID != focusedEndpoint.capture.focusedWindowID
            )
        ) {
            foreach (Endpoint endpoint in m_endpoints.Values)
            {
                ReleaseVirtualFocus(endpoint);
            }
        }
        m_presentationFocusedEndpointID = focusedEndpoint?.id;
        m_presentationFocusedWindowID = focusedEndpoint?.capture.focusedWindowID ?? 0;
        foreach (Endpoint endpoint in m_endpoints.Values)
        {
            if (endpoint.windowID != 0 && endpoint.windowID != endpoint.capture.focusedWindowID)
            {
                endpoint.deliver(new WindowFocusChangedEvent(endpoint.windowID, false));
                endpoint.windowID = 0;
                endpoint.physicalKeysDown.Clear();
                endpoint.physicalButtonsDown.Clear();
                RestoreVirtualInputFocus(endpoint);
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
    /// Delivers an event to an endpoint held by the specified virtual-focus client.
    /// </summary>
    /// <param name="viewportID">
    /// The rendering identity of the target session.
    /// </param>
    /// <param name="clientID">
    /// The action client that currently owns virtual focus.
    /// </param>
    /// <param name="generation">
    /// The generation obtained from the target query.
    /// </param>
    /// <param name="evnt">
    /// The neutral input event; the session consumes it at its next frame boundary.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the client owns focus and the endpoint received the event.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The calling thread is wrong.
    /// </exception>
    /// <remarks>
    /// Virtual input requires explicit focus ownership. Presentation focus takes priority and releases virtual
    /// ownership.
    /// </remarks>
    public bool Deliver(
        string viewportID,
        Guid clientID,
        ulong generation,
        Event evnt
    ) {
        EnsureOwner();
        InputValidation validation = evnt switch
        {
            MouseMovedEvent moved => ValidateVirtualPointer(viewportID, generation, moved.x, moved.y),
            MouseScrolledEvent scrolled when !float.IsFinite(scrolled.offsetX) || !float.IsFinite(scrolled.offsetY)
                => InputValidation.NonFinitePointer,
            _ => ValidateVirtualInput(viewportID, generation)
        };
        return validation == InputValidation.Valid && Deliver(viewportID, clientID, evnt);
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
        TrackPhysicalGamepad(evnt);
        if (m_gamepadCapture is { } capture
            && evnt is GamepadEvent { kind: GamepadEventKind.ValueChanged } gamepad
            && m_physicalGamepads.Contains(gamepad.connection) && Math.Abs(gamepad.value) >= 0.65
        ) {
            capture.Dispose();
            capture.assign(gamepad.control);
            return;
        }
        foreach (Endpoint endpoint in m_endpoints.Values)
        {
            bool losesFocusedWindow = endpoint.windowID != 0 && evnt switch
            {
                WindowFocusChangedEvent { isFocused: false } focus => focus.windowID == endpoint.windowID,
                WindowVisibilityChangedEvent { isVisible: false } visibility => visibility.windowID == endpoint.windowID,
                WindowCloseEvent closed => closed.windowID == endpoint.windowID,
                _ => false
            };
            if (endpoint.capture.Route(evnt) is not { } routed)
            {
                if (losesFocusedWindow && endpoint.virtualFocusClient is not null)
                {
                    endpoint.deliver(new WindowFocusChangedEvent(endpoint.windowID, false));
                    endpoint.windowID = 0;
                    endpoint.physicalKeysDown.Clear();
                    endpoint.physicalButtonsDown.Clear();
                    ReleaseVirtualFocus(endpoint);
                }
                continue;
            }
            endpoint.TrackPhysicalHeldInput(routed);
            if (routed is KeyReleasedEvent key && endpoint.virtualKeysDown.Contains(key.key)) continue;
            if (routed is MouseButtonReleasedEvent button
                && endpoint.virtualButtonsDown.Contains(button.button)
            ) {
                continue;
            }
            // The isolated worker consumes the session snapshot directly. Virtual input already uses output pixels.
            if (routed is MouseMovedEvent moved && endpoint.outputGeneration != 0)
            {
                Vector2 scale = endpoint.inputSize / endpoint.size;
                routed = moved.WithPosition(moved.x * scale.X, moved.y * scale.Y);
            }
            endpoint.deliver(routed);
            if (routed is WindowFocusChangedEvent { isFocused: false }
                or ApplicationSuspensionChangedEvent { isSuspended: true }
            ) {
                endpoint.windowID = 0;
                endpoint.physicalKeysDown.Clear();
                endpoint.physicalButtonsDown.Clear();
                ReleaseVirtualFocus(endpoint);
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
            Vector2 scale = endpoint.size / endpoint.inputSize;
            TextInputArea caret = current.area;
            var local = new TextInputArea(caret.x * scale.X, caret.y * scale.Y, caret.width * scale.X, caret.height * scale.Y);
            if (endpoint.capture.MapTextInput(local) is not { } area) continue;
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
        Vector2 size = endpoint.inputSize;
        bool inside = endpoint.hovered && pointer.x >= 0f && pointer.y >= 0f
                      && pointer.x < size.X && pointer.y < size.Y;
        return new RenderOutputInput(
            new EngineVector2(pointer.x * pixelWidth / size.X, pointer.y * pixelHeight / size.Y),
            inside,
            snapshot
        );
    }

    /// <summary>
    /// Releases every endpoint on the owner thread; sources remain owned by their original lifetimes.
    /// </summary>
    /// <exception cref="AggregateException">
    /// One or more borrowed sources failed to release held input. All routes have been revoked.
    /// </exception>
    public void Dispose()
    {
        if (m_disposed) return;
        EnsureOwner();
        m_gamepadCapture?.Dispose();

        m_disposed = true;
        List<Exception>? failures = null;
        foreach (Endpoint endpoint in m_endpoints.Values)
        {
            endpoint.registration.Revoke();
            try
            {
                Reset(endpoint);
            }
            catch (Exception exception)
            {
                failures ??= [];
                failures.Add(exception);
            }
        }
        m_endpoints.Clear();
        m_physicalGamepads.Clear();
        if (failures is not null)
        {
            throw new AggregateException("Viewport input release failed.", failures);
        }
    }

    internal ulong GetOutputGeneration(string viewportID)
    {
        EnsureOwner();
        return m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint) ? endpoint.outputGeneration : 0;
    }

    internal string? GetOutputUnavailableReason(string viewportID)
    {
        EnsureOwner();
        return m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint) ? endpoint.outputUnavailableReason : null;
    }

    internal InputValidation ValidateVirtualInput(
        string viewportID,
        ulong generation
    ) {
        EnsureOwner();
        if (!m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint)
            || endpoint.outputGeneration == 0
            || endpoint.outputPixelWidth <= 0
            || endpoint.outputPixelHeight <= 0
        ) {
            return InputValidation.OutputUnavailable;
        }
        return generation == endpoint.outputGeneration
               ? InputValidation.Valid
               : InputValidation.StaleOutput;
    }

    internal InputValidation ValidateVirtualPointer(
        string viewportID,
        ulong generation,
        float x,
        float y
    ) {
        EnsureOwner();
        if (!float.IsFinite(x) || !float.IsFinite(y)) return InputValidation.NonFinitePointer;
        InputValidation output = ValidateVirtualInput(viewportID, generation);
        if (output != InputValidation.Valid) return output;
        Endpoint endpoint = m_endpoints[viewportID];
        return x >= 0f && y >= 0f && x < endpoint.outputPixelWidth && y < endpoint.outputPixelHeight
               ? InputValidation.Valid
               : InputValidation.PointerOutOfBounds;
    }

    /// <summary>
    /// Assigns virtual focus after the requesting output generation has been validated.
    /// </summary>
    /// <param name="viewportID">
    /// The registered Play or Preview endpoint.
    /// </param>
    /// <param name="clientID">
    /// The non-empty action client identity requesting focus.
    /// </param>
    /// <returns>
    /// Whether the endpoint has no owner or is already owned by this client.
    /// </returns>
    private bool TryAcquireVirtualFocus(
        string viewportID,
        Guid clientID
    ) {
        EnsureOwner();
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportID);
        if (clientID == Guid.Empty || !m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint)) return false;
        if (endpoint.virtualFocusClient is Guid owner && owner != clientID) return false;
        if (endpoint.virtualFocusClient == clientID) return true;
        if (endpoint.windowID == 0 && !endpoint.automationFocused)
        {
            endpoint.deliver(new WindowFocusChangedEvent(0, true));
            endpoint.automationFocused = true;
        }
        endpoint.virtualFocusClient = clientID;
        return true;
    }

    private bool Deliver(
        string viewportID,
        Guid clientID,
        Event evnt
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportID);
        ArgumentNullException.ThrowIfNull(evnt);
        EnsureOwner();
        if (clientID == Guid.Empty
            || !m_endpoints.TryGetValue(viewportID, out Endpoint? endpoint)
            || endpoint.virtualFocusClient != clientID
        ) {
            return false;
        }
        switch (evnt)
        {
            case KeyPressedEvent key when endpoint.physicalKeysDown.Contains(key.key):
                return false;
            case KeyPressedEvent key:
                endpoint.virtualKeysDown.Add(key.key);
                break;
            case KeyReleasedEvent key when !endpoint.virtualKeysDown.Remove(key.key):
                return true;
            case KeyReleasedEvent key when endpoint.physicalKeysDown.Contains(key.key):
                return true;
            case MouseButtonPressedEvent button when endpoint.physicalButtonsDown.Contains(button.button):
                return false;
            case MouseButtonPressedEvent button:
                endpoint.virtualButtonsDown.Add(button.button);
                break;
            case MouseButtonReleasedEvent button when !endpoint.virtualButtonsDown.Remove(button.button):
                return true;
            case MouseButtonReleasedEvent button when endpoint.physicalButtonsDown.Contains(button.button):
                return true;
            case GamepadEvent { kind: GamepadEventKind.Connected } gamepad:
                if (m_physicalGamepads.Contains(gamepad.connection)
                    || (
                        !endpoint.virtualGamepads.Contains(gamepad.connection)
                        && endpoint.IsConnected(gamepad.connection)
                    )
                ) {
                    return false;
                }
                endpoint.virtualGamepads.Add(gamepad.connection);
                break;
            case GamepadEvent { kind: GamepadEventKind.ValueChanged } gamepad
                when !endpoint.virtualGamepads.Contains(gamepad.connection):
                return false;
            case GamepadEvent { kind: GamepadEventKind.Disconnected } gamepad
                when !endpoint.virtualGamepads.Remove(gamepad.connection):
                return false;
        }
        endpoint.deliver(evnt);
        return true;
    }

    private void Remove(Registration registration)
    {
        if (m_disposed) return;
        EnsureOwner();

        string id = registration.id;
        if (!m_endpoints.TryGetValue(id, out Endpoint? endpoint) || endpoint.registration != registration) return;

        registration.Revoke();
        m_endpoints.Remove(id);
        m_transitioning.Add(id);
        try
        {
            Reset(endpoint);
        }
        finally
        {
            m_transitioning.Remove(id);
        }
    }

    private void EnsureOwner()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (Environment.CurrentManagedThreadId != m_ownerThread)
        {
            throw new InvalidOperationException("Viewport input belongs to the Editor owner thread.");
        }
    }

    private void Reset(Endpoint endpoint)
    {
        if (StringComparer.Ordinal.Equals(m_presentationFocusedEndpointID, endpoint.id))
        {
            m_presentationFocusedEndpointID = null;
            m_presentationFocusedWindowID = 0;
        }
        ReleaseVirtualFocus(endpoint);
        endpoint.capture.BeginFrame();
        _ = endpoint.capture.CompleteFrame();
        if (endpoint.windowID != 0 || endpoint.automationFocused)
        {
            endpoint.deliver(new WindowFocusChangedEvent(endpoint.windowID, false));
        }
        endpoint.windowID = 0;
        endpoint.automationFocused = false;
        endpoint.physicalKeysDown.Clear();
        endpoint.physicalButtonsDown.Clear();
    }

    private void ReleaseVirtualFocus(Endpoint endpoint)
    {
        foreach (KeyCode key in endpoint.virtualKeysDown)
        {
            if (!endpoint.physicalKeysDown.Contains(key)) endpoint.deliver(new KeyReleasedEvent(0, key));
        }
        endpoint.virtualKeysDown.Clear();
        foreach (MouseButton button in endpoint.virtualButtonsDown)
        {
            if (!endpoint.physicalButtonsDown.Contains(button))
            {
                endpoint.deliver(new MouseButtonReleasedEvent(0, button));
            }
        }
        endpoint.virtualButtonsDown.Clear();
        foreach (Guid gamepad in endpoint.virtualGamepads)
        {
            if (!m_physicalGamepads.Contains(gamepad))
            {
                endpoint.deliver(new GamepadEvent(gamepad, GamepadEventKind.Disconnected));
            }
        }
        endpoint.virtualGamepads.Clear();
        if (endpoint.windowID == 0 && endpoint.automationFocused)
        {
            endpoint.deliver(new WindowFocusChangedEvent(0, false));
        }
        endpoint.automationFocused = false;
        endpoint.virtualFocusClient = null;
    }

    private void RestoreVirtualInputFocus(Endpoint endpoint)
    {
        if (endpoint.virtualFocusClient is null || endpoint.automationFocused) return;
        endpoint.deliver(new WindowFocusChangedEvent(0, true));
        endpoint.automationFocused = true;
    }

    private void TrackPhysicalGamepad(Event evnt)
    {
        switch (evnt)
        {
            case GamepadEvent { kind: GamepadEventKind.Connected } gamepad:
                m_physicalGamepads.Add(gamepad.connection);
                foreach (Endpoint endpoint in m_endpoints.Values)
                {
                    if (endpoint.virtualGamepads.Remove(gamepad.connection))
                    {
                        endpoint.deliver(new GamepadEvent(gamepad.connection, GamepadEventKind.Disconnected));
                    }
                }
                break;
            case GamepadEvent { kind: GamepadEventKind.Disconnected } gamepad:
                m_physicalGamepads.Remove(gamepad.connection);
                break;
        }
    }

    // A retained lease must not keep a closed project's event sinks or window resolver alive.
    private sealed class Registration(
        EditorViewportInputs owner,
        string id
    ) : IDisposable
    {
        private EditorViewportInputs? m_owner = owner;

        /// <inheritdoc/>
        public void Dispose() => m_owner?.Remove(this);

        internal string id { get; } = id;

        internal void Revoke() => m_owner = null;
    }

    private sealed class GamepadCapture(
        EditorViewportInputs owner,
        Action<GamepadControl> onControl
    ) : IDisposable
    {
        internal readonly Action<GamepadControl> assign = onControl;

        /// <inheritdoc/>
        public void Dispose()
        {
            if (owner.m_disposed) return;
            owner.EnsureOwner();
            if (ReferenceEquals(owner.m_gamepadCapture, this)) owner.m_gamepadCapture = null;
        }
    }

    private sealed class Endpoint(
        EditorViewportInputs owner,
        string id,
        EditorViewportInputCapture capture,
        Action<Event> deliver,
        Func<TextInputRequest?> readTextInput,
        Func<IReadOnlyList<Guid>>? readConnectedGamepads
    ) {
        internal Registration registration { get; } = new(owner, id);
        internal string id => registration.id;
        internal EditorViewportInputCapture capture { get; } = capture;
        internal Action<Event> deliver { get; } = deliver;
        internal Func<TextInputRequest?> readTextInput { get; } = readTextInput;
        internal Func<IReadOnlyList<Guid>>? readConnectedGamepads { get; } = readConnectedGamepads;
        internal HashSet<KeyCode> virtualKeysDown { get; } = [];
        internal HashSet<MouseButton> virtualButtonsDown { get; } = [];
        internal HashSet<Guid> virtualGamepads { get; } = [];
        internal HashSet<KeyCode> physicalKeysDown { get; } = [];
        internal HashSet<MouseButton> physicalButtonsDown { get; } = [];
        internal uint windowID { get; set; }
        internal ulong outputGeneration { get; set; }
        internal int outputPixelWidth { get; set; }
        internal int outputPixelHeight { get; set; }
        internal string? outputUnavailableReason { get; set; }
        internal bool automationFocused { get; set; }
        internal Guid? virtualFocusClient { get; set; }
        internal Vector2 size { get; set; }
        internal Vector2 inputSize => outputGeneration == 0 ? size : new Vector2(outputPixelWidth, outputPixelHeight);
        internal bool reported { get; set; }
        internal bool hovered { get; set; }

        internal void TrackPhysicalHeldInput(Event evnt)
        {
            switch (evnt)
            {
                case KeyPressedEvent key:
                    physicalKeysDown.Add(key.key);
                    break;
                case KeyReleasedEvent key:
                    physicalKeysDown.Remove(key.key);
                    break;
                case MouseButtonPressedEvent button:
                    physicalButtonsDown.Add(button.button);
                    break;
                case MouseButtonReleasedEvent button:
                    physicalButtonsDown.Remove(button.button);
                    break;
                case WindowFocusChangedEvent { isFocused: false }:
                case ApplicationSuspensionChangedEvent { isSuspended: true }:
                    physicalKeysDown.Clear();
                    physicalButtonsDown.Clear();
                    break;
            }
        }

        internal bool IsConnected(Guid gamepad)
        {
            if (readConnectedGamepads?.Invoke() is not { } connected) return false;
            foreach (Guid connection in connected)
            {
                if (connection == gamepad) return true;
            }
            return false;
        }
    }

    internal enum InputValidation
    {
        Valid,
        OutputUnavailable,
        StaleOutput,
        NonFinitePointer,
        PointerOutOfBounds
    }
}
