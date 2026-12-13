using System;
using System.Threading;
using Inno.Core.Execution;
using Inno.Core.Serialization;

namespace Inno.Runtime;

/// <summary>
/// Encodes neutral save-state models and decodes candidates through the current session's serialization and asset owners.
/// </summary>
/// <remarks>
/// Call synchronously within a live session execution scope on its owner thread. Each call pins the current converter
/// generation until completion; returned bytes retain no plugin types. Keep decoded candidates within their plugin generation.
/// Models contain values, collections and declared asset references, never live scene objects or components. Constructors,
/// property accessors and custom converters must operate only on the candidate and must not apply state to the game.
/// The caller applies a successfully decoded candidate explicitly. Storage owns atomic persistence of the returned bytes.
/// Standard Editor and Player sessions supply asset resolution; a custom session must compose an asset reference resolver.
/// </remarks>
public static class SessionSnapshots
{
    /// <summary>
    /// Encodes a complete neutral root using the current session's pinned converter generation.
    /// </summary>
    /// <typeparam name="T">
    /// The exact concrete serializable model declaration, with no live identity-bearing state except asset references.
    /// </typeparam>
    /// <param name="value">
    /// Borrowed non-null state that must remain unchanged during this synchronous call.
    /// </param>
    /// <param name="cancellationToken">
    /// Checked before admission and after conversion. Cancellation does not interrupt an executing user converter.
    /// </param>
    /// <returns>
    /// Independently owned engine-format bytes that the caller may persist, modify or retain across plugin replacement.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// No live owner-thread scope exists, a declaration contains live engine objects, or the converter rejects the model.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The custom session did not compose asset reference resolution.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation was observed before returning the encoded result.
    /// </exception>
    public static byte[] Serialize<T>(
        T value,
        CancellationToken cancellationToken = default
    ) where T : class, ISerializable
        => ExecutionBindingManager.instance.Resolve<BindingKey, RuntimeSession>().SerializeSnapshot(value, cancellationToken);

    /// <summary>
    /// Decodes an independently owned candidate without applying it to the current game.
    /// </summary>
    /// <typeparam name="T">
    /// The exact concrete serializable model declaration expected in the current converter generation.
    /// </typeparam>
    /// <param name="bytes">
    /// Borrowed complete engine-format data; the method does not retain the supplied memory.
    /// </param>
    /// <param name="cancellationToken">
    /// Checked before admission and after conversion. Cancellation discards the candidate instead of applying it.
    /// </param>
    /// <returns>
    /// A new candidate whose asset references resolve to canonical objects borrowed from this session's asset owner.
    /// </returns>
    /// <exception cref="System.IO.InvalidDataException">
    /// The input is corrupt or an asset reference is missing, incompatible or resolved to the wrong identity.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// No live owner-thread scope exists, the declaration contains live engine objects, or conversion fails.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The custom session did not compose asset reference resolution.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation was observed before returning the candidate.
    /// </exception>
    public static T Deserialize<T>(
        ReadOnlySpan<byte> bytes,
        CancellationToken cancellationToken = default
    ) where T : class, ISerializable
        => ExecutionBindingManager.instance.Resolve<BindingKey, RuntimeSession>().DeserializeSnapshot<T>(bytes, cancellationToken);

    internal static IDisposable EnterScope(RuntimeSession session)
        => ExecutionBindingManager.instance.Enter<BindingKey, RuntimeSession>(session, threadAffine: true);

    internal static IDisposable Suspend() => ExecutionBindingManager.instance.Suspend<BindingKey, RuntimeSession>();

    private sealed class BindingKey;
}
