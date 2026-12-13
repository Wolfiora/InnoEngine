using System;
using System.Collections.Generic;
using System.Threading;
using Inno.Assets;
using Inno.Core.Identity;
using Inno.Core.Serialization;

namespace Inno.Runtime;

public sealed partial class RuntimeSession
{
    internal byte[] SerializeSnapshot<T>(
        T value,
        CancellationToken cancellationToken
    ) where T : class, ISerializable
    {
        ArgumentNullException.ThrowIfNull(value);
        cancellationToken.ThrowIfCancellationRequested();
        using IDisposable read = AcquireSnapshotRead();
        using SerializationGeneration generation = m_host.serialization.CaptureGeneration();
        SerializationContext context = CreateSnapshotContext<T>();
        byte[] bytes = generation.Serialize(value, context);
        cancellationToken.ThrowIfCancellationRequested();
        return bytes;
    }

    internal T DeserializeSnapshot<T>(
        ReadOnlySpan<byte> bytes,
        CancellationToken cancellationToken
    ) where T : class, ISerializable
    {
        cancellationToken.ThrowIfCancellationRequested();
        using IDisposable read = AcquireSnapshotRead();
        using SerializationGeneration generation = m_host.serialization.CaptureGeneration();
        SerializationContext context = CreateSnapshotContext<T>();
        T candidate = generation.Deserialize<T>(bytes, context);
        cancellationToken.ThrowIfCancellationRequested();
        return candidate;
    }

    private IDisposable AcquireSnapshotRead()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return m_host.generations.AcquireRead("access a session snapshot");
    }

    private SerializationContext CreateSnapshotContext<T>()
        where T : class, ISerializable
    {
        IAssetReferenceResolver assets = m_snapshotAssets
                                         ?? throw new NotSupportedException("This session has no snapshot asset reference resolver.");
        if (typeof(IdentityObject).IsAssignableFrom(typeof(T)))
        {
            throw new InvalidOperationException("A snapshot root must be a neutral state model, not a live engine object.");
        }
        var pending = new Queue<Type>();
        var visited = new HashSet<Type>();
        pending.Enqueue(typeof(T));
        while (pending.TryDequeue(out Type? declaration))
        {
            Type type = Nullable.GetUnderlyingType(declaration) ?? declaration;
            if (!visited.Add(type) || type.IsPrimitive || type.IsEnum || type == typeof(string)
                || type == typeof(decimal) || type == typeof(Guid) || typeof(AssetObject).IsAssignableFrom(type)
            ) {
                continue;
            }
            if (typeof(IdentityObject).IsAssignableFrom(type))
            {
                throw new InvalidOperationException(
                    $"Snapshot member '{type.FullName}' is live engine state. Store a persistent identity instead."
                );
            }
            if (type.IsArray)
            {
                pending.Enqueue(type.GetElementType()!);
                continue;
            }
            SerializationTypeMetadata metadata = m_host.serialization.GetMetadata(type);
            if (metadata.collection is SerializationCollectionMetadata collection)
            {
                pending.Enqueue(collection.elementType);
                if (collection.keyType is Type key)
                {
                    pending.Enqueue(key);
                }
            }
            foreach (SerializationMemberMetadata member in metadata.members)
            {
                if ((member.visibility & (PropertyVisibility.Serialize | PropertyVisibility.Deserialize)) != 0)
                {
                    pending.Enqueue(member.type);
                }
            }
        }
        return m_assetSerializationContext.Create(new SnapshotAssetReferences(assets)).With(m_references);
    }
}
