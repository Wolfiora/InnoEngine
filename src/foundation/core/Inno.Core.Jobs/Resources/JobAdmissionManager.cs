using System;
using System.Collections.Generic;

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
    internal const string KEY = "Inno.Core.Jobs.Admission";

    private JobAdmissionManager() {}

    internal Dictionary<string, object> state { get; } = new(StringComparer.Ordinal);

    internal static JobAdmissionManager Acquire()
    {
        lock (AppDomain.CurrentDomain)
        {
            if (AppContext.GetData(KEY) is not null)
            {
                throw new InvalidOperationException("Jobs admission is already registered for this process.");
            }
            var owner = new JobAdmissionManager();
            AppContext.SetData(KEY, owner.state);
            return owner;
        }
    }
}
