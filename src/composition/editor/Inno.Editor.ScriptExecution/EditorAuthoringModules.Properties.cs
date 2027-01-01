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
        AuthoringPropertyRequest[] requests = element.requests!;
        bool writing = requests.Any(item => item.json is not null || item.snapshot is not null);
        // Only the scene owner can resolve live object identities. Keep those bytes in the outgoing snapshot.
        HashSet<string> links = serialization.GetMetadata(type).members
            .Where(member => typeof(EngineObject).IsAssignableFrom(member.type))
            .Select(member => member.name)
            .ToHashSet(StringComparer.Ordinal);
        SerializationPropertyRestoreResult restored = serialization.RestoreProperties(
            target,
            snapshots.Where(snapshot => !links.Contains(snapshot.name)).ToArray(),
            SerializationPropertyRestoreMode.CollectFailures,
            context
        );
        if (writing)
        {
            // A failed old value is safe to replace before any other setter can observe it.
            foreach (SerializationPropertyRestoreFailure failure in restored.failures)
            {
                if (failure.name != requests[0].name)
                {
                    throw new InvalidOperationException(failure.message);
                }
            }
            SerializationContext input = new AssetSerializationContext().Create(assets);
            foreach ((string name, string? json, byte[]? snapshot) in requests)
            {
                if (snapshot is not null)
                {
                    SerializationPropertySnapshot field = serialization.DecodePropertySnapshots(snapshot).Single();
                    if (field.name != name) throw new InvalidOperationException("Mismatched property snapshot.");
                    if (!links.Contains(name))
                    {
                        // Scene-encoded fields use persistence permissions even when runtime access is disabled.
                        const PropertyVisibility REQUIRED = PropertyVisibility.Serialize | PropertyVisibility.Deserialize;
                        SerializationMemberMetadata scalar = serialization.GetMetadata(type).members.Single(item => item.name == name);
                        if ((scalar.visibility & REQUIRED) != REQUIRED || DescribeField(type, name).readOnly)
                        {
                            throw new InvalidOperationException($"Property '{name}' is unavailable or read-only.");
                        }
                        var declaration = new Dictionary<string, Type> { [name] = scalar.type };
                        object? value = serialization.ReadDetachedProperties(snapshot, declaration, input)[name];
                        scalar.SetValue(target, value);
                    }
                    Replace(field);
                    continue;
                }
                if (json is null || !members.TryGetValue(name, out SerializedProperty? member)
                    || DescribeField(type, name).readOnly || !member.canWrite || !member.canRead
                ) {
                    throw new InvalidOperationException($"Property '{name}' is unavailable or read-only.");
                }
                member.SetValue(m_codec.ReadJson(json, member.propertyType, serialization, references));
                Replace(serialization.DecodePropertySnapshots(serialization.CapturePropertyData(target, name, input)).Single());
            }

            // A batch must also survive a fresh load in the persisted member order.
            ISerializable check = (ISerializable)host.types.current.CreateInstance(type);
            serialization.RestoreProperties(check, snapshots.Where(item => !links.Contains(item.name)).ToArray(), context: input);
            byte[] state = serialization.EncodePropertySnapshots(snapshots);
            Dictionary<string, Type> opaque = serialization.GetMetadata(type).members
                .Where(member => !links.Contains(member.name) && !typeof(AssetObject).IsAssignableFrom(member.type))
                .ToDictionary(member => member.name, member => member.type, StringComparer.Ordinal);
            foreach ((string key, object? value) in serialization.ReadDetachedProperties(state, opaque, context))
            {
                _ = serialization.EncodeDetachedProperty(key, opaque[key], value, context);
            }
            return element with
            {
                requests = null,
                properties = state,
                assetTypes = dependencies.dependencies.ToDictionary(item => item.persistentID, item => item.type.stableID)
            };

            void Replace(SerializationPropertySnapshot field)
            {
                int index = snapshots.FindIndex(item => item.name == field.name);
                if (index < 0)
                {
                    snapshots.Add(field);
                }
                else
                {
                    snapshots[index] = field;
                }
            }
        }
        var visibility = new Dictionary<string, AuthoringField>(StringComparer.Ordinal);
        if (restored.success)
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
        foreach (AuthoringPropertyRequest request in requests)
        {
            string name = request.name;
            AuthoringField field = DescribeField(type, name);
            try
            {
                if (links.Contains(name))
                {
                    throw new InvalidOperationException("Scene references require the owning world to resolve the target.");
                }
                if (!members.TryGetValue(name, out SerializedProperty? member))
                {
                    throw new InvalidOperationException($"Property '{name}' does not allow runtime reads.");
                }
                if (restored.failures.FirstOrDefault(item => item.name == name) is { } failure)
                {
                    throw new InvalidOperationException(failure.message);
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
            catch (Exception error) when (error is not OutOfMemoryException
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
            visibility = visibility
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
