using System;
using System.Collections.Generic;
using Inno.Assets.Pipeline;
using Inno.Scripting.Api;

namespace Inno.Scripting.Reload;

/// <summary>
/// Freezes the contributions owned by one authenticated worker.
/// </summary>
/// <param name="revision">
/// The candidate generation used to reject stale commands.
/// </param>
/// <param name="commands">
/// Action descriptions available to the workbench.
/// </param>
/// <param name="importers">
/// Import declarations routed through the asset pipeline.
/// </param>
/// <param name="types">
/// Stable type and property declarations without runtime assembly references.
/// </param>
/// <param name="panels">
/// Host-rendered panel declarations.
/// </param>
/// <param name="languages">
/// Text completion services.
/// </param>
/// <param name="historyKinds">
/// History protocols supported by the worker.
/// </param>
/// <param name="inspectors">
/// Host-rendered property captions by stable target identity.
/// </param>
/// <param name="modules">
/// Project feature configuration declarations and verified plugin ownership.
/// </param>
/// <param name="actions">
/// Targetless commands with their presentation and input requirements.
/// </param>
/// <param name="queries">
/// Read-only text query declarations.
/// </param>
/// <param name="contributors">
/// Child producers dispatched alongside parent import.
/// </param>
/// <param name="dataTypes">
/// Native source creation templates.
/// </param>
/// <param name="settings">
/// Editor settings backed by the host document.
/// </param>
/// <param name="templates">
/// Asset creation declarations and source defaults captured by this worker.
/// </param>
public sealed record AuthoringManifest(
    long revision,
    IReadOnlyList<AuthoringCommand> commands,
    IReadOnlyList<AuthoringImporter> importers,
    IReadOnlyList<AuthoringType> types,
    IReadOnlyList<AuthoringPanel> panels,
    IReadOnlyList<AuthoringLanguage> languages,
    IReadOnlyList<string> historyKinds,
    IReadOnlyList<AuthoringInspector> inspectors,
    IReadOnlyList<AuthoringModule> modules,
    IReadOnlyList<AuthoringAction> actions,
    IReadOnlyList<AuthoringTextQuery> queries,
    IReadOnlyList<AuthoringContributor> contributors,
    IReadOnlyList<AuthoringDataType> dataTypes,
    IReadOnlyList<AuthoringSetting> settings,
    IReadOnlyList<AuthoringAssetTemplate> templates
);

/// <summary>
/// Describes a project type without exposing its runtime metadata.
/// </summary>
/// <param name="id">
/// Stable type identity.
/// </param>
/// <param name="name">
/// Full display name.
/// </param>
/// <param name="properties">
/// Serialized property names and declared type names.
/// </param>
/// <param name="kind">
/// Scene role of a document type, or none for other contributions.
/// </param>
/// <param name="defaults">
/// Detached serialized defaults for a new scene element or a project setting.
/// </param>
/// <param name="settingID">
/// Stable setting key for a project setting, otherwise null.
/// </param>
/// <param name="editorSections">
/// Published setting paths or an empty array for a scene inspector. Null when no editor is registered.
/// </param>
/// <param name="allowPluginContributions">
/// Whether the isolated project setting admits contributions from exported plugins.
/// </param>
public sealed record AuthoringType(
    Guid id,
    string name,
    IReadOnlyDictionary<string, string> properties,
    AuthoringElementKind kind,
    byte[] defaults,
    string? settingID,
    string[]? editorSections = null,
    bool allowPluginContributions = false
) {
    /// <summary>
    /// Gets whether this declaration provides a detached property editor.
    /// </summary>
    public bool hasPropertyEditor { get; init; }

    /// <summary>
    /// Gets whether the element editor owns a custom Inspector layout.
    /// </summary>
    public bool presentsInspector { get; init; }

    /// <summary>
    /// Gets detached inspection constraints for supported scene properties.
    /// </summary>
    public IReadOnlyDictionary<string, AuthoringField> fields { get; init; } = new Dictionary<string, AuthoringField>();
}

/// <summary>
/// Describes one declared sibling comparison without retaining a script type.
/// </summary>
/// <param name="member">
/// Sibling name in the declaration.
/// </param>
/// <param name="comparison">
/// Inspector comparison name.
/// </param>
/// <param name="expected">
/// Invariant scalar operand or null.
/// </param>
/// <param name="hide">
/// Whether a match hides the field.
/// </param>
/// <param name="numericEnum">
/// Whether the serialized sibling uses the signed enum representation.
/// </param>
public sealed record AuthoringCondition(
    string member,
    string comparison,
    string? expected,
    bool hide,
    bool numericEnum
);

/// <summary>
/// Captures the static presentation and write restrictions of an isolated scene member.
/// </summary>
/// <param name="label">
/// Display label.
/// </param>
/// <param name="tooltip">
/// Help text.
/// </param>
/// <param name="visible">
/// Whether to show the control.
/// </param>
/// <param name="readOnly">
/// Whether detached edits are prohibited.
/// </param>
/// <param name="minimum">
/// Optional lower bound.
/// </param>
/// <param name="maximum">
/// Optional upper bound.
/// </param>
public sealed record AuthoringField(
    string label,
    string tooltip,
    bool visible,
    bool readOnly,
    double? minimum,
    double? maximum
) {
    /// <summary>
    /// Gets the ordered comparisons for this member. All must admit presentation.
    /// </summary>
    public AuthoringCondition[] conditions { get; init; } = [];

    /// <summary>
    /// Gets the ordered Inspector group captions and descriptions at this property.
    /// </summary>
    public KeyValuePair<string, string>[] headers { get; init; } = [];

    /// <summary>
    /// Gets whether this declaration requires the worker's converter generation for inspection.
    /// </summary>
    public bool usesConverter { get; init; }

    /// <summary>
    /// Gets whether the active generation supplies a drawer for this exact field.
    /// </summary>
    public bool hasDrawer { get; init; }
}

/// <summary>
/// Describes one isolated Editor configuration owner.
/// </summary>
/// <param name="id">
/// Stable configuration key.
/// </param>
/// <param name="name">
/// Unqualified module name.
/// </param>
/// <param name="pluginID">
/// Owning plugin package, or null for project code.
/// </param>
/// <param name="icon">
/// Optional font glyph binding.
/// </param>
/// <param name="typeName">
/// Full name of the implementation in the authoring worker.
/// </param>
/// <param name="assembly">
/// Simple name of the implementation assembly.
/// </param>
/// <param name="dependencies">
/// Module identifiers resolved during startup in the isolated worker. An empty array denotes a running
/// module without dependencies. Metadata-only declarations have no lifecycle and use null.
/// </param>
public sealed record AuthoringModule(
    string id,
    string name,
    string? pluginID,
    AuthoringIcon? icon,
    string typeName,
    string assembly,
    string[]? dependencies = null
);
