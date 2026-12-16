using System;
using Inno.Adapter;
using Inno.Assets;
using Inno.Audio;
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
    /// <param name="adapters">
    /// The host's neutral adapter catalog.
    /// </param>
    /// <param name="selection">
    /// The user's backend selections interpreted only by adapter factories.
    /// </param>
    /// <param name="inputBackend">
    /// Opens an independent connection to the input source selected for this session.
    /// </param>
    /// <param name="artifacts">
    /// The selected authoring or deployed artifact lookup.
    /// </param>
    /// <param name="audioSettings">
    /// The portable audio defaults, captured during factory activation.
    /// </param>
    /// <param name="createStorage">
    /// The host factory transferring one isolated storage service to the session.
    /// </param>
    /// <param name="audioOverride">
    /// An optional product-specific audio owner, such as Editor preview/Play isolation.
    /// </param>
    public EngineSessionComposition(
        RuntimeSession session,
        IAdapterCatalog adapters,
        AdapterSelection selection,
        InputBackend inputBackend,
        IAssetArtifactLookup artifacts,
        Func<AudioProjectSettings> audioSettings,
        Func<IApplicationStorage> createStorage,
        AudioBackend? audioOverride = null
    ) {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(adapters);
        ArgumentNullException.ThrowIfNull(inputBackend);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(audioSettings);
        ArgumentNullException.ThrowIfNull(createStorage);
        this.session = session;
        this.adapters = adapters;
        this.selection = selection;
        this.inputBackend = inputBackend;
        this.artifacts = artifacts;
        this.audioSettings = audioSettings;
        this.createStorage = createStorage;
        this.audioOverride = audioOverride;
    }

    /// <summary>
    /// Gets the isolated session selected by the product.
    /// </summary>
    public RuntimeSession session { get; }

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
    /// Gets immutable encoded content artifacts from the selected host environment.
    /// </summary>
    public IAssetArtifactLookup artifacts { get; }

    /// <summary>
    /// Gets the control-thread source of portable audio defaults.
    /// </summary>
    public Func<AudioProjectSettings> audioSettings { get; }

    /// <summary>
    /// Gets the factory transferring storage ownership to this session.
    /// </summary>
    public Func<IApplicationStorage> createStorage { get; }

    /// <summary>
    /// Gets an optional product-specific audio owner factory.
    /// </summary>
    public AudioBackend? audioOverride { get; }
}
