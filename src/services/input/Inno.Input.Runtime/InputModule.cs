using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Input.Runtime;

/// <summary>
/// Captures one immutable input snapshot and binds it for the complete runtime frame.
/// </summary>
[RuntimeModule("inno.runtime.input", order = -1000)]
public sealed partial class InputModule : RuntimeModule, IInputActionService, IInputDeviceSource
{
    private readonly InputExecutionContext m_inputExecutionContext = new();

    private readonly HashSet<MouseButton> m_capturedButtons = [];
    private readonly HashSet<KeyCode> m_capturedKeys = [];
    private IInputBackend m_backend = null!;
    private TextRequest? m_textRequest;
    private bool m_capturingBackend;

    /// <summary>
    /// Gets the immutable input state captured at the beginning of the current frame.
    /// </summary>
    public InputSnapshot snapshot { get; private set; } = InputSnapshot.empty;

    /// <summary>
    /// Gets input available to world views after the session overlay has handled its transitions.
    /// </summary>
    public InputSnapshot viewSnapshot { get; private set; } = InputSnapshot.empty;

    /// <param name="context">
    /// The active module owner.
    /// </param>
    /// <inheritdoc/>
    protected override void OnStart(RuntimeContext context)
    {
        InputBackend backend = context.services.Get<InputBackend>();
        IdentityAllocator identities = context.identities;
        EventDispatcher events = context.events;
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(events);
        m_identities = identities;
        m_events = events;
        if (backend.profile is { isMissing: true } profile)
        {
            throw new InvalidOperationException($"The project's input action profile '{profile.assetPath}' is missing.");
        }
        SetActionProfile(backend.profile);
        m_backend = backend.createConnection();
        m_backend.AttachDevices(this);
    }

    /// <summary>
    /// Captures pending backend input and binds the resulting snapshot to the runtime frame.
    /// </summary>
    /// <param name="context">
    /// The immutable frame state whose index labels the captured snapshot.
    /// </param>
    protected override void OnBeginFrame(RuntimeContext context)
    {
        m_capturingBackend = true;
        try
        {
            snapshot = m_backend.Capture(context.frame.frameIndex);
        }
        finally
        {
            m_capturingBackend = false;
        }
        if (m_connections.Count != 0 || m_changes.Count != 0)
        {
            snapshot = snapshot.WithDevices(m_connections.Select(static device => device.Capture()), m_changes);
            m_changes.Clear();
        }
        EvaluateActions();
    }

    /// <inheritdoc/>
    protected override IDisposable EnterFrameScope() => m_inputExecutionContext.EnterScope(this);

    /// <summary>
    /// Releases the input backend after its frame scope and owned work have quiesced.
    /// </summary>
    /// <param name="context">
    /// The active module owner.
    /// </param>
    protected override void OnStop(RuntimeContext context)
    {
        m_accepting = false;
        m_routeActions = null;
        m_actionEvaluator.Retire();
        snapshot = InputSnapshot.empty;
        viewSnapshot = InputSnapshot.empty;
        m_capturedButtons.Clear();
        m_capturedKeys.Clear();
        actions = InputActionFrame.empty;
        List<Exception>? failures = null;
        try
        {
            m_textRequest?.Dispose();
        }
        catch (Exception exception)
        {
            (failures ??= []).Add(exception);
        }
        foreach (Connection device in m_connections.ToArray())
        {
            try
            {
                device.Dispose();
            }
            catch (Exception exception)
            {
                (failures ??= []).Add(exception);
            }
        }
        try
        {
            m_backend?.Dispose();
        }
        catch (Exception exception)
        {
            (failures ??= []).Add(exception);
        }
        m_changes.Clear();
        if (failures is not null) throw new AggregateException("Input retirement failed.", failures);
    }
}
