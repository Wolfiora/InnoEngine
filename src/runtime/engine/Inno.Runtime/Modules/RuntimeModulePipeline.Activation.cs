using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Collections;
using Inno.Core.Execution;
using Inno.Extensibility.Reload;
using Inno.Runtime.Contracts;

namespace Inno.Runtime;

public sealed partial class RuntimeModulePipeline
{
    private List<Entry> Activate(
        Binding[] registrations,
        Dictionary<string, Entry> active,
        List<Entry> release
    ) {
        DependencyGraph<string> graph = BuildGraph(registrations);
        Dictionary<string, Binding> byID = registrations.ToDictionary(item => item.descriptor.id.value);
        var unavailable = new HashSet<string>();
        string? starting = null;
        foreach ((string id, Entry entry) in active)
        {
            graph.ReplaceDependencies(id, entry.dependencies);
        }
        CheckCycle(graph);
        m_resolve = Resolve;
        try
        {
            foreach (string id in graph.TopologicalSort())
            {
                StartOne(id);
            }
            return graph.TopologicalSort().Where(active.ContainsKey).Select(id => active[id]).ToList();
        }
        finally
        {
            m_resolve = null;
        }

        RuntimeModule? Resolve(Type contract)
        {
            string[] matches = byID
                .Where(pair => (
                    contract.IsAssignableFrom(pair.Value.implementation)
                    || active.TryGetValue(pair.Key, out Entry? entry) && contract.IsInstanceOfType(entry.module)
                ))
                .Select(pair => pair.Key)
                .ToArray();
            if (matches.Length == 0) return null;
            if (matches.Length > 1)
            {
                throw new InvalidOperationException($"Ambiguous runtime module '{contract.FullName}'.");
            }
            string id = matches[0];
            if (starting is not null)
            {
                graph.AddDependency(starting, id);
                CheckCycle(graph);
            }
            return StartOne(id)?.module;
        }

        Entry? StartOne(string id)
        {
            if (active.TryGetValue(id, out Entry? existing)) return existing;
            if (unavailable.Contains(id) || !byID.TryGetValue(id, out Binding? registration))
            {
                return null;
            }
            RuntimeModuleDescriptor descriptor = registration.descriptor;
            foreach (RuntimeModuleID dependency in descriptor.dependencies)
            {
                if (StartOne(dependency.value) is not null) continue;
                RejectOrReport(descriptor, $"Unavailable dependency '{dependency}'.");
                unavailable.Add(id);
                return null;
            }
            string? parent = starting;
            starting = id;
            var entry = new Entry(descriptor) { external = !registration.builtIn };
            release.Add(entry);
            try
            {
                Attach(entry, registration);
                CheckCycle(graph);
                entry.dependencies = graph.GetDependencies(id).ToArray();
                entry.descriptor = new RuntimeModuleDescriptor(
                    descriptor.id,
                    descriptor.order,
                    entry.dependencies.Select(static dependency => new RuntimeModuleID(dependency)).ToArray(),
                    descriptor.requirement
                );
                active.Add(id, entry);
                return entry;
            }
            catch (Exception failure) when (descriptor.requirement == RuntimeModuleRequirement.Optional
                                            && !graph.TryFindCycle(out _) && RetirementPendingException.Find(failure) is null
                                            && m_generations.state != GenerationState.Faulted)
            {
                try
                {
                    new RetirementBarrier($"Optional module {id}", m_retirementTimeout).Wait(() => RetireEntry(entry));
                }
                catch (Exception cleanupFailure)
                {
                    m_generations.Fault(new AggregateException($"Optional module '{id}' failed rollback.", failure, cleanupFailure));
                    throw;
                }
                release.Remove(entry);
                unavailable.Add(id);
                RejectOrReport(descriptor, $"Startup failed: {failure.Message}");
                return null;
            }
            finally
            {
                starting = parent;
                if (release.Remove(entry)) release.Add(entry);
            }
        }
    }

    private static void CheckCycle(DependencyGraph<string> graph)
    {
        if (graph.TryFindCycle(out IReadOnlyList<string>? cycle))
        {
            throw new InvalidOperationException($"Runtime module cycle: {string.Join(" -> ", cycle)}");
        }
    }
}
