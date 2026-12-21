using System;
using Inno.Animation;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

/// <summary>
/// Controls one editor-owned animation preview on the workspace thread.
/// </summary>
public sealed class AnimationPreview : IDisposable
{
    private readonly AnimationDocuments m_documents;
    private readonly IEditorActions m_actions;
    private readonly AnimationPreviewStart m_start;
    private readonly EditorActionClient m_client;
    private Guid m_id;

    internal AnimationPreview(
        AnimationDocuments documents,
        IEditorActions actions,
        AnimationPreviewStart start
    ) {
        m_documents = documents;
        m_actions = actions;
        m_start = start;
        m_client = actions.CreateClient();
    }

    /// <summary>
    /// Gets whether the current preview is advancing.
    /// </summary>
    public bool isPlaying => m_documents.FindPlayback(m_id)?.isPlaying == true;

    /// <summary>
    /// Gets the last sampled controller state.
    /// </summary>
    public AnimationControllerStatus status => m_documents.FindPlayback(m_id)?.status ?? default;

    /// <summary>
    /// Starts from the beginning using the captured revision.
    /// </summary>
    public void Play()
    {
        Stop();
        EditorActionResult result = m_client.Execute(m_actions.CreateRequest("animation/preview-start", m_start));
        if (result.succeeded) m_id = Guid.Parse(result.values["previewID"]);
    }

    /// <summary>
    /// Stops this view's preview without affecting other views.
    /// </summary>
    public void Stop()
    {
        if (m_id == Guid.Empty) return;
        if (m_documents.FindPlayback(m_id) is not null)
        {
            m_client.Execute(m_actions.CreateRequest("animation/preview-stop", m_id));
        }
        m_id = Guid.Empty;
    }

    /// <summary>
    /// Samples a registered animation binding.
    /// </summary>
    /// <param name="binding">
    /// Stable binding identifier.
    /// </param>
    /// <returns>
    /// The current segment, or the default value when unavailable.
    /// </returns>
    public AnimationExtensionSegment Sample(string binding) => m_documents.FindPlayback(m_id)?.Sample(binding) ?? default;

    /// <summary>
    /// Changes a parameter of the live preview.
    /// </summary>
    /// <param name="parameter">
    /// Parameter identity and value.
    /// </param>
    public void SetParameter(AnimationParameter parameter)
    {
        if (m_id == Guid.Empty) return;
        var change = new AnimationPreviewParameter { previewID = m_id, parameter = parameter };
        m_client.Execute(m_actions.CreateRequest("animation/preview-parameter", change));
    }

    /// <inheritdoc/>
    public void Dispose() => m_client.Dispose();
}
