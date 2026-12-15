using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Inno.Editor.Core;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

internal sealed class EditorExtensionActivator
{
    private readonly EditorContext m_context;
    private readonly TypeCacheSnapshot m_types;
    private readonly EditorInteractions m_interactions;
    private readonly IReadOnlyDictionary<Type, EditorModuleRegistration>? m_builtIns;
    private readonly Type[] m_moduleTypes;
    private readonly EditorServiceCatalog m_services;
    private readonly Dictionary<Type, object> m_instances = [];
    private readonly Dictionary<object, object[]> m_dependencies = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Type> m_constructing = [];
    private readonly Dictionary<Type, bool> m_creatable = [];

    internal EditorExtensionActivator(
        EditorContext context,
        EditorInteractions interactions,
        TypeCacheSnapshot types,
        IEnumerable<Type> moduleTypes,
        IEnumerable<Type> activeTypes,
        EditorServiceCatalog services,
        IReadOnlyDictionary<Type, EditorModuleRegistration>? builtIns,
        EditorExtensionCatalog.Snapshot? previous = null
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(activeTypes);
        ArgumentNullException.ThrowIfNull(services);
        m_context = context;
        m_types = types;
        m_interactions = interactions;
        m_moduleTypes = moduleTypes
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .ToArray();
        m_services = services;
        m_builtIns = builtIns;
        if (previous is null)
        {
            return;
        }
        var activeTypeSet = new HashSet<Type>(activeTypes);
        var retained = new HashSet<object>(
            previous.instances.Where(instance => (
                activeTypeSet.Contains(instance.GetType())
                && m_builtIns?.ContainsKey(instance.GetType()) != true
            )),
            ReferenceEqualityComparer.Instance
        );

        // An instance survives only while every module it consumed survives, so replacing a dependency rebuilds
        // its dependents in the new generation.
        bool changed = true;
        while (changed)
        {
            changed = retained.RemoveWhere(instance => !GetPreviousDependencies(previous, instance).All(retained.Contains)) != 0;
        }
        foreach (object instance in previous.instances)
        {
            if (retained.Contains(instance) && m_instances.TryAdd(instance.GetType(), instance))
            {
                m_dependencies[instance] = previous.constructionDependencies.TryGetValue(instance, out object[]? dependencies)
                                           ? dependencies
                                           : [];
            }
        }
    }

    internal IReadOnlyCollection<object> instances => m_instances.Values;

    internal IReadOnlyDictionary<object, object[]> dependencies => m_dependencies;

    internal bool CanCreate(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return CanDiscover(type) && CanCreate(type, []);
    }

    internal EditorModule CreateModule(Type type) => (EditorModule)Create(type, typeof(EditorModule));

    internal TExtension CreateExtension<TExtension>(Type type)
        where TExtension : class
            => (TExtension)Create(type, typeof(TExtension));

    internal static bool CanDiscover(Type type)
        => !type.Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Any(static metadata => metadata.Key == "Inno.ScriptScope" && metadata.Value == "Tests");

    private bool CanCreate(
        Type type,
        HashSet<Type> visiting
    ) {
        if (m_instances.ContainsKey(type))
        {
            return true;
        }

        if (m_creatable.TryGetValue(type, out bool cached))
        {
            return cached;
        }

        if (typeof(EditorModule).IsAssignableFrom(type))
        {
            bool creatable = m_moduleTypes.Contains(type) && !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) is not null;
            m_creatable[type] = creatable;
            return creatable;
        }
        ConstructorInfo[] constructors = type.GetConstructors(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        if (constructors.Length != 1 || !visiting.Add(type))
        {
            return true;
        }

        bool result = true;
        foreach (ParameterInfo parameter in constructors[0].GetParameters())
        {
            Type parameterType = parameter.ParameterType;
            if (parameterType == typeof(EditorContext) || IsService(parameterType))
            {
                continue;
            }

            Type[] matches = m_moduleTypes
                .Where(parameterType.IsAssignableFrom)
                .ToArray();
            if (matches.Length == 0
                || matches.Length == 1 && !CanCreate(matches[0], visiting)
            ) {
                result = false;
                break;
            }
        }

        _ = visiting.Remove(type);
        m_creatable[type] = result;
        return result;
    }

