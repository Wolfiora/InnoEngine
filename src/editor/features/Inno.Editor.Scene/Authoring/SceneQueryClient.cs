using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Scene;

namespace Inno.Editor.Scene;

/// <summary>
/// Queries the presented world from an isolated Editor module. Resolve through context.modules on start.
/// Await results without blocking a callback. The next Editor frames carry the request and reply.
/// </summary>
public sealed class SceneQueryClient
{
    private readonly SceneAuthoringClient m_client;

    internal SceneQueryClient(SceneAuthoringClient client)
    {
        m_client = client;
    }

    /// <summary>
    /// Resolves the only component of the exact declared type on the single selected object.
    /// </summary>
    /// <typeparam name="T">
    /// Component declaration registered in the current authoring generation.
    /// </typeparam>
    /// <param name="cancellationToken">
    /// Cancels this wait. An admitted read still drains on its original connection.
    /// </param>
    /// <returns>
    /// An exact selection sample. Missing, ambiguous and retired targets fail the request.
    /// </returns>
    public async Task<SceneSelectionMatch> GetSelectedComponentAsync<T>(CancellationToken cancellationToken = default)
        where T : GameBehavior
    {
        cancellationToken.ThrowIfCancellationRequested();
        var call = new SceneCall(SceneCall.SELECTED_COMPONENT, [], m_client.ComponentID<T>().ToString("D"));
        SceneSelectionMatch match = await m_client
            .RequestAsync<SceneSelectionMatch>(call)
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);
        match.client = m_client;
        return match;
    }

    /// <summary>
    /// Reads named fields of a selected component. Assignments retain the selection guard through dispatch.
    /// </summary>
    /// <param name="selection">
    /// Match produced by this client for the current selection.
    /// </param>
    /// <param name="names">
    /// Unique, case-sensitive serialized property names. Request one to one thousand names.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels waiting and prevents further page requests.
    /// </param>
    /// <returns>
    /// Samples keyed by name. Inspect the read and write permissions before using each field.
    /// A missing field, retired match or changed selection fails the read.
    /// </returns>
    public async Task<IReadOnlyDictionary<string, SceneField>> ReadFieldsAsync(
        SceneSelectionMatch selection,
        IReadOnlyList<string> names,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(names);
        if (selection.client != m_client || names.Count is < 1 or > 1000)
        {
            throw new ArgumentException("Provide a current selection and between one and 1000 field names.");
        }
        var missing = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (!missing.Add(name)) throw new ArgumentException("Duplicate field name.", nameof(names));
        }
        var result = new Dictionary<string, SceneField>(StringComparer.Ordinal);
        for (int offset = 0; missing.Count != 0; offset = checked(offset + 100))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var call = new SceneCall("scene/properties", [selection.component.reference], offset: offset, selection: selection);
            SceneField[] fields = await m_client.RequestAsync<SceneField[]>(call).WaitAsync(cancellationToken).ConfigureAwait(false);
            foreach (SceneField field in fields)
            {
                if (!missing.Remove(field.name)) continue;
                field.client = m_client;
                field.selection = selection;
                result.Add(field.name, field);
            }
            if (fields.Length < call.count && missing.Count != 0)
            {
                throw new InvalidOperationException($"Unavailable component fields: {string.Join(", ", missing)}.");
            }
        }
        return result;
    }

    /// <summary>
    /// Requests a page of scenes from the Editor.
    /// </summary>
    /// <param name="offset">
    /// Number of entries to skip.
    /// </param>
    /// <param name="count">
    /// Page size from one to one thousand.
    /// </param>
    /// <returns>
    /// A detached page. A stale target or rejected query faults the task.
    /// </returns>
    public Task<IReadOnlyList<SceneNode>> GetScenesAsync(
        int offset = 0,
        int count = 100
    ) => m_client.RequestAsync<IReadOnlyList<SceneNode>>(
        new SceneCall("scene/scenes", [], offset: offset, count: count)
    );

    /// <summary>
    /// Lists the editable documents, even when another world is being presented.
    /// </summary>
    /// <param name="offset">
    /// Number of entries to skip.
    /// </param>
    /// <param name="count">
    /// Page size from one to one thousand.
    /// </param>
    /// <returns>
    /// A detached page. A stale target or rejected query faults the task.
    /// </returns>
    public Task<IReadOnlyList<SceneNode>> GetAuthoringScenesAsync(
        int offset = 0,
        int count = 100
    ) => m_client.RequestAsync<IReadOnlyList<SceneNode>>(
        new SceneCall("scene/authoring-scenes", [], offset: offset, count: count)
    );

    /// <summary>
    /// Requests a page of objects from the Editor.
    /// </summary>
    /// <param name="scene">
    /// Exact address from a current query.
    /// </param>
    /// <param name="offset">
    /// Number of entries to skip.
    /// </param>
    /// <param name="count">
    /// Page size from one to one thousand.
    /// </param>
    /// <returns>
    /// A detached page. A stale target or rejected query faults the task.
    /// </returns>
    public Task<IReadOnlyList<SceneNode>> GetObjectsAsync(
        SceneTarget scene,
        int offset = 0,
        int count = 100
    ) => m_client.RequestAsync<IReadOnlyList<SceneNode>>(
        new SceneCall("scene/objects", [scene], offset: offset, count: count)
    );

    /// <summary>
    /// Requests a page of components from the Editor.
    /// </summary>
    /// <param name="owner">
    /// Exact address from a current query.
    /// </param>
    /// <param name="offset">
    /// Number of entries to skip.
    /// </param>
    /// <param name="count">
    /// Page size from one to one thousand.
    /// </param>
    /// <returns>
    /// A detached page. A stale target or rejected query faults the task.
    /// </returns>
    public Task<IReadOnlyList<SceneNode>> GetComponentsAsync(
        SceneTarget owner,
        int offset = 0,
        int count = 100
    ) => m_client.RequestAsync<IReadOnlyList<SceneNode>>(
        new SceneCall("scene/components", [owner], offset: offset, count: count)
    );

    /// <summary>
    /// Requests a page of systems from the Editor.
    /// </summary>
    /// <param name="scene">
    /// Exact address from a current query.
    /// </param>
    /// <param name="offset">
    /// Number of entries to skip.
    /// </param>
    /// <param name="count">
    /// Page size from one to one thousand.
    /// </param>
    /// <returns>
    /// A detached page. A stale target or rejected query faults the task.
    /// </returns>
    public Task<IReadOnlyList<SceneNode>> GetSystemsAsync(
        SceneTarget scene,
        int offset = 0,
        int count = 100
    ) => m_client.RequestAsync<IReadOnlyList<SceneNode>>(
        new SceneCall("scene/systems", [scene], offset: offset, count: count)
    );

    /// <summary>
    /// Requests a page of addable component or system types from the Editor.
    /// </summary>
    /// <param name="kind">
    /// Component or System.
    /// </param>
    /// <param name="offset">
    /// Number of entries to skip.
    /// </param>
    /// <param name="count">
    /// Page size from one to one thousand.
    /// </param>
    /// <returns>
    /// A detached page. A stale target or rejected query faults the task.
    /// </returns>
    public Task<IReadOnlyList<SceneTypeSnapshot>> GetTypesAsync(
        SceneObjectKind kind,
        int offset = 0,
        int count = 100
    ) => m_client.RequestAsync<IReadOnlyList<SceneTypeSnapshot>>(
        new SceneCall("scene/types", [], m_client.Encode(kind, typeof(SceneObjectKind)), offset, count)
    );

    /// <summary>
    /// Requests a page of assets from the Editor.
    /// </summary>
    /// <param name="offset">
    /// Number of entries to skip.
    /// </param>
    /// <param name="count">
    /// Page size from one to one thousand.
    /// </param>
    /// <returns>
    /// A detached page. A stale target or rejected query faults the task.
    /// </returns>
    public Task<IReadOnlyList<SceneAssetEntry>> GetAssetsAsync(
        int offset = 0,
        int count = 100
    ) => m_client.RequestAsync<IReadOnlyList<SceneAssetEntry>>(
        new SceneCall("scene/assets", [], offset: offset, count: count)
    );

    /// <summary>
    /// Requests a page of properties from the Editor.
    /// </summary>
    /// <param name="owner">
    /// Exact address from a current query.
    /// </param>
    /// <param name="offset">
    /// Number of entries to skip.
    /// </param>
    /// <param name="count">
    /// Page size from one to one thousand.
    /// </param>
    /// <returns>
    /// A detached page. A stale target or rejected query faults the task.
    /// </returns>
    public async Task<IReadOnlyList<SceneField>> ReadPropertiesAsync(
        SceneTarget owner,
        int offset = 0,
        int count = 100
    ) {
        SceneField[] fields = await m_client.RequestAsync<SceneField[]>(
            new SceneCall("scene/properties", [owner], offset: offset, count: count)
        ).ConfigureAwait(false);
        foreach (SceneField field in fields)
        {
            field.client = m_client;
        }
        return fields;
    }
}
