using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Inno.Editor.Core;
using Inno.Extensibility.Reload;
using Inno.Scripting.Api;
using Inno.Scripting.Reload;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog : IEditorAuthoringProjection
{
    private Dictionary<string, TextLanguageRegistration> m_projectLanguages = new(StringComparer.Ordinal);

    IGenerationChange IEditorAuthoringProjection.Prepare(
        ScriptAuthoringSession session,
        AuthoringManifest manifest
    ) {
        Snapshot snapshot = extensions;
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
            var provider = new ProjectLanguage(session, manifest.revision, language.id);
            languages.Add(language.id, new TextLanguageRegistration(declaration, provider));
        }
        List<PanelRegistration> panels = [.. snapshot.hostPanels];
        foreach (AuthoringPanel panel in manifest.panels)
        {
            var attribute = new EditorPanelAttribute(panel.id, panel.title, defaultOpen: panel.defaultOpen);
            var view = new ProjectPanel(panel);
            PanelRegistration? previous = snapshot.panels.FirstOrDefault(item => item.attribute.id == panel.id);
            bool open = m_state.TryGetPanelOpen(panel.id, out bool saved) ? saved : panel.defaultOpen;
            view.SetOpen(previous?.panel.isOpen ?? open);
            panels.Add(new PanelRegistration(attribute, typeof(ProjectPanel), view, null));
        }
        PanelRegistration[] registrations = panels.ToArray();
        ValidatePanels(registrations);
        ValidateExtensionIDs(snapshot.modules, registrations);
        List<HistoryHandlerRegistration> history = [.. snapshot.historyHandlers];
        foreach (string kind in manifest.historyKinds)
        {
            var attribute = new EditorHistoryHandlerAttribute(kind);
            var handler = new ProjectHistory(session, manifest.revision, kind);
            history.Add(new HistoryHandlerRegistration(attribute, typeof(ProjectHistory), handler));
        }
        EditorHistory.HandlerUpdate handlers = m_interactions.historyHost.PrepareHandlerUpdate(CreateHistoryHandlerMap(history));
        return new ProjectChange(this, snapshot, registrations, languages, handlers);
    }

    internal void AttachAuthoring() => m_hostServices.OfType<EditorReloadCoordinator>().SingleOrDefault()?.AttachAuthoring(this);

    private sealed class ProjectChange(
        EditorExtensionCatalog catalog,
        Snapshot snapshot,
        PanelRegistration[] panels,
        Dictionary<string, TextLanguageRegistration> languages,
        EditorHistory.HandlerUpdate handlers
    ) : IGenerationChange
    {
        private readonly PanelRegistration[] m_previous = snapshot.panels;
        private readonly Dictionary<string, TextLanguageRegistration> m_languages = catalog.m_projectLanguages;

        /// <inheritdoc/>
        public void PrepareForActivation()
        {
            if (catalog.m_active != snapshot || snapshot.panels != m_previous)
            {
                throw new InvalidOperationException("The workbench changed during authoring preparation.");
            }
        }

        /// <inheritdoc/>
        public void Apply()
        {
            handlers.Activate();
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
            handlers.Complete();
            Detach(m_previous);
            catalog.NotifyExtensionsChanged();
        }

        /// <inheritdoc/>
        public void RollbackStructure()
        {
            snapshot.panels = m_previous;
            catalog.m_projectLanguages = m_languages;
            Detach(panels);
            handlers.Rollback();
        }

        /// <inheritdoc/>
        public void RestorePreviousState() => catalog.NotifyExtensionsChanged();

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

    private sealed class ProjectPanel(AuthoringPanel declaration) : EditorContentPanel
    {
        /// <inheritdoc/>
        protected override void BuildContent(
            EditorPanelContent content,
            EditorContext context
        ) {
            foreach (string label in declaration.labels)
            {
                content.AddLabel(label);
            }
        }
    }

    private sealed class ProjectLanguage(
        ScriptAuthoringSession session,
        long generation,
        string id
    ) : IEditorTextLanguage
    {
        /// <inheritdoc/>
        public long inputRevision => generation;

        /// <inheritdoc/>
        public EditorTextAnalysis Analyze(
            EditorTextSnapshot snapshot,
            CancellationToken cancellationToken
        ) {
            var draft = new AuthoringText(snapshot.documentID, snapshot.revision, snapshot.assetPath, snapshot.text);
            AuthoringSymbol[] symbols = session.AnalyzeAsync(generation, id, draft, cancellationToken).GetAwaiter().GetResult();
            EditorTextSymbol[] result = symbols.Select(static item => new EditorTextSymbol(item.name, item.description)).ToArray();
            return new EditorTextAnalysis([], result, []);
        }
    }

    private sealed class ProjectHistory(
        ScriptAuthoringSession session,
        long generation,
        string kind
    ) : EditorHistoryHandler
    {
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
            string error = Transition(change, direction, false);
            return error.Length == 0 ? EditorHistoryAvailability.Available() : EditorHistoryAvailability.Unavailable(error);
        }

        /// <inheritdoc/>
        protected override EditorHistoryResult Apply(
            EditorHistoryContext context,
            EditorHistoryChange change,
            EditorHistoryDirection direction
        ) {
            string error = Transition(change, direction, true);
            return error.Length == 0 ? EditorHistoryResult.Success() : EditorHistoryResult.Failure(error);
        }

        private string Transition(
            EditorHistoryChange change,
            EditorHistoryDirection direction,
            bool apply
        ) {
            var transition = new AuthoringTransition(change.payload.ReadBytes(), direction == EditorHistoryDirection.Redo, apply);
            return session.TransitionAsync(generation, kind, transition).GetAwaiter().GetResult();
        }
    }
}
