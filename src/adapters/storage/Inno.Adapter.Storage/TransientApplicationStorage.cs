using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Storage;

namespace Inno.Adapter.Storage;

/// <summary>
/// Provides an independent, bounded application sandbox retained only for its owner's lifetime.
/// </summary>
/// <remarks>
/// No operation reads or writes persistent storage. Operations are thread-safe and complete synchronously;
/// values are copied at the boundary. Disposal clears all values and rejects subsequent access.
/// Products explicitly select this adapter for temporary sessions such as isolated previews.
/// </remarks>
public sealed class TransientApplicationStorage : IApplicationStorage, IDisposable
{
    private readonly object m_sync = new();
    private readonly Dictionary<StorageKey, byte[]> m_values = [];
    private readonly long m_maxBytes;
    private readonly int m_maxKeys;
    private long m_bytes;
    private bool m_disposed;

    /// <summary>
    /// Creates an empty sandbox with finite byte and entry capacities.
    /// </summary>
    /// <param name="maxBytes">
    /// Maximum total retained value bytes; replacement reuses the old value's allowance.
    /// </param>
    /// <param name="maxKeys">
    /// Maximum retained entries, including empty values.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A capacity is not positive.
    /// </exception>
    public TransientApplicationStorage(
        long maxBytes = 64 * 1024 * 1024,
        int maxKeys = 4096
    ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxKeys);
        m_maxBytes = maxBytes;
        m_maxKeys = maxKeys;
    }

    /// <inheritdoc/>
    public ValueTask<bool> ExistsAsync(
        StorageKey key,
        CancellationToken cancellationToken = default
    ) {
        lock (m_sync)
        {
            EnsureActive(key, cancellationToken);
            return ValueTask.FromResult(m_values.ContainsKey(key));
        }
    }

    /// <inheritdoc/>
    public ValueTask<byte[]?> ReadAsync(
        StorageKey key,
        CancellationToken cancellationToken = default
    ) {
        lock (m_sync)
        {
            EnsureActive(key, cancellationToken);
            return ValueTask.FromResult(m_values.TryGetValue(key, out byte[]? value) ? (byte[])value.Clone() : null);
        }
    }

    /// <exception cref="IOException">
    /// Capacity is exhausted; the previous value remains unchanged.
    /// </exception>
    /// <inheritdoc/>
    public ValueTask WriteAsync(
        StorageKey key,
        ReadOnlyMemory<byte> value,
        CancellationToken cancellationToken = default
    ) {
        lock (m_sync)
        {
            EnsureActive(key, cancellationToken);
            bool replacing = m_values.TryGetValue(key, out byte[]? previous);
            long remainingBytes = m_bytes - (previous?.LongLength ?? 0);
            if (value.Length > m_maxBytes - remainingBytes || (!replacing && m_values.Count >= m_maxKeys))
            {
                throw new IOException("The transient storage sandbox has reached its capacity.");
            }
            byte[] owned = value.ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            m_values[key] = owned;
            m_bytes = remainingBytes + owned.LongLength;
            return ValueTask.CompletedTask;
        }
    }

    /// <inheritdoc/>
    public ValueTask<bool> DeleteAsync(
        StorageKey key,
        CancellationToken cancellationToken = default
    ) {
        lock (m_sync)
        {
            EnsureActive(key, cancellationToken);
            if (!m_values.Remove(key, out byte[]? previous))
            {
                return ValueTask.FromResult(false);
            }
            m_bytes -= previous.LongLength;
            return ValueTask.FromResult(true);
        }
    }

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<StorageKey>> ListAsync(
        StorageKey? prefix = null,
        CancellationToken cancellationToken = default
    ) {
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (prefix.HasValue)
            {
                EnsureActive(prefix.Value, cancellationToken);
            }
            string? directory = prefix?.value + "/";
            StorageKey[] keys = m_values.Keys
                .Where(key => !prefix.HasValue || key.value.StartsWith(directory!, StringComparison.Ordinal))
                .OrderBy(static key => key.value, StringComparer.Ordinal)
                .ToArray();
            return ValueTask.FromResult<IReadOnlyList<StorageKey>>(Array.AsReadOnly(keys));
        }
    }

    /// <summary>
    /// Clears this sandbox after any already admitted synchronous operation finishes; repeated disposal is harmless.
    /// </summary>
    public void Dispose()
    {
        lock (m_sync)
        {
            m_disposed = true;
            m_values.Clear();
            m_bytes = 0;
        }
        GC.SuppressFinalize(this);
    }

    private void EnsureActive(
        StorageKey key,
        CancellationToken cancellationToken
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!key.isValid)
        {
            throw new ArgumentException("A valid storage key is required.", nameof(key));
        }
    }
}
