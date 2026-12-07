using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Editor.Core;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using ImGuiApi = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Shaders.ImGui;

/// <summary>
/// Hosts isolated Shader and Material images using domain-contributed preview pipelines.
/// </summary>
[EditorModule("rendering.shader-previews", order: 176)]
public sealed class ShaderPreviews : EditorModule
{
    private readonly ShaderPreviewProviders m_providers;
    private readonly IEditorPreviewService m_previews;
    private readonly EditorShaderCompilation m_compilation;
    private readonly Dictionary<Guid, State> m_states = [];
    private ulong m_frame;

    internal ShaderPreviews(
        ShaderPreviewProviders providers,
        IEditorPreviewService previews,
        EditorShaderCompilation compilation
    ) {
        m_providers = providers;
        m_previews = previews;
        m_compilation = compilation;
    }

    /// <summary>
    /// Draws detached Material overrides using its Shader's compiled contract.
    /// </summary>
    /// <param name="ownerID">
    /// Persistent document identity; no Material is retained under this identity.
    /// </param>
    /// <param name="material">
    /// Invocation-local Material values.
    /// </param>
    /// <param name="logicalSize">
    /// Positive square image size in logical pixels.
    /// </param>
    public void DrawMaterial(
        Guid ownerID,
        MaterialAsset material,
        float logicalSize
    ) {
        if (material.shader is null || material.shader.isMissing)
        {
            EditorUI.current.widgets.Hint("Preview requires an available Shader.");
            return;
        }

        try
        {
            Draw(
                ownerID,
                material,
                m_compilation.RequestArtifact(material.shader, RenderShaderVariant.FromMaterial(material)),
                logicalSize
            );
        }
        catch (Exception error) when (Recoverable(error))
        {
            EditorUI.current.widgets.Hint("Preview: " + error.Message);
        }
    }

    /// <summary>
    /// Draws a compiled draft without modifying the source Shader or its canonical runtime publication.
    /// </summary>
    /// <param name="ownerID">
    /// Persistent document identity, independent of the canonical Shader publication.
    /// </param>
    /// <param name="material">
    /// Detached defaults or overrides with the current Shader reference.
    /// </param>
    /// <param name="compilation">
    /// Isolated draft compiler result, including explicit last-good state.
    /// </param>
    /// <param name="logicalSize">
    /// Positive square image size in logical pixels.
    /// </param>
    public void Draw(
        Guid ownerID,
        MaterialAsset material,
        EditorShaderDraftCompilationSnapshot compilation,
        float logicalSize
    ) {
        if (ownerID == Guid.Empty)
        {
            throw new ArgumentException("A preview owner identity is required.", nameof(ownerID));
        }
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(compilation);
        if (!(logicalSize > 0f) || !float.IsFinite(logicalSize))
        {
            throw new ArgumentOutOfRangeException(nameof(logicalSize));
        }
        if (compilation.artifact is not { } artifact)
        {
            EditorUI.current.widgets.Hint("Preview: " + compilation.state);
            return;
        }

        if (!m_states.TryGetValue(ownerID, out State? state))
        {
            m_states.Add(ownerID, state = new("shader-preview/" + ownerID.ToString("N")));
        }
        state.frame = m_frame;
        try
        {
            ShaderDefinition definition = m_compilation.ReadDefinition(artifact);
            int pixels = Math.Clamp((int)MathF.Ceiling(logicalSize * ImGuiApi.GetWindowDpiScale()), 1, 2048);
            var context = new ShaderPreviewContext(
                new RenderPersistentResourceID(state.viewportID),
                material,
                artifact,
                definition,
                state,
                pixels,
                pixels
            );
            if (m_providers.TryRender(context, m_previews, out EditorPreviewHandle handle, out string? reason))
            {
                m_previews.Draw(handle, new Vector2(logicalSize, logicalSize));
            }
            else if (reason is not null)
            {
                EditorUI.current.widgets.Hint(reason);
                return;
            }
            else
            {
                ImGuiApi.Dummy(new Vector2(logicalSize, logicalSize));
            }
            EditorUI.current.widgets.Hint(
                compilation.usingLastGood ? "Draft preview · last-good candidate · Scene/Game unchanged" : "Isolated preview · Scene/Game unchanged"
            );
            foreach (Diagnostic error in state.errors.Values)
            {
                EditorUI.current.widgets.WrappedText(error.message);
            }
        }
        catch (Exception error) when (Recoverable(error))
        {
            EditorUI.current.widgets.Hint("Preview: " + error.Message);
        }
    }

    /// <summary>
    /// Releases this document's viewport and scoped GPU publication without touching other consumers.
    /// </summary>
    /// <param name="ownerID">
    /// Closing or disabled preview owner.
    /// </param>
    public void Release(Guid ownerID)
    {
        if (m_states.Remove(ownerID, out State? state))
        {
            m_previews.ReleaseRendered(state.viewportID);
        }
    }

    /// <summary>
    /// Advances this feature using the current runtime state.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnUpdate(EditorContext context)
    {
        m_frame++;
        foreach (Guid id in m_states.Where(pair => m_frame - pair.Value.frame > 2).Select(pair => pair.Key).ToArray())
        {
            Release(id);
        }
    }

    /// <summary>
    /// Stops this feature before its owning runtime releases the active generation.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStop(EditorContext context)
    {
        foreach (Guid id in m_states.Keys.ToArray())
        {
            Release(id);
        }
    }

    private static bool Recoverable(Exception error)
        => RetirementPendingException.Find(error) is null
           && error is InvalidOperationException or ArgumentException or FormatException;

    private sealed class State(string viewportID) : IDiagnosticReporter
    {
        internal readonly string viewportID = viewportID;
        internal readonly Dictionary<(string code, string? semanticID, Guid? objectID), Diagnostic> errors = [];
        internal ulong frame;

        /// <summary>
        /// Publishes the supplied diagnostic to the configured observers.
        /// </summary>
        /// <param name="diagnostic">
        /// The diagnostic consumed by publish; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        public void Publish(Diagnostic diagnostic) => errors[(diagnostic.code, diagnostic.semanticID, diagnostic.objectID)] = diagnostic;

        /// <summary>
        /// Resolves the requested stable identity to its current-generation value.
        /// </summary>
        /// <param name="code">
        /// The code text validated by the resolve operation.
        /// </param>
        /// <param name="semanticID">
        /// The semantic id text validated by the resolve operation.
        /// </param>
        /// <param name="objectID">
        /// The object id consumed by resolve; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        public void Resolve(
            string code,
            string? semanticID = null,
            Guid? objectID = null
        ) => errors.Remove((code, semanticID, objectID));

        /// <summary>
        /// Records errors from the current diagnostic report.
        /// </summary>
        /// <param name="diagnostics">
        /// The diagnostics consumed by replace; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        public void Replace(IEnumerable<Diagnostic> diagnostics)
        {
            errors.Clear();
            foreach (Diagnostic value in diagnostics)
            {
                Publish(value);
            }
        }
    }
}
