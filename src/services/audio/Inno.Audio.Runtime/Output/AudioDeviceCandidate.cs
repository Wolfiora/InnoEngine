using System;
using System.Collections.Generic;
using Inno.Core.Execution;

namespace Inno.Audio.Runtime;

internal sealed class AudioDeviceCandidate : IDisposable
{
    private readonly List<Exception> m_failures = [];
    private readonly List<AudioMixerOwner> m_mixers = [];
    private IAudioDevice? m_device;

    internal AudioDeviceCandidate(IAudioDevice device)
    {
        m_device = device;
    }

    /// <summary>
    /// Retires an unpublished graph before its device, retaining both while retirement remains pending.
    /// </summary>
    public void Dispose()
    {
        while (m_mixers.Count != 0)
        {
            try
            {
                m_mixers[^1].Dispose();
            }
            catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
            {
                m_failures.Add(exception);
            }
            m_mixers.RemoveAt(m_mixers.Count - 1);
        }
        try
        {
            m_device?.Dispose();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            m_failures.Add(exception);
        }
        m_device = null;
        if (m_failures.Count == 0)
        {
            return;
        }
        Exception[] failures = m_failures.ToArray();
        m_failures.Clear();
        throw new AggregateException("Audio candidate retirement failed after every owner was attempted.", failures);
    }

    internal void Prepare(AudioMixerOwner previous) => m_mixers.Add(previous.PrepareReplacement(m_device!));

    internal void Commit(IReadOnlyList<IAudioOutputClient> sessions)
    {
        for (int index = 0; index < sessions.Count; index++)
        {
            sessions[index].InstallOutput(m_device!, m_mixers[index]);
        }
        m_mixers.Clear();
        m_device = null;
    }
}
