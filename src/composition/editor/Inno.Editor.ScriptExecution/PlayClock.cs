using System;
using System.Diagnostics;

namespace Inno.Editor.ScriptExecution;

internal sealed class PlayClock(float interval)
{
    private readonly double m_period = interval * Stopwatch.Frequency;
    private long m_previous;
    private double m_deadline;

    internal int remainingMilliseconds
        => (int)Math.Clamp(Math.Ceiling((m_deadline - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency), 0, int.MaxValue);

    internal void Resume()
    {
        m_previous = Stopwatch.GetTimestamp();
        m_deadline = m_previous + m_period;
    }

    internal float Advance()
    {
        long now = Stopwatch.GetTimestamp();
        float elapsed = (float)Stopwatch.GetElapsedTime(m_previous, now).TotalSeconds;
        m_previous = now;
        // Keep normal wake-up jitter out of the next deadline. After a stall the session
        // bounds elapsed time and fixed steps, so never replay a burst of rendered frames.
        m_deadline += m_period;
        if (m_deadline <= now)
        {
            m_deadline = now + m_period;
        }
        return elapsed;
    }
}
