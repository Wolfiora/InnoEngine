using System;
using Inno.Adapter;
using Inno.Animation.Runtime;
using Inno.Assets;
using Inno.Audio.Runtime;
using Inno.Input.Runtime;
using Inno.Runtime;
using Inno.Storage;

namespace Inno.Engine.Default;

/// <summary>
/// Supplies product resources and adapter selections for the default session services.
/// </summary>
public sealed class EngineSessionComposition
{
    /// <summary>
    /// Captures the resources borrowed when composing a session.
    /// </summary>
    /// <param name="session">
    /// The session receiving the modules and services.
    /// </param>
    /// <param name="animation">
    /// Animation settings and property bindings for this session.
    /// </param>
    /// <param name="adapters">
    /// The host's neutral adapter catalog.
    /// </param>
    /// <param name="selection">
    /// The user's backend selections interpreted only by adapter factories.
    /// </param>
    /// <param name="inputBackend">
    /// Opens an independent connection to the input source selected for this session.
    /// </param>
    /// <param name="audioBackend">
    /// Device acquisition and playback settings selected for this session.
    /// </param>
    /// <param name="artifacts">
    /// The selected authoring or deployed artifact lookup.
    /// </param>
    /// <param name="createStorage">
    /// The host factory transferring one isolated storage service to the session.
    /// </param>
    public EngineSessionComposition(
        RuntimeSession session,
        AnimationRuntimeOptions animation,
        IAdapterCatalog adapters,
        AdapterSelection selection,
        InputBackend inputBackend,
        AudioBackend audioBackend,
        IAssetArtifactLookup artifacts,
        Func<IApplicationStorage> createStorage
    ) {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(animation);
        ArgumentNullException.ThrowIfNull(adapters);
        ArgumentNullException.ThrowIfNull(inputBackend);
        ArgumentNullException.ThrowIfNull(audioBackend);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(createStorage);
        this.session = session;
        this.animation = animation;
        this.adapters = adapters;
        this.selection = selection;
        this.inputBackend = inputBackend;
        this.audioBackend = audioBackend;
        this.artifacts = artifacts;
        this.createStorage = createStorage;
    }

    /// <summary>
    /// Gets the isolated session selected by the product.
    /// </summary>
    public RuntimeSession session { get; }

    /// <summary>
    /// Gets the session animation configuration.
    /// </summary>
    public AnimationRuntimeOptions animation { get; }

    /// <summary>
    /// Gets the backend-neutral adapter factory catalog.
    /// </summary>
    public IAdapterCatalog adapters { get; }

    /// <summary>
    /// Gets portable backend selection values.
    /// </summary>
    public AdapterSelection selection { get; }

    /// <summary>
    /// Gets the input configuration for this session.
    /// </summary>
    public InputBackend inputBackend { get; }

    /// <summary>
    /// Gets the audio configuration for this session.
    /// </summary>
    public AudioBackend audioBackend { get; }

    /// <summary>
    /// Gets immutable encoded content artifacts from the selected host environment.
    /// </summary>
    public IAssetArtifactLookup artifacts { get; }

    /// <summary>
    /// Gets the factory transferring storage ownership to this session.
    /// </summary>
    public Func<IApplicationStorage> createStorage { get; }
}
