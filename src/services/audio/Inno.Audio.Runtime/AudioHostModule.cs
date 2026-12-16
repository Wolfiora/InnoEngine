using System;
using System.Collections.Generic;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Runtime.Contracts;

namespace Inno.Audio.Runtime;

/// <summary>
/// Shares one output device across the connected sessions. The last disconnect closes it.
/// Replacement prepares every mixer before retiring the current output.
/// </summary>
[HostModule("inno.host.audio")]
public sealed class AudioHostModule : HostModule
{
    private readonly List<AudioModule> m_sessions = [];
    private IAudioDevice? m_device;
    private AudioDeviceCandidate? m_candidateRetirement;
    private bool m_frameOpen;
    private bool m_advanced;
    private float m_deviceRecoveryElapsed;

    /// <inheritdoc/>
    protected override void OnBeginFrame(RuntimeContext context)
    {
        m_frameOpen = true;
        m_advanced = false;
    }

    /// <inheritdoc/>
    protected override void OnEndFrame(RuntimeContext context) => m_frameOpen = false;

    /// <inheritdoc/>
    protected override void OnStop(RuntimeContext context)
    {
        m_candidateRetirement?.Dispose();
        m_candidateRetirement = null;
        CloseOutput();
        m_sessions.Clear();
    }

    internal IAudioDevice Connect(
        AudioModule session,
        AudioBackend backend,
        IDiagnosticReporter diagnostics
    ) {
        m_device ??= backend.createDevice(diagnostics) ?? throw new InvalidOperationException("Missing application audio device.");
        m_sessions.Add(session);
        return m_device;
    }

    internal void Disconnect(AudioModule session)
    {
        if (!m_sessions.Contains(session)) return;
        if (m_sessions.Count == 1)
        {
            try
            {
                CloseOutput();
            }
            catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
            {
                m_sessions.Remove(session);
                throw;
            }
        }
        m_sessions.Remove(session);
    }

    internal void Advance(
        AudioModule session,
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
            foreach (AudioModule owner in m_sessions)
            {
                if (owner.RouteCompletion(completion)) break;
            }
        }
    }

    internal void ReplaceDevice(
        IAudioDevice replacement,
        AudioExtensionRegistry extensions
    ) {
        if (ReferenceEquals(replacement, m_device))
        {
            throw new ArgumentException("The replacement must be a different device instance.", nameof(replacement));
        }
        m_candidateRetirement = new AudioDeviceCandidate(replacement);
        try
        {
            foreach (AudioModule session in m_sessions)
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

    private void RetireOutput(List<Exception> failures)
    {
        foreach (AudioModule session in m_sessions)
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
        AudioModule session,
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
