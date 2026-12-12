using System;
using System.Collections.Generic;
using System.Reflection;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Extensibility.Types;

namespace Inno.Animation.Runtime;

/// <summary>
/// Resolves declared binding protocols through transactional, generation-owned extension snapshots.
/// </summary>
public sealed class AnimationBindingRuntime : IAnimationBindingSink, IDisposable
{
    private readonly Registry m_registry;
    private readonly IDiagnosticReporter m_diagnostics;
    private readonly Func<AnimationSample, bool>? m_applyUnclaimed;
    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private bool m_disposed;

    /// <summary>
    /// Creates a binding owner connected to the host's transactional type catalog.
    /// </summary>
    /// <param name="types">
    /// The shared type catalog; candidate failure preserves its last good snapshot.
    /// </param>
    /// <param name="diagnostics">
    /// A borrowed reporter scoped to this session's binding diagnostics.
    /// </param>
    /// <param name="applyUnclaimed">
    /// Optional composition binding for protocols without a registered provider. It runs on the owner thread.
    /// </param>
    public AnimationBindingRuntime(
        TypeCatalog types,
        IDiagnosticReporter diagnostics,
        Func<AnimationSample, bool>? applyUnclaimed = null
    ) {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(diagnostics);
        m_diagnostics = diagnostics;
        m_applyUnclaimed = applyUnclaimed;
        m_registry = new Registry(types);
        try
        {
            m_registry.Refresh();
        }
        catch
        {
            m_registry.Dispose();
            throw;
        }
    }

    internal long version => m_registry.snapshot.version;

    /// <summary>
    /// Applies a frame batch using the currently committed binding generation.
    /// </summary>
    /// <param name="samples">
    /// Final samples, independently blended by destination and binding.
    /// </param>
    /// <exception cref="ObjectDisposedException">
    /// This binding owner has retired.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Called outside the owner thread.
    /// </exception>
    public void Apply(ReadOnlySpan<AnimationSample> samples)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (Environment.CurrentManagedThreadId != m_ownerThread)
        {
            throw new InvalidOperationException("Animation bindings must run on their owner thread.");
        }
        Snapshot snapshot = m_registry.snapshot;
        var issues = new Dictionary<(string, Guid), Diagnostic>();
        foreach (AnimationSample sample in samples)
        {
            if (sample.target.isSamplingOnly)
            {
                continue;
            }
            string? message = null;
            try
            {
                AnimationValueKind? kind = sample.extension is null ? sample.value.kind : null;
                if (snapshot.providers.TryGetValue((sample.binding, kind), out AnimationBindingProvider? provider))
                {
                    bool applied = sample.extension is { } segment
                                   ? provider.TryApplyExtension(sample.target, segment)
                                   : provider.TryApply(sample.target, sample.value);
                    if (!applied)
                    {
                        message = "The animation destination is missing or incompatible.";
                    }
                }
                else if (m_applyUnclaimed?.Invoke(sample) != true)
                {
                    message = "No binding accepted this animation protocol and destination.";
                }
            }
            catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
            {
                message = $"The animation binding failed: {exception.Message}";
            }
            if (message is not null)
            {
                issues[(sample.binding.value, sample.target.persistentID)] = new Diagnostic(
                    "animation.binding.unavailable",
                    message,
                    DiagnosticSeverity.Warning,
                    sample.binding.value,
                    sample.target.persistentID
                );
            }
        }
        m_diagnostics.Replace(issues.Values);
    }

    /// <summary>
    /// Releases all provider instances and unregisters their generation participant.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        m_registry.Dispose();
        m_diagnostics.Replace([]);
    }

    private sealed class Registry(TypeCatalog types) : TypeRegistry<Snapshot>(types)
    {
        internal Snapshot snapshot => current;

        /// <summary>
        /// Validates and constructs every binding before publication.
        /// </summary>
        /// <param name="types">
        /// The candidate type generation.
        /// </param>
        /// <returns>
        /// A complete binding plan owned by the candidate generation.
        /// </returns>
        protected override Snapshot Build(TypeCacheSnapshot types)
        {
            var result = new Snapshot(types.version);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (TypeRef reference in types.GetTypesWithAttribute<AnimationBindingProviderAttribute>())
                {
                    Type type = reference.Resolve(types);
                    AnimationBindingProviderAttribute declaration = types.GetAttribute<AnimationBindingProviderAttribute>(
                        reference,
                        false
                    )!;
                    if (type.IsAbstract || type.ContainsGenericParameters || !typeof(AnimationBindingProvider).IsAssignableFrom(type)
                        || !types.CanCreateInstance(reference)
                    ) {
                        throw new InvalidOperationException(
                            $"Animation provider '{declaration.id}' requires a concrete public parameterless implementation."
                        );
                    }
                    (AnimationBindingID bindingID, AnimationValueKind? kind) key = (
                        declaration.bindingID,
                        declaration.isExtension ? null : declaration.kind
                    );
                    if (!ids.Add(declaration.id) || result.providers.ContainsKey(key))
                    {
                        throw new InvalidOperationException(
                            $"Animation provider '{declaration.id}' duplicates an extension ID or binding protocol."
                        );
                    }
                    result.providers.Add(key, CreateExtension<AnimationBindingProvider>(type));
                }
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Releases a rejected or retired binding plan.
        /// </summary>
        /// <param name="snapshot">
        /// The generation that is no longer active.
        /// </param>
        protected override void DisposeSnapshot(Snapshot snapshot) => snapshot.Dispose();
    }

    private sealed class Snapshot(long version) : IDisposable
    {
        /// <summary>
        /// Attempts to release every provider without retaining failed instances.
        /// </summary>
        public void Dispose()
        {
            List<Exception>? failures = null;
            foreach (AnimationBindingProvider provider in providers.Values)
            {
                try
                {
                    provider.Dispose();
                }
                catch (Exception exception)
                {
                    (failures ??= []).Add(exception);
                }
            }
            providers.Clear();
            if (failures is not null)
            {
                throw new AggregateException("Animation provider retirement failed.", failures);
            }
        }

        internal Dictionary<(AnimationBindingID, AnimationValueKind?), AnimationBindingProvider> providers { get; } = [];

        internal long version { get; } = version;
    }
}
