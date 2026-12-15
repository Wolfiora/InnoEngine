using System;
using System.Collections.Generic;
using Inno.Core.Events;
using Inno.Core.Identity;

namespace Inno.Input.Runtime;

public sealed partial class InputRuntime
{
    private readonly List<Connection> m_connections = [];
    private readonly List<InputDeviceChange> m_changes = [];
    private readonly IdentityAllocator m_identities;
    private readonly EventDispatcher m_events;
    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private bool m_accepting = true;

    /// <inheritdoc/>
    public InputDeviceConnection ConnectDevice(string typeID)
    {
        Connection device = RegisterDevice(typeID);
        try
        {
            device.Publish(InputDeviceChangeKind.Connected);
            return device;
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    InputDeviceConnection IInputDeviceSource.RestoreDevice(
        string typeID,
        IReadOnlyDictionary<string, double> controls
    ) {
        ArgumentNullException.ThrowIfNull(controls);
        var baseline = new Dictionary<string, double>(controls.Count, StringComparer.Ordinal);
        foreach ((string control, double value) in controls)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(control);
            if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(controls));
            baseline.Add(control, value);
        }
        return RegisterDevice(typeID, baseline);
    }

    private Connection RegisterDevice(
        string typeID,
        Dictionary<string, double>? controls = null
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeID);
        EnsureInputThread();
        ObjectDisposedException.ThrowIf(!m_accepting, this);
        var device = new Connection(this, typeID, controls ?? new Dictionary<string, double>(StringComparer.Ordinal));
        m_identities.Register(device);
        m_connections.Add(device);
        return device;
    }

    private void EnsureInputThread()
    {
        if (Environment.CurrentManagedThreadId != m_ownerThread)
        {
            throw new InvalidOperationException("Input mutations require the input session thread.");
        }
    }

    private void PublishDeviceChange(InputDeviceChange change)
    {
        m_changes.Add(change);
        if (m_capturingBackend)
        {
            m_events.Enqueue(new InputDeviceEvent(change));
        }
        else
        {
            m_events.Emit(new InputDeviceEvent(change));
        }
    }

    private sealed class Connection(
        InputRuntime source,
        string typeID,
        Dictionary<string, double> controls
    ) : InputDeviceConnection
    {
        private readonly Dictionary<string, double> m_controls = controls;
        private InputRuntime? m_source = source;
        private InputDeviceState? m_cached;

        /// <inheritdoc/>
        public override void SetValue(
            string controlID,
            double value
        ) {
            ArgumentException.ThrowIfNullOrWhiteSpace(controlID);
            if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            InputRuntime owner = m_source ?? throw new ObjectDisposedException(nameof(InputDeviceConnection));
            owner.EnsureInputThread();
            m_controls[controlID] = value;
            m_cached = null;
            Publish(InputDeviceChangeKind.ValueChanged, controlID, value);
        }

        /// <inheritdoc/>
        public override void Dispose()
        {
            if (m_source is not { } owner) return;
            owner.EnsureInputThread();
            InputDeviceChange change = MakeChange(InputDeviceChangeKind.Disconnected, null, 0);
            m_source = null;
            owner.m_connections.Remove(this);
            owner.m_identities.Unregister(this);
            owner.PublishDeviceChange(change);
        }

        internal InputDeviceState Capture()
            => m_cached ??= new InputDeviceState(identity.runtimeIdentity!.Value, typeID, m_controls);

        internal void Publish(
            InputDeviceChangeKind kind,
            string? controlID = null,
            double value = 0
        ) => m_source!.PublishDeviceChange(MakeChange(kind, controlID, value));

        private InputDeviceChange MakeChange(
            InputDeviceChangeKind kind,
            string? controlID,
            double value
        ) => new(identity.runtimeIdentity!.Value, typeID, kind, controlID, value);
    }
}
