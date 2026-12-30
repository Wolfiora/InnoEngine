using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;

namespace Inno.Editor.Scene;

/// <summary>
/// Owns the isolated generation's Scene clients. Each admitted Editor tick may carry one request.
/// No worker blocks waiting for a response and no work is replayed on a replacement generation.
/// </summary>
public sealed class SceneAuthoringClient : IEditorModules, IDisposable
{
    private const int MAX_REQUESTS = 64;
    private readonly Lock m_gate = new();
    private readonly Queue<Pending> m_requests = [];
    private readonly SceneQueryClient m_queries;
    private readonly SceneEditClient m_edits;
    private readonly EditorValueCodec m_codec = new();
    private readonly SerializationRegistry m_serialization;
    private readonly TypeCatalog m_types;
    private Pending? m_active;
    private Guid m_gestureID;
    private bool m_disposed;

    /// <summary>
    /// Creates the two module capabilities for one authoring worker.
    /// </summary>
    /// <param name="serialization">
    /// The worker's current metadata registry.
    /// </param>
    /// <param name="types">
    /// The current worker type catalog used to translate component declarations to stable identities.
    /// </param>
    public SceneAuthoringClient(
        SerializationRegistry serialization,
        TypeCatalog types
    ) {
        m_types = types;
        m_serialization = serialization;
        m_queries = new SceneQueryClient(this);
        m_edits = new SceneEditClient(this);
    }

    /// <inheritdoc/>
    public TModule Get<TModule>()
        where TModule : class
    {
        if (TryGet(out TModule? module)) return module;
        throw new InvalidOperationException("Unknown remote module.");
    }

    /// <inheritdoc/>
    public bool TryGet<TModule>([NotNullWhen(true)] out TModule? module)
        where TModule : class
    {
        module = null;
        if (typeof(TModule) == typeof(SceneQueryClient)) module = m_queries as TModule;
        if (typeof(TModule) == typeof(SceneEditClient)) module = m_edits as TModule;
        return module is not null;
    }

    /// <summary>
    /// Takes the next command after the previous reply has been delivered.
    /// </summary>
    /// <returns>
    /// The admitted command, or an empty frame.
    /// </returns>
    public byte[] TakeRequest()
    {
        lock (m_gate)
        {
            if (m_active is not null || !m_requests.TryDequeue(out m_active)) return [];
            return m_active.data;
        }
    }

    /// <summary>
    /// Resumes the caller of the outstanding request.
    /// </summary>
    /// <param name="reply">
    /// A reply carried by a frame of the same generation.
    /// </param>
    public void Complete(byte[] reply)
    {
        lock (m_gate)
        {
            Pending active = m_active ?? throw new InvalidOperationException("No Scene request is pending.");
            m_active = null;
            active.result.SetResult(reply);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (m_gate)
        {
            m_disposed = true;
            m_active?.result.TrySetCanceled();
            m_active = null;
            while (m_requests.TryDequeue(out Pending? pending))
            {
                pending.result.TrySetCanceled();
            }
        }
    }

    internal string Encode(
        object? value,
        Type type
    ) => m_codec.WriteJson(value, type, m_serialization);

    internal T Decode<T>(string value) => (T)m_codec.ReadJson(value, typeof(T), m_serialization)!;

    internal Guid ComponentID<T>() => m_types.GetTypeRef(typeof(T)).stableID;

    internal ScenePropertyAssignment Assign<T>(
        SceneField field,
        T value
    ) {
        if (field.client != this || !field.canWrite || field.value is null
            || field.contract != m_codec.Describe(typeof(T), null)[0].contract
        ) {
            throw new ArgumentException("The field is unavailable or the value type does not match.", nameof(field));
        }
        return new ScenePropertyAssignment
        {
            property = field.name,
            valueContract = field.contract,
            json = Encode(value, typeof(T)),
            expectedJson = field.value
        };
    }

    internal async Task<T> RequestAsync<T>(SceneCall request)
    {
        var pending = new Pending(JsonSerializer.SerializeToUtf8Bytes(request));
        lock (m_gate)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            bool finish = request.id is SceneCall.COMMIT or SceneCall.CANCEL;
            if (request.gesture != Guid.Empty && m_gestureID != Guid.Empty && request.gesture != m_gestureID)
            {
                throw new InvalidOperationException("Finish the active Scene gesture before starting another.");
            }
            // Leave one slot for rollback or commit even when a plugin saturates its query budget.
            if (m_requests.Count >= (finish ? MAX_REQUESTS : MAX_REQUESTS - 1) || pending.data.Length > 2_097_152)
            {
                throw new InvalidOperationException("Scene request capacity exceeded.");
            }
            if (request.gesture != Guid.Empty)
            {
                m_gestureID = finish ? Guid.Empty : request.gesture;
            }
            m_requests.Enqueue(pending);
        }
        byte[] response = await pending.result.Task.ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(response);
        if (document.RootElement.ValueKind == JsonValueKind.String)
        {
            throw new InvalidOperationException(document.RootElement.GetString());
        }
        return document.RootElement.Deserialize<T>() ?? throw new InvalidOperationException("Missing Scene response.");
    }

    private sealed class Pending(byte[] data)
    {
        internal byte[] data { get; } = data;
        internal TaskCompletionSource<byte[]> result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

internal sealed record SceneCall(
    string id,
    SceneTarget[] targets,
    string? argument = null,
    int offset = 0,
    int count = 100,
    Guid gesture = default,
    SceneSelectionMatch? selection = null
) {
    internal const string SELECTED_COMPONENT = "scene/selected-component";
    internal const string COMMIT = "commit";
    internal const string CANCEL = "cancel";
}
