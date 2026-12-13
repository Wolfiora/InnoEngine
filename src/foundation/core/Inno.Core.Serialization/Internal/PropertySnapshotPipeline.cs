using System;
using System.Collections.Generic;
using System.Reflection;

namespace Inno.Core.Serialization;

internal readonly struct PropertySnapshotPipeline
{
    internal BinarySerializationNode CaptureData(
        ISerializable value,
        SerializationContext context,
        ConverterRegistryLease converters,
        BinarySerializationNode? previous
    ) {
        var values = new ValuePipeline();
        var propertyFormat = new PropertySnapshotBinaryFormat();
        IReadOnlyList<SerializationMemberMetadata> members = context
            .GetRequired<ISerializationMetadataSource>()
            .GetMetadata(value.GetType()).members;
        KeyValuePair<string, SerializationNode>[]? before = previous?.properties?.members;
        List<KeyValuePair<string, SerializationNode>>? captured = before is null ? [] : null;
        int count = 0;
        var operation = new SerializationOperation(context, converters, snapshotCapture: previous is not null);
        try
        {
            for (int index = 0; index < members.Count; index++)
            {
                SerializationMemberMetadata member = members[index];
                if ((member.visibility & PropertyVisibility.Serialize) == 0)
                {
                    continue;
                }
                SerializationNode? prior = before is not null && count < before.Length
                                           && string.Equals(before[count].Key, member.name, StringComparison.Ordinal)
                                           ? before[count].Value
                                           : null;
                SerializationNode node = values.Write(
                    member.GetValue(value),
                    member.type,
                    operation,
                    prior?.capturePath ?? AppendPath(member.name),
                    allowDefaultObject: false,
                    prior
                );
                operation.RetireCaptureMember();
                if (captured is null && !ReferenceEquals(node, prior))
                {
                    captured = [.. before!];
                    captured.RemoveRange(count, captured.Count - count);
                }
                captured?.Add(new KeyValuePair<string, SerializationNode>(member.name, node));
                count++;
            }
        }
        finally
        {
            operation.Fail();
        }
        if (captured is null && before is not null && count == before.Length)
        {
            return previous!.properties!.hasConverters == (operation.converterWrites != 0)
                   ? previous
                   : new BinarySerializationNode(previous.value)
                   {
                       properties = new(before) { hasConverters = operation.converterWrites != 0 }
                   };
        }
        if (captured is null)
        {
            captured = [.. before!];
            captured.RemoveRange(count, captured.Count - count);
        }
        var state = new PropertyDataCapture([.. captured]) { hasConverters = operation.converterWrites != 0 };
        return new BinarySerializationNode(propertyFormat.Encode(state.members)) { properties = state };
    }

    internal SerializationPropertyRestoreResult Restore(
        ISerializable target,
        IReadOnlyList<SerializationPropertySnapshot> snapshots,
        SerializationPropertyRestoreMode mode,
        SerializationContext context,
        ConverterRegistryLease converters
    ) {
        var binaryFormat = new BinarySerializationFormat();
        var values = new ValuePipeline();
        IReadOnlyList<SerializationMemberMetadata> members = context
            .GetRequired<ISerializationMetadataSource>()
            .GetMetadata(target.GetType()).members;
        var membersByName = new Dictionary<string, SerializationMemberMetadata>(members.Count, StringComparer.Ordinal);
        for (int i = 0; i < members.Count; i++)
        {
            SerializationMemberMetadata member = members[i];
            if ((member.visibility & PropertyVisibility.Deserialize) != 0)
            {
                membersByName.Add(member.name, member);
            }
        }

        ValidateSnapshots(snapshots);
        List<SerializationPropertyRestoreFailure> failures = [];
        int restoredCount = 0;
        int ignoredCount = 0;
        var operation = new SerializationOperation(context, converters);
        try
        {
            for (int i = 0; i < snapshots.Count; i++)
            {
                SerializationPropertySnapshot snapshot = snapshots[i];
                if (!membersByName.TryGetValue(snapshot.name, out SerializationMemberMetadata? member))
                {
                    ignoredCount++;
                    continue;
                }

                SerializationOperation.Checkpoint checkpoint = operation.CreateCheckpoint();
                try
                {
                    SerializationNode node = binaryFormat.Decode(snapshot.dataSpan);
                    object? value = values.Read(
                        node,
                        member.type,
                        operation,
                        AppendPath(member.name),
                        allowDefaultObject: false
                    );
                    member.SetValue(target, value);
                    restoredCount++;
                }
                catch (Exception exception) when (
                    mode == SerializationPropertyRestoreMode.CollectFailures
                    && IsRecoverable(exception))
                {
                    operation.Rollback(checkpoint);
                    failures.Add(
                        new SerializationPropertyRestoreFailure(
                            member.name,
                            snapshot.propertyType,
                            member.type,
                            Unwrap(exception).Message
                        )
                    );
                }
            }

            operation.ScheduleRestoredObject(target);
            operation.Complete();
            return new SerializationPropertyRestoreResult(restoredCount, ignoredCount, failures);
        }
        catch
        {
            operation.Fail();
            throw;
        }
    }

    internal static SerializationPropertySnapshot CaptureProperty(
        ISerializable value,
        string propertyName,
        SerializationContext context,
        ConverterRegistryLease converters
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        IReadOnlyList<SerializationMemberMetadata> members = context
            .GetRequired<ISerializationMetadataSource>()
            .GetMetadata(value.GetType()).members;
        for (int index = 0; index < members.Count; index++)
        {
            SerializationMemberMetadata member = members[index];
            if ((member.visibility & PropertyVisibility.Serialize) != 0
                && string.Equals(member.name, propertyName, StringComparison.Ordinal)
            ) {
                return CaptureMember(value, member, context, converters);
            }
        }
        throw new ArgumentException(
            $"Serializable property '{propertyName}' was not found on '{value.GetType().FullName}'.",
            nameof(propertyName)
        );
    }

    internal static IReadOnlyList<SerializationPropertySnapshot> Capture(
        ISerializable value,
        SerializationContext context,
        ConverterRegistryLease converters
    ) {
        IReadOnlyList<SerializationMemberMetadata> members = context
            .GetRequired<ISerializationMetadataSource>()
            .GetMetadata(value.GetType()).members;
        var snapshots = new List<SerializationPropertySnapshot>(members.Count);
        for (int i = 0; i < members.Count; i++)
        {
            SerializationMemberMetadata member = members[i];
            if ((member.visibility & PropertyVisibility.Serialize) == 0)
            {
                continue;
            }

            snapshots.Add(CaptureMember(value, member, context, converters));
        }
        return snapshots;
    }

    private static void ValidateSnapshots(IReadOnlyList<SerializationPropertySnapshot> snapshots)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < snapshots.Count; i++)
        {
            SerializationPropertySnapshot snapshot = snapshots[i]
                ?? throw new ArgumentException("A property snapshot collection cannot contain null entries.", nameof(snapshots));
            if (!names.Add(snapshot.name))
            {
                throw new ArgumentException(
                    $"Property snapshot key '{snapshot.name}' appears more than once.",
                    nameof(snapshots)
                );
            }
        }
    }

    private static SerializationPropertySnapshot CaptureMember(
        ISerializable value,
        SerializationMemberMetadata member,
        SerializationContext context,
        ConverterRegistryLease converters
    ) {
        var values = new ValuePipeline();
        var binaryFormat = new BinarySerializationFormat();
        var operation = new SerializationOperation(context, converters);
        try
        {
            SerializationNode node = values.Write(
                member.GetValue(value),
                member.type,
                operation,
                AppendPath(member.name),
                allowDefaultObject: false
            );
            return new SerializationPropertySnapshot(member.name, member.type, binaryFormat.Encode(node));
        }
        finally
        {
            operation.Fail();
        }
    }

    private static bool IsRecoverable(Exception exception)
        => exception is not OutOfMemoryException
           and not StackOverflowException
           and not AccessViolationException
           and not OperationCanceledException;

    private static Exception Unwrap(Exception exception)
        => exception is TargetInvocationException { InnerException: not null } invocation
           ? invocation.InnerException!
           : exception;

    private static string AppendPath(string name) => "$." + name;
}
