using System;
using System.Collections.Generic;
using System.IO;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Core.Serialization;

/// <summary>
/// Owns one generation-aware converter registry and provides deterministic root serialization operations.
/// </summary>
public sealed partial class SerializationRegistry : IDisposable
{
    private readonly PropertySnapshotPipeline m_properties = new();
    private readonly PropertySnapshotBinaryFormat m_propertyFormat = new();
    private readonly BinarySerializationFormat m_binaryFormat = new();
    private readonly ValuePipeline m_values = new();
    private readonly ConverterRegistry m_converters;
    private readonly TypeCatalog m_types;
    private readonly ISerializationMetadataSource m_metadata;
    private bool m_disposed;

    /// <summary>
    /// Creates a serialization registry derived from one isolated type catalog.
    /// </summary>
    /// <param name="types">
    /// The type catalog that owns converter extension generations.
    /// </param>
    /// <param name="metadata">
    /// The declaration access provider selected by the same composition root.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="types"/> is null.
    /// </exception>
    [ScriptingApiIgnore]
    public SerializationRegistry(
        TypeCatalog types,
        ISerializationMetadataSource metadata
    ) {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(metadata);
        m_types = types;
        m_metadata = metadata;
        m_converters = new ConverterRegistry(types);
    }

    /// <summary>
    /// Releases every converter generation owned by this registry.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        m_converters.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Captures the currently active converter generation for deterministic work that may cross
    /// asynchronous continuations.
    /// </summary>
    /// <returns>
    /// An immutable serialization generation owned by the caller.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when serialization services have not been initialized.
    /// </exception>
    [ScriptingApiIgnore]
    public SerializationGeneration CaptureGeneration()
    {
        EnsureInitialized();
        return new SerializationGeneration(this, m_converters.Capture());
    }

    /// <summary>
    /// Verifies that persistent members use only default scalar or pure field serialization.
    /// Unresolved converters decline projection until an authoritative capture has established their behavior.
    /// </summary>
    /// <param name="snapshot">
    /// Snapshot produced by the same converter generation.
    /// </param>
    /// <param name="type">
    /// The property owner type in this registry.
    /// </param>
    /// <returns>
    /// Whether a fixed-shape value projection is available for this type.
    /// </returns>
    [ScriptingApiIgnore]
    public bool CanProjectProperties(
        SerializationSnapshot snapshot,
        Type type
    ) {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(type);
        using ConverterRegistryLease converters = m_converters.Capture();
        return snapshot.converterIdentity == converters.captureIdentity
               && converters.CanReuseRevision(m_metadata.GetMetadata(type), m_metadata);
    }

    /// <summary>
    /// Reads the current provider's declaration metadata for domain operations such as prefab overrides.
    /// </summary>
    /// <param name="type">
    /// The exact declaration owned by the current serialization generation.
    /// </param>
    /// <returns>
    /// Immutable declaration accessors owned by this generation; unsupported declarations throw.
    /// The caller must not retain the result across generation retirement.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The declaration is null.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The registry has been disposed.
    /// </exception>
    [ScriptingApiIgnore]
    public SerializationTypeMetadata GetMetadata(Type type)
    {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(type);
        return m_metadata.GetMetadata(type);
    }

    /// <summary>
    /// Gets the stable ordered runtime-visible properties for a serializable object.
    /// </summary>
    /// <param name="value">
    /// The object whose property metadata should be created.
    /// </param>
    /// <returns>
    /// The properties that permit runtime reads.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="value"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the manager is not initialized.
    /// </exception>
    public IReadOnlyList<SerializedProperty> GetProperties(ISerializable value)
    {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(value);
        IReadOnlyList<SerializationMemberMetadata> members = m_metadata.GetMetadata(value.GetType()).members;
        var properties = new List<SerializedProperty>(members.Count);
        foreach (SerializationMemberMetadata member in members)
        {
            if ((member.visibility & PropertyVisibility.RuntimeGet) == 0)
            {
                continue;
            }
            properties.Add(
                new SerializedProperty(
                    member.name,
                    member.type,
                    () => member.GetValue(value),
                    propertyValue => member.SetValue(value, propertyValue),
                    member.visibility,
                    true,
                    (member.visibility & PropertyVisibility.RuntimeSet) != 0
                )
            );
        }
        return properties;
    }

