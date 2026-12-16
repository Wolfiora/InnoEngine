using System;
using System.Collections.Generic;
using System.IO;
using Inno.Editor.Core;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Provides the project, frame and shared capabilities for editor extensions.
/// </summary>
public sealed class EditorContext
{
    private readonly Inno.Core.Execution.CollectibleObservers<Action<EditorModule>> m_moduleStoppedObservers = new();

    /// <summary>
    /// Creates a passive editor context for one project.
    /// </summary>
    /// <param name="projectDirectory">
    /// The project root containing Assets and Library.
    /// </param>
    /// <param name="keyboard">
    /// The explicit immutable conventions selected by product composition.
    /// </param>
    /// <param name="initialLayoutDocument">
    /// An optional host-owned initial settings document, installed atomically only when
    /// <c>editor.ini</c> does not exist. Existing documents, including empty files, are preserved.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The keyboard policy is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="projectDirectory"/> is empty.
    /// </exception>
    /// <exception cref="IOException">
    /// The current document cannot be read or its initial document cannot be installed.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// The caller cannot access or initialize the project settings document.
    /// </exception>
    [ScriptingApiIgnore]
    public EditorContext(
        string projectDirectory,
        EditorKeyboardPolicy keyboard,
        string? initialLayoutDocument = null
    ) {
        if (string.IsNullOrWhiteSpace(projectDirectory))
        {
            throw new ArgumentException("A project directory is required.", nameof(projectDirectory));
        }
        ArgumentNullException.ThrowIfNull(keyboard);
        this.keyboard = keyboard;
        this.projectDirectory = Path.GetFullPath(projectDirectory);
        this.layout = new EditorLayoutSettings(this.projectDirectory, initialLayoutDocument);
        this.statistics = new EditorStatistics();
    }

    /// <summary>
    /// Gets the normalized project root directory.
    /// </summary>
    public string projectDirectory { get; }

    /// <summary>
    /// Gets the fixed host services composed for this editor workspace.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A runtime has not attached host services to this context.
    /// </exception>
    [ScriptingApiIgnore]
    public IEditorServices services
        => serviceLookup
           ?? throw new InvalidOperationException("The editor context has no attached host services.");

    /// <summary>
    /// Gets the active editor's module lookup.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A runtime has not attached a module lookup to this context.
    /// </exception>
    public IEditorModules modules
        => moduleLookup
           ?? throw new InvalidOperationException("The editor context has no attached module lookup.");

    /// <summary>
    /// Gets the action router for this editor workspace.
    /// </summary>
    [ScriptingApiIgnore]
    public IEditorActions actions => RequireInteractions();

    /// <summary>
    /// Gets the queries for this editor workspace.
    /// </summary>
    [ScriptingApiIgnore]
    public IEditorQueries queries => RequireInteractions();

    /// <summary>
    /// Gets the document service shared by the workspace's editors and actions.
    /// </summary>
    [ScriptingApiIgnore]
    public IEditorDocumentService documents => RequireInteractions().documents;

    /// <summary>
    /// Gets the workspace's shared Undo and Redo history.
    /// </summary>
    [ScriptingApiIgnore]
    public IEditorHistory history => RequireInteractions().history;

    /// <summary>
    /// Gets the module whose lifecycle callback is executing, or null outside a module callback.
    /// Host registries use this to scope contributions to their module owner.
    /// </summary>
    [ScriptingApiIgnore]
    public EditorModule? callbackModule { get; internal set; }

    /// <summary>
    /// Gets the type snapshot for the generation currently running a transition callback.
    /// </summary>
    [ScriptingApiIgnore]
    public TypeCacheSnapshot? callbackTypes { get; internal set; }

    /// <summary>
    /// Gets the immutable keyboard conventions shared by discovery, dispatch and presentation.
    /// </summary>
    [ScriptingApiIgnore]
    public EditorKeyboardPolicy keyboard { get; }

    /// <summary>
    /// Gets the frame-scoped statistics exchange used by independent editor features and viewers.
    /// </summary>
    [ScriptingApiIgnore]
    public EditorStatistics statistics { get; }

    /// <summary>
    /// Gets the absolute path of the project editor layout document.
    /// </summary>
    [ScriptingApiIgnore]
    public string layoutPath => layout.path;

