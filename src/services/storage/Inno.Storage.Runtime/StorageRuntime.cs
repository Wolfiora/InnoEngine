using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Storage.Runtime;

/// <summary>
/// Binds one application storage sandbox throughout every runtime frame.
/// </summary>
[RuntimeModule("inno.runtime.storage", order = -900, backend = typeof(IApplicationStorage))]
public sealed class StorageRuntime : RuntimeModule, IApplicationStorage
{
    private readonly StorageExecutionContext m_storageExecutionContext = new();

    private IApplicationStorage m_storage = null!;
    private LifetimeScope m_operations = null!;
    private int m_maxWriteBytes;

    /// <summary>
    /// Gets the storage service owned by this runtime feature.
    /// </summary>
    public IApplicationStorage storage => this;

    /// <summary>
    /// Gets asynchronous operations retained until completion or retirement reporting.
    /// </summary>
    public int pendingOperations => m_operations.trackedWorkCount;

    /// <summary>
    /// Gets operations rejected by finite asynchronous admission capacity.
    /// </summary>
    public long rejectedOperations => m_operations.rejectedWorkCount;

    /// <summary>
    /// Determines whether a value exists.
    /// </summary>
    /// <param name="key">
    /// The sandbox-relative storage key.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation requested by the caller.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the value exists.
    /// </returns>
    public ValueTask<bool> ExistsAsync(
        StorageKey key,
        CancellationToken cancellationToken = default
    ) => new(m_operations.RunAsync(token => m_storage.ExistsAsync(key, token), cancellationToken));

    /// <summary>
    /// Reads a complete immutable value.
    /// </summary>
    /// <param name="key">
    /// The sandbox-relative storage key.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation requested by the caller.
    /// </param>
    /// <returns>
    /// The stored bytes, or <see langword="null"/> when the key does not exist.
    /// </returns>
    public ValueTask<byte[]?> ReadAsync(
        StorageKey key,
        CancellationToken cancellationToken = default
    ) => new(m_operations.RunAsync(token => m_storage.ReadAsync(key, token), cancellationToken));

    /// <summary>
    /// Atomically replaces a complete value.
    /// </summary>
    /// <param name="key">
    /// The sandbox-relative storage key.
    /// </param>
    /// <param name="value">
    /// The complete value to commit.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation requested by the caller.
    /// </param>
    /// <returns>
    /// A task that completes after the value is durably replaced.
    /// </returns>
    public ValueTask WriteAsync(
        StorageKey key,
        ReadOnlyMemory<byte> value,
        CancellationToken cancellationToken = default
    ) => new(
        m_operations.RunAsync(async token =>
        {
            if (value.Length > m_maxWriteBytes)
            {
                throw new ArgumentException("The storage value exceeds its write byte budget.", nameof(value));
            }
            byte[] snapshot = value.ToArray();
            await m_storage.WriteAsync(key, snapshot, token).ConfigureAwait(false);
            return true;
        }, cancellationToken)
    );

    /// <summary>
    /// Deletes one value without failing when it is already absent.
    /// </summary>
    /// <param name="key">
    /// The sandbox-relative storage key.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation requested by the caller.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when an existing value was deleted.
    /// </returns>
    public ValueTask<bool> DeleteAsync(
        StorageKey key,
        CancellationToken cancellationToken = default
    ) => new(m_operations.RunAsync(token => m_storage.DeleteAsync(key, token), cancellationToken));

    /// <summary>
    /// Lists immutable keys below an optional logical prefix.
    /// </summary>
    /// <param name="prefix">
    /// An optional normalized directory prefix.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation requested by the caller.
    /// </param>
    /// <returns>
    /// Keys in deterministic ordinal order.
    /// </returns>
    public ValueTask<IReadOnlyList<StorageKey>> ListAsync(
        StorageKey? prefix = null,
        CancellationToken cancellationToken = default
    ) => new(m_operations.RunAsync(token => m_storage.ListAsync(prefix, token), cancellationToken));

    /// <param name="context">
    /// The active module owner.
    /// </param>
    /// <inheritdoc/>
    protected override void OnStart(RuntimeContext context)
    {
        IApplicationStorage storage = context.backends.Get<IApplicationStorage>();
        context.backends.TryGet(out StorageRuntimeOptions? options);
        int maxPendingOperations = options?.maxPendingOperations ?? 128;
        int maxWriteBytes = options?.maxWriteBytes ?? 64 * 1024 * 1024;
        ArgumentNullException.ThrowIfNull(storage);
        m_storage = storage;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxWriteBytes);
        m_maxWriteBytes = maxWriteBytes;
        m_operations = lifetime.Own(new LifetimeScope(maxPendingOperations));
        if (storage is IDisposable disposable)
        {
            m_operations.Own(disposable);
        }
    }

    /// <summary>
    /// Begins a frame-scoped operation and makes queued work visible.
    /// </summary>
    /// <param name="context">
    /// The frame consumed by begin frame; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    protected override void OnBeginFrame(RuntimeContext context) => OwnFrameScope(m_storageExecutionContext.EnterScope(this));

    /// <summary>
    /// Releases the storage backend after owned work has quiesced.
    /// </summary>
    /// <param name="context">
    /// The active module owner.
    /// </param>
    protected override void OnStop(RuntimeContext context) => m_operations.Dispose();
}
