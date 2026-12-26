using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using Inno.Core.Execution;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Annotations;
using Inno.Editor.Core;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog : TypeRegistry<EditorExtensionCatalog.Snapshot>, IEditorModules
{
    private readonly EditorXmlDocumentation m_editorXmlDocumentation = new();
    private readonly EditorContext m_context;
    private readonly Action m_extensionsChanged;
    private readonly EditorExtensionDiagnosticPublisher m_diagnostics = new();
    private readonly EditorInteractions m_interactions;
    private readonly HashSet<string>? m_moduleIDs;
    private readonly Logger m_log;
    private readonly object[] m_hostServices;
    private readonly IEditorModules? m_remoteModules;
    private readonly EditorServiceCatalog m_services;
    private readonly EditorExtensionStateStore m_state;
    private readonly Dictionary<string, PanelState> m_panelStates = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_pendingPanelFocus = new(StringComparer.Ordinal);
    private Snapshot? m_active;
    private ActivationState? m_activation;
    private Snapshot? m_callbackGeneration;
    private Snapshot? m_staging;

    internal EditorExtensionCatalog(
        TypeCatalog types,
        EditorContext context,
        EditorInteractions interactions,
        Logger log,
        IEnumerable<object> hostServices,
        Action extensionsChanged,
        IEnumerable<string>? moduleIDs
    ) : base(types)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(extensionsChanged);
        m_moduleIDs = moduleIDs?.ToHashSet(StringComparer.Ordinal);
        m_context = context;
        m_interactions = interactions;
        m_log = log;
        ArgumentNullException.ThrowIfNull(hostServices);
        m_hostServices = hostServices
            .Select(static service => service ?? throw new ArgumentException("Host services cannot contain null.", nameof(hostServices)))
            .ToArray();
        m_remoteModules = m_hostServices.OfType<IEditorModules>().SingleOrDefault();
        m_services = new EditorServiceCatalog(interactions, m_hostServices);
        m_extensionsChanged = extensionsChanged;
        m_state = new EditorExtensionStateStore(
            context,
            log,
            m_hostServices.OfType<SerializationRegistry>().SingleOrDefault(),
            m_hostServices.OfType<SerializationContext>().SingleOrDefault()
        );
    }

    TModule IEditorModules.Get<TModule>()
        => ResolveModule(out TModule? module)
           ? module
           : throw new InvalidOperationException($"No started editor module implements '{typeof(TModule).FullName}'.");

    bool IEditorModules.TryGet<TModule>([NotNullWhen(true)] out TModule? module)
        where TModule : class
            => ResolveModule(out module, optional: true);

    internal IEditorServices services => m_services;

    internal Snapshot extensions
    {
        get
        {
            Snapshot snapshot = m_callbackGeneration ?? current;
            if (!ReferenceEquals(snapshot, m_active) && !ReferenceEquals(snapshot, m_staging))
            {
                throw new InvalidOperationException("The extension registry returned an unpublished snapshot.");
            }
            return snapshot;
        }
    }

    /// <summary>
    /// Builds a validated result from the current immutable input snapshot.
    /// </summary>
    /// <param name="types">
    /// The active type catalog generation used for extension resolution.
    /// </param>
    /// <returns>
    /// The validated snapshot that represents the completed operation.
    /// </returns>
    protected override Snapshot Build(TypeCacheSnapshot types)
    {
        CapturePanelStates();
        Type[] moduleTypes = types.GetTypesWithAttribute<EditorModuleAttribute>()
            .Select(typeRef => typeRef.Resolve(types))
            .Where(EditorExtensionActivator.CanDiscover)
            .Where(type => m_moduleIDs is null || m_moduleIDs.Contains(type.GetCustomAttribute<EditorModuleAttribute>(false)!.id))
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .ToArray();
        var moduleIDs = new HashSet<string>(StringComparer.Ordinal);
        foreach (Type type in moduleTypes)
        {
            string id = type.GetCustomAttribute<EditorModuleAttribute>(false)?.id
                        ?? throw new InvalidOperationException($"Editor module '{type.FullName}' requires an EditorModule attribute.");
            if (!moduleIDs.Add(id))
            {
                throw new InvalidOperationException($"Editor module ID '{id}' is duplicated.");
            }
        }
        var activator = new EditorExtensionActivator(
            m_context,
            m_interactions,
            types,
            moduleTypes,
            types.types.Select(typeRef => typeRef.Resolve(types)).ToArray(),
            m_services,
            m_active
        );
        foreach (Type type in moduleTypes.Where(type => !activator.CanCreate(type)))
        {
            LogError("Editor module '{0}' requires a public parameterless constructor and was not enabled.", type.FullName);
        }
        ModuleRegistration[] modules = moduleTypes
            .Where(activator.CanCreate)
            .Select(type => CreateModuleRegistration(type, activator))
            .OrderBy(static value => value.attribute.id, StringComparer.Ordinal)
            .ToArray();
        EditorMenuAttribute[] menus = ReadPlacements<EditorMenuAttribute>(types);
        EditorToolbarItemAttribute[] toolbars = ReadPlacements<EditorToolbarItemAttribute>(types);
        EditorShortcutAttribute[] shortcuts = ReadPlacements<EditorShortcutAttribute>(types);
        Type[] actionTypes = types
            .GetTypesWithAttribute<EditorActionAttribute>()
            .Select(typeRef => typeRef.Resolve(types))
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .ToArray();
        var declaredActions = new HashSet<string>(
            actionTypes.Select(static type => type.GetCustomAttribute<EditorActionAttribute>(false)!.action),
            StringComparer.Ordinal
        );
        foreach (string action in menus.Select(static placement => placement.action)
            .Concat(toolbars.Select(static placement => placement.action))
            .Concat(shortcuts.Select(static placement => placement.action))
        ) {
            if (!declaredActions.Contains(action))
            {
                throw new InvalidOperationException($"Editor presentation references undeclared action '{action}'.");
            }
        }
        ActionRegistration[] actions = actionTypes
            .Where(activator.CanCreate)
            .Select(type => CreateActionRegistration(type, activator, menus, toolbars, shortcuts))
            .ToArray();
        ValidateActions(actions);
        ValidateShortcuts(actions);
        ValidateToolbars(actions, toolbars);
        Dictionary<Type, EditorShortcutArguments> shortcutArguments = actions
            .SelectMany(static action => action.shortcuts)
            .Select(static shortcut => shortcut.arguments)
            .OfType<Type>()
            .Distinct()
            .ToDictionary(static type => type, activator.CreateExtension<EditorShortcutArguments>);
        MenuSourceRegistration[] menuSources = types
            .GetTypesWithAttribute<EditorMenuSourceAttribute>()
            .Select(typeRef => typeRef.Resolve(types))
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .Where(activator.CanCreate)
            .SelectMany(type => CreateMenuSourceRegistrations(type, activator))
            .OrderByDescending(static value => value.priority)
            .ThenBy(static value => value.type.FullName, StringComparer.Ordinal)
            .ToArray();
        DropRegistration[] drops = types.GetTypesWithAttribute<EditorDropAttribute>().Select(typeRef => typeRef.Resolve(types)).OrderBy(
            static type => type.FullName,
            StringComparer.Ordinal
        ).Where(activator.CanCreate).SelectMany(type => CreateDropRegistrations(type, activator)).ToArray();
        ValidateDrops(drops);
        PanelRegistration[] panels = types.GetTypesWithAttribute<EditorPanelAttribute>()
            .Select(typeRef => typeRef.Resolve(types))
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .Where(activator.CanCreate)
            .Select(type => CreatePanelRegistration(type, activator))
            .OrderBy(static value => value.attribute.order)
            .ThenBy(static value => value.type.FullName, StringComparer.Ordinal)
            .ToArray();
        ValidatePanels(panels);
        ValidateExtensionIDs(modules, panels);
        ModalRegistration[] modals = types.GetTypesWithAttribute<EditorModalAttribute>()
            .Select(typeRef => typeRef.Resolve(types))
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .Where(activator.CanCreate)
            .Select(type => CreateModalRegistration(type, activator))
            .OrderBy(static value => value.attribute.order)
            .ThenBy(static value => value.type.FullName, StringComparer.Ordinal)
            .ToArray();
        ValidateModals(modals);
        HistoryHandlerRegistration[] historyHandlers = types
            .GetTypesWithAttribute<EditorHistoryHandlerAttribute>()
            .Select(typeRef => typeRef.Resolve(types))
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .Where(activator.CanCreate)
            .Select(type => CreateHistoryHandlerRegistration(type, activator))
            .OrderBy(static value => value.attribute.kind, StringComparer.Ordinal)
            .ThenBy(static value => value.type.FullName, StringComparer.Ordinal)
            .ToArray();
        ValidateHistoryHandlers(historyHandlers);
        QueryRegistration[] queries = CreateQueryRegistrations(types, activator);
        Dictionary<(Type target, string property), DrawerRegistration> drawers = CreateDrawerRegistrations(types, activator);
        StateRegistration[] state = CreateStateRegistrations(modules, panels);
        return new Snapshot(
            new WeakReference<TypeCacheSnapshot>(types),
            modules,
            actions,
            menuSources,
            drops,
            panels,
            modals,
            historyHandlers,
            queries,
            drawers,
            CreateInspectorRegistrations(types, activator),
            CreateTextLanguageRegistrations(types, activator),
            CreateSceneRegistrations<EditorSceneModeAttribute, IEditorSceneMode>(
                types,
                activator,
                static value => value.id,
                static value => value.order
            ),
            CreateSceneRegistrations<EditorSceneToolAttribute, IEditorSceneTool>(
                types,
                activator,
                static value => value.id,
                static value => value.order
            ),
            state,
            activator.instances.ToArray(),
            new Dictionary<object, object[]>(activator.dependencies, ReferenceEqualityComparer.Instance),
            shortcutArguments
        );
    }

    internal bool TryGetModule<TModule>(out TModule? module)
        where TModule : class
            => TryFindModule(m_active, out module);

    internal IReadOnlyList<EditorModuleInfo> DescribeModules()
    {
        if (m_active is not { } snapshot) return [];
        List<EditorModuleInfo> rows = [];
        HashSet<string> visible = snapshot.modules
            .Where(static registration => !registration.isBuiltIn || registration.type.IsVisible)
            .Select(static registration => registration.attribute.id)
            .ToHashSet(StringComparer.Ordinal);
        int position = 0;
        foreach (ModuleRegistration registration in snapshot.modules)
        {
            Type type = registration.type;
            string id = registration.attribute.id;
            string status = snapshot.quarantinedModules.Contains(registration.module)
                            ? "Quarantined"
                            : IsModuleAvailable(snapshot, registration.module) ? "Started" : "Stopped";
            int startPosition = status == "Started" ? ++position : 0;
            if (!visible.Contains(id)) continue;
            rows.Add(
                new EditorModuleInfo(
                    id,
                    registration.authoring?.name ?? type.Name,
                    registration.authoring?.typeName ?? type.FullName ?? type.Name,
                    registration.authoring?.assembly ?? type.Assembly.GetName().Name ?? string.Empty,
                    registration.pluginID ?? (registration.isBuiltIn ? "Built-in" : "Project"),
                    status,
                    "Generation",
                    startPosition,
                    [..snapshot.moduleGraph.GetDependencies(id).Where(visible.Contains)],
                    true
                )
            );
        }
        var classifier = new AssemblyClassifier();
        foreach (object service in m_hostServices)
        {
            Type type = service.GetType();
            if (!type.IsVisible) continue;
            string assembly = type.Assembly.GetName().Name ?? string.Empty;
            bool builtIn = classifier.TryGetClassification(type.Assembly, out AssemblyDomain domain, out _)
                           && domain == AssemblyDomain.InnoInternal;
            rows.Add(
                new EditorModuleInfo(
                    type.FullName ?? type.Name,
                    type.Name,
                    type.FullName ?? type.Name,
                    assembly,
                    builtIn ? "Built-in" : assembly,
                    "Started",
                    "Host",
                    0,
                    [],
                    false
                )
            );
        }
        return rows.AsReadOnly();
    }

    internal IReadOnlyList<(string id, string name, bool isBuiltIn, string? pluginID)> GetModuleDeclarations()
        => m_active is { } snapshot
           ? snapshot.modules.Where(registration => IsModuleAvailable(snapshot, registration.module))
               .Select(static registration => (
                   registration.attribute.id,
                   registration.authoring?.name ?? registration.type.Name,
                   registration.isBuiltIn,
                   registration.pluginID
               ))
               .ToArray()
           : [];

    internal EditorModule? FindModule(string id)
        => m_active is { } snapshot
           ? snapshot.modules.FirstOrDefault(registration => (
               registration.attribute.id == id
               && IsModuleAvailable(snapshot, registration.module)
           ))?.module
           : null;

    internal IEditorTextLanguageProvider? FindTextLanguage(
        string languageID,
        out string? displayName
    ) {
        displayName = null;
        if (m_projectLanguages.TryGetValue(languageID, out TextLanguageRegistration? projected))
        {
            displayName = projected.declaration.displayName;
            return projected.provider;
        }
        if (m_active is not { } snapshot
            || !snapshot.textLanguages.TryGetValue(languageID, out TextLanguageRegistration? registration)
            || registration.provider is EditorModule module && !IsModuleAvailable(snapshot, module)
        ) {
            return null;
        }

        displayName = registration.declaration.displayName;
        return registration.provider;
    }

    internal void UpdatePanelVisibility()
    {
        Snapshot snapshot = extensions;
        UpdatePanelVisibility(snapshot, GetPanelMode(snapshot));
    }

    internal void UpdateModules()
    {
        Snapshot snapshot = extensions;
        EditorPanelModes modeBefore = GetPanelMode(snapshot);
        for (int i = 0; i < snapshot.modules.Length; i++)
        {
            ModuleRegistration registration = snapshot.modules[i];
            if (snapshot.quarantinedModules.Contains(registration.module))
            {
                continue;
            }
            try
            {
                registration.module.Update(m_context);
            }
            catch (Exception exception)
            {
                QuarantineModules(snapshot, registration);
                LogError("Editor module '{0}' failed to update and was quarantined: {1}", registration.attribute.id, exception);
                continue;
            }
            try
            {
                if (registration.module.blocksFollowingUpdates)
                {
                    break;
                }
            }
            catch (Exception exception)
            {
                snapshot.quarantinedModules.Add(registration.module);
                LogError("Editor module '{0}' failed to read its update barrier: {1}", registration.attribute.id, exception);
            }
        }

        EditorPanelModes modeAfter = GetPanelMode(snapshot);
        if (modeBefore != modeAfter)
        {
            UpdatePanelVisibility(snapshot, modeAfter);
        }
        m_state.Update(m_context.frame.totalTime, GetAvailableState(snapshot), GetAvailablePanels(snapshot));
    }

    internal void SaveState()
    {
        if (m_active is not null)
        {
            m_state.Save(GetAvailableState(m_active), GetAvailablePanels(m_active));
        }
    }

    internal void PrepareShutdown()
    {
        if (m_active is not null)
        {
            m_state.PrepareShutdown(GetAvailableState(m_active), GetAvailablePanels(m_active));
        }
    }

    internal void QuarantinePanel(
        Snapshot snapshot,
        PanelRegistration registration,
        Exception exception
    ) {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(exception);
        if (!ReferenceEquals(snapshot, m_active) || !snapshot.quarantinedPanels.Add(registration.panel))
        {
            return;
        }
        registration.panel.SetOpen(false);
        m_diagnostics.ReportPanelFailure(registration.attribute.id, exception);
        m_diagnostics.Commit();
        LogError("Editor panel '{0}' failed to draw and was quarantined: {1}", registration.attribute.id, exception);
    }

    internal void QuarantineModal(
        Snapshot snapshot,
        ModalRegistration registration,
        Exception exception
    ) {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(exception);
        if (!ReferenceEquals(snapshot, m_active) || !snapshot.quarantinedModals.Add(registration.modal))
        {
            return;
        }
        LogError("Editor modal '{0}' failed and was quarantined: {1}", registration.attribute.id, exception);
    }

    internal void Shutdown(bool saveState = true)
    {
        m_hostServices.OfType<EditorReloadCoordinator>().SingleOrDefault()?.DetachAuthoring(this);
        m_projectLanguages.Clear();
        List<Exception> failures = [];
        if (m_active is not null)
        {
            Snapshot active = m_active;
            if (saveState)
            {
                AttemptCleanup(() => m_state.PrepareShutdown(GetAvailableState(active), GetAvailablePanels(active)), failures);
            }
            AttemptCleanup(() => Deactivate(active), failures);
        }

        m_active = null;
        NotifyExtensionsChanged();
        m_diagnostics.Dispose();
        m_state.ClearDiagnostics();
        ThrowCleanupFailures(failures);
    }

    private void UpdatePanelVisibility(
        Snapshot snapshot,
        EditorPanelModes mode
    ) {
        foreach (PanelRegistration registration in snapshot.panels)
        {
            if (!snapshot.attachedPanels.Contains(registration.panel)) continue;
            bool closing = registration.panel.isClosing;
            try
            {
                string? unavailableReason = (registration.attribute.modes & mode) != 0
                                            ? null
                                            : mode == EditorPanelModes.Play
                                              ? "Only available in Edit mode."
                                              : "Only available in Play mode.";
                registration.panel.SetModeAvailability(unavailableReason);
                registration.panel.UpdateVisibility(m_context);
            }
            catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
            {
                // The generation retains the panel and retries before the next module update.
            }
            catch (Exception exception)
            {
                QuarantinePanel(snapshot, registration, exception);
                if (closing) ReportRetirementFailure(exception);
            }
        }
    }

    private ActionRegistration CreateActionRegistration(
        Type type,
        EditorExtensionActivator activator,
        EditorMenuAttribute[] menus,
        EditorToolbarItemAttribute[] toolbars,
        EditorShortcutAttribute[] shortcuts
    ) {
        EditorAction action = activator.CreateExtension<EditorAction>(type);
        EditorActionAttribute attribute = type.GetCustomAttribute<EditorActionAttribute>(false)!;
        return new ActionRegistration(
            attribute,
            type,
            action,
            action.targetType,
            action.argumentType,
            menus.Where(placement => string.Equals(placement.action, attribute.action, StringComparison.Ordinal)).ToArray(),
            action.targetType is null && action.argumentType is null
            ? toolbars.Where(placement => string.Equals(placement.action, attribute.action, StringComparison.Ordinal)).ToArray()
            : [],
            shortcuts.Where(
                placement => (
                    string.Equals(placement.action, attribute.action, StringComparison.Ordinal)
                    && (placement.arguments is null || activator.CanCreate(placement.arguments))
                )
            ).ToArray()
        );
    }

    private void LogError(
        string message,
        params object? [] arguments
    ) => m_log.Write(LogLevel.Error, message, arguments);

    private PanelRegistration CreatePanelRegistration(
        Type type,
        EditorExtensionActivator activator
    ) {
        EditorPanel panel = activator.CreateExtension<EditorPanel>(type);
        EditorPanelAttribute attribute = type.GetCustomAttribute<EditorPanelAttribute>(false)!;
        if (m_panelStates.TryGetValue(attribute.id, out PanelState state))
        {
            panel.SetOpen(state.isOpen);
            if (panel is IEditorPanelReloadState reloadable && !state.payload.IsEmpty)
            {
                reloadable.RestoreReloadState(state.payload);
            }
        }
        else
        {
            panel.SetOpen(m_state.TryGetPanelOpen(attribute.id, out bool isOpen) ? isOpen : attribute.defaultOpen);
        }

        return new PanelRegistration(attribute, type, panel, type.GetCustomAttribute<IconAttribute>(false)?.iconID);
    }

    private bool ResolveModule<TModule>(
        [NotNullWhen(true)] out TModule? module,
        bool optional = false
    ) where TModule : class
    {
        Snapshot? snapshot = m_callbackGeneration ?? m_active;
        if (snapshot is not null && m_remoteModules is not null && m_remoteModules.TryGet(out module))
        {
            return true;
        }
        string? dependent = snapshot?.starting;
        if (snapshot is null || dependent is null)
        {
            return TryFindModule(snapshot, out module);
        }
        ModuleRegistration? registration = FindModule<TModule>(snapshot, true, optional ? m_context.callbackModule : null);
        if (registration?.module is not TModule candidate)
        {
            module = null;
            return false;
        }
        snapshot.moduleGraph.AddDependency(dependent, registration.attribute.id);
        CheckCycle(snapshot.moduleGraph);
        if (!snapshot.startedModules.Contains(registration.module))
        {
            ActivateModule(snapshot, registration);
        }
        module = candidate;
        return true;
    }

    private ModuleRegistration CreateModuleRegistration(
        Type type,
        EditorExtensionActivator activator
    ) {
        var classifier = new AssemblyClassifier();
        Assembly assembly = type.Assembly;
        bool classified = classifier.TryGetClassification(assembly, out AssemblyDomain domain, out _);
        string? pluginID = null;
        if (classified && domain == AssemblyDomain.InnoPlugin)
        {
            pluginID = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(static metadata => metadata.Key == "Inno.AssetSource")?.Value
                       ?? assembly.GetName().Name;
        }
        return new ModuleRegistration(
            type.GetCustomAttribute<EditorModuleAttribute>(false)!,
            type,
            activator.CreateModule(type),
            classified && domain == AssemblyDomain.InnoInternal,
            pluginID
        );
    }

    private static void QuarantineModules(
        Snapshot snapshot,
        ModuleRegistration failed
    ) {
        // Activation sorted dependencies before their consumers, including those discovered during Start.
        var unavailable = new HashSet<string>(StringComparer.Ordinal) { failed.attribute.id };
        foreach (ModuleRegistration registration in snapshot.modules)
        {
            string id = registration.attribute.id;
            if (registration != failed && !snapshot.moduleGraph.GetDependencies(id).Any(unavailable.Contains))
            {
                continue;
            }
            unavailable.Add(id);
            snapshot.quarantinedModules.Add(registration.module);
        }
    }

    private static EditorPanelModes GetPanelMode(Snapshot snapshot)
    {
        foreach (ModuleRegistration registration in snapshot.localModules)
        {
            if (registration.isBuiltIn && registration.module is IEditorPanelModeSource source
                && IsModuleAvailable(snapshot, registration.module)
            ) {
                return source.panelMode;
            }
        }
        return EditorPanelModes.Edit;
    }

    private static IReadOnlyDictionary<string, TextLanguageRegistration> CreateTextLanguageRegistrations(
        TypeCacheSnapshot types,
        EditorExtensionActivator activator
    ) {
        var registrations = new Dictionary<string, TextLanguageRegistration>(StringComparer.Ordinal);
        foreach (Type type in types.GetTypesWithAttribute<EditorTextLanguageAttribute>()
            .Select(typeRef => typeRef.Resolve(types))
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .Where(activator.CanCreate)
        ) {
            EditorTextLanguageAttribute declaration = type.GetCustomAttribute<EditorTextLanguageAttribute>(false)!;
            if (!typeof(IEditorTextLanguage).IsAssignableFrom(type)
                && !typeof(IEditorTextSemanticLanguage).IsAssignableFrom(type)
            ) {
                throw new InvalidOperationException(
                    $"Editor language '{declaration.languageID}' on '{type.FullName}' must implement IEditorTextLanguage or IEditorTextSemanticLanguage."
                );
            }
            if (typeof(EditorModule).IsAssignableFrom(type) && !type.IsDefined(typeof(EditorModuleAttribute), false))
            {
                throw new InvalidOperationException($"Editor language module '{type.FullName}' must declare an Editor module identifier.");
            }
            if (registrations.ContainsKey(declaration.languageID))
            {
                throw new InvalidOperationException($"Multiple Editor extensions declared language '{declaration.languageID}'.");
            }
            registrations.Add(
                declaration.languageID,
                new TextLanguageRegistration(declaration, activator.CreateExtension<IEditorTextLanguageProvider>(type))
            );
        }
        return registrations;
    }

    private static bool TryFindModule<TModule>(
        Snapshot? snapshot,
        [NotNullWhen(true)] out TModule? module
    ) where TModule : class
    {
        module = snapshot is null ? null : FindModule<TModule>(snapshot, false, null)?.module as TModule;
        return module is not null;
    }

    private static ModuleRegistration? FindModule<TModule>(
        Snapshot snapshot,
        bool starting,
        EditorModule? excluded
    ) where TModule : class
    {
        ModuleRegistration? match = null;
        foreach (ModuleRegistration registration in snapshot.modules)
        {
            if (registration.module is not TModule || ReferenceEquals(registration.module, excluded)
                || snapshot.quarantinedModules.Contains(registration.module)
                || !starting && !snapshot.startedModules.Contains(registration.module)
            ) {
                continue;
            }
            if (match is not null)
            {
                throw new InvalidOperationException(
                    $"Ambiguous Editor module '{typeof(TModule)}' provided by '{match.attribute.id}' and '{registration.attribute.id}'."
                );
            }
            match = registration;
        }
        return match;
    }

    private static TPlacement[] ReadPlacements<TPlacement>(TypeCacheSnapshot types)
        where TPlacement : Attribute
            => types.GetTypesWithAttribute<TPlacement>()
                .Select(typeRef => typeRef.Resolve(types))
                .Where(EditorExtensionActivator.CanDiscover)
                .OrderBy(static type => type.FullName, StringComparer.Ordinal)
                .SelectMany(static type => type.GetCustomAttributes<TPlacement>(false))
                .ToArray();

    private static void AttemptCleanup(
        Action action,
        List<Exception> failures
    ) {
        try
        {
            action();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    private static bool IsModuleAvailable(
        Snapshot snapshot,
        EditorModule module
    ) => snapshot.startedModules.Contains(module) && !snapshot.quarantinedModules.Contains(module);

    private static StateRegistration[] GetAvailableState(Snapshot snapshot)
        => snapshot.state
            .Where(
                registration => (
                    registration.kind != StateOwnerKind.Panel
                    || !snapshot.quarantinedPanels.Contains((EditorPanel)registration.owner)
                )
            )
            .Where(
                registration => (
                    registration.kind != StateOwnerKind.Module
                    || !snapshot.quarantinedModules.Contains((EditorModule)registration.owner)
                )
            )
            .ToArray();

    private static PanelRegistration[] GetAvailablePanels(Snapshot snapshot)
        => snapshot.panels.Where(registration => !snapshot.quarantinedPanels.Contains(registration.panel)).ToArray();

    private static IEnumerable<MenuSourceRegistration> CreateMenuSourceRegistrations(
        Type type,
        EditorExtensionActivator activator
    ) {
        EditorMenuSource source = activator.CreateExtension<EditorMenuSource>(type);
        return type
            .GetCustomAttributes<EditorMenuSourceAttribute>(false)
            .Select(attribute => new MenuSourceRegistration(attribute.area, attribute.priority, type, source));
    }

    private static IEnumerable<DropRegistration> CreateDropRegistrations(
        Type type,
        EditorExtensionActivator activator
    ) {
        EditorDrop drop = activator.CreateExtension<EditorDrop>(type);
        Type sourceType = drop.sourceType;
        Type targetType = drop.targetType;
        return type
            .GetCustomAttributes<EditorDropAttribute>(false)
            .Select(attribute => new DropRegistration(sourceType, targetType, attribute.area, attribute.priority, type, drop));
    }

    private static ModalRegistration CreateModalRegistration(
        Type type,
        EditorExtensionActivator activator
    ) => new(type.GetCustomAttribute<EditorModalAttribute>(false)!, type, activator.CreateExtension<EditorModal>(type));

    private static HistoryHandlerRegistration CreateHistoryHandlerRegistration(
        Type type,
        EditorExtensionActivator activator
    ) => new(type.GetCustomAttribute<EditorHistoryHandlerAttribute>(false)!, type, activator.CreateExtension<EditorHistoryHandler>(type));
}
