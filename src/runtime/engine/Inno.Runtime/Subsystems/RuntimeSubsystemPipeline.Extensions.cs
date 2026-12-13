using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Execution;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Runtime.Contracts;

namespace Inno.Runtime;

public sealed partial class RuntimeSubsystemPipeline
{
    private sealed class ExtensionRegistry(
        RuntimeSubsystemPipeline pipeline,
        IReadOnlyList<RuntimeSubsystemBinding> configured
    ) : TypeRegistry<Generation>(pipeline.m_context.types, pipeline.m_retirementTimeout)
    {
        private readonly AssemblyClassifier m_classifier = new();
        internal RuntimeSubsystemBinding[] ordered => current.ordered;

        /// <inheritdoc/>
        protected override Generation Build(TypeCacheSnapshot types)
        {
            List<RuntimeSubsystemBinding> bindings = [.. configured];
            HashSet<Type?> composedTypes = configured.Select(static binding => binding.implementation).ToHashSet();
            var implementations = new Dictionary<RuntimeSubsystemBinding, Type>();
            foreach (TypeRef reference in types.GetTypesWithAttribute<RuntimeSubsystemAttribute>())
            {
                Type type = reference.Resolve(types);
                if (composedTypes.Contains(type) || !m_classifier.TryGetClassification(type.Assembly, out AssemblyDomain domain, out _))
                {
                    continue;
                }
                RuntimeSubsystemAttribute declaration = types.GetAttribute<RuntimeSubsystemAttribute>(
                    reference,
                    inherit: false
                )!;
                if (!Enum.IsDefined(declaration.lifetime))
                {
                    throw new InvalidOperationException($"Unknown owner scope for subsystem '{declaration.id}'.");
                }
                if (declaration.lifetime != pipeline.m_context.lifetime) continue;

                bool canConstruct = types.CanCreateInstance(reference);
                if (!canConstruct && domain == AssemblyDomain.InnoInternal && typeof(RuntimeSubsystem).IsAssignableFrom(type))
                {
                    // Products bind engine services that require backend or session construction inputs.
                    continue;
                }
                if (!typeof(RuntimeSubsystem).IsAssignableFrom(type) || !canConstruct)
                {
                    throw new InvalidOperationException($"Subsystem '{declaration.id}' requires a constructible RuntimeSubsystem.");
                }
                var binding = new RuntimeSubsystemBinding(declaration, _ => (RuntimeSubsystem)types.CreateInstance(type));
                implementations.Add(binding, type);
                bindings.Add(binding);
            }
            return new Generation(pipeline.Order(bindings), implementations);
        }

        /// <inheritdoc/>
        protected override void OnActivating(
            Generation? previous,
            Generation candidate
        ) {
            if (previous is null) return;
            if (pipeline.m_frameOpen || pipeline.m_stopping)
            {
                throw new InvalidOperationException("Subsystem generations can change only between active frames.");
            }

            Dictionary<RuntimeSubsystemID, Entry> active = pipeline.m_entries.ToDictionary(static entry => entry.descriptor.id);
            Dictionary<RuntimeSubsystemID, RuntimeSubsystemBinding> oldBindings = previous.ordered
                .ToDictionary(static binding => binding.descriptor.id);
            var changed = new HashSet<RuntimeSubsystemID>();
            foreach (RuntimeSubsystemBinding binding in candidate.ordered)
            {
                RuntimeSubsystemID id = binding.descriptor.id;
                oldBindings.TryGetValue(id, out RuntimeSubsystemBinding? prior);
                if (candidate.discovered.TryGetValue(binding, out Type? type)
                    && (prior is null || previous.discovered.GetValueOrDefault(prior) != type)
                    || binding.descriptor.dependencies.Any(changed.Contains)
                ) {
                    changed.Add(id);
                    if (active.ContainsKey(id) && (prior is null || !previous.discovered.ContainsKey(prior) || prior.requiresRestart
                                                   || !candidate.discovered.ContainsKey(binding) || binding.requiresRestart)
                    ) {
                        throw new InvalidOperationException($"Replacing subsystem '{id}' requires a host restart.");
                    }
                }
            }
            HashSet<RuntimeSubsystemID> retainedIDs = candidate.ordered.Select(static binding => binding.descriptor.id).ToHashSet();
            foreach (RuntimeSubsystemBinding removed in previous.discovered.Keys)
            {
                if (!retainedIDs.Contains(removed.descriptor.id) && active.ContainsKey(removed.descriptor.id) && removed.requiresRestart)
                {
                    throw new InvalidOperationException($"Removing subsystem '{removed.descriptor.id}' requires a host restart.");
                }
            }
            var entries = new List<Entry>(candidate.ordered.Length);
            var available = new HashSet<RuntimeSubsystemID>();
            foreach (RuntimeSubsystemBinding binding in candidate.ordered)
            {
                RuntimeSubsystemDescriptor descriptor = binding.descriptor;
                if (!changed.Contains(descriptor.id))
                {
                    if (active.TryGetValue(descriptor.id, out Entry? retained))
                    {
                        entries.Add(retained);
                        available.Add(descriptor.id);
                    }
                    continue;
                }
                if (!descriptor.dependencies.All(available.Contains))
                {
                    throw new InvalidOperationException($"Subsystem '{descriptor.id}' has unavailable dependencies.");
                }
                var entry = new Entry(descriptor);
                candidate.release.Add(entry);
                try
                {
                    pipeline.Attach(entry, binding);
                }
                catch (Exception failure) when (new RetirementFailure(failure).FindPending() is null)
                {
                    // Exception stack frames can keep a collectible candidate alive beyond rollback.
                    throw new InvalidOperationException($"Subsystem '{descriptor.id}' rejected activation: {failure.Message}");
                }
                entries.Add(entry);
                available.Add(descriptor.id);
            }
            candidate.before = pipeline.m_entries;
            pipeline.m_entries = entries;
        }

        /// <inheritdoc/>
        protected override void OnActivationRolledBack(
            Generation? previous,
            Generation candidate
        ) {
            if (candidate.before is not null) pipeline.m_entries = candidate.before;
            candidate.before = null;
        }

        /// <inheritdoc/>
        protected override void OnActivationCompleted(
            Generation? previous,
            Generation candidate
        ) {
            if (previous is null || candidate.before is null) return;
            HashSet<Entry> retained = pipeline.m_entries.ToHashSet();
            previous.release.AddRange(candidate.before.Where(entry => !retained.Contains(entry)));
            candidate.before = null;
            candidate.release.Clear();
        }

        /// <inheritdoc/>
        protected override void DisposeSnapshot(Generation snapshot)
        {
            while (snapshot.release.Count != 0)
            {
                Entry entry = snapshot.release[^1];
                try
                {
                    pipeline.RetireEntry(entry);
                }
                catch (Exception exception) when (new RetirementFailure(exception).FindPending() is null)
                {
                    snapshot.failures.Add(exception);
                }
                snapshot.release.RemoveAt(snapshot.release.Count - 1);
            }
            if (snapshot.failures.Count != 0)
            {
                throw new AggregateException("Plugin subsystem retirement failed.", snapshot.failures);
            }
        }
    }

    private sealed class Generation(
        RuntimeSubsystemBinding[] ordered,
        Dictionary<RuntimeSubsystemBinding, Type> discovered
    ) {
        internal RuntimeSubsystemBinding[] ordered { get; } = ordered;
        internal Dictionary<RuntimeSubsystemBinding, Type> discovered { get; } = discovered;
        internal List<Entry>? before { get; set; }
        internal List<Entry> release { get; } = [];
        internal List<Exception> failures { get; } = [];
    }
}
