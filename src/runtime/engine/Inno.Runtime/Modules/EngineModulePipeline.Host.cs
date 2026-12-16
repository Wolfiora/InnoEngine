using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Execution;
using Inno.Runtime.Contracts;

namespace Inno.Runtime;

public sealed partial class EngineModulePipeline
{
    internal void StartHost(IReadOnlyList<HostModule> services)
    {
        isHost = true;
        m_backends = new RuntimeBackendSet(m_engine, []) { isHost = true };
        AttachServices(services, m_backends, false);
        m_started = true;
    }

    internal void ChangeBackends(IReadOnlyList<object> backends)
    {
        EnsureActive();
        if (!isHost || m_ownerThread != Environment.CurrentManagedThreadId || m_frameOpen)
        {
            throw new InvalidOperationException("Only an idle host can change devices.");
        }
        if (backends.Any(static item => item is EngineModuleFactory or RuntimeModule))
        {
            throw new InvalidOperationException("Session modules cannot be registered with application devices.");
        }
        int retain = m_entries.Count(static entry => !entry.deviceBound);
        if (backends.Count == 0)
        {
            ReleaseDevices(retain);
            m_backends = new RuntimeBackendSet(m_engine, []) { isHost = true };
            return;
        }
        var devices = new RuntimeBackendSet(m_engine, backends) { isHost = true };
        try
        {
            AttachServices(backends.OfType<HostModule>(), devices, true);
        }
        catch (Exception failure)
        {
            try
            {
                ReleaseDevices(retain);
            }
            catch (Exception cleanup) when (RetirementPendingException.Find(cleanup) is null)
            {
                throw new AggregateException("Device startup and retirement failed.", failure, cleanup);
            }
            throw;
        }
        m_backends = devices;
    }

    private void AttachServices(
        IEnumerable<HostModule> services,
        RuntimeBackendSet backends,
        bool deviceBound
    ) {
        foreach (HostModule service in services)
        {
            ArgumentNullException.ThrowIfNull(service);
            if (service.isStarted || m_entries.Any(entry => entry.module.GetType() == service.GetType()))
            {
                throw new InvalidOperationException($"Application service '{service.GetType()}' is already registered.");
            }
            m_entries.Add(new Entry { module = service, deviceBound = deviceBound });
            Attach(service, backends);
        }
    }

    private void ReleaseDevices(int retain)
    {
        try
        {
            new RetirementBarrier("Host devices", m_retirementTimeout).Wait(() => Release(retain));
            if (m_retirementFailures.Count != 0)
            {
                throw new AggregateException("Device retirement failed.", m_retirementFailures);
            }
        }
        catch (Exception failure)
        {
            m_generations.Fault(failure);
            throw;
        }
    }
}
