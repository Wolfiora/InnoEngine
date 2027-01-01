using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

public sealed partial class AssetSourceStore
{
    private readonly Dictionary<AssetDeploymentScope, AssetEditorChoice[]> m_choices = [];
    private long m_choiceRevision = -1;

    /// <summary>
    /// Rejects a change of the concrete source type from an isolated document editor.
    /// </summary>
    /// <param name="before">
    /// Current asset.
    /// </param>
    /// <param name="after">
    /// Candidate returned by the worker.
    /// </param>
    public void ValidateEditorAssignment(
        AssetObject before,
        AssetObject after
    ) {
        if (before is not AuthoringImportTable.DetachedAsset current
            || after is not AuthoringImportTable.DetachedAsset candidate || current.typeID != candidate.typeID
        ) {
            throw new InvalidOperationException("An editor cannot replace the document type.");
        }
    }

    /// <summary>
    /// Gets whether a source belongs to a native editor in the active generation.
    /// </summary>
    /// <param name="path">
    /// Mounted source path.
    /// </param>
    /// <returns>
    /// True when a worker declares an editor for the native type.
    /// </returns>
    public bool HasEditor(AssetPath path)
    {
        if (!m_assets.TryGetInfo(path, out AssetInfo? info) || info is null)
        {
            return false;
        }
        return m_assets.dataTypes.Any(item => item.hasEditor && item.id == info.stableAssetTypeID);
    }

