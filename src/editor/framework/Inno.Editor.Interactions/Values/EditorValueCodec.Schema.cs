using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

public sealed partial class EditorValueCodec
{
    /// <summary>
    /// Describes a borrowed current declaration using neutral metadata without retaining plugin types.
    /// </summary>
    /// <param name="root">
    /// The current value declaration, or null for an absent argument.
    /// </param>
    /// <param name="serialization">
    /// The owning Core metadata registry, or null when only scalar declarations are available.
    /// </param>
    /// <returns>
    /// Independently owned declarations, including nested shapes, on the caller's owner thread.
    /// </returns>
    public IReadOnlyList<EditorActionValueContract> Describe(
        Type? root,
        SerializationRegistry? serialization
    ) => Describe(root, serialization, null);

    private static IReadOnlyList<EditorActionValueContract> Describe(
        Type? root,
        SerializationRegistry? serialization,
        Dictionary<Type, IReadOnlyList<SerializationField>>? converted
    ) {
        if (root is null)
        {
            return [];
        }
        var pending = new Queue<Type>();
        var visited = new HashSet<Type>();
        List<EditorActionValueContract> contracts = [];
        pending.Enqueue(root);
        while (pending.TryDequeue(out Type? type))
        {
            if (!visited.Add(type))
            {
                continue;
            }
            contracts.Add(DescribeParameter(type, serialization, pending, converted?.GetValueOrDefault(type)));
        }
        return Array.AsReadOnly(contracts.ToArray());
    }

    private static EditorActionValueContract DescribeParameter(
        Type type,
        SerializationRegistry? serialization,
        Queue<Type> pending,
        IReadOnlyList<SerializationField>? fields
    ) {
        string contract = ContractName(type);
        EditorActionValueKind primitive = ParameterKind(type);
        if (primitive != EditorActionValueKind.Opaque)
        {
            return new EditorActionValueContract(contract, primitive);
        }
        if (type.IsEnum)
        {
            return new EditorActionValueContract(contract, EditorActionValueKind.Enum, names: Enum.GetNames(type));
        }
        if (Nullable.GetUnderlyingType(type) is Type underlying)
        {
            pending.Enqueue(underlying);
            return new EditorActionValueContract(contract, EditorActionValueKind.Nullable, ContractName(underlying));
        }
        if (serialization is null)
        {
            return new EditorActionValueContract(contract, EditorActionValueKind.Opaque, reason: "The host has no serialization metadata.");
        }
        try
        {
            // No current item can supply a shape for an empty collection or a null nullable.
            if (type.IsValueType)
            {
                fields ??= serialization.CaptureConvertedFields(type);
                if (fields is not null)
                {
                    foreach (SerializationField field in fields)
                    {
                        pending.Enqueue(field.type);
                    }
                    return new EditorActionValueContract(
                        contract,
                        EditorActionValueKind.Object,
                        members: fields.Select(
                            static field => new EditorActionValueMember(field.name, ContractName(field.type), true, true)
                        )
                    );
                }
            }
            SerializationTypeMetadata metadata = serialization.GetMetadata(type);
            if (metadata.requiresConverter)
            {
                return new EditorActionValueContract(
                    contract,
                    EditorActionValueKind.Opaque,
                    reason: "An explicit converter owns this value."
                );
            }
            if (metadata.collection is SerializationCollectionMetadata collection)
            {
                pending.Enqueue(collection.elementType);
                if (collection.keyType is Type key)
                {
                    pending.Enqueue(key);
                }
                return new EditorActionValueContract(
                    contract,
                    collection.keyType is not null
                    ? EditorActionValueKind.Map
                    : IsSet(type) ? EditorActionValueKind.Set : EditorActionValueKind.Sequence,
                    ContractName(collection.elementType),
                    ContractName(collection.keyType)
                );
            }
            if (!type.IsValueType && !typeof(ISerializable).IsAssignableFrom(type))
            {
                return new EditorActionValueContract(
                    contract,
                    EditorActionValueKind.Opaque,
                    reason: "The type has no structured serialization contract."
                );
            }
            SerializationMemberMetadata[] members = metadata.members
                .Where(static member => (member.visibility & (PropertyVisibility.Serialize | PropertyVisibility.Deserialize)) != 0)
                .ToArray();
            foreach (SerializationMemberMetadata member in members)
            {
                pending.Enqueue(member.type);
            }
            return new EditorActionValueContract(
                contract,
                EditorActionValueKind.Object,
                members: members.Select(static member => new EditorActionValueMember(
                    member.name,
                    ContractName(member.type),
                    (member.visibility & PropertyVisibility.Serialize) != 0,
                    (member.visibility & PropertyVisibility.Deserialize) != 0
                ))
            );
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                          or NotSupportedException
                                          or ArgumentException
                                          or NullReferenceException)
        {
            return new EditorActionValueContract(contract, EditorActionValueKind.Opaque, reason: exception.Message);
        }
    }

    private static bool IsSet(Type type) => type.GetInterfaces().Prepend(type).Any(IsSetInterface);

    private static bool IsSetInterface(Type type)
    {
        if (!type.IsGenericType)
        {
            return false;
        }
        Type definition = type.GetGenericTypeDefinition();
        return definition == typeof(ISet<>) || definition == typeof(IReadOnlySet<>) || definition == typeof(IImmutableSet<>);
    }

    private static EditorActionValueKind ParameterKind(Type type)
    {
        if (typeof(IdentityObject).IsAssignableFrom(type))
        {
            return EditorActionValueKind.Reference;
        }
        if (type == typeof(byte[]))
        {
            return EditorActionValueKind.Binary;
        }
        if (type == typeof(bool))
        {
            return EditorActionValueKind.Boolean;
        }
        if (type == typeof(string) || type == typeof(char))
        {
            return EditorActionValueKind.Text;
        }
        if (type == typeof(Guid))
        {
            return EditorActionValueKind.Guid;
        }
        if (type == typeof(TypeRef))
        {
            return EditorActionValueKind.TypeReference;
        }
        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
        {
            return EditorActionValueKind.Number;
        }
        return type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)
               || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong)
               ? EditorActionValueKind.Integer
               : EditorActionValueKind.Opaque;
    }
}
