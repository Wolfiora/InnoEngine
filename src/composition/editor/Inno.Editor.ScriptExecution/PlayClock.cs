using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Editor.ScriptExecution;

internal sealed class PlayClock(double interval)
{
    private readonly double m_period = interval * Stopwatch.Frequency;
    private long m_previous;
    private double m_deadline;

    internal bool isDue => Stopwatch.GetTimestamp() >= m_deadline;

    // A relative timeout can expire early. Only the monotonic clock can authorize a tick.
    // A receive that completes at the deadline gets first use of that frame.
    internal bool WaitForDeadline(
        Task? pending,
        CancellationToken cancellationToken
    ) {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double remaining = m_deadline - Stopwatch.GetTimestamp();
            if (remaining <= 0)
            {
                return pending is null || !pending.IsCompleted;
            }
            int delay = (int)Math.Clamp(Math.Ceiling(remaining * 1000 / Stopwatch.Frequency), 1, int.MaxValue);
            if (pending is null)
            {
                cancellationToken.WaitHandle.WaitOne(delay);
            }
            else if (pending.IsCompleted || pending.Wait(delay, cancellationToken))
            {
                return false;
            }
        }
    }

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
