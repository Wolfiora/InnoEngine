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
        bool deviceBound,
        bool requiresRestart,
        Func<EngineModule> create
    );

    private sealed class ExtensionRegistry(RuntimeModulePipeline pipeline)
        : TypeRegistry<Generation>(pipeline.m_context.types, pipeline.m_retirementTimeout)
    {
        private readonly AssemblyClassifier m_classifier = new();

        internal Binding[] ordered => current.ordered;

        /// <inheritdoc/>
        protected override Generation Build(TypeCacheSnapshot types)
            => pipeline.isHost
               ? Discover<HostModuleAttribute, HostModule>(types)
               : Discover<RuntimeModuleAttribute, RuntimeModule>(types);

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
                if (prior?.implementation != binding.implementation
                    || active.GetValueOrDefault(id)?.quarantined == true
                    || binding.descriptor.dependencies.Any(changed.Contains)
                ) {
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
                if (oldBindings[dependent.descriptor.id].requiresRestart)
                {
                    throw new InvalidOperationException($"Replacing module '{dependent.descriptor.id}' requires a host restart.");
                }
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
            foreach (Entry entry in candidate.before)
            {
                if (retained.Contains(entry)) continue;
                if (entry.quarantined)
                {
                    pipeline.m_reporter!.Resolve("runtime.module.quarantined", entry.descriptor.id.value);
                }
                previous.release.Add(entry);
            }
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
            foreach (EngineModuleFactory factory in pipeline.m_sharedFactories)
            {
                Register(factory, false);
            }
            foreach (EngineModuleFactory factory in pipeline.m_backends.factories)
            {
                Register(factory, pipeline.isHost);
            }
            foreach (TypeRef reference in types.GetTypesWithAttribute<TDeclaration>())
            {
                Type type = reference.Resolve(types);
                if (!m_classifier.TryGetClassification(type.Assembly, out AssemblyDomain domain, out AssemblyScope scope)
                    || domain == AssemblyDomain.InnoInternal || scope == AssemblyScope.Editor
                ) {
                    continue;
                }
                if (!types.CanCreateInstance(reference))
                {
                    throw new InvalidOperationException($"Module '{type.FullName}' requires a public parameterless constructor.");
                }
                Add(type, reference, false, false, () => (EngineModule)types.CreateInstance(type));
            }
            Inno.Core.Collections.DependencyGraph<string> graph = BuildGraph(bindings);
            Dictionary<string, Binding> byID = bindings.ToDictionary(item => item.descriptor.id.value);
            return new Generation(graph.TopologicalSort().Select(id => byID[id]).ToArray());

            void Register(
                EngineModuleFactory factory,
                bool deviceBound
            ) {
                Type type = factory.implementation;
                Add(type, types.GetTypeRef(type), true, deviceBound, factory.create);
            }

            void Add(
                Type type,
                TypeRef reference,
                bool builtIn,
                bool deviceBound,
                Func<EngineModule> create
            ) {
                if (!typeof(TModule).IsAssignableFrom(type)
                    || types.GetAttribute<TDeclaration>(reference, inherit: false) is not { } declaration
                ) {
                    throw new InvalidOperationException($"Module '{type.FullName}' requires {typeof(TModule).Name} and its declaration.");
                }
                var descriptor = new RuntimeModuleDescriptor(
                    new RuntimeModuleID(declaration.id),
                    declaration.order,
                    declaration.dependencies.Select(static id => new RuntimeModuleID(id)).ToArray(),
                    declaration.requirement
                );
                bindings.Add(new Binding(descriptor, type, builtIn, deviceBound, declaration.requiresRestart, create));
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
