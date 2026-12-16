using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Creates a request to open a panel-owned preview world.
/// </summary>
public interface IEditorPreviewPanelFactory
{
    /// <summary>
    /// Retires the previous compilation and restarts published client previews from the editing scene.
    /// The preview ID survives replacement. Scene references and in-flight captures do not.
    /// </summary>
    void RetirePreviews();

    /// <summary>
    /// Binds a detached initializer to the current host selection.
    /// </summary>
    /// <param name="context">
    /// Host selection and actions.
    /// </param>
    /// <param name="initializer">
    /// Initializer type identity.
    /// </param>
    /// <param name="initialState">
    /// Worker initialization data.
    /// </param>
    /// <param name="paused">
    /// Whether the preview starts paused.
    /// </param>
    /// <returns>
    /// A typed preview action for the panel's client.
    /// </returns>
    EditorActionRequest CreatePreview(
        EditorContext context,
        Guid initializer,
        byte[] initialState,
        bool paused
    );
}
