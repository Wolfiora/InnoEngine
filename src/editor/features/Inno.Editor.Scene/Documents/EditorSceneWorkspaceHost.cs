using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Runtime;

namespace Inno.Editor.Scene;

/// <summary>
/// Owns an editor scene workspace created outside the attribute-discovered editor application.
/// </summary>
public sealed class EditorSceneWorkspaceHost : IDisposable
{
    private readonly EditorSceneWorkspace m_workspace;
    private bool m_disposed;

    /// <summary>
    /// Creates an unattached workspace over explicitly owned Edit-session services.
    /// </summary>
    /// <param name="runtimeSession">
    /// The Edit session that owns the workspace scene world.
    /// </param>
    /// <param name="assets">
    /// The authoring asset pipeline used for scene and prefab documents.
    /// </param>
    /// <param name="settings">
    /// The read-only effective project settings whose current project identity scopes discovered asset identities.
    /// </param>
    /// <param name="types">
    /// The host type catalog used for scene extension generations.
    /// </param>
    /// <param name="serialization">
    /// The host serialization registry used for scene snapshots.
    /// </param>
    /// <param name="logs">
    /// The application log router used for workspace lifecycle diagnostics.
    /// </param>
    /// <param name="selection">
    /// The optional selection coordinator used by the standalone document workspace.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a required owner is <see langword="null"/>.
    /// </exception>
    public EditorSceneWorkspaceHost(
        RuntimeSession runtimeSession,
        AssetPipeline assets,
        IProjectSettingsLookup settings,
        TypeCatalog types,
        SerializationRegistry serialization,
        LogRouter logs,
        IEditorSelectionCoordinator? selection = null
    ) {
        m_workspace = new EditorSceneWorkspace();
        m_workspace.Initialize(
            runtimeSession,
            assets,
            settings,
            types,
            serialization,
            new EditorReloadCoordinator(),
            logs,
            selection
        );
    }

    /// <summary>
    /// Gets the Edit-or-Play scene presentation and persistence boundary owned by this host.
    /// </summary>
    public IEditorSceneWorkspace workspace => GetWorkspace();

    /// <summary>
    /// Gets the Edit-or-Play rendering presentation boundary owned by this host.
    /// </summary>
    public IEditorGameScenePresentation gamePresentation => GetWorkspace();

    /// <summary>
    /// Gets the isolated Play Mode scene-session boundary owned by this host.
    /// </summary>
    public IEditorScenePlayMode playMode => GetWorkspace();

    /// <summary>
    /// Releases the workspace and any isolated scene session that it still owns.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_workspace.DisposeUnattached();
        m_disposed = true;
    }

    private EditorSceneWorkspace GetWorkspace()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return m_workspace;
    }
}
