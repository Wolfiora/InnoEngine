using System;

namespace Inno.Input.Runtime;

public sealed partial class InputModule
{
    private readonly InputActionEvaluator m_actionEvaluator = new();
    private Action<InputDeliveryFrame>? m_routeActions;
    private bool m_evaluatingActions;

    /// <inheritdoc/>
    public InputActionFrame actions { get; private set; } = InputActionFrame.empty;

    /// <summary>
    /// Installs a copy of an authored profile for the next frame. Null clears the map configuration.
    /// </summary>
    /// <param name="profile">
    /// An optional profile belonging to the host's authored or deployed asset scope.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The profile is invalid, or the call is outside a mutable session boundary.
    /// </exception>
    public void SetActionProfile(InputActionProfile? profile)
    {
        EnsureActionMutation();
        m_actionEvaluator.Install(profile);
    }

    /// <inheritdoc/>
    public bool SetActionMapEnabled(
        string mapID,
        bool enabled
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(mapID);
        EnsureActionMutation();
        return m_actionEvaluator.SetMapEnabled(mapID, enabled);
    }

    /// <summary>
    /// Borrows the host's ordered delivery callback for this session. At most one host may own delivery.
    /// </summary>
    /// <param name="route">
    /// Receives the captured input before action evaluation. The host chooses delivery
    /// targets and may acknowledge events they consume. An exception aborts the runtime frame.
    /// </param>
    /// <returns>
    /// An owner-thread lease that releases the callback. Dispose it before retiring any borrowed view or UI owner.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The session already has a delivery owner, or the call is outside a mutable session boundary.
    /// </exception>
    public IDisposable RegisterActionDelivery(Action<InputDeliveryFrame> route)
    {
        ArgumentNullException.ThrowIfNull(route);
        EnsureActionMutation();
        if (m_routeActions is not null) throw new InvalidOperationException("Input delivery already has an owner.");
        m_routeActions = route;
        return new ActionRegistration(this, null);
    }

    /// <summary>
    /// Borrows one processor for authored bindings in this session.
    /// </summary>
    /// <param name="id">
    /// The case-sensitive stable protocol ID used by authored bindings.
    /// </param>
    /// <param name="processor">
    /// The processor borrowed until lease disposal or session retirement.
    /// </param>
    /// <returns>
    /// An owner-thread lease that unregisters the processor when disposed.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The ID is already registered, or the call is outside a mutable session boundary.
    /// </exception>
    public IDisposable RegisterActionProcessor(
        string id,
        InputBindingProcessor processor
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(processor);
        EnsureActionMutation();
        if (!m_actionEvaluator.RegisterProcessor(id, processor))
        {
            throw new InvalidOperationException($"Input processor '{id}' is already registered.");
        }
        return new ActionRegistration(this, id);
    }

    private void EvaluateActions()
    {
        m_evaluatingActions = true;
        InputDeliveryFrame? delivery = m_routeActions is null ? null : new InputDeliveryFrame(snapshot);
        try
        {
            if (delivery is not null) m_routeActions!(delivery);
            delivery?.Close();
            viewSnapshot = delivery?.ForViews(m_capturedButtons, m_capturedKeys) ?? snapshot;
            actions = m_actionEvaluator.Evaluate(snapshot, delivery);
        }
        catch
        {
            m_actionEvaluator.Reset();
            actions = InputActionFrame.empty;
            throw;
        }
        finally
        {
            delivery?.Close();
            m_evaluatingActions = false;
        }
    }

    private void EnsureActionMutation()
    {
        EnsureInputThread();
        ObjectDisposedException.ThrowIf(!m_accepting, this);
        if (m_evaluatingActions)
        {
            throw new InvalidOperationException("Input action configuration cannot change during action evaluation.");
        }
    }

    private sealed class ActionRegistration(
        InputModule owner,
        string? processorID
    ) : IDisposable
    {
        private WeakReference<InputModule>? m_owner = new(owner);

        /// <inheritdoc/>
        public void Dispose()
        {
            if (m_owner?.TryGetTarget(out InputModule? input) == true && input.m_accepting)
            {
                input.EnsureActionMutation();
                if (processorID is null)
                {
                    input.m_routeActions = null;
                    input.m_capturedButtons.Clear();
                    input.m_capturedKeys.Clear();
                }
                else
                {
                    input.m_actionEvaluator.RemoveProcessor(processorID);
                }
            }
            m_owner = null;
        }
    }
}
