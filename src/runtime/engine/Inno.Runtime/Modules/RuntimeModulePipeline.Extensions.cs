using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Execution;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Runtime.Contracts;

namespace Inno.Runtime;

public sealed partial class RuntimeModulePipeline
{
    private sealed record Binding(
        RuntimeModuleDescriptor descriptor,
        Type implementation,
        bool builtIn,
        bool usesBackend,
        bool requiresRestart,
        TypeCacheSnapshot catalog
    );

    private sealed class ExtensionRegistry(RuntimeModulePipeline pipeline)
        : TypeRegistry<Generation>(pipeline.m_context.types, pipeline.m_retirementTimeout)
    {
        private readonly AssemblyClassifier m_classifier = new();

        internal Binding[] ordered => current.ordered;

        // A worker can switch between offscreen capture and interactive presentation without
        // restarting its engine. Reuse the reload transaction and keep unrelated modules alive.
        internal void ChangeBackends(RuntimeBackendSet backends)
        {
            Generation previous = current;
            RuntimeBackendSet original = pipeline.m_backends;
            pipeline.m_backends = backends;
            Generation? candidate = null;
            try
            {
                candidate = Build(pipeline.m_context.types.current);
                OnActivating(previous, candidate);
            }
            catch
            {
                pipeline.m_backends = original;
                if (candidate is not null)
                {
                    OnActivationRolledBack(previous, candidate);
                    Retire(candidate);
                }
                throw;
            }
            OnActivationCompleted(previous, candidate);
            previous.ordered = candidate.ordered;
            Retire(previous);
        }

        /// <inheritdoc/>
        protected override Generation Build(TypeCacheSnapshot types)
            => pipeline.isHost
                ? Discover<HostModuleAttribute, HostModule>(types)
                : Discover<RuntimeModuleAttribute, RuntimeModule>(types);

        private void Retire(Generation generation)
        {
            try
            {
                new RetirementBarrier("Host device modules", pipeline.m_retirementTimeout).Wait(() => DisposeSnapshot(generation));
            }
            catch (Exception failure)
            {
                pipeline.m_generations.Fault(failure);
                throw;
            }
        }

        private Generation Discover<TDeclaration, TModule>(TypeCacheSnapshot types)
            where TDeclaration : EngineModuleAttribute
            where TModule : EngineModule
        {
            List<Binding> bindings = [];
            foreach (TypeRef reference in types.GetTypesWithAttribute<TDeclaration>())
            {
                Type type = reference.Resolve(types);
                if (!m_classifier.TryGetClassification(type.Assembly, out AssemblyDomain domain, out _)) continue;
                TDeclaration declaration = types.GetAttribute<TDeclaration>(
                    reference,
                    inherit: false
                )!;
                if (declaration.backend is { } contract && !pipeline.m_backends.types.Any(contract.IsAssignableFrom))
                {
                    continue;
                }
                if (!typeof(TModule).IsAssignableFrom(type)
                    || type.GetConstructor(Type.EmptyTypes) is null
                    || !types.CanCreateInstance(reference)
                ) {
                    throw new InvalidOperationException(
                        $"Module '{type.FullName}' must derive from {typeof(TModule).Name} and have a public parameterless constructor."
                    );
                }
                var descriptor = new RuntimeModuleDescriptor(
                    new RuntimeModuleID(declaration.id),
                    declaration.order,
                    declaration.dependencies.Select(static id => new RuntimeModuleID(id)).ToArray(),
                    declaration.requirement
                );
                bindings.Add(
                    new Binding(
                        descriptor,
                        type,
                        domain == AssemblyDomain.InnoInternal,
                        declaration.backend is not null,
                        declaration.requiresRestart,
                        types
                    )
                );
            }
            Inno.Core.Collections.DependencyGraph<string> graph = BuildGraph(bindings);
            Dictionary<string, Binding> byID = bindings.ToDictionary(item => item.descriptor.id.value);
            return new Generation(graph.TopologicalSort().Select(id => byID[id]).ToArray());
        }

        /// <inheritdoc/>
        protected override void OnActivating(
            Generation? previous,
            Generation candidate
        ) {
            if (previous is null) return;
            if (pipeline.m_frameOpen || pipeline.m_stopping)
            {
                throw new InvalidOperationException("Module generations can change only between active frames.");
            }

            Dictionary<RuntimeModuleID, Entry> active = pipeline.m_entries.ToDictionary(static entry => entry.descriptor.id);
            Dictionary<RuntimeModuleID, Binding> oldBindings = previous.ordered
                .ToDictionary(static binding => binding.descriptor.id);
            var changed = new HashSet<RuntimeModuleID>();
            foreach (Binding binding in candidate.ordered)
            {
                RuntimeModuleID id = binding.descriptor.id;
                oldBindings.TryGetValue(id, out Binding? prior);
                if (prior?.implementation != binding.implementation || binding.descriptor.dependencies.Any(changed.Contains))
                {
                    changed.Add(id);
                    if (active.ContainsKey(id) && (prior?.requiresRestart == true || binding.requiresRestart))
                    {
                        throw new InvalidOperationException($"Replacing module '{id}' requires a host restart.");
                    }
                }
            }
            HashSet<RuntimeModuleID> retainedIDs = candidate.ordered.Select(static binding => binding.descriptor.id).ToHashSet();
            foreach (Binding removed in previous.ordered)
            {
                if (!retainedIDs.Contains(removed.descriptor.id) && active.ContainsKey(removed.descriptor.id) && removed.requiresRestart)
                {
                    throw new InvalidOperationException($"Removing module '{removed.descriptor.id}' requires a host restart.");
                }
            }
            Dictionary<string, Entry> retained = active.Values
                .Where(entry => retainedIDs.Contains(entry.descriptor.id) && !changed.Contains(entry.descriptor.id))
                .ToDictionary(entry => entry.descriptor.id.value);
            while (retained.Values.FirstOrDefault(entry => entry.dependencies.Any(id => !retained.ContainsKey(id))) is { } dependent)
            {
                retained.Remove(dependent.descriptor.id.value);
            }
            List<Entry> entries = pipeline.Activate(candidate.ordered, retained, candidate.release);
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
                    RetireEntry(entry);
                }
                catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
                {
                    snapshot.failures.Add(exception);
                }
                snapshot.release.RemoveAt(snapshot.release.Count - 1);
            }
            if (snapshot.failures.Count != 0)
            {
                throw new AggregateException("Plugin module retirement failed.", snapshot.failures);
            }
        }
    }

    private sealed class Generation(Binding[] ordered)
    {
        internal Binding[] ordered { get; set; } = ordered;
        internal List<Entry>? before { get; set; }
        internal List<Entry> release { get; } = [];
        internal List<Exception> failures { get; } = [];
    }
}
