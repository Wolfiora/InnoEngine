using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Inno.Core.Serialization.Converters;
using Inno.Extensibility.Types;

namespace Inno.Core.Serialization;

internal sealed class ConverterRegistry : IDisposable
{
    private readonly ConverterTypeRegistry m_registry;
    private bool m_disposed;

    internal ConverterRegistry(TypeCatalog types)
    {
        ArgumentNullException.ThrowIfNull(types);
        m_registry = new ConverterTypeRegistry(types);
        m_registry.Refresh();
    }

    /// <summary>
    /// Releases the resources owned by this instance.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        m_registry.Dispose();
    }

    internal void Refresh() => RequireRegistry().Refresh();

    internal ConverterInvoker? Resolve(Type valueType)
    {
        using ConverterRegistryLease lease = Capture();
        return lease.Resolve(valueType);
    }

    internal ConverterRegistryLease Capture() => RequireRegistry().Capture();

    private ConverterTypeRegistry RequireRegistry()
        => !m_disposed
           ? m_registry
           : throw new ObjectDisposedException(nameof(ConverterRegistry));

    private sealed class ConverterTypeRegistry : TypeRegistry<ConverterRegistrySnapshot>
    {
        private readonly ConverterResolver m_resolver = new();

        internal ConverterTypeRegistry(TypeCatalog types)
            : base(types) {}

        /// <summary>
        /// Builds a validated result from the current immutable input snapshot.
        /// </summary>
        /// <param name="types">
        /// The active type catalog generation used for extension resolution.
        /// </param>
        /// <returns>
        /// The validated converter registry snapshot that represents the completed operation.
        /// </returns>
        protected override ConverterRegistrySnapshot Build(TypeCacheSnapshot types)
        {
            IReadOnlyList<Type> registrations = types
                .GetSubTypesOf<SerializationConverter>()
                .Select(typeRef => typeRef.Resolve(types))
                .OrderBy(static type => type.FullName, StringComparer.Ordinal)
                .ToArray();
            for (int i = 0; i < registrations.Count; i++)
            {
                if (!m_resolver.TryGetConverterTargetPattern(registrations[i], out _))
                {
                    throw new InvalidOperationException(
                        $"Serialization extension '{registrations[i].FullName}' must inherit SerializationConverter<T>."
                    );
                }
            }

            return new ConverterRegistrySnapshot(registrations, types);
        }

        /// <summary>
        /// Releases the generation lease retained by an immutable registry snapshot.
        /// </summary>
        /// <param name="snapshot">
        /// The immutable state snapshot consumed by this operation.
        /// </param>
        protected override void DisposeSnapshot(ConverterRegistrySnapshot snapshot) => snapshot.Release();

        internal ConverterRegistryLease Capture()
        {
            while (true)
            {
                ConverterRegistrySnapshot snapshot = current;
                if (snapshot.TryAcquire())
                {
                    return new ConverterRegistryLease(snapshot);
                }
            }
        }
    }

    internal sealed class ConverterRegistrySnapshot(
        IReadOnlyList<Type> registrations,
        TypeCacheSnapshot types
    ) {
        internal readonly ConverterResolver resolver = new();
        internal readonly Guid captureIdentity = Guid.NewGuid();
        internal readonly Lock sync = new();
        internal readonly ConcurrentDictionary<Type, ConverterInvoker?> cache = new();
        internal readonly Dictionary<Type, object> converterInstances = [];
        private TypeCacheSnapshot? m_types = types;
        internal IReadOnlyList<Type> registrations = registrations;
        private int m_referenceCount = 1;

        internal TypeCacheSnapshot types => m_types ?? throw new ObjectDisposedException(nameof(ConverterRegistrySnapshot));

        internal object CreateInstance(Type type)
            => (m_types ?? throw new ObjectDisposedException(nameof(ConverterRegistrySnapshot))).CreateInstance(type);

        internal Type? ConstructGenericType(
            Type definition,
            Type[] arguments
        ) => (m_types ?? throw new ObjectDisposedException(nameof(ConverterRegistrySnapshot)))
            .ConstructGenericType(definition, arguments);

        internal bool TryAcquire()
        {
            lock (sync)
            {
                if (m_referenceCount == 0)
                {
                    return false;
                }
                m_referenceCount++;
                return true;
            }
        }

        internal void Release()
        {
            bool dispose;
            lock (sync)
            {
                if (m_referenceCount <= 0)
                {
                    throw new InvalidOperationException("The serialization converter generation was released twice.");
                }
                m_referenceCount--;
                dispose = m_referenceCount == 0;
            }
            if (!dispose)
            {
                return;
            }

            foreach (object converter in converterInstances.Values.Distinct(ReferenceEqualityComparer.Instance))
            {
                if (converter is IDisposable disposable)
                {
                    try
                    {
                        disposable.Dispose();
                    }
                    catch (Exception exception)
                    {
                        Trace.TraceError(
                            "Serialization converter '{0}' failed while being disposed: {1}",
                            converter.GetType().FullName,
                            exception
                        );
                    }
                }
            }
            lock (sync)
            {
                cache.Clear();
                converterInstances.Clear();
                registrations = [];
                m_types = null;
            }
        }
    }
}
