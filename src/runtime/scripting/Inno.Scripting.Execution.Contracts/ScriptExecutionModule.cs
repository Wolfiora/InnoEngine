using System.Collections.Generic;

namespace Inno.Scripting.Execution;

/// <summary>
/// Describes a module in an immutable execution generation.
/// </summary>
/// <param name="name">
/// The logical module identity.
/// </param>
/// <param name="primary">
/// The relative primary assembly filename.
/// </param>
/// <param name="plugin">
/// Whether the module belongs to the project's plugin closure.
/// </param>
/// <param name="editor">
/// Whether the module is Editor scoped by default.
/// </param>
/// <param name="preload">
/// Other assembly filenames loaded in this module.
/// </param>
/// <param name="upstream">
/// Earlier module identities providing dependencies.
/// </param>
/// <param name="editorScopes">
/// Assembly name overrides indicating Editor scope.
/// </param>
/// <param name="managedDependencies">
/// The names of supplied managed dependencies.
/// </param>
public sealed record ScriptExecutionModule(
    string name,
    string primary,
    bool plugin,
    bool editor,
    IReadOnlyList<string> preload,
    IReadOnlyList<string> upstream,
    IReadOnlyDictionary<string, bool> editorScopes,
    IReadOnlyList<string> managedDependencies
);
