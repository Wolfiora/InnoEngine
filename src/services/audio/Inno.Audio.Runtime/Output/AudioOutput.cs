using System;
using System.Collections.Generic;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;

namespace Inno.Audio.Runtime;

/// <summary>
/// Shares one device between connected playback sessions and closes it after the last disconnect.
/// </summary>
public sealed class AudioOutput
{
    private readonly List<IAudioOutputClient> m_sessions = [];
    private IAudioDevice? m_device;
    private AudioDeviceCandidate? m_candidateRetirement;
    private bool m_frameOpen;
    private bool m_advanced;
    private float m_deviceRecoveryElapsed;

    /// <summary>
    /// Groups updates from several sessions so the device advances once during this frame.
    /// </summary>
    public void BeginFrame()
    {
        m_frameOpen = true;
        m_advanced = false;
    }

    /// <summary>
    /// Ends a shared frame. Outside a frame each playback update advances the device.
    /// </summary>
    public void EndFrame() => m_frameOpen = false;

    internal IAudioDevice Connect(
        IAudioOutputClient session,
        Func<IDiagnosticReporter, IAudioDevice> createDevice,
        IDiagnosticReporter diagnostics
    ) {
        EnsureAvailable();
        m_device ??= createDevice(diagnostics) ?? throw new InvalidOperationException("Missing application audio device.");
        m_sessions.Add(session);
        return m_device;
    }

    internal void Disconnect(IAudioOutputClient session)
    {
        if (!m_sessions.Contains(session)) return;
        if (m_sessions.Count == 1)
        {
            List<Exception>? failures = null;
            try
            {
                m_candidateRetirement?.Dispose();
            }
            catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
            {
                failures = [failure];
            }
            m_candidateRetirement = null;
            try
            {
                CloseOutput();
            }
            catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
            {
                (failures ??= []).Add(failure);
            }
            if (failures is not null)
            {
                m_sessions.Remove(session);
                throw new AggregateException("Audio output shutdown failed.", failures);
            }
        }
        m_sessions.Remove(session);
    }

    internal void Advance(
        IAudioOutputClient session,
        float deltaTime,
        Func<IAudioDevice>? recover,
        float interval,
        int maxVoices
    ) {
        if (!m_frameOpen || !m_advanced)
        {
            m_advanced = true;
            m_device!.Update(deltaTime);
            AdvanceDeviceRecovery(session, deltaTime, recover, interval);
        }
        long budget = Math.Max(64L, 2L * maxVoices);
        while (budget-- > 0 && m_device!.TryDequeueCompletion(out AudioDeviceCompletion completion))
        {
            foreach (IAudioOutputClient owner in m_sessions)
            {
                if (owner.RouteCompletion(completion)) break;
            }
        }
    }

    internal void ReplaceDevice(
        IAudioDevice replacement,
        AudioExtensionRegistry extensions
    ) {
        EnsureAvailable();
        if (ReferenceEquals(replacement, m_device))
        {
            throw new ArgumentException("The replacement must be a different device instance.", nameof(replacement));
        }
        m_candidateRetirement = new AudioDeviceCandidate(replacement);
        try
        {
            foreach (IAudioOutputClient session in m_sessions)
            {
                m_candidateRetirement.Prepare(session.mixer);
            }
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception failure)
        {
            try
            {
                extensions.RetireBackend(m_candidateRetirement.Dispose);
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception cleanup)
            {
                extensions.Fault(cleanup);
                throw new AggregateException("Audio device preparation and candidate retirement failed.", failure, cleanup);
            }
            m_candidateRetirement = null;
            throw;
        }
        List<Exception> failures = [];
        extensions.RetireBackend(() => RetireOutput(failures));
        if (failures.Count > 0)
        {
            try
            {
                extensions.RetireBackend(m_candidateRetirement.Dispose);
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
            m_candidateRetirement = null;
            var failure = new AggregateException(
                "Audio device retirement failed; the previous generation cannot resume.",
                failures
            );
            extensions.Fault(failure);
            throw failure;
        }
        m_candidateRetirement.Commit(m_sessions);
        m_candidateRetirement = null;
        m_device = replacement;
        m_deviceRecoveryElapsed = 0f;
    }

    internal void EnsureAvailable()
    {
        if (m_candidateRetirement is not null)
        {
            throw new InvalidOperationException("Audio device replacement has not completed.");
        }
    }

    private void RetireOutput(List<Exception> failures)
    {
        foreach (IAudioOutputClient session in m_sessions)
        {
            failures.AddRange(session.RetireOutput());
        }
        try
        {
            CloseOutput();
        }
        catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
        {
            failures.Add(failure);
        }
    }

    private void CloseOutput()
    {
        try
        {
            m_device?.Dispose();
        }
        catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
        {
            throw;
        }
        catch
        {
            m_device = null;
            throw;
        }
        m_device = null;
        m_deviceRecoveryElapsed = 0f;
    }

    private void AdvanceDeviceRecovery(
        IAudioOutputClient session,
        float deltaTime,
        Func<IAudioDevice>? recover,
        float interval
    ) {
        if (m_device!.state is AudioDeviceState.Ready or AudioDeviceState.Offline)
        {
            m_deviceRecoveryElapsed = 0f;
            return;
        }
        if (recover is null)
        {
            return;
        }
        m_deviceRecoveryElapsed += deltaTime;
        if (m_deviceRecoveryElapsed < interval)
        {
            return;
        }
        m_deviceRecoveryElapsed = 0f;
        _ = session.TryRecoverDevice(recover);
    }
}
