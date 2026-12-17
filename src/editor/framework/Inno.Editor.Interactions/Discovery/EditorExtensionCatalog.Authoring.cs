using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Core.Collections;
using Inno.Editor.Core;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;
using Inno.Scripting.Reload;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog : IEditorAuthoringProjection
{
    private Dictionary<Guid, AuthoringInspector[]> m_dataInspectors = [];
    private Dictionary<string, TextLanguageRegistration> m_projectLanguages = new(StringComparer.Ordinal);

    IGenerationChange IEditorAuthoringProjection.Prepare(
        ScriptAuthoringSession session,
        AuthoringManifest manifest
    ) {
        Snapshot snapshot = extensions;
        Type Resolve(AuthoringReference field)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(field.label);
            if (!snapshot.typeSnapshot.TryGetTarget(out TypeCacheSnapshot? types))
            {
                throw new InvalidOperationException("The picker type catalog has retired.");
            }
            Type type = new TypeRef(field.assetTypeID).Resolve(types);
            if (!typeof(AssetObject).IsAssignableFrom(type))
            {
                throw new InvalidOperationException($"Unknown picker contract '{field.assetTypeID}'.");
            }
            return type;
        }

        Dictionary<Guid, AuthoringInspector[]> inspectors = manifest.inspectors
            .Where(item => item.assignmentJson is not null)
            .GroupBy(item => item.typeID)
            .ToDictionary(group => group.Key, group => group.ToArray());
        IEditorSettingProjection? projection = snapshot.localModules
            .Select(item => item.module)
            .OfType<IEditorSettingProjection>()
            .SingleOrDefault();
        if (projection is null && manifest.settings.Count > 0)
        {
            throw new InvalidOperationException("Settings require the host settings service.");
        }
        IGenerationChange? settings = projection?.Prepare(manifest.settings.Select(item => (item, Resolve(item.field))).ToArray());
        IProjectSettingProjection? settingsProjection = snapshot.localModules
            .Select(item => item.module)
            .OfType<IProjectSettingProjection>()
            .SingleOrDefault();
        IGenerationChange? projectSettings = settingsProjection?.Prepare(
            manifest.types.Where(item => item.settingID is not null && item.editorSections is { Length: > 0 })
                .Select(item => (item.settingID!, item.id, item.defaults, item.editorSections!))
                .ToArray()
        );
        ActionRegistration[] actions = ProjectActions(snapshot, session, manifest);
        QueryRegistration[] textQueries = ProjectQueries(snapshot, session, manifest);
        var languages = new Dictionary<string, TextLanguageRegistration>(StringComparer.Ordinal);
        foreach (AuthoringLanguage language in manifest.languages)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(language.id);
            ArgumentException.ThrowIfNullOrWhiteSpace(language.title);
            if (snapshot.textLanguages.ContainsKey(language.id))
            {
                throw new InvalidOperationException($"Language '{language.id}' already belongs to the host.");
            }
            var declaration = new EditorTextLanguageAttribute(language.id, language.title);
            var queries = new LanguageQueries(session, manifest.revision, language.id);
            IEditorTextLanguageProvider provider = (language.synchronous, language.semantic) switch
            {
                (true, true) => new ProjectLanguage(queries),
                (true, false) => new ImmediateLanguage(queries),
                (false, true) => new SemanticLanguage(queries),
                _ => throw new InvalidOperationException($"Language '{language.id}' has no analysis capability.")
            };
            languages.Add(language.id, new TextLanguageRegistration(declaration, provider));
        }
        List<ModuleRegistration> modules = [.. snapshot.modules[..snapshot.localModules.Length]];
        var glyphs = new HashSet<string>(StringComparer.Ordinal);
        // One request drives the entire worker graph, irrespective of its number of modules.
        long revision = manifest.revision;
        Action<EditorFrame>? advance = frame => session.AdvanceEditorFrame(
            revision,
            frame.deltaTime,
            frame.totalTime,
            frame.isFocused
        );
        foreach (AuthoringModule declaration in manifest.modules)
        {
            EditorModule module;
            if (declaration.icon is { } icon)
            {
                if (!glyphs.Add(icon.id) || manifest.types.All(type => type.id != icon.typeID))
                {
                    throw new InvalidOperationException($"Duplicate or unknown icon binding '{icon.id}'.");
                }
                IEditorIconModuleFactory factory = snapshot.localModules.Select(static item => item.module)
                    .OfType<IEditorIconModuleFactory>()
                    .Single();
                module = factory.CreateIconModule(icon.typeID, icon.id, icon.text, icon.version);
            }
            else
            {
                var project = new ProjectModule();
                if (declaration.dependencies is not null)
                {
                    project.advance = advance;
                    advance = null;
                }
                module = project;
            }
            var attribute = new EditorModuleAttribute(declaration.id) { dependencies = declaration.dependencies ?? [] };
            modules.Add(new ModuleRegistration(attribute, module.GetType(), module, false, declaration.pluginID, declaration));
        }
        List<PanelRegistration> panels = [.. snapshot.hostPanels];
        foreach (AuthoringPanel panel in manifest.panels)
        {
            var attribute = new EditorPanelAttribute(panel.id, panel.title, defaultOpen: panel.defaultOpen);
            IEditorPreviewPanelFactory? factory = panel.preview is null
                                                  ? null
                                                  : snapshot.localModules.Select(static item => item.module)
                                                      .OfType<IEditorPreviewPanelFactory>()
                                                      .Single();
            Type[] contracts = panel.references?.Select(Resolve).ToArray() ?? [];
            var view = new ProjectPanel(panel, factory, contracts);
            PanelRegistration? previous = snapshot.panels.FirstOrDefault(item => item.attribute.id == panel.id);
            bool open = m_state.TryGetPanelOpen(panel.id, out bool saved) ? saved : panel.defaultOpen;
            view.SetOpen(previous?.panel.isOpen ?? open);
            panels.Add(new PanelRegistration(attribute, typeof(ProjectPanel), view, panel.iconID));
        }
        PanelRegistration[] registrations = panels.ToArray();
        ValidatePanels(registrations);
        ValidateExtensionIDs(modules, registrations);
        List<HistoryHandlerRegistration> history = [.. snapshot.historyHandlers];
        foreach (string kind in manifest.historyKinds)
        {
            var attribute = new EditorHistoryHandlerAttribute(kind);
            var handler = new ProjectHistory(session, manifest.revision, kind);
            history.Add(new HistoryHandlerRegistration(attribute, typeof(ProjectHistory), handler));
        }
        EditorHistory.HandlerUpdate handlers = m_interactions.historyHost.PrepareHandlerUpdate(CreateHistoryHandlerMap(history));
        return new ProjectChange(
            this,
            snapshot,
            modules.ToArray(),
            registrations,
            languages,
            actions,
            textQueries,
            handlers,
            settings,
            projectSettings,
            inspectors
        );
    }

    internal void AttachAuthoring() => m_hostServices.OfType<EditorReloadCoordinator>().SingleOrDefault()?.AttachAuthoring(this);

    private sealed class ProjectModule : EditorModule
    {
        internal Action<EditorFrame>? advance { get; set; }

        /// <inheritdoc/>
        protected override void OnUpdate(EditorContext context) => advance?.Invoke(context.frame);

        /// <inheritdoc/>
        protected override void OnStop(EditorContext context) => advance = null;
    }

    private sealed class ProjectChange(
        EditorExtensionCatalog catalog,
        Snapshot snapshot,
        ModuleRegistration[] modules,
        PanelRegistration[] panels,
        Dictionary<string, TextLanguageRegistration> languages,
        ActionRegistration[] actions,
        QueryRegistration[] queries,
        EditorHistory.HandlerUpdate handlers,
        IGenerationChange? settings,
        IGenerationChange? projectSettings,
        Dictionary<Guid, AuthoringInspector[]> inspectors
    ) : IGenerationChange
    {
        private readonly Dictionary<Guid, AuthoringInspector[]> m_inspectors = catalog.m_dataInspectors;
        private readonly Guid m_generation = snapshot.generation;
        private readonly ActionRegistration[] m_previousActions = snapshot.actions;
        private readonly QueryRegistration[] m_previousQueries = snapshot.queries;
        private readonly DependencyGraph<string> m_previousGraph = snapshot.moduleGraph;
        private readonly ModuleRegistration[] m_previousModules = snapshot.modules;
        private readonly StateRegistration[] m_previousState = snapshot.state;
        private readonly PanelRegistration[] m_previous = snapshot.panels;
        private readonly Dictionary<string, TextLanguageRegistration> m_languages = catalog.m_projectLanguages;
        private bool m_transition;

        /// <inheritdoc/>
        public void PrepareForActivation()
        {
            settings?.PrepareForActivation();
            projectSettings?.PrepareForActivation();
            if (catalog.m_active != snapshot || snapshot.panels != m_previous)
            {
                throw new InvalidOperationException("The workbench changed during authoring preparation.");
            }
        }

        /// <inheritdoc/>
        public void Apply()
        {
            catalog.m_interactions.RetireClientEdit();
            catalog.m_interactions.PrepareGenerationTransition(modules.Select(item => item.module));
            m_transition = true;
            handlers.Activate();
            settings?.Apply();
            projectSettings?.Apply();
            catalog.m_dataInspectors = inspectors;
            if (m_previousModules.Length > snapshot.localModules.Length)
            {
                catalog.SaveState();
            }
            StateRegistration[] state = CreateStateRegistrations(modules[snapshot.localModules.Length..], []);
            snapshot.generation = Guid.NewGuid();
            snapshot.actions = actions;
            snapshot.queries = queries;
            snapshot.moduleGraph = CreateGraph(modules);
            foreach (ModuleRegistration local in snapshot.localModules)
            {
                string id = local.attribute.id;
                snapshot.moduleGraph.ReplaceDependencies(id, m_previousGraph.GetDependencies(id));
            }
            snapshot.modules = modules;
            snapshot.state = [.. snapshot.hostState, .. state];
            for (int index = snapshot.localModules.Length; index < modules.Length; index++)
            {
                ModuleRegistration registration = modules[index];
                catalog.m_state.RestoreModuleProperties(registration.attribute.id, registration.module);
                catalog.StartModule(snapshot, registration);
            }
            catalog.m_state.Restore(state);
            foreach (PanelRegistration registration in panels)
            {
                if (registration.panel is ProjectPanel panel)
                {
                    panel.Attach(catalog.m_context);
                    snapshot.attachedPanels.Add(panel);
                }
            }
            snapshot.panels = panels;
            catalog.m_projectLanguages = languages;
        }

        /// <inheritdoc/>
        public void Complete()
        {
            settings?.Complete();
            projectSettings?.Complete();
            handlers.Complete();
            catalog.m_interactions.CompleteGenerationTransition();
            foreach (ModuleRegistration registration in snapshot.localModules)
            {
                if (registration.module is IEditorPreviewPanelFactory factory)
                {
                    factory.RetirePreviews();
                }
            }
            Detach(m_previous);
            Stop(m_previousModules);
            catalog.NotifyExtensionsChanged();
        }

        /// <inheritdoc/>
        public void RollbackStructure()
        {
            snapshot.generation = m_generation;
            snapshot.actions = m_previousActions;
            snapshot.queries = m_previousQueries;
            snapshot.panels = m_previous;
            snapshot.moduleGraph = m_previousGraph;
            snapshot.modules = m_previousModules;
            snapshot.state = m_previousState;
            catalog.m_projectLanguages = m_languages;
            Detach(panels);
            Stop(modules);
            catalog.m_dataInspectors = m_inspectors;
            projectSettings?.RollbackStructure();
            settings?.RollbackStructure();
            handlers.Rollback();
            if (m_transition)
            {
                catalog.m_interactions.RollbackGenerationTransition();
            }
        }

        /// <inheritdoc/>
        public void RestorePreviousState()
        {
            projectSettings?.RestorePreviousState();
            settings?.RestorePreviousState();
            catalog.NotifyExtensionsChanged();
        }

        private void Stop(ModuleRegistration[] registrations)
        {
            for (int index = registrations.Length - 1; index >= snapshot.localModules.Length; index--)
            {
                ModuleRegistration registration = registrations[index];
                if (snapshot.startedModules.Remove(registration.module))
                {
                    catalog.StopModule(snapshot, registration, "authoring replacement");
                }
                snapshot.quarantinedModules.Remove(registration.module);
                ((IDisposable)registration.module).Dispose();
            }
        }

        private void Detach(PanelRegistration[] registrations)
        {
            for (int i = registrations.Length - 1; i >= 0; i--)
            {
                if (registrations[i].panel is ProjectPanel panel && snapshot.attachedPanels.Remove(panel))
                {
                    snapshot.quarantinedPanels.Remove(panel);
                    panel.Detach(catalog.m_context);
                }
            }
        }
    }

    private sealed class ProjectPanel(
        AuthoringPanel declaration,
        IEditorPreviewPanelFactory? factory,
        Type[] contracts
    ) : EditorContentPanel
    {
        /// <inheritdoc/>
        protected override bool refreshOnSelectionChange => declaration.assetEditorTypeID != Guid.Empty;

        /// <inheritdoc/>
        protected override void BuildContent(EditorContext context)
        {
            ui.assetEditorTypeID = declaration.assetEditorTypeID;
            if (declaration.preview is { } preview)
            {
                EditorActionRequest request = factory!.CreatePreview(context, preview.initializer, preview.initialState, preview.paused);
                ui.StartPreview(context.actions, request);
            }
            for (int index = 0; index < contracts.Length; index++)
            {
                AuthoringReference field = declaration.references![index];
                ui.AddAssetReference(contracts[index], field.label, null, _ => {});
            }
            foreach (string label in declaration.labels)
            {
                ui.AddLabel(label);
            }
        }
    }

    private sealed class ProjectHistory(
        ScriptAuthoringSession session,
        long generation,
        string kind
    ) : EditorHistoryHandler
    {
        /// <inheritdoc/>
        protected override bool requiresAsync => true;

        /// <inheritdoc/>
        protected override void Validate(EditorHistoryChange change)
        {
            if (change.kind != kind || session.manifest?.revision != generation)
            {
                throw new InvalidOperationException("The extension History protocol is no longer available.");
            }
        }

        /// <inheritdoc/>
        protected override EditorHistoryAvailability Query(
            EditorHistoryContext context,
            EditorHistoryChange change,
            EditorHistoryDirection direction
        ) {
            string error = TransitionAsync(change, direction, false).GetAwaiter().GetResult();
            return error.Length == 0 ? EditorHistoryAvailability.Available() : EditorHistoryAvailability.Unavailable(error);
        }

        /// <inheritdoc/>
        protected override EditorHistoryResult Apply(
            EditorHistoryContext context,
            EditorHistoryChange change,
            EditorHistoryDirection direction
        ) => EditorHistoryResult.Failure("Project history requires asynchronous Undo or Redo.");

        /// <inheritdoc/>
        protected override async ValueTask<EditorHistoryResult> ApplyAsync(
            EditorHistoryContext context,
            EditorHistoryChange change,
            EditorHistoryDirection direction
        ) {
            string error = await TransitionAsync(change, direction, true).ConfigureAwait(false);
            return error.Length == 0 ? EditorHistoryResult.Success() : EditorHistoryResult.Failure(error);
        }

        private Task<string> TransitionAsync(
            EditorHistoryChange change,
            EditorHistoryDirection direction,
            bool apply
        ) {
            var transition = new AuthoringTransition(change.payload.ReadBytes(), direction == EditorHistoryDirection.Redo, apply);
            return session.TransitionAsync(generation, kind, transition);
        }
    }
}
