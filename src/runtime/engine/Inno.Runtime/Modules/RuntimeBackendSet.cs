using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Inno.Runtime.Contracts;

namespace Inno.Runtime;

/// <summary>
/// Resolves a fixed snapshot of platform backends by assignable contract.
/// </summary>
/// <param name="host">
/// Engine supplying the input, audio and presentation devices used by this session.
/// </param>
/// <param name="backends">
/// Objects supplied exclusively by the composition root.
/// </param>
public sealed class RuntimeBackendSet(
    EngineHost host,
    IEnumerable<object> backends
) : IRuntimeBackends
{
    private readonly object[] m_backends = backends.Where(static item => item is not EngineModuleFactory and not EngineModule).ToArray();

    private readonly IServiceContainer m_devices = host.devices;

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
            0 when isHost => typeof(T) == typeof(IServiceContainer) ? m_devices as T : null,
            0 when typeof(IServiceContainer).IsAssignableFrom(typeof(T)) => null,
            0 => m_devices.GetService(typeof(T)) as T,
            1 => matches[0],
            _ => throw new InvalidOperationException($"Ambiguous runtime backend '{typeof(T).FullName}'.")
        };
        return value is not null;
    }

    internal bool isHost { get; init; }

    internal IReadOnlyList<EngineModuleFactory> factories { get; } = backends.OfType<EngineModuleFactory>().ToArray();

    internal IEnumerable<Type> types => m_backends.Select(static backend => backend.GetType());
}
