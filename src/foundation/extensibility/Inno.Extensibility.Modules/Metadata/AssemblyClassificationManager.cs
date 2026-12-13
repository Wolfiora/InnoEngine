using System;

using ClassificationTable = System.Runtime.CompilerServices.ConditionalWeakTable<System.Reflection.Assembly, System.Tuple<int?, int?>>;

namespace Inno.Extensibility.Modules;

/// <summary>
/// Owns weak assembly metadata across host and plugin load contexts.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Extensibility.Types.Tests.AssemblyClassifierTests"/>
/// Only framework types cross load contexts so collectible hosts can retire independently.
/// </remarks>
internal sealed class AssemblyClassificationManager
{
    internal const string KEY = "Inno.Extensibility.Modules.AssemblyClassificationManager";

    private AssemblyClassificationManager() {}

    internal ClassificationTable state { get; } = new();

    internal static AssemblyClassificationManager Acquire()
    {
        lock (AppDomain.CurrentDomain)
        {
            if (AppContext.GetData(KEY) is not null)
            {
                throw new InvalidOperationException("The process already owns the AssemblyClassificationManager registration.");
            }
            var owner = new AssemblyClassificationManager();
            AppContext.SetData(KEY, owner.state);
            return owner;
        }
    }
}
