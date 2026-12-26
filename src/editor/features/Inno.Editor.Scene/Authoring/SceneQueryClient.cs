using System.Collections.Generic;
using System.Threading.Tasks;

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