    /// <summary>
    /// Sends the draft and its declared reference closure to the generation that owns the editor.
    /// </summary>
    /// <param name="id">
    /// Persistent asset identity.
    /// </param>
    /// <param name="revision">
    /// Draft revision for optimistic concurrency.
    /// </param>
    /// <param name="data">
    /// Current unsaved native bytes.
    /// </param>
    /// <param name="readOnly">
    /// Whether the source is mounted read-only.
    /// </param>
    /// <param name="input">
    /// One control interaction.
    /// </param>
    /// <param name="cancellationToken">
    /// Stops the request if its view is retired.
    /// </param>
    /// <returns>
    /// Visible controls and a proposed edit.
    /// </returns>
    public async Task<AssetEditorPage> EditAsync(
        Guid id,
        Guid revision,
        byte[] data,
        bool readOnly,
        AssetEditorInput input,
        CancellationToken cancellationToken
    ) {
        if (m_assets.authoringSource is not IAssetEditorSource source
            || !m_assets.TryGetInfo(id, out AssetInfo? info) || info is null
            || Decode<AssetObject>(data) is not AuthoringImportTable.DetachedAsset target
        ) {
            throw new InvalidOperationException("The asset editor is no longer available.");
        }
        AssetDeploymentScope scope = new AssetScopeRules().ReadReferenceScope(info.assetPath);
        var request = new AssetEditorRequest(id, target.typeID, revision, data, readOnly, GetEditorChoices(scope), [], input);
        AssetEditorPage response = await DispatchAsync(
            source,
            request,
            target.dependencies.Select(item => item.persistentID),
            cancellationToken
        );
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(source, m_assets.authoringSource))
        {
            throw new InvalidOperationException("The asset editor retired during the request.");
        }
        return response;
    }

    /// <summary>
    /// Presents a detached scene element or project setting in its declaring worker.
    /// </summary>
    /// <param name="id">
    /// Persistent target identity.
    /// </param>
    /// <param name="typeID">
    /// Stable type of the detached element.
    /// </param>
    /// <param name="revision">
    /// Revision captured by the document owner.
    /// </param>
    /// <param name="data">
    /// Serialized properties of the current draft.
    /// </param>
    /// <param name="readOnly">
    /// Whether the target permits changes.
    /// </param>
    /// <param name="input">
    /// One control interaction.
    /// </param>
    /// <param name="section">
    /// Settings path or an empty string for a scene inspector.
    /// </param>
    /// <param name="siblings">
    /// Optional component type identities for the current scene object.
    /// </param>
    /// <param name="cancellationToken">
    /// Signals retirement of this view.
    /// </param>
    /// <returns>
    /// The editor response against the supplied draft.
    /// </returns>
    public async Task<AssetEditorPage> EditElementAsync(
        Guid id,
        Guid typeID,
        Guid revision,
        byte[] data,
        bool readOnly,
        AssetEditorInput input,
        string section = "",
        Guid[]? siblings = null,
        CancellationToken cancellationToken = default
    ) {
        if (m_assets.authoringSource is not IAssetEditorSource source)
        {
            throw new InvalidOperationException("The element editor is no longer available.");
        }
        var request = new AssetEditorRequest(
            id,
            typeID,
            revision,
            data,
            readOnly,
            GetEditorChoices(AssetDeploymentScope.Runtime),
            [],
            input,
            section,
            siblings: siblings
        );
        AssetEditorPage page = await DispatchAsync(source, request, [], cancellationToken);
        if (page.requiredReferences.Length != 0)
        {
            // Only the worker knows the element's nested property types. Dispatch the actual interaction
            // once, after the host supplies the reference graph discovered while restoring that snapshot.
            cancellationToken.ThrowIfCancellationRequested();
            page = await DispatchAsync(source, request with { resolved = true }, page.requiredReferences, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(source, m_assets.authoringSource))
        {
            throw new InvalidOperationException("The element editor retired during the request.");
        }
        return page;
    }

    /// <summary>
    /// Dispatches detached field input without resolving or restoring a serialized element.
    /// </summary>
    /// <param name="id">
    /// Inspected element identity.
    /// </param>
    /// <param name="typeID">
    /// Registered concrete type.
    /// </param>
    /// <param name="revision">
    /// Owner revision supplied by the caller.
    /// </param>
    /// <param name="fields">
    /// Detached field values and permissions.
    /// </param>
    /// <param name="mode">
    /// Scene mode captured with the fields.
    /// </param>
    /// <param name="input">
    /// Current control input.
    /// </param>
    /// <param name="property">
    /// Exact registered drawer name, or empty for an element inspector.
    /// </param>
    /// <param name="cancellationToken">
    /// Retires a pending presentation.
    /// </param>
    /// <returns>
    /// The neutral presentation and proposed field changes.
    /// </returns>
    public async Task<AssetEditorPage> EditPropertiesAsync(
        Guid id,
        Guid typeID,
        Guid revision,
        ElementEditorProperty[] fields,
        ElementEditorMode mode,
        AssetEditorInput input,
        string property,
        CancellationToken cancellationToken
    ) {
        if (m_assets.authoringSource is not IAssetEditorSource source)
        {
            throw new InvalidOperationException("The property editor is no longer available.");
        }
        AssetEditorChoice[] choices = property.Length == 0 ? [] : GetEditorChoices(AssetDeploymentScope.Runtime);
        var request = new AssetEditorRequest(id, typeID, revision, [], false, choices, [], input, property)
        {
            fields = fields,
            elementMode = mode
        };
        AssetEditorPage page = property.Length == 0
                               ? await source.EditAsync(request, cancellationToken)
                               : await DispatchAsync(source, request, [], cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(source, m_assets.authoringSource))
        {
            throw new InvalidOperationException("The property editor retired during the request.");
        }
        return page;
    }

    /// <summary>
    /// Discovers direct asset references using the worker's element schema without invoking the element editor.
    /// </summary>
    /// <param name="typeID">
    /// Stable component or system type identity.
    /// </param>
    /// <param name="data">
    /// Serialized properties of the current scene element.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels discovery when the selection changes.
    /// </param>
    /// <returns>
    /// Distinct direct reference identities, including unresolved assets.
    /// </returns>
    public async Task<Guid[]> GetElementAssetsAsync(
        Guid typeID,
        byte[] data,
        CancellationToken cancellationToken
    ) {
        if (m_assets.authoringSource is not IAssetEditorSource source)
        {
            throw new InvalidOperationException("The element editor is no longer available.");
        }
        var request = new AssetEditorRequest(
            Guid.Empty,
            typeID,
            Guid.Empty,
            data,
            true,
            [],
            [],
            new AssetEditorInput(),
            section: string.Empty,
            referencesOnly: true
        );
        AssetEditorPage page = await source.EditAsync(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(source, m_assets.authoringSource))
        {
            throw new InvalidOperationException("The element editor retired during discovery.");
        }
        return page.requiredReferences;
    }

    private AssetEditorChoice[] GetEditorChoices(AssetDeploymentScope scope)
    {
        if (m_choiceRevision != m_assets.revision)
        {
            m_choices.Clear();
            m_choiceRevision = m_assets.revision;
        }
        if (m_choices.TryGetValue(scope, out AssetEditorChoice[]? cached))
        {
            return cached;
        }
        ScopedAssetLookup lookup = m_assets.ForScope(scope);
        List<AssetEditorChoice> choices = [];
        foreach (AssetFileEntry entry in m_assets.GetFileSystemEntries(false))
        {
            if (m_assets.TryGetInfo(entry.assetPath, out AssetInfo? info)
                && info is { status: AssetImportStatus.Imported } && lookup.CanAccess(entry.assetPath)
            ) {
                choices.Add(new AssetEditorChoice(info.persistentID, info.stableAssetTypeID, entry.assetPath.ToString()));
            }
        }
        return m_choices[scope] = choices.ToArray();
    }

    private Task<AssetEditorPage> DispatchAsync(
        IAssetEditorSource source,
        AssetEditorRequest request,
        IEnumerable<Guid> dependencies,
        CancellationToken cancellationToken
    ) {
        var pending = new Queue<Guid>(dependencies);
        if (request.input.reference != Guid.Empty)
        {
            if (!request.choices.Any(item => item.id == request.input.reference))
            {
                throw new InvalidOperationException("The selected reference is missing or not visible in this document.");
            }
            pending.Enqueue(request.input.reference);
        }
        List<AuthoringDependency> references = [];
        HashSet<Guid> visited = [request.assetID];
        while (pending.TryDequeue(out Guid key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(key) || !m_assets.TryGetInfo(key, out AssetInfo? info) || info is null)
            {
                continue;
            }
            AssetObject asset = m_assets.Load<AssetObject>(key);
            // Loaded script assets retain only property bytes. The pipeline tracks their runtime references.
            AssetPropertySnapshot state = asset is AuthoringImportTable.DetachedAsset detached
                                          ? new AssetPropertySnapshot(detached.typeID, detached.state, m_assets.GetDependencies(asset))
                                          : m_serialization.CaptureProperties(asset);
            references.Add(new AuthoringDependency(key, state.stableTypeID, info.assetPath.ToString(), state.data.ToArray()));
            foreach (AssetDependency dependency in state.dependencies)
            {
                pending.Enqueue(dependency.persistentID);
            }
        }
        return source.EditAsync(request with { dependencies = references.ToArray() }, cancellationToken);
    }
}
