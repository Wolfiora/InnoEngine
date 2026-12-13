using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Scene;

/// <summary>
/// Stores imported scene source that can create independent runtime scenes.
/// </summary>
[StableTypeID("56815f6e-87bb-421b-af5f-c43b9171ce84")]
public sealed class SceneAsset : AssetObject
{
    private byte[] m_pendingPayload = [];

    /// <summary>
    /// Replaces the pending source content with a fresh capture while preserving this asset identity.
    /// </summary>
    /// <param name="scene">
    /// Scene to capture.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry that owns the active scene converter generation.
    /// </param>
    /// <param name="assets">
    /// The asset database generation used to resolve references while collecting dependencies.
    /// </param>
    [ScriptingApiIgnore]
    public void CaptureFrom(
        GameScene scene,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);
        var dependencyCollection = new AssetDependencyCollection();
        SerializationContext context = new AssetSerializationContext().Create(assets, dependencyCollection);
        m_pendingPayload = serialization.Serialize(scene, context);
        sourceDependencies = dependencyCollection.dependencies.ToArray();
    }

    /// <summary>
    /// Creates an unloaded runtime scene and acquires its hard asset dependencies.
    /// </summary>
    /// <param name="serialization">
    /// The serialization registry that owns the active scene converter generation.
    /// </param>
    /// <param name="assets">
    /// The runtime asset generation used to resolve persistent references in the scene graph.
    /// </param>
    /// <returns>
    /// A newly allocated scene.
    /// </returns>
    [ScriptingApiIgnore]
    public GameScene Instantiate(
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);
        SerializationContext context = new AssetSerializationContext().Create(assets)
            .With<AssetObject>(this);
        GameScene scene = serialization.Deserialize<GameScene>(GetPayload(), context);
        if (!string.IsNullOrWhiteSpace(assetPath.localPath))
        {
            scene.name = Path.GetFileNameWithoutExtension(assetPath.localPath);
        }
        return scene;
    }

    /// <summary>
    /// Restores the authored scene with its serialized persistent identities in the current scene world.
    /// </summary>
    /// <param name="serialization">
    /// The owning serialization registry whose active generation resolves scene declarations.
    /// </param>
    /// <param name="assets">
    /// The owning asset resolver preserving canonical references and dependencies.
    /// </param>
    /// <returns>
    /// An unloaded scene owned by the caller, with fresh runtime addresses and the original persistent identities.
    /// Load or unload it through its scene owner before releasing the world.
    /// </returns>
    /// <remarks>
    /// Call on the current world's owner thread. Existing identity conflicts reject restoration; they never replace live content.
    /// Use Instantiate when creating another independent instance of the same asset, such as a game or isolated preview copy.
    /// </remarks>
    [ScriptingApiIgnore]
    public GameScene Restore(
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);
        SerializationContext context = new AssetSerializationContext().Create(assets);
        GameScene scene = serialization.Deserialize<GameScene>(GetPayload(), context);
        scene.SetSourceAsset(this);
        if (!string.IsNullOrWhiteSpace(assetPath.localPath))
        {
            scene.name = Path.GetFileNameWithoutExtension(assetPath.localPath);
        }
        return scene;
    }

    /// <summary>
    /// Captures the immutable runtime payload and dependency descriptors required by the scene asset pipeline.
    /// </summary>
    /// <returns>
    /// A detached authoring-content snapshot owned by the caller.
    /// </returns>
    [ScriptingApiIgnore]
    public EngineAssetContent CaptureContent() => new(GetPayload(), sourceDependencies);

    /// <summary>
    /// Captures a runtime scene into a new unsaved scene asset.
    /// </summary>
    /// <param name="scene">
    /// Scene to capture.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry that owns the active scene converter generation.
    /// </param>
    /// <param name="assets">
    /// The asset database generation used to resolve references while collecting dependencies.
    /// </param>
    /// <returns>
    /// A detached scene asset that an authoring asset database can save.
    /// </returns>
    [ScriptingApiIgnore]
    public static SceneAsset Capture(
        GameScene scene,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        var asset = new SceneAsset();
        asset.CaptureFrom(scene, serialization, assets);
        return asset;
    }

    /// <summary>
    /// Creates an imported scene asset from validated runtime content produced by the scene asset pipeline.
    /// </summary>
    /// <param name="payload">
    /// The complete serialized runtime scene graph.
    /// </param>
    /// <param name="dependencies">
    /// The direct persistent asset dependencies captured with the scene graph.
    /// </param>
    /// <returns>
    /// A scene asset ready for an asset import writer to commit.
    /// </returns>
    [ScriptingApiIgnore]
    public static SceneAsset CreateImported(
        ReadOnlySpan<byte> payload,
        IReadOnlyList<AssetDependency> dependencies
    ) {
        ArgumentNullException.ThrowIfNull(dependencies);
        if (payload.IsEmpty)
        {
            throw new ArgumentException("Imported scene content cannot be empty.", nameof(payload));
        }
        return new SceneAsset
        {
            m_pendingPayload = payload.ToArray(),
            sourceDependencies = dependencies.ToArray()
        };
    }

    [SerializableProperty]
    internal AssetDependency[] sourceDependencies { get; set; } = [];

    /// <summary>
    /// Rebuilds runtime-derived state after the serialized asset payload changes.
    /// </summary>
    /// <param name="previousPayload">
    /// The previous payload consumed by on runtime payload changed; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="currentPayload">
    /// The current payload consumed by on runtime payload changed; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    protected override void OnRuntimePayloadChanged(
        ReadOnlyMemory<byte> previousPayload,
        ReadOnlyMemory<byte> currentPayload
    ) => m_pendingPayload = [];

    private byte[] GetPayload()
    {
        if (m_pendingPayload.Length != 0)
        {
            return (byte[])m_pendingPayload.Clone();
        }
        if (!runtimePayload.IsEmpty)
        {
            return runtimePayload.ToArray();
        }
        throw new InvalidOperationException($"Scene asset '{assetPath}' does not contain an imported or pending scene payload.");
    }
}
