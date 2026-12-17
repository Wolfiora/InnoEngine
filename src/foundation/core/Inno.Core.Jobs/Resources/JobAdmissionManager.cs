using System;
using System.Collections.Generic;
using System.Globalization;

namespace Inno.Core.Jobs;

/// <summary>
/// Registers one process lifetime admission table across application and private MSBuild load contexts.
/// Only framework objects may enter the table so it cannot pin a collectible Jobs assembly.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Core.Jobs.Tests.JobResourceManagerTests"/>
/// </remarks>
internal sealed class JobAdmissionManager
{
    internal const string QUOTA_VARIABLE = "INNO_JOB_QUOTA";
    internal const string CAPACITY = "Capacity";
    private const string KEY = "Inno.Core.Jobs.Admission";

    private readonly Dictionary<string, object> m_state = new(StringComparer.Ordinal);

    private JobAdmissionManager()
    {
        int processors = Environment.ProcessorCount;
        string? inherited = Environment.GetEnvironmentVariable(QUOTA_VARIABLE);
        if (inherited is not null)
        {
            int limit = int.Parse(inherited, CultureInfo.InvariantCulture);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
            processors = Math.Min(processors, limit);
        }

        int maximum = Math.Min(processors, 64);
        int automatic = Math.Clamp(processors - 1, 1, maximum);
        int processes = inherited is null ? Math.Max(4, automatic) : maximum;
        m_state.Add(CAPACITY, (maximum, automatic, processes));
    }

    internal static Dictionary<string, object> Connect()
    {
        lock (AppDomain.CurrentDomain)
        {
            return (Dictionary<string, object>?)AppContext.GetData(KEY) ?? Acquire().m_state;
        }
    }

    private static JobAdmissionManager Acquire()
    {
        lock (AppDomain.CurrentDomain)
        {
            if (AppContext.GetData(KEY) is not null)
            {
                throw new InvalidOperationException("Jobs admission is already registered for this process.");
            }
            var owner = new JobAdmissionManager();
            AppContext.SetData(KEY, owner.m_state);
            return owner;
        }
    }
}