    /// <summary>
    /// Captures each persistent property independently for reload-safe state restoration.
    /// </summary>
    /// <param name="value">
    /// The object whose serializable properties should be captured.
    /// </param>
    /// <param name="context">
    /// Optional immutable converter context.
    /// </param>
    /// <returns>
    /// Ordered independent property snapshots.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="value"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the manager is not initialized.
    /// </exception>
    [ScriptingApiIgnore]
    public IReadOnlyList<SerializationPropertySnapshot> CaptureProperties(
        ISerializable value,
        SerializationContext? context = null
    ) {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(value);
        using ConverterRegistryLease converters = m_converters.Capture();
        return PropertySnapshotPipeline.Capture(value, CreateContext(context), converters);
    }

    /// <summary>
    /// Captures one persistent property as independently restorable neutral bytes without reading unrelated members.
    /// </summary>
    /// <param name="value">
    /// The serializable object containing the requested property.
    /// </param>
    /// <param name="propertyName">
    /// The exact serialized member key to capture.
    /// </param>
    /// <param name="context">
    /// Optional immutable converter context.
    /// </param>
    /// <returns>
    /// Neutral bytes containing the property name and encoded value.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="value"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="propertyName"/> is empty or does not identify a persistent property.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the manager is not initialized.
    /// </exception>
    public byte[] CapturePropertyData(
        ISerializable value,
        string propertyName,
        SerializationContext? context = null
    ) {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(value);
        using ConverterRegistryLease converters = m_converters.Capture();
        SerializationPropertySnapshot snapshot = PropertySnapshotPipeline.CaptureProperty(
            value,
            propertyName,
            CreateContext(context),
            converters
        );
        return m_propertyFormat.Encode([snapshot]);
    }

    /// <summary>
    /// Captures every persistent property as neutral bytes without serializing the owning object graph.
    /// </summary>
    /// <param name="value">
    /// The serializable object whose persistent properties should be captured.
    /// </param>
    /// <param name="context">
    /// Optional immutable converter context.
    /// </param>
    /// <returns>
    /// Strictly validated bytes containing independently encoded property values.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="value"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the manager is not initialized.
    /// </exception>
    public byte[] CapturePropertiesData(
        ISerializable value,
        SerializationContext? context = null
    ) {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(value);
        using ConverterRegistryLease converters = m_converters.Capture();
        return m_properties.CaptureData(value, CreateContext(context), converters, null).value;
    }

    /// <summary>
    /// Encodes an existing ordered set of independent property snapshots as neutral restoration bytes.
    /// </summary>
    /// <param name="snapshots">
    /// Snapshots previously produced by <see cref="CaptureProperties"/>.
    /// </param>
    /// <returns>
    /// Strictly validated bytes accepted by <see cref="RestorePropertiesData"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="snapshots"/> is <see langword="null"/>.
    /// </exception>
    [ScriptingApiIgnore]
    public byte[] EncodePropertySnapshots(IReadOnlyList<SerializationPropertySnapshot> snapshots)
    {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(snapshots);
        return m_propertyFormat.Encode(snapshots);
    }

    /// <summary>
    /// Unpacks independently encoded members without resolving their original declaring assembly.
    /// </summary>
    /// <param name="data">
    /// A complete property snapshot captured by the serializer.
    /// </param>
    /// <returns>
    /// Owned member bytes in capture order. The transport omits declared types, so each type is object.
    /// </returns>
    [ScriptingApiIgnore]
    public IReadOnlyList<SerializationPropertySnapshot> DecodePropertySnapshots(ReadOnlySpan<byte> data)
    {
        EnsureInitialized();
        return m_propertyFormat.Decode(data);
    }

    /// <summary>
    /// Encodes one declared property for assignment to an independently hosted object.
    /// </summary>
    /// <param name="name">
    /// Exact serialized member name.
    /// </param>
    /// <param name="type">
    /// Trusted type from the current declaration. The caller supplies any required reference scope.
    /// </param>
    /// <param name="value">
    /// Proposed value of the declared type.
    /// </param>
    /// <param name="context">
    /// Optional converter context supplied by the owning world.
    /// </param>
    /// <returns>
    /// One encoded property suitable for property restore and history.
    /// </returns>
    [ScriptingApiIgnore]
    public byte[] EncodeDetachedProperty(
        string name,
        Type type,
        object? value,
        SerializationContext? context = null
    ) {
        EnsureInitialized();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(type);
        if (value is null ? type.IsValueType && Nullable.GetUnderlyingType(type) is null : !type.IsInstanceOfType(value))
        {
            throw new ArgumentException("The property value does not match its declaration.", nameof(value));
        }
        using ConverterRegistryLease converters = m_converters.Capture();
        var operation = new SerializationOperation(CreateContext(context), converters);
        try
        {
            SerializationNode node = m_values.Write(value, type, operation, name, allowDefaultObject: false);
            return m_propertyFormat.Encode([new KeyValuePair<string, SerializationNode>(name, node)]);
        }
        finally
        {
            operation.Fail();
        }
    }

