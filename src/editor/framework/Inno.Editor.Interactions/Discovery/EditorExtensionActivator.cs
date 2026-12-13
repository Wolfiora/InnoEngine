using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Inno.Editor.Core;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

internal sealed class EditorExtensionActivator
{
    private readonly EditorContext m_context;
    private readonly TypeCacheSnapshot m_types;
    private readonly EditorInteractions m_interactions;
    private readonly Type[] m_moduleTypes;
    private readonly object[] m_hostServices;
    private readonly Dictionary<Type, object> m_instances = [];
    private readonly HashSet<Type> m_constructing = [];
    private readonly Dictionary<Type, bool> m_creatable = [];

    internal EditorExtensionActivator(
        EditorContext context,
        EditorInteractions interactions,
        TypeCacheSnapshot types,
        IEnumerable<Type> moduleTypes,
        IEnumerable<Type> activeTypes,
        IEnumerable<object> hostServices,
        IEnumerable<object>? retainedInstances = null
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(activeTypes);
        ArgumentNullException.ThrowIfNull(hostServices);
        m_context = context;
        m_types = types;
        m_interactions = interactions;
        m_moduleTypes = moduleTypes
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .ToArray();
        m_hostServices = (hostServices).ToArray();
        var activeTypeSet = new HashSet<Type>(activeTypes);
        if (retainedInstances is null)
        {
            return;
        }
        foreach (object instance in retainedInstances)
        {
            Type instanceType = instance.GetType();
            if (activeTypeSet.Contains(instanceType))
            {
                m_instances.TryAdd(instanceType, instance);
            }
        }
    }

    internal IReadOnlyCollection<object> instances => m_instances.Values;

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

        ConstructorInfo[] constructors = type.GetConstructors(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        if (RequiresParameterlessModule(type) || constructors.Length != 1 || !visiting.Add(type))
        {
            return true;
        }

        bool result = true;
        foreach (ParameterInfo parameter in constructors[0].GetParameters())
        {
            Type parameterType = parameter.ParameterType;
            if (parameterType == typeof(EditorContext)
                || IsInteractionContract(parameterType)
                || parameterType == typeof(IEditorDocumentService)
                || parameterType == typeof(IEditorHistory)
            ) {
                continue;
            }

            int serviceCount = m_hostServices.Count(parameterType.IsInstanceOfType);
            if (serviceCount != 0)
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
            ConstructorInfo constructor = SelectConstructor(type);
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
        if (IsInteractionContract(parameterType))
        {
            return m_interactions;
        }
        if (parameterType == typeof(IEditorDocumentService))
        {
            return m_interactions.documents;
        }
        if (parameterType == typeof(IEditorHistory))
        {
            return m_interactions.history;
        }

        object[] services = m_hostServices
            .Where(parameterType.IsInstanceOfType)
            .ToArray();
        if (services.Length == 1)
        {
            return services[0];
        }
        if (services.Length > 1)
        {
            throw new InvalidOperationException(
                $"Editor extension '{ownerType.FullName}' has ambiguous host service dependency "
                + $"'{parameterType.FullName}'."
            );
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

    private static ConstructorInfo SelectConstructor(Type type)
    {
        ConstructorInfo[] constructors = type.GetConstructors(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        if (RequiresParameterlessModule(type))
        {
            return constructors.SingleOrDefault(static constructor => constructor.GetParameters().Length == 0)
                   ?? throw new InvalidOperationException(
                       $"Editor module '{type.FullName}' must declare a parameterless constructor. "
                       + "Resolve workspace capabilities from EditorContext during OnStart."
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

    private static bool RequiresParameterlessModule(Type type)
        => typeof(EditorModule).IsAssignableFrom(type)
           && type.Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(
               static metadata => (
                   metadata.Key == "Inno.AssemblyDomain"
                   && metadata.Value is nameof(AssemblyDomain.InnoPlugin) or nameof(AssemblyDomain.InnoScripting)
               )
           );

    private static bool IsInteractionContract(Type type)
        => type.IsInterface && type.IsAssignableFrom(typeof(EditorInteractions));

    private static InvalidOperationException CreateContractException(
        Type type,
        Type contract
    ) => new($"Editor extension '{type.FullName}' must be a non-abstract '{contract.FullName}'.");
}
