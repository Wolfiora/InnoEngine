using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.ExceptionServices;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Runtime.Contracts;

namespace Inno.Runtime;

/// <summary>
/// Drives explicitly composed application services or a dependency-ordered session generation.
/// </summary>
public sealed partial class EngineModulePipeline : IDisposable, IRuntimeModules
{
    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private readonly LifetimeScope m_resources;
    private readonly RuntimeContext m_context;
    private readonly EngineHost m_engine;
    private readonly List<Exception> m_retirementFailures = [];
    private readonly List<Diagnostic> m_startupDiagnostics = [];
    private readonly TimeSpan m_retirementTimeout;
    private readonly GenerationCoordinator m_generations;
    private RuntimeBackendSet m_backends;
    private Func<Type, EngineModule?>? m_resolve;
    private List<Entry> m_entries = [];
    private ExtensionRegistry? m_extensions;
    private DiagnosticReporter? m_reporter;
    private int m_begunEntryCount;
    private bool m_frameOpen;
    private bool m_disposed;
    private bool m_stopping;
    private bool m_started;

    /// <summary>
    /// Acquires construction ownership before any binding or attachment callback runs.
    /// </summary>
    /// <param name="context">
    /// Foundation services and resources whose lifetime transfers to this pipeline.
    /// </param>
    /// <param name="retirementTimeout">
    /// The maximum candidate compensation duration.
    /// </param>
    /// <param name="generations">
    /// The shared gate faulted by irreversible retirement failure.
    /// </param>
    /// <param name="engine">
    /// Engine providing platform devices to this owner.
    /// </param>
    internal EngineModulePipeline(
        RuntimeContext context,
        TimeSpan retirementTimeout,
        GenerationCoordinator generations,
        EngineHost engine
    ) {
        ArgumentNullException.ThrowIfNull(context);
        m_context = context;
        m_engine = engine;
        m_backends = new RuntimeBackendSet(engine, []);
        m_resources = context.resources;
        m_retirementTimeout = retirementTimeout;
        m_generations = generations;
    }

    /// <summary>
    /// Gets session declarations in execution order. Explicitly registered application services have no declarations.
    /// </summary>
    public IReadOnlyList<EngineModuleDescriptor> descriptors => isHost ? [] : m_entries.Select(static entry => entry.descriptor).ToArray();

    /// <summary>
    /// Gets immutable diagnostics for unavailable optional modules; no exception or extension instance is retained.
    /// </summary>
    public IReadOnlyList<Diagnostic> startupDiagnostics => Array.AsReadOnly(m_startupDiagnostics.ToArray());

    /// <summary>
    /// Captures all external modules, public built-in modules, visible dependencies and public backends.
    /// </summary>
    /// <returns>
    /// Detached rows safe to retain after this generation retires.
    /// </returns>
    public IReadOnlyList<RuntimeModuleInfo> Describe()
    {
        List<RuntimeModuleInfo> rows = [];
        if (isHost)
        {
            foreach (Entry entry in m_entries)
            {
                Type type = entry.module.GetType();
                if (!type.IsVisible) continue;
                rows.Add(
                    new RuntimeModuleInfo(
                        type.FullName ?? type.Name,
                        type.Name,
                        type.FullName ?? type.Name,
                        type.Assembly.GetName().Name ?? string.Empty,
                        "Built-in",
                        "Started",
                        owner,
                        rows.Count + 1,
                        [],
                        true
                    )
                );
            }
        }
        else if (m_extensions is not null)
        {
            DescribeSession(rows);
        }
        DescribeBackends(rows);
        return rows.AsReadOnly();
    }