    /// <summary>
    /// Gets the the active presentation layout text without editor module or panel state sections.
    /// </summary>
    [ScriptingApiIgnore]
    public string presentationLayout => layout.presentationLayout;

    /// <summary>
    /// Gets the latest immutable editor frame snapshot.
    /// </summary>
    public EditorFrame frame { get; internal set; }

    /// <summary>
    /// Gets whether any editor viewport currently owns application focus.
    /// </summary>
    public bool isFocused => frame.isFocused;

    /// <summary>
    /// Signals that a module's stop completed or failed, after any pending retirement has drained.
    /// Host registries can retire contributions scoped to that instance.
    /// </summary>
    [ScriptingApiIgnore]
    public event Action<EditorModule>? moduleStopped
    {
        add => m_moduleStoppedObservers.Add(value);
        remove => m_moduleStoppedObservers.Remove(value);
    }

    /// <summary>
    /// Gets layout section names matching an ordinal prefix.
    /// </summary>
    /// <param name="prefix">
    /// The prefix to match, or an empty string for every section.
    /// </param>
    /// <returns>
    /// A stable sorted snapshot of matching section names.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="prefix"/> is <see langword="null"/>.
    /// </exception>
    [ScriptingApiIgnore]
    public IReadOnlyList<string> GetLayoutSectionNames(string prefix = "") => layout.GetSectionNames(prefix);

    /// <summary>
    /// Tries to read one independent editor layout section snapshot.
    /// </summary>
    /// <param name="sectionName">
    /// The section name without its INI header syntax.
    /// </param>
    /// <param name="values">
    /// The copied values when the section exists.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested section exists.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="sectionName"/> is empty or cannot be represented in the layout.
    /// </exception>
    [ScriptingApiIgnore]
    public bool TryGetLayoutSection(
        string sectionName,
        out IReadOnlyDictionary<string, string> values
    ) => layout.TryGetSection(sectionName, out values);

    /// <summary>
    /// Adds or replaces one human-readable editor layout section in memory.
    /// </summary>
    /// <param name="sectionName">
    /// The section name without its INI header syntax.
    /// </param>
    /// <param name="values">
    /// The complete scalar or JSON-formatted values.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="values"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when a section name, key, or value cannot be represented in the layout.
    /// </exception>
    [ScriptingApiIgnore]
    public void SetLayoutSection(
        string sectionName,
        IEnumerable<KeyValuePair<string, string>> values
    ) => layout.SetSection(sectionName, values);

    /// <summary>
    /// Removes one editor layout section from the in-memory document.
    /// </summary>
    /// <param name="sectionName">
    /// The section name without its INI header syntax.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when an existing section was removed.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="sectionName"/> is empty or cannot be represented in the layout.
    /// </exception>
    [ScriptingApiIgnore]
    public bool RemoveLayoutSection(string sectionName) => layout.RemoveSection(sectionName);

    /// <summary>
    /// Replaces the the active presentation layout while retaining editor module and panel state sections.
    /// </summary>
    /// <param name="value">
    /// The complete layout text returned by the active presentation.
    /// </param>
    [ScriptingApiIgnore]
    public void SetPresentationLayout(string? value) => layout.SetPresentationLayout(value);

    /// <summary>
    /// Atomically saves the project editor layout when it changed.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when a changed document was written.
    /// </returns>
    /// <exception cref="IOException">
    /// Thrown when the layout document cannot be written atomically.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// Thrown when the layout document is inaccessible.
    /// </exception>
    [ScriptingApiIgnore]
    public bool SaveLayoutIfChanged() => layout.SaveIfChanged();

    /// <summary>
    /// Atomically rewrites the complete project editor layout document.
    /// </summary>
    /// <exception cref="IOException">
    /// Thrown when the layout document cannot be written atomically.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// Thrown when the layout document is inaccessible.
    /// </exception>
    [ScriptingApiIgnore]
    public void SaveLayout() => layout.Save();

    internal EditorLayoutSettings layout { get; }

    internal IEditorModules? moduleLookup { get; set; }

    internal IEditorServices? serviceLookup { get; set; }

    internal EditorInteractions? interactionHost { get; set; }

    internal void NotifyModuleStopped(EditorModule module) => m_moduleStoppedObservers.snapshot?.Invoke(module);

    internal EditorInteractions RequireInteractions()
        => interactionHost
           ?? throw new InvalidOperationException("The editor context has no attached interaction runtime.");
}
