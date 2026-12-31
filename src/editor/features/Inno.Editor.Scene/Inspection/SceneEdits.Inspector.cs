using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;
using Inno.Scripting.Api;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Opens an isolated property editor for one selection when the author registered one.
    /// </summary>
    /// <param name="target">
    /// Exact owner from the current hierarchy.
    /// </param>
    /// <param name="property">
    /// Exact field name for a single drawer, or empty for the complete Inspector.
    /// </param>
    /// <returns>
    /// A presentation binding to dispose when its view closes, or null for standard fields.
    /// </returns>
    [ScriptingApiIgnore]
    public PropertyEditor? OpenPropertyEditor(
        SceneObjectSnapshot target,
        string property = ""
    ) {
        if (m_queries.authoringManifest is not { } manifest
            || !manifest.types.Any(type => (
                type.id == target.typeID && (property.Length == 0
                                             ? type.hasPropertyEditor
                                             : type.fields.TryGetValue(property, out var field) && field.hasDrawer)
            ))
            || m_queries.FindHierarchyTarget(target.reference) is not { isMissing: false } current
            || current.typeID != target.typeID
        ) {
            return null;
        }
        m_editorSources ??= m_workspace.pipeline.CreateSourceStore();
        return new PropertyEditor(this, current, manifest.revision, m_editorSources, property);
    }

    /// <summary>
    /// Owns the sampled fields and gesture for one isolated inspector. Process inputs serially on the Editor thread.
    /// </summary>
    public sealed class PropertyEditor : IDisposable
    {
        private readonly SceneEdits m_owner;
        private readonly SceneObjectSnapshot m_target;
        private readonly long m_generation;
        private readonly AssetSourceStore m_source;
        private readonly string m_property;
        private readonly ScenePropertyObservation? m_observation;
        private IReadOnlyList<ScenePropertySnapshot>? m_fields;
        private ElementEditorMode m_mode;
        private Guid m_revision;
        private EditorEditGesture? m_edit;
        private string? m_control;
        private bool m_disposed;

        internal PropertyEditor(
            SceneEdits owner,
            SceneObjectSnapshot target,
            long generation,
            AssetSourceStore source,
            string property
        ) {
            m_owner = owner;
            m_target = target;
            m_generation = generation;
            m_source = source;
            m_property = property;
            if (owner.m_queries.IsCurrentPlayReference(target.reference))
            {
                m_observation = owner.m_queries.ObserveProperties();
                m_observation.SetTargets([target.reference]);
            }
        }

        /// <summary>
        /// Gets the current local revision for presentation invalidation.
        /// </summary>
        public Guid revision
        {
            get
            {
                EnsureCurrent();
                if (m_observation is null)
                {
                    return m_owner.GetElementRevision(m_target.reference);
                }
                Span<byte> bytes = stackalloc byte[16];
                BinaryPrimitives.WriteInt64LittleEndian(bytes, m_generation);
                BinaryPrimitives.WriteUInt64LittleEndian(bytes[8..], m_owner.m_queries.playPropertyVersion.GetValueOrDefault());
                return new Guid(bytes);
            }
        }

        /// <summary>
        /// Processes a redraw or one author-defined interaction through the normal scene actions.
        /// </summary>
        /// <param name="input">
        /// Neutral control input, including the pointer phase.
        /// </param>
        /// <param name="cancellationToken">
        /// Signals that the view is closing.
        /// </param>
        /// <returns>
        /// Controls produced by the current plugin generation.
        /// </returns>
        public async Task<AssetEditorPage> PresentAsync(
            AssetEditorInput input,
            CancellationToken cancellationToken
        ) {
            try
            {
                EnsureCurrent();
                if (input.phase == "cancel")
                {
                    await FinishAsync(false);
                    return new AssetEditorPage([]);
                }
                if (input.phase == "press")
                {
                    if (m_control is not null)
                    {
                        throw new InvalidOperationException("A gesture is already active.");
                    }
                    m_control = input.control;
                }
                if (input.phase is "drag" or "release" && input.control != m_control)
                {
                    throw new InvalidOperationException("The original pointer binding has retired.");
                }
                if (m_fields is null || input.control.Length == 0 && m_control is null)
                {
                    m_mode = CurrentMode();
                    m_revision = revision;
                    m_fields = await m_owner.m_queries.ReadPropertiesAsync(
                        m_target.reference,
                        count: 1000,
                        cancellationToken: cancellationToken
                    );
                    if (m_property.Length != 0)
                    {
                        m_fields = m_fields.Where(static field => field.inspection.isVisible).ToArray();
                    }
                }
                EnsureCurrent(m_mode);
                ElementEditorProperty[] fields = m_fields.Select(field => new ElementEditorProperty(
                    field.inspection.name,
                    field.inspection.label,
                    field.json,
                    field.contracts.FirstOrDefault()?.kind == EditorActionValueKind.Integer,
                    field.canWrite && (m_property.Length == 0 || field.inspection.name == m_property),
                    field.json is null ? field.unavailableReason : field.readOnlyReason
                )).ToArray();
                AssetEditorPage page = await m_source.EditPropertiesAsync(
                    m_target.reference.persistentID,
                    m_target.typeID,
                    m_revision,
                    fields,
                    m_mode,
                    input,
                    m_property,
                    cancellationToken
                );
                EnsureCurrent(m_mode);
                if (page.changes is { Count: > 0 } changes)
                {
                    if (m_observation is null && m_revision != revision)
                    {
                        throw new InvalidOperationException("The selected element changed while its Inspector was editing.");
                    }
                    if (input.control.Length == 0 || changes.Count > ScriptExecutionSceneEdit.PROPERTY_LIMIT
                        || m_control is not null && input.control != m_control
                    ) {
                        throw new InvalidOperationException("Field changes require an explicit, bounded interaction.");
                    }
                    var assignments = new ScenePropertyAssignment[changes.Count];
                    int index = 0;
                    foreach ((string name, string json) in changes.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
                    {
                        int slot = Array.FindIndex(fields, field => field.name == name);
                        if (slot < 0 || !fields[slot].canWrite
                            || json is not { Length: > 0 and <= ScriptExecutionPropertyChange.VALUE_LIMIT }
                        ) {
                            throw new InvalidOperationException("Invalid or read-only field: " + name);
                        }
                        assignments[index++] = ScenePropertySelection.PropertyAssignment(m_fields[slot], json);
                    }
                    EditorActionRequest request = m_owner.m_interactions.CreateRequest(
                        SceneActionIDs.SET_PROPERTIES,
                        new ScenePropertyAssignments { assignments = assignments },
                        [m_target.reference]
                    );
                    if (m_control is not null)
                    {
                        m_edit ??= new EditorEditGesture(m_owner.m_interactions, "Change Properties");
                    }
                    EditorActionResult result = m_edit is null
                                                ? m_owner.m_interactions.Execute(request, cancellationToken)
                                                : m_edit.Execute(request);
                    await CheckResultAsync(result);
                    if (m_observation is null) m_revision = revision;
                }
                if (input.phase == "release")
                {
                    await FinishAsync(true);
                }
                return page;
            }
            catch
            {
                await FinishAsync(false);
                throw;
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            m_disposed = true;
            m_edit?.Dispose();
            m_edit = null;
            m_observation?.Dispose();
            m_fields = null;
        }

        private ElementEditorMode CurrentMode()
        {
            if (m_observation is null)
            {
                return ElementEditorMode.Edit;
            }
            return m_owner.m_workspace.playHierarchy?.session.isRunning == true ? ElementEditorMode.Play : ElementEditorMode.Pause;
        }

        private void EnsureCurrent(ElementEditorMode? expectedMode = null)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (m_owner.authoring?.revision != m_generation
                || expectedMode.HasValue && expectedMode != CurrentMode()
                || m_owner.m_queries.FindHierarchyTarget(m_target.reference)?.typeID != m_target.typeID
            ) {
                throw new InvalidOperationException("The property editor binding has retired.");
            }
        }

        private async Task FinishAsync(bool commit)
        {
            m_control = null;
            if (m_edit is { } edit)
            {
                m_edit = null;
                using (edit)
                {
                    if (edit.isActive)
                    {
                        await CheckResultAsync(commit ? edit.Commit() : edit.Cancel());
                    }
                }
            }
        }

        private static async Task CheckResultAsync(EditorActionResult result)
        {
            if (result.completion is { } completion)
            {
                result = await completion;
            }
            if (!result.succeeded)
            {
                throw new InvalidOperationException(result.message);
            }
        }
    }
}
