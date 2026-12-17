using System;
using System.Collections.Generic;
using System.Reflection;
using Inno.Adapter.Modules.DotNet;
using Inno.Extensibility.Catalogs;
using Inno.Extensibility.Types;

namespace Inno.Testing.Runtime;

/// <summary>
/// Keeps reflection discovery intact and binds newly created probes to one test's observations.
/// </summary>
public sealed class ProbeTypeCatalogSource(Action<object> bind) : ITypeCatalogSource
{
    private readonly ReflectionTypeCatalogSource m_source = new();

    /// <inheritdoc/>
    public IReadOnlyList<Type> GetTypes(Assembly assembly) => m_source.GetTypes(assembly);

    /// <inheritdoc/>
    public TypeCatalogMetadata GetMetadata(Type type) => m_source.GetMetadata(type);

    /// <inheritdoc/>
    public Type? ConstructGenericType(
        Type definition,
        IReadOnlyList<Type> arguments
    ) => m_source.ConstructGenericType(definition, arguments);

    /// <inheritdoc/>
    public bool CanCreateInstance(Type type) => m_source.CanCreateInstance(type);

    /// <inheritdoc/>
    public object CreateInstance(Type type)
    {
        object instance = m_source.CreateInstance(type);
        try
        {
            bind(instance);
            return instance;
        }
        catch
        {
            (instance as IDisposable)?.Dispose();
            throw;
        }
    }
}