    /// <summary>
    /// Resolves the unique active module that implements the requested contract.
    /// </summary>
    /// <typeparam name="TFeature">
    /// The module contract or concrete module type required by the composition root.
    /// </typeparam>
    /// <returns>
    /// The unique compatible module owned by this pipeline.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no compatible module exists or more than one compatible module is active.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this pipeline has been disposed.
    /// </exception>
    public TFeature Get<TFeature>()
        where TFeature : class
            => TryGet(out TFeature? value)
               ? value
               : throw new InvalidOperationException($"No runtime module implements '{typeof(TFeature).FullName}'.");

    /// <summary>
    /// Resolves the unique active module that implements an optional contract.
    /// </summary>
    /// <typeparam name="TFeature">
    /// The module contract or concrete module type that this composition may omit.
    /// </typeparam>
    /// <param name="module">
    /// The unique compatible module, or <see langword="null"/> when none is active.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when exactly one compatible module is active.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when more than one compatible module is active.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this pipeline has been disposed.
    /// </exception>
    public bool TryGet<TFeature>([NotNullWhen(true)] out TFeature? module)
        where TFeature : class
    {
        if (m_resolve is not null)
        {
            module = m_resolve(typeof(TFeature)) as TFeature;
            return module is not null;
        }
        EnsureActive();
        TFeature[] matches = m_entries
            .Where(static entry => !entry.quarantined)
            .Select(static entry => entry.module)
            .OfType<TFeature>()
            .ToArray();
        module = matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new InvalidOperationException(
                $"Multiple runtime modules implement '{typeof(TFeature).FullName}'."
            )
        };
        return module is not null;
    }

    /// <summary>
    /// Opens foundation scopes and immutable snapshots for one owner frame.
    /// </summary>
    /// <param name="frame">
    /// The frame timing snapshot.
    /// </param>
    public void BeginFrame(RuntimeFrame frame)
    {
        EnsureActive();
        if (m_frameOpen)
        {
            throw new InvalidOperationException("A runtime module frame is already active.");
        }
        m_frameOpen = true;
        m_begunEntryCount = 0;
        for (int index = 0; index < m_entries.Count; index++)
        {
            Entry entry = m_entries[index];
            if (!entry.quarantined)
            {
                try
                {
                    entry.module.BeginFrame(frame);
                }
                catch (Exception exception) when (CanIsolate(entry, exception))
                {
                    Quarantine(entry, exception);
                }
            }
            m_begunEntryCount++;
        }
    }

    /// <summary>
    /// Advances every module by one deterministic fixed step.
    /// </summary>
    /// <param name="frame">
    /// The fixed-step timing snapshot.
    /// </param>
    public void FixedUpdate(RuntimeFixedFrame frame)
    {
        EnsureFrame();
        if (isHost) throw new InvalidOperationException("Only sessions advance fixed simulation steps.");
        ExecuteForward(static (
            module,
            state
        ) => ((RuntimeModule)module).FixedUpdate(state), frame);
    }

    /// <summary>
    /// Advances variable-clock domain state.
    /// </summary>
    /// <param name="frame">
    /// The frame timing snapshot.
    /// </param>
    public void Update(RuntimeFrame frame)
    {
        EnsureFrame();
        ExecuteForward(static (
            module,
            state
        ) => module.Update(state), frame);
    }

    /// <summary>
    /// Advances state that depends on completed simulation.
    /// </summary>
    /// <param name="frame">
    /// The frame timing snapshot.
    /// </param>
    public void LateUpdate(RuntimeFrame frame)
    {
        EnsureFrame();
        ExecuteForward(static (
            module,
            state
        ) => module.LateUpdate(state), frame);
    }

    /// <summary>
    /// Opens output resources, accepts product requests and submits each owner's output once.
    /// </summary>
    /// <param name="frame">
    /// The frame timing snapshot.
    /// </param>
    /// <param name="submit">
    /// Control-thread presentation code that submits requests while output is open.
    /// Without presentation, only device-independent modules produce output.
    /// </param>
    public void RenderFrame(
        RuntimeFrame frame,
        Action? submit = null
    ) {
        EnsureFrame();
        int preparedCount = 0;
        List<Exception> failures = [];
        try
        {
            for (int index = 0; index < m_entries.Count; index++)
            {
                Entry entry = m_entries[index];
                if (!entry.quarantined && (!entry.deviceBound || submit is not null))
                {
                    try
                    {
                        entry.module.BeforeRender(frame);
                        entry.prepared = true;
                    }
                    catch (Exception exception) when (CanIsolate(entry, exception))
                    {
                        Quarantine(entry, exception);
                    }
                }
                preparedCount++;
            }
            submit?.Invoke();
            ExecuteForward(static (
                module,
                state
            ) => module.Render(state), frame, output: true);
        }
        catch (Exception failure)
        {
            failures.Add(failure);
        }
        try
        {
            ExecuteCleanup(
                static (
                    module,
                    state
                ) => module.AfterRender(state),
                frame,
                preparedCount,
                completeOutput: true
            );
        }
        catch (Exception failure)
        {
            failures.Add(failure);
        }
        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }
        if (failures.Count > 1)
        {
            throw new AggregateException("Module output and cleanup failed.", failures);
        }
    }

    /// <summary>
    /// Closes every successfully opened frame scope in reverse dependency order.
    /// </summary>
    /// <param name="frame">
    /// The frame being closed.
    /// </param>
    public void EndFrame(RuntimeFrame frame)
    {
        if (!m_frameOpen)
        {
            return;
        }
        try
        {
            ExecuteCleanup(
                static (
                    module,
                    state
                ) => module.EndFrame(state),
                frame,
                m_begunEntryCount
            );
        }
        finally
        {
            m_begunEntryCount = 0;
            m_frameOpen = false;
        }
    }

    /// <summary>
    /// Detaches and disposes every module in reverse dependency order.
    /// </summary>
    /// <exception cref="AggregateException">
    /// Thrown after every release stage is attempted when one or more modules fail to detach or dispose.
    /// </exception>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_stopping = true;
        m_frameOpen = false;
        m_extensions?.Dispose();
        m_extensions = null;
        Release();
        try
        {
            m_resources.Dispose();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            m_retirementFailures.Add(exception);
        }
        m_backends = new RuntimeBackendSet(m_engine, []);
        m_disposed = true;
        if (m_retirementFailures.Count > 0)
        {
            var failure = new AggregateException("Module pipeline retirement failed.", m_retirementFailures);
            m_retirementFailures.Clear();
            throw failure;
        }
    }

    internal void Start(IReadOnlyList<object> backends)
    {
        if (backends.Any(static item => item is EngineModule))
        {
            throw new InvalidOperationException("Sessions accept module factories and platform backends only.");
        }
        m_backends = new RuntimeBackendSet(m_engine, backends);
        try
        {
            m_extensions = new ExtensionRegistry(this);
            m_reporter = m_resources.Own(
                m_context.diagnostics.CreateReporter(
                    new DiagnosticSource($"inno.runtime.modules.{m_context.identities.domainID}", "Runtime modules")
                )
            );
            m_entries = Activate(m_extensions.ordered, [], m_entries);
            m_started = true;
        }
        catch
        {
            m_stopping = true;
            throw;
        }
    }

    private bool isHost { get; set; }

    private string owner => isHost ? "Host" : "Session";

    private void DescribeSession(List<RuntimeModuleInfo> rows)
    {
        var started = new Dictionary<RuntimeModuleID, (Entry entry, int position)>();
        foreach (Entry entry in m_entries)
        {
            started.Add(entry.descriptor.id, (entry, started.Count + 1));
        }
        var visible = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (Binding binding in m_extensions!.ordered)
        {
            RuntimeModuleID id = binding.descriptor.id;
            Type type = binding.implementation;
            if (!binding.builtIn || type.IsVisible)
            {
                visible.Add(id.value, type);
            }
        }
        foreach (Binding binding in m_extensions!.ordered)
        {
            EngineModuleDescriptor descriptor = binding.descriptor;
            if (!visible.TryGetValue(descriptor.id.value, out Type? type)) continue;
            (Entry? active, int position) = started.GetValueOrDefault(descriptor.id);
            IEnumerable<string> dependencies = active?.dependencies ?? descriptor.dependencies.Select(item => item.value);
            string assembly = type.Assembly.GetName().Name ?? string.Empty;
            rows.Add(
                new RuntimeModuleInfo(
                    descriptor.id.value,
                    type.Name,
                    type.FullName ?? type.Name,
                    assembly,
                    binding.builtIn ? "Built-in" : assembly,
                    active is null ? "Unavailable" : active.quarantined ? "Quarantined" : "Started",
                    owner,
                    position,
                    [..dependencies.Where(visible.ContainsKey)],
                    true
                )
            );
        }
    }

    private void DescribeBackends(List<RuntimeModuleInfo> rows)
    {
        var classifier = new AssemblyClassifier();
        foreach (Type type in m_backends.types)
        {
            if (!type.IsVisible) continue;
            string assembly = type.Assembly.GetName().Name ?? string.Empty;
            bool builtIn = classifier.TryGetClassification(type.Assembly, out AssemblyDomain domain, out _)
                           && domain == AssemblyDomain.InnoInternal;
            rows.Add(
                new RuntimeModuleInfo(
                    type.FullName ?? type.Name,
                    type.Name,
                    type.FullName ?? type.Name,
                    assembly,
                    builtIn ? "Built-in" : assembly,
                    "Started",
                    owner,
                    0,
                    [],
                    false
                )
            );
        }
    }

    private void Attach(
        Entry entry,
        Binding binding
    ) {
        entry.module = binding.create();
        Attach(entry.module, m_backends);
    }

    private void Attach(
        EngineModule module,
        RuntimeBackendSet backends
    ) {
        var context = new RuntimeContext(
            m_context.events,
            m_context.diagnostics,
            m_context.identities,
            m_context.types,
            new LifetimeScope(),
            m_context.isEditMode,
            isHost ? null : this,
            backends,
            backends.TryGet(out IRuntimeContent? content) ? content : null
        );
        module.Attach(context);
    }

    private void Release(int retain = 0)
    {
        while (m_entries.Count > retain)
        {
            Entry entry = m_entries[^1];
            try
            {
                RetireEntry(entry);
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                m_retirementFailures.Add(exception);
            }
            m_entries.RemoveAt(m_entries.Count - 1);
        }
    }

    private void RejectOrReport(
        EngineModuleDescriptor descriptor,
        string reason
    ) {
        if (descriptor.requirement == RuntimeModuleRequirement.Required)
        {
            throw new InvalidOperationException($"Required module '{descriptor.id}' cannot start: {reason}");
        }
        var diagnostic = new Diagnostic(
            "runtime.module.unavailable",
            reason,
            DiagnosticSeverity.Warning,
            semanticID: descriptor.id.value
        );
        m_startupDiagnostics.Add(diagnostic);
        m_reporter!.Publish(diagnostic);
    }

    private void Quarantine(
        Entry failed,
        Exception exception
    ) {
        var unavailable = new HashSet<string>(StringComparer.Ordinal) { failed.descriptor.id.value };
        foreach (Entry entry in m_entries)
        {
            if (entry != failed && !entry.dependencies.Any(unavailable.Contains)) continue;
            string id = entry.descriptor.id.value;
            entry.quarantined = true;
            unavailable.Add(id);
            string reason = entry == failed ? exception.ToString() : $"Dependency '{failed.descriptor.id}' failed.";
            m_reporter!.Publish(new Diagnostic("runtime.module.quarantined", reason, DiagnosticSeverity.Error, semanticID: id));
        }
    }

    private void ExecuteForward<TState>(
        Action<EngineModule, TState> action,
        TState state,
        bool output = false
    ) {
        foreach (Entry entry in m_entries)
        {
            if (entry.quarantined || output && !entry.prepared) continue;
            try
            {
                action(entry.module, state);
            }
            catch (Exception exception) when (CanIsolate(entry, exception))
            {
                Quarantine(entry, exception);
            }
        }
    }

    private void ExecuteCleanup<TState>(
        Action<EngineModule, TState> action,
        TState state,
        int count,
        bool completeOutput = false
    ) {
        List<Exception>? failures = null;
        for (int index = 0; index < count; index++)
        {
            Entry entry = m_entries[index];
            if (completeOutput && !entry.prepared) continue;
            entry.prepared = false;
            try
            {
                action(entry.module, state);
            }
            catch (Exception exception) when (CanIsolate(entry, exception))
            {
                Quarantine(entry, exception);
            }
            catch (Exception exception)
            {
                failures ??= [];
                failures.Add(exception);
            }
        }
        if (failures is not null)
        {
            throw new AggregateException("One or more runtime module phases failed.", failures);
        }
    }

    private void EnsureActive()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_stopping)
        {
            throw new InvalidOperationException("The module pipeline is retiring and cannot execute new work.");
        }
        if (!m_started)
        {
            throw new InvalidOperationException("The module pipeline has not finished startup.");
        }
    }

    private void EnsureFrame()
    {
        EnsureActive();
        if (!m_frameOpen)
        {
            throw new InvalidOperationException("No runtime module frame is active.");
        }
    }

    private static bool CanIsolate(
        Entry entry,
        Exception exception
    ) => entry.external && RetirementPendingException.Find(exception) is null;

    private static DependencyGraph<string> BuildGraph(IReadOnlyList<Binding> bindings)
    {
        var byID = new Dictionary<string, Binding>();
        foreach (Binding binding in bindings)
        {
            ArgumentNullException.ThrowIfNull(binding);
            EngineModuleDescriptor descriptor = binding.descriptor;
            if (!byID.TryAdd(descriptor.id.value, binding))
            {
                throw new InvalidOperationException($"Runtime module ID '{descriptor.id}' is duplicated.");
            }
        }
        Comparer<string> priority = Comparer<string>.Create((
            left,
            right
        ) => CompareBindings(byID[left], byID[right]));
        var graph = new DependencyGraph<string>(orderingComparer: priority);
        foreach (string id in byID.Keys)
        {
            graph.AddNode(id);
        }
        foreach (Binding binding in bindings)
        {
            foreach (RuntimeModuleID dependency in binding.descriptor.dependencies)
            {
                if (byID.ContainsKey(dependency.value))
                {
                    graph.AddDependency(binding.descriptor.id.value, dependency.value);
                }
                else if (binding.descriptor.requirement == RuntimeModuleRequirement.Required)
                {
                    throw new InvalidOperationException(
                        $"Runtime module '{binding.descriptor.id}' requires missing module '{dependency}'."
                    );
                }
            }
        }
        CheckCycle(graph);
        return graph;
    }

    private static int CompareBindings(
        Binding left,
        Binding right
    ) {
        int order = left.descriptor.order.CompareTo(right.descriptor.order);
        return order != 0
               ? order
               : StringComparer.Ordinal.Compare(left.descriptor.id.value, right.descriptor.id.value);
    }

    private static void RetireEntry(Entry entry)
    {
        entry.module?.Dispose();
        entry.module = null!;
    }

    private sealed class Entry(EngineModuleDescriptor? declaration = null)
    {
        internal EngineModuleDescriptor descriptor
        {
            get => declaration ?? throw new InvalidOperationException("Application services have no session descriptor.");
            set => declaration = value;
        }

        internal EngineModule module { get; set; } = null!;

        internal string[] dependencies { get; set; } = [];
        internal bool external { get; init; }
        internal bool deviceBound { get; init; }
        internal bool quarantined { get; set; }
        internal bool prepared { get; set; }
    }
}
