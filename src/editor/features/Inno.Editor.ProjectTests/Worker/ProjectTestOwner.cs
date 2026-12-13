using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.ProjectTests;

// Only this owner-thread adapter can resolve Edit identities or advance a borrowed preview.
internal sealed class ProjectTestOwner(
    Guid generation,
    EditorTestModule module,
    IEditorInteractionHost interactions,
    TypeCatalog types,
    SerializationRegistry serialization,
    ScopedAssetLookup fixtures,
    IEditorPlayTestWorld? world,
    CancellationToken cancellationToken
) {
    private readonly AssetSerializationContext m_serializationContext = new();
    private readonly Dictionary<Guid, EditorObjectReference> m_targets = [];
    private bool m_started;

    internal void CaptureTargets(IReadOnlyList<GameScene> scenes)
    {
        foreach (GameScene scene in scenes)
        {
            m_targets.Add(scene.identity.persistentID, EditorObjectReference.Capture(scene));
            foreach (GameObject obj in scene.GetObjects())
            {
                m_targets.Add(obj.identity.persistentID, EditorObjectReference.Capture(obj));
            }
        }
    }

    internal ProjectTestReply Apply(ProjectTestOperation operation)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (generation != module.generation)
        {
            throw new InvalidOperationException("The project test generation retired.");
        }
        try
        {
            if (operation.assetID is Guid assetID && operation.artifactOutput is { } output)
            {
                return ReadArtifact(assetID, output, operation.includeBytes);
            }
            if (operation.assetID is not null || operation.assetPath is not null)
            {
                return ReadAsset(operation);
            }
            if (world is not null)
            {
                if (operation.input is { } input)
                {
                    world.Input(input);
                    return new ProjectTestReply(generation, outputGeneration: world.outputGeneration);
                }
                if (operation.frames is < 1 or > EditorFrameStep.MAX_FRAMES || m_started == (operation.setup is not null))
                {
                    throw new InvalidOperationException("Invalid preview frame request.");
                }
                SerializationContext context = m_serializationContext.Create((IAssetReferenceResolver)fixtures);
                if (operation.setup is { } setup)
                {
                    serialization.Restore(world.scene, setup, context);
                }
                world.Step(operation.frames);
                m_started = true;
                return new ProjectTestReply(
                    generation,
                    scene: serialization.Serialize(world.scene, context),
                    outputGeneration: world.outputGeneration
                );
            }
            if (operation.query is { } query)
            {
                var request = new EditorQueryRequest(query.id, Targets(query), query.argumentJson, query.offset, query.count);
                EditorQueryResult result = interactions.CaptureQuery(request);
                if (!result.succeeded)
                {
                    throw new InvalidOperationException(result.message);
                }
                return new ProjectTestReply(generation, json: JsonSerializer.Serialize(result.value, result.valueType!));
            }
            Execute(operation.actions ?? []);
            return new ProjectTestReply(generation);
        }
        catch (Exception failure) when (failure is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            return new ProjectTestReply(generation, failure: failure.Message);
        }
    }

    private ProjectTestReply ReadArtifact(
        Guid assetID,
        string output,
        bool includeBytes
    ) {
        IAssetArtifactLookup lookup = fixtures;
        using ArtifactLease? lease = includeBytes ? lookup.AcquireArtifact(assetID, output) : null;
        AssetArtifactInfo? info = lease?.info;
        if (info is null && !lookup.TryGetArtifact(assetID, output, out info))
        {
            return new ProjectTestReply(generation);
        }
        // Reserve room for base64 expansion and the envelope within the 64 MiB role message.
        if (lease is not null && lease.info.length > 47 * 1024 * 1024)
        {
            throw new InvalidOperationException("The fixture artifact exceeds the project test channel budget.");
        }
        var artifact = new ProjectTestArtifact(info!.key.value, info.outputName, info.contentHash, info.length, lease?.ReadAllBytes());
        return new ProjectTestReply(generation, artifact: artifact);
    }

    private ProjectTestReply ReadAsset(ProjectTestOperation operation)
    {
        IAssetLookup lookup = fixtures;
        AssetObject? asset;
        if (operation.assetID is Guid id)
        {
            lookup.TryLoad(id, out asset);
        }
        else
        {
            lookup.TryLoad(AssetPath.Parse(operation.assetPath!), out asset);
        }
        if (asset is null)
        {
            return new ProjectTestReply(generation);
        }
        var data = new ProjectTestAsset(
            asset.identity.persistentID,
            types.current.GetTypeRef(asset.GetType()).stableID,
            asset.assetPath.ToString(),
            serialization.CapturePropertiesData(asset, m_serializationContext.Create((IAssetReferenceResolver)fixtures)),
            asset.runtimePayload.ToArray(),
            asset.contentVersion
        );
        return new ProjectTestReply(generation, asset: data);
    }

    private EditorObjectReference[] Targets(EditorTestCommand command)
        => command.target == Guid.Empty ? [] : [m_targets[command.target]];

    private void Execute(EditorTestCommand[] actions)
    {
        if (actions.Length is < 1 or > 1000)
        {
            throw new InvalidOperationException("A test batch requires one through one thousand actions.");
        }
        bool batch = actions.Length > 1;
        EditorActionRequest[] requests = actions.Select(action => CreateRequest(action, batch)).ToArray();
        using EditorHistoryTransaction? transaction = batch ? interactions.history.BeginTransaction("Project test") : null;
        foreach (EditorActionRequest request in requests)
        {
            RequireSuccess(interactions.Execute(request, cancellationToken));
        }
        transaction?.Commit();
    }

    private EditorActionRequest CreateRequest(
        EditorTestCommand command,
        bool batch
    ) {
        if (string.Equals(command.id, "test/run", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Project tests cannot recursively invoke test/run.");
        }
        EditorActionDescriptor descriptor = interactions.Describe(command.id)
            .Single(item => item.area.Length == 0 || item.area == command.area);
        if (batch && !descriptor.transactional)
        {
            throw new InvalidOperationException($"Action '{command.id}' cannot participate in a transactional edit.");
        }
        EditorObjectReference[] targets = Targets(command);
        return command.argumentJson is { } json
               ? new EditorActionRequest(command.id, descriptor.argumentContract, json, targets, command.area, descriptor.generation)
               : new EditorActionRequest(command.id, targets, command.area, descriptor.generation);
    }

    private void RequireSuccess(EditorActionResult result)
    {
        if (!result.succeeded)
        {
            throw new InvalidOperationException(result.message);
        }
    }
}