    /// <summary>
    /// Reads selected properties from an independent snapshot without constructing its declaring type.
    /// </summary>
    /// <param name="data">
    /// Property bytes produced by <see cref="CapturePropertiesData"/>.
    /// </param>
    /// <param name="declarations">
    /// Trusted serialized keys and types in the caller's current reference scope. Unselected keys remain opaque.
    /// </param>
    /// <param name="context">
    /// Optional converter context supplied by the owning world.
    /// </param>
    /// <returns>
    /// The selected values present in the snapshot.
    /// </returns>
    [ScriptingApiIgnore]
    public IReadOnlyDictionary<string, object?> ReadDetachedProperties(
        ReadOnlySpan<byte> data,
        IReadOnlyDictionary<string, Type> declarations,
        SerializationContext? context = null
    ) {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(declarations);
        using ConverterRegistryLease converters = m_converters.Capture();
        var operation = new SerializationOperation(CreateContext(context), converters);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        try
        {
            foreach (SerializationPropertySnapshot snapshot in m_propertyFormat.Decode(data))
            {
                if (!declarations.TryGetValue(snapshot.name, out Type? type))
                {
                    continue;
                }
                SerializationNode node = m_binaryFormat.Decode(snapshot.dataSpan);
                values.Add(snapshot.name, m_values.Read(node, type, operation, snapshot.name, allowDefaultObject: false));
            }
            operation.Complete();
            return values;
        }
        catch
        {
            operation.Fail();
            throw;
        }
    }