    private object Create(
        Type type,
        Type contract
    ) {
        if (m_instances.TryGetValue(type, out object? existing))
        {
            if (!contract.IsInstanceOfType(existing))
            {
                throw CreateContractException(type, contract);
            }
            return existing;
        }
        if (type.IsAbstract || !contract.IsAssignableFrom(type))
        {
            throw CreateContractException(type, contract);
        }
        if (!m_constructing.Add(type))
        {
            throw new InvalidOperationException(
                $"Editor extension constructor dependency cycle contains '{type.FullName}'."
            );
        }

        try
        {
            if (m_builtIns is not null && m_builtIns.TryGetValue(type, out EditorModuleRegistration? registration))
            {
                EditorModule module = registration.factory();
                m_instances.Add(type, module);
                m_dependencies[module] = [];
                return module;
            }
            ConstructorInfo constructor = typeof(EditorModule).IsAssignableFrom(type)
                                          ? type.GetConstructor(Type.EmptyTypes)!
                                          : SelectConstructor(type);
            ParameterInfo[] parameters = constructor.GetParameters();
            var arguments = new object?[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                arguments[i] = Resolve(parameters[i].ParameterType, type);
            }
            object instance;
            try
            {
                instance = constructor.Invoke(arguments);
            }
            catch (TargetInvocationException exception)
            {
                throw new InvalidOperationException(
                    $"Editor extension '{type.FullName}' constructor failed.",
                    exception.InnerException ?? exception
                );
            }
            m_instances.Add(type, instance);
            m_dependencies[instance] = arguments.OfType<EditorModule>().ToArray<object>();
            return instance;
        }
        catch (Exception exception) when (exception is not TypeActivationException)
        {
            throw m_types.CaptureActivationFailure(type, "activate Editor extension", exception);
        }
        finally
        {
            _ = m_constructing.Remove(type);
        }
    }

    private object Resolve(
        Type parameterType,
        Type ownerType
    ) {
        if (parameterType == typeof(EditorContext))
        {
            return m_context;
        }
        if (m_services.TryResolve(parameterType, out object? service))
        {
            return service;
        }

        Type[] matches = m_moduleTypes
            .Where(parameterType.IsAssignableFrom)
            .ToArray();
        if (matches.Length == 1)
        {
            return CreateModule(matches[0]);
        }
        if (matches.Length == 0)
        {
            throw new InvalidOperationException(
                $"Editor extension '{ownerType.FullName}' requests unsupported constructor dependency "
                + $"'{parameterType.FullName}'. Only Editor context and capability interfaces, discovered "
                + "EditorModule types or explicit host services are injectable."
            );
        }
        throw new InvalidOperationException(
            $"Editor extension '{ownerType.FullName}' has ambiguous module dependency "
            + $"'{parameterType.FullName}': {string.Join(", ", matches.Select(static type => type.FullName))}."
        );
    }

    private bool IsService(Type type)
    {
        try
        {
            return m_services.TryResolve(type, out _);
        }
        catch (InvalidOperationException)
        {
            // Ambiguous services remain resolvable candidates so construction reports the ambiguity by name.
            return true;
        }
    }

    private static ConstructorInfo SelectConstructor(Type type)
    {
        ConstructorInfo[] constructors = type.GetConstructors(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        if (typeof(EditorModule).IsAssignableFrom(type))
        {
            return type.GetConstructor(Type.EmptyTypes)
                   ?? throw new InvalidOperationException(
                       $"Editor module '{type.FullName}' must declare a public parameterless constructor. "
                       + "Resolve host services and modules from EditorContext during OnStart."
                   );
        }
        if (constructors.Length == 0)
        {
            throw new InvalidOperationException($"Editor extension '{type.FullName}' has no instance constructor.");
        }
        if (constructors.Length > 1)
        {
            throw new InvalidOperationException(
                $"Editor extension '{type.FullName}' must declare exactly one constructor."
            );
        }
        return constructors[0];
    }

    private static IEnumerable<object> GetPreviousDependencies(
        EditorExtensionCatalog.Snapshot previous,
        object instance
    ) {
        IEnumerable<object> constructed = previous.constructionDependencies.TryGetValue(instance, out object[]? values)
                                          ? values
                                          : [];
        return instance is EditorModule module
               ? constructed.Concat(
                   previous.moduleGraph.GetDependencies(
                       previous.hostModules.Single(item => ReferenceEquals(item.module, module)).attribute.id
                   ).Select(id => previous.modules.Single(item => item.attribute.id == id).module)
               )
               : constructed;
    }

    private static InvalidOperationException CreateContractException(
        Type type,
        Type contract
    ) => new($"Editor extension '{type.FullName}' must be a non-abstract '{contract.FullName}'.");
}
