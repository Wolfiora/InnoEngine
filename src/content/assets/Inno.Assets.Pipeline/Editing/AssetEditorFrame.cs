using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Binds a native draft and its reference choices to one isolated editing request.
/// </summary>
public sealed class AssetEditorFrame
{
    private readonly NativeAssetSourceSerialization m_codec = new();
    private readonly AssetEditorRequest m_request;
    private readonly AuthoringAssetScope m_scope;
    private readonly AssetObject? m_asset;
    private readonly ISerializable? m_element;
    private readonly Func<Type, object>? m_readSetting;

    /// <summary>
    /// Binds the document to the worker's scoped references.
    /// </summary>
    /// <param name="request">
    /// Detached source and input from the host.
    /// </param>
    /// <param name="scope">
    /// Asset reference graph owned by the dispatch.
    /// </param>
    /// <param name="element">
    /// Worker-owned element instance to restore for an element editor.
    /// </param>
    /// <param name="readSetting">
    /// Loads the current project configuration in the worker's reference scope.
    /// </param>
    [ScriptingApiIgnore]
    public AssetEditorFrame(
        AssetEditorRequest request,
        AuthoringAssetScope scope,
        ISerializable? element = null,
        Func<Type, object>? readSetting = null
    ) {
        m_request = request;
        m_scope = scope;
        m_readSetting = readSetting;
        if (request.fields is not null)
        {
            return;
        }
        if (element is null)
        {
            m_asset = Decode<AssetObject>(request.data);
        }
        else
        {
            m_element = element;
            SerializationPropertyRestoreResult restored = scope.services.serialization.RestorePropertiesData(
                element,
                request.data,
                context: scope.services.context
            );
            if (!restored.success || restored.ignoredCount != 0)
            {
                throw new InvalidOperationException("The detached editor cannot restore the current properties without loss.");
            }
        }
        if (scope.services.types.GetTypeRef((element ?? asset).GetType()).stableID != request.typeID)
        {
            throw new InvalidOperationException("The draft does not match its editor.");
        }
    }

    /// <summary>
    /// Gets the detached source value.
    /// </summary>
    public AssetObject asset => m_asset ?? throw new InvalidOperationException("This editor is displaying an element.");

    /// <summary>
    /// Gets the current project setting path, or an empty string for an Inspector.
    /// </summary>
    public string section => m_request.section ?? string.Empty;

    /// <summary>
    /// Gets the persistent document target.
    /// </summary>
    public Guid assetID => m_request.assetID;

    /// <summary>
    /// Gets the document revision against which the interaction was submitted.
    /// </summary>
    public Guid revision => m_request.revision;

    /// <summary>
    /// Gets the control event and the dimensions of the visible surface.
    /// </summary>
    public AssetEditorInput input => m_request.input;

    /// <summary>
    /// Gets whether the source is read-only.
    /// </summary>
    public bool readOnly => m_request.readOnly;

    /// <summary>
    /// Checks whether the current scene object has a matching component declaration.
    /// </summary>
    /// <typeparam name="T">
    /// Concrete component type.
    /// </typeparam>
    /// <returns>
    /// Whether the owner has the requested type.
    /// </returns>
    public bool HasComponent<T>() => m_request.siblings?.Contains(m_scope.services.GetStableTypeID<T>()) == true;

    /// <summary>
    /// Reads project configuration for the current element inspector.
    /// </summary>
    /// <typeparam name="T">
    /// Concrete project setting type.
    /// </typeparam>
    /// <returns>
    /// A detached setting valid for this operation.
    /// </returns>
    public T GetSetting<T>()
        where T : class => m_readSetting?.Invoke(typeof(T)) as T
                           ?? throw new InvalidOperationException("No setting provider is available for this editor.");

    /// <summary>
    /// Places a standard scene property row in a custom component or system layout.
    /// The scene owner supplies the current value, validates edits and records history.
    /// </summary>
    /// <param name="name">
    /// Serialized name on the current detached element. Use nameof for ordinary property names.
    /// </param>
    /// <returns>
    /// A host-rendered property item for this element editor page.
    /// </returns>
    public AssetEditorItem Property(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (m_element is null || m_request.section is not { Length: 0 })
        {
            throw new InvalidOperationException("Only a scene element can bind a property row.");
        }
        return new AssetEditorItem("property/" + name, "property", name, enabled: !readOnly);
    }

    /// <summary>
    /// Captures a replacement for the current detached element.
    /// </summary>
    /// <param name="element">
    /// The instance supplied to the element editor.
    /// </param>
    /// <returns>
    /// Serialized properties for the host's existing edit transaction.
    /// </returns>
    public byte[] EncodeElement(object element)
    {
        if (m_element is null || !ReferenceEquals(element, m_element))
        {
            throw new InvalidOperationException("An editor can only replace its own element.");
        }
        return m_scope.services.serialization.CapturePropertiesData(m_element, m_scope.services.context);
    }

    /// <summary>
    /// Captures a candidate with persistent dependencies.
    /// </summary>
    /// <param name="value">
    /// Detached editable value.
    /// </param>
    /// <returns>
    /// Native source bytes.
    /// </returns>
    public byte[] Encode(AssetObject value) => m_codec.Export(value, m_scope.services);

    /// <summary>
    /// Restores a detached value against the current reference graph.
    /// </summary>
    /// <typeparam name="TAsset">
    /// Expected source contract.
    /// </typeparam>
    /// <param name="data">
    /// Native source bytes.
    /// </param>
    /// <returns>
    /// Restored value.
    /// </returns>
    public TAsset Decode<TAsset>(byte[] data)
        where TAsset : AssetObject => m_codec.Import<TAsset>(data, m_scope.services, out _);

    /// <summary>
    /// Lists mounted candidates of a concrete asset type.
    /// </summary>
    /// <typeparam name="TAsset">
    /// Declared picker type.
    /// </typeparam>
    /// <returns>
    /// Paths with durable asset identities.
    /// </returns>
    public IReadOnlyList<AssetEditorChoice> Choices<TAsset>()
        where TAsset : AssetObject
    {
        Guid typeID = m_scope.services.GetStableTypeID<TAsset>();
        return m_request.choices.Where(item => item.typeID == typeID).ToArray();
    }

    /// <summary>
    /// Resolves a referenced asset from the current request.
    /// </summary>
    /// <typeparam name="TAsset">
    /// Requested contract.
    /// </typeparam>
    /// <param name="id">
    /// Persistent selection.
    /// </param>
    /// <returns>
    /// The requested asset or null for an empty selection.
    /// </returns>
    public TAsset? Find<TAsset>(Guid id)
        where TAsset : AssetObject => id == Guid.Empty ? null : m_scope.Find<TAsset>(id);

    internal IReadOnlyList<SerializedProperty> GetDraftProperties()
        => m_scope.services.serialization.GetProperties(m_element ?? asset);
}
