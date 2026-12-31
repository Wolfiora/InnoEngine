using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.ScriptExecution;

public sealed partial class EditorAuthoringModules
{
    /// <inheritdoc/>
    public AuthoringElement ProjectProperties(
        AuthoringElement element,
        Type type,
        AuthoringAssetScope assets
    ) {
        SerializationRegistry serialization = host.serialization;
        using SerializationGeneration generation = serialization.CaptureGeneration();
        var references = new AuthoringReferences(assets, host.types);
        var dependencies = new AssetDependencyCollection();
        SerializationContext context = new AssetSerializationContext().Create(assets, dependencies);
        ISerializable target = (ISerializable)host.types.current.CreateInstance(type);
        Dictionary<string, SerializedProperty> members = serialization
            .GetProperties(target)
            .ToDictionary(member => member.name, StringComparer.Ordinal);
        List<SerializationPropertySnapshot> snapshots = serialization.DecodePropertySnapshots(element.properties).ToList();
        List<ScriptExecutionProperty> rows = [];
        bool writing = element.requests!.Values.Any(static value => value is not null);
        if (writing)
        {
            // Restore exactly the proposed batch, so an old value cannot invalidate a replacement.
            SerializationContext input = new AssetSerializationContext().Create(assets);
            foreach ((string name, string? json) in element.requests!)
            {
                if (json is null) continue;
                if (!members.TryGetValue(name, out SerializedProperty? member)
                    || DescribeField(type, name).readOnly || !member.canWrite || !member.canRead
                ) {
                    throw new InvalidOperationException($"Property '{name}' is unavailable or read-only.");
                }
                object? candidate = m_codec.ReadJson(json, member.propertyType, serialization, references);
                byte[] encoded = serialization.EncodeDetachedProperty(name, member.propertyType, candidate, input);
                SerializationPropertySnapshot snapshot = serialization.DecodePropertySnapshots(encoded).Single();
                int index = snapshots.FindIndex(item => item.name == name);
                if (index < 0)
                {
                    snapshots.Add(snapshot);
                }
                else
                {
                    snapshots[index] = snapshot;
                }
            }
        }
        // Only the scene owner can resolve live object identities. Keep those bytes in the outgoing snapshot.
        HashSet<string> links = serialization.GetMetadata(type).members
            .Where(member => typeof(EngineObject).IsAssignableFrom(member.type))
            .Select(member => member.name)
            .ToHashSet(StringComparer.Ordinal);
        SerializationPropertyRestoreResult restored = serialization.RestoreProperties(
            target,
            snapshots.Where(snapshot => !links.Contains(snapshot.name)).ToArray(),
            writing ? SerializationPropertyRestoreMode.Strict : SerializationPropertyRestoreMode.CollectFailures,
            context
        );
        if (writing)
        {
            if (restored.ignoredCount != 0)
            {
                throw new InvalidOperationException("The declaration has retired fields whose dependencies cannot be verified.");
            }
            // The scene owner accounts for direct asset properties, including edits in this same batch.
            // Recompute dependencies of the untouched opaque siblings from their exact saved bytes.
            Dictionary<string, Type> siblings = serialization.GetMetadata(type).members
                .Where(member => !links.Contains(member.name))
                .Where(member => !element.requests!.ContainsKey(member.name) && !typeof(AssetObject).IsAssignableFrom(member.type))
                .ToDictionary(member => member.name, member => member.type, StringComparer.Ordinal);
            foreach ((string key, object? value) in serialization.ReadDetachedProperties(element.properties, siblings, context))
            {
                _ = serialization.EncodeDetachedProperty(key, siblings[key], value, context);
            }
        }
        var visibility = new Dictionary<string, AuthoringField>(StringComparer.Ordinal);
        if (!writing && restored.success)
        {
            foreach (string key in members.Keys)
            {
                if (DescribeField(type, key).conditions.Length == 0) continue;
                try
                {
                    visibility.Add(key, DescribeField(type, key, target));
                }
                catch (Exception error) when (RetirementPendingException.Find(error) is null && error is not OutOfMemoryException)
                {
                    visibility.Add(key, DescribeField(type, key) with { tooltip = error.Message });
                }
            }
        }
        foreach ((string name, string? replacement) in element.requests!)
        {
            AuthoringField field = DescribeField(type, name);
            int index = snapshots.FindIndex(item => item.name == name);
            try
            {
                if (!members.TryGetValue(name, out SerializedProperty? member))
                {
                    throw new InvalidOperationException($"Property '{name}' does not allow runtime reads.");
                }
                if (restored.failures.FirstOrDefault(item => item.name == name) is { } failure)
                {
                    throw new InvalidOperationException(failure.message);
                }
                if (replacement is not null)
                {
                    byte[] encoded = serialization.CapturePropertyData(target, name, context);
                    snapshots[index] = serialization.DecodePropertySnapshots(encoded).Single();
                }
                string json = m_codec.CaptureJson(member.GetValue(), member.propertyType, serialization, references, out var contracts);
                contracts ??= m_codec.Describe(member.propertyType, serialization);
                rows.Add(
                    new ScriptExecutionProperty(
                        name,
                        field.label,
                        field.tooltip,
                        field.visible,
                        field.minimum,
                        field.maximum,
                        [.. field.conditions.Select(condition => condition.member)],
                        contracts.Select(WorkerSceneEdits.ToWireContract).ToImmutableArray(),
                        json,
                        string.Empty,
                        field.readOnly || !member.canWrite ? "The property is read-only." : string.Empty
                    )
                );
            }
            catch (Exception error) when (replacement is null
                                          && error is not OutOfMemoryException
                                          && RetirementPendingException.Find(error) is null)
            {
                rows.Add(
                    new ScriptExecutionProperty(
                        name,
                        field.label,
                        field.tooltip,
                        field.visible,
                        null,
                        null,
                        [],
                        [],
                        null,
                        error.Message,
                        error.Message
                    )
                );
            }
        }
        return element with
        {
            requests = null,
            projected = [.. rows],
            visibility = visibility,
            properties = writing ? serialization.EncodePropertySnapshots(snapshots) : element.properties,
            assetTypes = writing ? dependencies.dependencies.ToDictionary(item => item.persistentID, item => item.type.stableID) : null
        };
    }

    private sealed class AuthoringReferences(
        IAssetReferenceResolver assets,
        TypeCatalog types
    ) : IEditorValueReferences
    {
        /// <inheritdoc/>
        public object Read(
            Type type,
            string token
        ) {
            string[] parts = token.Split('/');
            if (!typeof(AssetObject).IsAssignableFrom(type) || parts.Length != 3 || parts[0] != "asset"
                || !Guid.TryParseExact(parts[1], "D", out Guid id) || id == Guid.Empty
                || !Guid.TryParseExact(parts[2], "D", out Guid stableType) || stableType == Guid.Empty
            ) {
                throw new ArgumentException("A persistent asset and stable type are required.", nameof(token));
            }
            return assets.Resolve(id, stableType, string.Empty, type, "$editor");
        }

        /// <inheritdoc/>
        public string Write(object value)
        {
            if (value is not AssetObject asset || asset.isMissing)
            {
                throw new InvalidOperationException("The property requires an available asset.");
            }
            string token = $"asset/{asset.identity.persistentID:D}/{types.GetTypeRef(asset.GetType()).stableID:D}";
            if (!ReferenceEquals(Read(asset.GetType(), token), asset))
            {
                throw new InvalidOperationException("The referenced asset belongs to another generation.");
            }
            return token;
        }
    }
}
