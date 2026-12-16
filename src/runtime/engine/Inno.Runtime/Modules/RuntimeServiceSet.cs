using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Inno.Runtime.Contracts;

namespace Inno.Runtime;

/// <summary>
/// Resolves a fixed snapshot of session services by assignable contract.
/// </summary>
/// <param name="services">
/// Objects supplied exclusively by the composition root.
/// </param>
public sealed class RuntimeServiceSet(IEnumerable<object> services) : IRuntimeServices
{
    private readonly object[] m_services = services.Where(static item => item is not RuntimeModuleFactory and not RuntimeModule).ToArray();

    /// <inheritdoc/>
    public T Get<T>()
        where T : class
            => TryGet(out T? value) ? value : throw new InvalidOperationException($"Missing runtime service '{typeof(T).FullName}'.");

    /// <inheritdoc/>
    public bool TryGet<T>([NotNullWhen(true)] out T? value)
        where T : class
    {
        T[] matches = m_services.OfType<T>().ToArray();
        value = matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new InvalidOperationException($"Ambiguous runtime service '{typeof(T).FullName}'.")
        };
        return value is not null;
    }

    internal IReadOnlyList<RuntimeModuleFactory> factories { get; } = services.OfType<RuntimeModuleFactory>().ToArray();

    internal IEnumerable<Type> types => m_services.Select(static service => service.GetType());
}
