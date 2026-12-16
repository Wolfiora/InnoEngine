using System;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Exposes only foundation services and owner metadata, never a complete RuntimeSession or domain service locator.
/// </summary>
public sealed class RuntimeContext
{
    private readonly IRuntimeModules? m_modules;
    private readonly IRuntimeModules? m_hostModules;
    private readonly IRuntimeBackends? m_backends;
    private readonly IRuntimeContent? m_content;

    /// <summary>
    /// Creates the explicit construction boundary for a host or session pipeline.
    /// </summary>
    /// <param name="events">
    /// The owner event dispatcher.
    /// </param>
    /// <param name="diagnostics">
    /// The shared diagnostic state owner.
    /// </param>
    /// <param name="identities">
    /// The isolated identity domain.
    /// </param>
    /// <param name="types">
    /// The active extension type catalog.
    /// </param>
    /// <param name="resources">
    /// The pipeline-owned construction lifetime.
    /// </param>
    /// <param name="isEditMode">
    /// Whether simulation belongs to an authoring session.
    /// </param>
    /// <param name="modules">
    /// The pipeline lookup during callbacks.
    /// </param>
    /// <param name="backends">
    /// Fixed platform implementations for this owner.
    /// </param>
    /// <param name="content">
    /// The content deployment, when available.
    /// </param>
    /// <param name="hostModules">
    /// Shared module lookup supplied to session callbacks by their engine host.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// A required foundation service is null.
    /// </exception>
    [ScriptingApiIgnore]
    public RuntimeContext(
        EventDispatcher events,
        DiagnosticHub diagnostics,
        IdentityAllocator identities,
        TypeCatalog types,
        LifetimeScope resources,
        bool isEditMode = false,
        IRuntimeModules? modules = null,
        IRuntimeBackends? backends = null,
        IRuntimeContent? content = null,
        IRuntimeModules? hostModules = null
    ) {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(resources);
        m_hostModules = hostModules;
        m_modules = modules;
        m_backends = backends;
        m_content = content;
        this.events = events;
        this.diagnostics = diagnostics;
        this.identities = identities;
        this.types = types;
        this.resources = resources;
        this.isEditMode = isEditMode;
    }

    /// <summary>
    /// Gets the owner-thread event dispatcher.
    /// </summary>
    public EventDispatcher events { get; }

    /// <summary>
    /// Gets the shared diagnostic state owner.
    /// </summary>
    [ScriptingApiIgnore]
    public DiagnosticHub diagnostics { get; }

    /// <summary>
    /// Gets the isolated live-object identity domain.
    /// </summary>
    [ScriptingApiIgnore]
    public IdentityAllocator identities { get; }

    /// <summary>
    /// Gets the current foundation type catalog.
    /// </summary>
    [ScriptingApiIgnore]
    public TypeCatalog types { get; }

    /// <summary>
    /// Gets resources released with this module after its stop callback.
    /// </summary>
    [ScriptingApiIgnore]
    public LifetimeScope resources { get; }

    /// <summary>
    /// Gets whether scaled simulation should be disabled for authoring.
    /// </summary>
    public bool isEditMode { get; }

    /// <summary>
    /// Gets modules, starting and tracking dependencies requested during startup.
    /// </summary>
    public IRuntimeModules modules => m_modules ?? throw new InvalidOperationException("No module owner.");

    /// <summary>
    /// Gets the shared host services. In a host callback this is the local module lookup.
    /// </summary>
    /// <remarks>
    /// Resolve services at use time. A device change or script reload can replace a provider between frames.
    /// </remarks>
    public IRuntimeModules hostModules => m_hostModules ?? throw new InvalidOperationException("No engine host is bound.");

    /// <summary>
    /// Gets fixed platform backends.
    /// </summary>
    [ScriptingApiIgnore]
    public IRuntimeBackends backends => m_backends ?? throw new InvalidOperationException("No backend owner.");

    /// <summary>
    /// Gets the content deployment for this owner.
    /// </summary>
    public IRuntimeContent content => m_content ?? throw new InvalidOperationException("No runtime content deployment.");

    /// <summary>
    /// Gets the current variable frame during frame callbacks.
    /// </summary>
    public RuntimeFrame frame { get; private set; }

    /// <summary>
    /// Gets the current fixed step during fixed updates.
    /// </summary>
    public RuntimeFixedFrame fixedFrame { get; private set; }

    internal RuntimeContext SetFrame(RuntimeFrame value)
    {
        frame = value;
        return this;
    }

    internal RuntimeContext SetFrame(RuntimeFixedFrame value)
    {
        fixedFrame = value;
        return this;
    }
}