    /// <summary>
    /// Restores independently captured properties into an existing object.
    /// </summary>
    /// <param name="target">
    /// The object receiving compatible property values.
    /// </param>
    /// <param name="snapshots">
    /// The previously captured property snapshots.
    /// </param>
    /// <param name="mode">
    /// The failure policy for matching but incompatible properties.
    /// </param>
    /// <param name="context">
    /// Optional immutable converter context.
    /// </param>
    /// <returns>
    /// A summary containing restored, ignored, and skipped properties.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when an argument is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="mode"/> is unknown.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when strict restoration or an object-level callback fails.
    /// </exception>
    [ScriptingApiIgnore]
    public SerializationPropertyRestoreResult RestoreProperties(
        ISerializable target,
        IReadOnlyList<SerializationPropertySnapshot> snapshots,
        SerializationPropertyRestoreMode mode = SerializationPropertyRestoreMode.Strict,
        SerializationContext? context = null
    ) {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(snapshots);
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown property restore mode.");
        }
        using ConverterRegistryLease converters = m_converters.Capture();
        return m_properties.Restore(target, snapshots, mode, CreateContext(context), converters);
    }

    /// <summary>
    /// Restores one or more independently encoded persistent properties from neutral bytes.
    /// </summary>
    /// <param name="target">
    /// The existing object receiving the captured values.
    /// </param>
    /// <param name="data">
    /// Strict property snapshot bytes created by <see cref="CapturePropertyData"/> or <see cref="CapturePropertiesData"/>.
    /// </param>
    /// <param name="mode">
    /// The failure policy for matching but incompatible current properties.
    /// </param>
    /// <param name="context">
    /// Optional immutable converter context.
    /// </param>
    /// <returns>
    /// A summary containing restored, ignored, and skipped properties.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="target"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="mode"/> is unknown.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when <paramref name="data"/> is malformed or unsupported.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when strict restoration or an object-level callback fails.
    /// </exception>
    [ScriptingApiIgnore]
    public SerializationPropertyRestoreResult RestorePropertiesData(
        ISerializable target,
        ReadOnlySpan<byte> data,
        SerializationPropertyRestoreMode mode = SerializationPropertyRestoreMode.Strict,
        SerializationContext? context = null
    ) {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(target);
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown property restore mode.");
        }
        using ConverterRegistryLease converters = m_converters.Capture();
        return m_properties.Restore(target, m_propertyFormat.Decode(data), mode, CreateContext(context), converters);
    }

    /// <summary>
    /// Serializes a complete serializable root object into deterministic binary data.
    /// </summary>
    /// <typeparam name="T">
    /// The declared concrete root type.
    /// </typeparam>
    /// <param name="value">
    /// The root object to serialize.
    /// </param>
    /// <param name="context">
    /// Optional immutable converter context.
    /// </param>
    /// <returns>
    /// The encoded bytes.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="value"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the manager is not initialized.
    /// </exception>
    public byte[] Serialize<T>(
        T value,
        SerializationContext? context = null
    ) where T : class, ISerializable
    {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(value);
        using ConverterRegistryLease converters = m_converters.Capture();
        return Serialize(value, converters, context);
    }

    /// <summary>
    /// Captures complete serialized state while sharing unchanged neutral values with a previous capture.
    /// </summary>
    /// <typeparam name="T">
    /// The exact concrete root type, interpreted by the current converter generation.
    /// </typeparam>
    /// <param name="value">
    /// The non-null root captured through its current converter and declared complete inputs.
    /// </param>
    /// <param name="context">
    /// The complete owner context, including required reference resolvers.
    /// </param>
    /// <param name="previous">
    /// An optional immutable capture to reuse; it is never changed or retained by this registry.
    /// </param>
    /// <returns>
    /// The previous instance when all captured values can be reused, otherwise a new immutable snapshot.
    /// Reference equality proves unchanged bytes; different instances may still encode identically.
    /// Ordinary serialization and snapshot encoding produce identical bytes. Capture failure publishes no snapshot.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The source value is null.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The registry has been disposed.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A converter, unsupported value or reference context prevents capture.
    /// </exception>
    /// <remarks>
    /// Writers borrowed by a snapshot converter belong to its synchronous callback and must not be used after it returns.
    /// Default capture evaluates getters and converters in full. An explicitly opted-in converter may
    /// reuse its prior node only after every current capture-key input has been verified. Ordinary
    /// serialization never uses these keys; incomplete or unavailable declarations retain complete capture.
    /// </remarks>
    [ScriptingApiIgnore]
    public SerializationSnapshot CaptureSnapshot<T>(
        T value,
        SerializationContext? context = null,
        SerializationSnapshot? previous = null
    ) where T : class, ISerializable
    {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(value);
        using ConverterRegistryLease converters = m_converters.Capture();
        var operation = new SerializationOperation(CreateContext(context), converters, snapshotCapture: true);
        try
        {
            SerializationNode root = m_values.WriteRoot(value, typeof(T), operation, previous?.root);
            return ReferenceEquals(root, previous?.root) ? previous! : new SerializationSnapshot(root, converters.captureIdentity);
        }
        finally
        {
            operation.Fail();
        }
    }

    /// <summary>
    /// Deserializes a new serializable root object from deterministic binary data.
    /// </summary>
    /// <typeparam name="T">
    /// The concrete root type to create.
    /// </typeparam>
    /// <param name="bytes">
    /// The encoded bytes.
    /// </param>
    /// <param name="context">
    /// Optional immutable converter context.
    /// </param>
    /// <returns>
    /// The restored object.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the manager is not initialized.
    /// </exception>
    public T Deserialize<T>(
        ReadOnlySpan<byte> bytes,
        SerializationContext? context = null
    ) where T : class, ISerializable
    {
        EnsureInitialized();
        using ConverterRegistryLease converters = m_converters.Capture();
        return Deserialize<T>(bytes, converters, context);
    }

    /// <summary>
    /// Restores deterministic binary data into an existing serializable root object.
    /// </summary>
    /// <typeparam name="T">
    /// The declared target contract.
    /// </typeparam>
    /// <param name="target">
    /// The existing target object.
    /// </param>
    /// <param name="bytes">
    /// The encoded bytes.
    /// </param>
    /// <param name="context">
    /// Optional immutable converter context.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="target"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the manager is not initialized.
    /// </exception>
    public void Restore<T>(
        T target,
        ReadOnlySpan<byte> bytes,
        SerializationContext? context = null
    ) where T : class, ISerializable
    {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(target);
        using ConverterRegistryLease converters = m_converters.Capture();
        SerializationNode root = m_binaryFormat.Decode(bytes);
        var operation = new SerializationOperation(CreateContext(context), converters);
        try
        {
            m_values.RestoreRoot(target, root, target.GetType(), operation);
            operation.Complete();
        }
        catch
        {
            operation.Fail();
            throw;
        }
    }

    /// <summary>
    /// Encodes a manually defined structured schema into deterministic binary data.
    /// </summary>
    /// <param name="write">
    /// The callback that writes the root object.
    /// </param>
    /// <param name="context">
    /// Optional immutable converter context.
    /// </param>
    /// <returns>
    /// The encoded bytes.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="write"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the manager is not initialized.
    /// </exception>
    public byte[] Encode(
        Action<SerializationWriter> write,
        SerializationContext? context = null
    ) {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(write);
        using ConverterRegistryLease converters = m_converters.Capture();
        return Encode(write, converters, context);
    }

    /// <summary>
    /// Decodes a manually defined structured schema from deterministic binary data.
    /// </summary>
    /// <typeparam name="TResult">
    /// The result produced by the read callback.
    /// </typeparam>
    /// <param name="bytes">
    /// The encoded bytes.
    /// </param>
    /// <param name="read">
    /// The callback that reads the root object.
    /// </param>
    /// <param name="context">
    /// Optional immutable converter context.
    /// </param>
    /// <returns>
    /// The callback result after all completion callbacks succeed.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="read"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the manager is not initialized.
    /// </exception>
    public TResult Decode<TResult>(
        ReadOnlySpan<byte> bytes,
        Func<SerializationReader, TResult> read,
        SerializationContext? context = null
    ) {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(read);
        using ConverterRegistryLease converters = m_converters.Capture();
        return Decode(bytes, read, converters, context);
    }

    internal byte[] Serialize<T>(
        T value,
        ConverterRegistryLease converters,
        SerializationContext? context = null
    ) where T : class, ISerializable
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(converters);
        var operation = new SerializationOperation(CreateContext(context), converters);
        try
        {
            SerializationNode root = m_values.WriteRoot(value, typeof(T), operation);
            return m_binaryFormat.Encode(root);
        }
        finally
        {
            operation.Fail();
        }
    }

    internal T Deserialize<T>(
        ReadOnlySpan<byte> bytes,
        ConverterRegistryLease converters,
        SerializationContext? context = null
    ) where T : class, ISerializable
    {
        ArgumentNullException.ThrowIfNull(converters);
        SerializationNode root = m_binaryFormat.Decode(bytes);
        var operation = new SerializationOperation(CreateContext(context), converters);
        try
        {
            T result = (T)m_values.ReadRoot(root, typeof(T), operation);
            operation.Complete();
            return result;
        }
        catch
        {
            operation.Fail();
            throw;
        }
    }

    internal byte[] Encode(
        Action<SerializationWriter> write,
        ConverterRegistryLease converters,
        SerializationContext? context = null
    ) {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(converters);
        var operation = new SerializationOperation(CreateContext(context), converters);
        try
        {
            var writer = new SerializationWriter(operation, null, "$", typeof(object));
            write(writer);
            return m_binaryFormat.Encode(writer.Complete());
        }
        finally
        {
            operation.Fail();
        }
    }

    internal TResult Decode<TResult>(
        ReadOnlySpan<byte> bytes,
        Func<SerializationReader, TResult> read,
        ConverterRegistryLease converters,
        SerializationContext? context = null
    ) {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(converters);
        SerializationNode decoded = m_binaryFormat.Decode(bytes);
        if (decoded is not ObjectSerializationNode root)
        {
            throw new InvalidOperationException("The advanced serialization root must be an object.");
        }

        var operation = new SerializationOperation(CreateContext(context), converters);
        try
        {
            TResult result = read(new SerializationReader(operation, root, "$", typeof(object)));
            operation.Complete();
            return result;
        }
        catch
        {
            operation.Fail();
            throw;
        }
    }

    private void EnsureInitialized() => ObjectDisposedException.ThrowIf(m_disposed, this);

    private SerializationContext CreateContext(SerializationContext? context)
    {
        context ??= SerializationContext.empty;
        if (context.TryGet<TypeCatalog>(out TypeCatalog? types) && ReferenceEquals(types, m_types)
            && context.TryGet<SerializationRegistry>(out SerializationRegistry? registry) && ReferenceEquals(registry, this)
            && context.TryGet<ISerializationMetadataSource>(out ISerializationMetadataSource? metadata)
            && ReferenceEquals(metadata, m_metadata)
        ) {
            return context;
        }
        return context.With(m_types).With(this).With<ISerializationMetadataSource>(m_metadata);
    }
}
