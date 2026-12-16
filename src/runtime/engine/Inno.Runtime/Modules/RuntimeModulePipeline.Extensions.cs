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
        bool requiresRestart,
        TypeCacheSnapshot catalog
    );

    private sealed class ExtensionRegistry(RuntimeModulePipeline pipeline)
        : TypeRegistry<Generation>(pipeline.m_context.types, pipeline.m_retirementTimeout)
    {
        private readonly AssemblyClassifier m_classifier = new();

        internal Binding[] ordered => current.ordered;

        /// <inheritdoc/>
        protected override Generation Build(TypeCacheSnapshot types)
        {
            List<Binding> bindings = [];
            foreach (TypeRef reference in types.GetTypesWithAttribute<RuntimeModuleAttribute>())
            {
                Type type = reference.Resolve(types);
                if (!m_classifier.TryGetClassification(type.Assembly, out AssemblyDomain domain, out _)) continue;
                RuntimeModuleAttribute declaration = types.GetAttribute<RuntimeModuleAttribute>(
                    reference,
                    inherit: false
                )!;
                if (!Enum.IsDefined(declaration.lifetime))
                {
                    throw new InvalidOperationException($"Unknown owner scope for module '{declaration.id}'.");
                }
                if (declaration.lifetime != pipeline.m_context.lifetime) continue;

                if (declaration.backend is { } contract && !pipeline.m_backends.types.Any(contract.IsAssignableFrom))
                {
                    continue;
                }
                if (!typeof(RuntimeModule).IsAssignableFrom(type)
                    || type.GetConstructor(Type.EmptyTypes) is null
                    || !types.CanCreateInstance(reference)
                ) {
                    throw new InvalidOperationException($"Runtime module '{type.FullName}' requires a public parameterless constructor.");
                }
                var descriptor = new RuntimeModuleDescriptor(
                    new RuntimeModuleID(declaration.id),
                    declaration.order,
                    declaration.dependencies.Select(static id => new RuntimeModuleID(id)).ToArray(),
                    declaration.lifetime,
                    declaration.requirement
                );
                bindings.Add(new Binding(descriptor, type, domain == AssemblyDomain.InnoInternal, declaration.requiresRestart, types));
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
        internal Binding[] ordered { get; } = ordered;
        internal List<Entry>? before { get; set; }
        internal List<Entry> release { get; } = [];
        internal List<Exception> failures { get; } = [];
    }
}
