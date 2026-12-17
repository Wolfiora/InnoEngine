using System;
using System.Runtime.CompilerServices;

namespace Inno.Extensibility.Types;

/// <summary>
/// Reserves one monotonic type identity sequence for all host catalogs.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Extensibility.Types.Tests.TypeCacheTests"/>
/// Only framework types cross load contexts so collectible hosts can retire independently.
/// </remarks>
internal sealed class RuntimeTypeIDManager
{
    private const string KEY = "Inno.Extensibility.Types.RuntimeTypeIDManager";

    private readonly StrongBox<int> m_state = new();

    private RuntimeTypeIDManager() {}

    internal static StrongBox<int> Connect()
    {
        lock (AppDomain.CurrentDomain)
        {
            return (StrongBox<int>?)AppContext.GetData(KEY) ?? Acquire().m_state;
        }
    }

    private static RuntimeTypeIDManager Acquire()
    {
        lock (AppDomain.CurrentDomain)
        {
            if (AppContext.GetData(KEY) is not null)
            {
                throw new InvalidOperationException("The process already owns the RuntimeTypeIDManager registration.");
            }
            var owner = new RuntimeTypeIDManager();
            AppContext.SetData(KEY, owner.m_state);
            return owner;
        }
    }
}
