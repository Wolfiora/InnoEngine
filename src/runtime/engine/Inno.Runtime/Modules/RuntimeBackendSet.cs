using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Inno.Runtime.Contracts;

namespace Inno.Runtime;

/// <summary>
/// Resolves a fixed snapshot of platform backends by assignable contract.
/// </summary>
/// <param name="backends">
/// Objects supplied exclusively by the composition root.
/// </param>
public sealed class RuntimeBackendSet(IEnumerable<object> backends) : IRuntimeBackends
{
    private readonly object[] m_backends = backends.Where(static item => item is not RuntimeModuleFactory and not RuntimeModule).ToArray();

    /// <inheritdoc/>
    public T Get<T>()
        where T : class
            => TryGet(out T? value) ? value : throw new InvalidOperationException($"Missing runtime backend '{typeof(T).FullName}'.");

    /// <inheritdoc/>
    public bool TryGet<T>([NotNullWhen(true)] out T? value)
        where T : class
    {
        T[] matches = m_backends.OfType<T>().ToArray();
        value = matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new InvalidOperationException($"Ambiguous runtime backend '{typeof(T).FullName}'.")
        };
        return value is not null;
    }

    internal IReadOnlyList<RuntimeModuleFactory> factories { get; } = backends.OfType<RuntimeModuleFactory>().ToArray();

    internal IEnumerable<Type> types => m_backends.Select(static backend => backend.GetType());
}
