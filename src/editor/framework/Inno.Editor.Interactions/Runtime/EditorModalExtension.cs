using System;
using System.Numerics;
using Inno.Core.Execution;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes one active modal extension.
/// </summary>
public sealed class EditorModalExtension
{
    private readonly Action<Exception> m_quarantine;
    private readonly EditorModal m_modal;
    private bool m_isQuarantined;

    internal EditorModalExtension(
        string id,
        string title,
        int order,
        EditorModal modal,
        Action<Exception> quarantine
    ) {
        this.id = id;
        this.title = title;
        this.order = order;
        m_modal = modal;
        m_quarantine = quarantine;
    }

    /// <summary>
    /// Gets the stable modal identifier.
    /// </summary>
    public string id { get; }

    /// <summary>
    /// Gets the visible modal title.
    /// </summary>
    public string title { get; }

    /// <summary>
    /// Gets the stable modal ordering value.
    /// </summary>
    public int order { get; }

    /// <summary>
    /// Invokes a native presentation adapter within the active modal's failure boundary.
    /// </summary>
    /// <typeparam name="TModal">
    /// The supported presentation contract.
    /// </typeparam>
    /// <param name="present">
    /// The callback receiving the borrowed modal.
    /// </param>
    /// <returns>
    /// True when this extension implements the contract and the callback succeeds.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The callback is null.
    /// </exception>
    public bool TryPresent<TModal>(Action<TModal> present)
        where TModal : class
    {
        ArgumentNullException.ThrowIfNull(present);
        if (m_isQuarantined || m_modal is not TModal modal)
        {
            return false;
        }
        try
        {
            present(modal);
            return true;
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            Quarantine(exception);
            return false;
        }
    }

    /// <summary>
    /// Captures progress for a visible, active operation.
    /// </summary>
    /// <param name="progress">
    /// The operation's current display and cancellation state.
    /// </param>
    /// <returns>
    /// Whether this extension has visible progress.
    /// </returns>
    public bool TryGetProgress(out EditorModalProgress progress)
    {
        progress = default;
        if (m_isQuarantined || m_modal is not EditorProgressModal modal)
        {
            return false;
        }
        try
        {
            if (!modal.isVisible)
            {
                return false;
            }
            progress = modal.progress;
            return true;
        }
        catch (Exception exception)
        {
            Quarantine(exception);
            return false;
        }
    }

    /// <summary>
    /// Cancels the active progress operation if its displayed identity still matches.
    /// </summary>
    /// <param name="operationID">
    /// The displayed operation identity.
    /// </param>
    public void CancelProgress(long operationID)
    {
        if (m_modal is not EditorProgressModal modal
            || !TryGetProgress(out EditorModalProgress progress) || !progress.canCancel || progress.operationID != operationID
        ) {
            return;
        }
        try
        {
            modal.Cancel(operationID);
        }
        catch (Exception exception)
        {
            Quarantine(exception);
        }
    }

    /// <summary>
    /// Prepares a visible retained-content modal for native layout without advancing its button callbacks.
    /// </summary>
    /// <param name="context">
    /// The active Editor context on the owner thread.
    /// </param>
    /// <param name="availableContentSize">
    /// The current content bounds. Null defers per-frame preparation until a native window has been laid out.
    /// </param>
    /// <returns>
    /// The current controls to measure and present, or null when the extension has closed or failed.
    /// </returns>
    public EditorPanelContent? PrepareContent(
        EditorContext context,
        Vector2? availableContentSize
    ) {
        if (m_isQuarantined || m_modal is not EditorContentModal { isVisible: true } modal)
        {
            return null;
        }
        try
        {
            if (availableContentSize is { } available)
            {
                ValidateContentSize(modal.Prepare(context, available));
            }
            modal.PrepareContent(context);
            return modal.content;
        }
        catch (Exception exception)
        {
            Quarantine(exception);
            return null;
        }
    }

    /// <summary>
    /// Advances a visible retained-content modal and returns its current controls.
    /// </summary>
    /// <param name="context">
    /// The active Editor context on the owner thread.
    /// </param>
    /// <returns>
    /// The visible interval's controls, or null when this extension supplies no retained content.
    /// </returns>
    public EditorPanelContent? DrawContent(EditorContext context)
        => m_modal is EditorContentModal { isVisible: true } modal && Draw(context) ? modal.content : null;

    /// <summary>
    /// Closes the retained modal when the specified presentation still represents its current visible interval.
    /// </summary>
    /// <param name="content">
    /// The closing presentation's content identity.
    /// </param>
    public void CloseContent(EditorPanelContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (m_modal is EditorContentModal modal && ReferenceEquals(modal.content, content))
        {
            modal.Close();
        }
    }

    /// <summary>
    /// Prepares one presentation frame and quarantines callback failures within its owning presentation boundary.
    /// </summary>
    /// <param name="context">
    /// The active owner-thread context.
    /// </param>
    /// <param name="presentation">
    /// The window policy already captured for this presentation attempt.
    /// </param>
    /// <param name="availableContentSize">
    /// The bounded content size in current presentation coordinates.
    /// </param>
    /// <param name="contentSize">
    /// The measured extent, or null for explicit sizing or failed preparation.
    /// </param>
    /// <returns>
    /// True when preparation succeeded; false when this extension is quarantined.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The context is null.
    /// </exception>
    public bool TryPrepare(
        EditorContext context,
        Presentation presentation,
        Vector2 availableContentSize,
        out Vector2? contentSize
    ) {
        ArgumentNullException.ThrowIfNull(context);
        contentSize = null;
        if (m_isQuarantined)
        {
            return false;
        }
        try
        {
            contentSize = m_modal.Prepare(context, availableContentSize);
            ValidateContentSize(contentSize);
            if (presentation.initialSize.Y <= 0f && contentSize is null)
            {
                throw new InvalidOperationException("A content-sized modal must measure its current content before drawing.");
            }
            return true;
        }
        catch (Exception exception)
        {
            contentSize = null;
            Quarantine(exception);
            return false;
        }
    }

    /// <summary>
    /// Safely captures generation-local modal presentation values.
    /// </summary>
    /// <param name="presentation">
    /// The captured immutable presentation, or its default value when the modal is quarantined.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when every presentation value was read successfully.
    /// </returns>
    public bool TryGetPresentation(out Presentation presentation)
    {
        if (m_isQuarantined)
        {
            presentation = default;
            return false;
        }
        try
        {
            presentation = new Presentation(
                m_modal.isVisible,
                m_modal.blocksInteraction,
                m_modal.canMove,
                m_modal.canResize,
                m_modal.allowScrolling,
                m_modal.initialSize,
                m_modal.minimumSize
            );
            Vector2 initial = presentation.initialSize;
            Vector2 minimum = presentation.minimumSize;
            if (!float.IsFinite(initial.X) || !float.IsFinite(initial.Y) || initial.X < 0f || initial.Y < 0f
                || !float.IsFinite(minimum.X) || !float.IsFinite(minimum.Y) || minimum.X < 0f || minimum.Y < 0f
            ) {
                throw new InvalidOperationException(
                    "Modal dimensions must be finite and nonnegative; zero leaves that dimension unspecified."
                );
            }
            return true;
        }
        catch (Exception exception)
        {
            presentation = default;
            Quarantine(exception);
            return false;
        }
    }

    /// <summary>
    /// Safely draws the modal body and quarantines a failing extension instance.
    /// </summary>
    /// <param name="context">
    /// The active editor context supplied by the presentation backend.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the modal completed drawing without being quarantined.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="context"/> is <see langword="null"/>.
    /// </exception>
    public bool Draw(EditorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (m_isQuarantined)
        {
            return false;
        }
        try
        {
            m_modal.Draw(context);
            return true;
        }
        catch (Exception exception)
        {
            Quarantine(exception);
            return false;
        }
    }

    private void Quarantine(Exception exception)
    {
        m_isQuarantined = true;
        if (m_modal is EditorContentModal modal)
        {
            modal.Close();
        }
        m_quarantine(exception);
    }

    private static void ValidateContentSize(Vector2? contentSize)
    {
        if (contentSize is Vector2 size
            && (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || size.X < 0f || size.Y < 0f)
        ) {
            throw new InvalidOperationException("Modal preparation returned an invalid content extent.");
        }
    }

    /// <summary>
    /// Stores immutable modal window policy values read from one extension generation.
    /// </summary>
    public readonly record struct Presentation
    {
        /// <summary>
        /// Creates an immutable modal presentation snapshot.
        /// </summary>
        /// <param name="isVisible">
        /// Whether the modal should currently be visible.
        /// </param>
        /// <param name="blocksInteraction">
        /// Whether the modal blocks regular editor interaction.
        /// </param>
        /// <param name="canMove">
        /// Whether the modal window can be moved.
        /// </param>
        /// <param name="canResize">
        /// Whether the modal window can be resized.
        /// </param>
        /// <param name="allowScrolling">
        /// Whether the modal window owns overflow scrolling.
        /// </param>
        /// <param name="initialSize">
        /// The initial size in unscaled editor units.
        /// </param>
        /// <param name="minimumSize">
        /// The minimum size in unscaled editor units.
        /// </param>
        public Presentation(
            bool isVisible,
            bool blocksInteraction,
            bool canMove,
            bool canResize,
            bool allowScrolling,
            Vector2 initialSize,
            Vector2 minimumSize
        ) {
            this.isVisible = isVisible;
            this.blocksInteraction = blocksInteraction;
            this.canMove = canMove;
            this.canResize = canResize;
            this.allowScrolling = allowScrolling;
            this.initialSize = initialSize;
            this.minimumSize = minimumSize;
        }

        /// <summary>
        /// Gets whether the modal should currently be visible.
        /// </summary>
        public bool isVisible { get; }

        /// <summary>
        /// Gets whether the modal blocks regular editor interaction.
        /// </summary>
        public bool blocksInteraction { get; }

        /// <summary>
        /// Gets whether the modal window can be moved.
        /// </summary>
        public bool canMove { get; }

        /// <summary>
        /// Gets whether the modal window can be resized.
        /// </summary>
        public bool canResize { get; }

        /// <summary>
        /// Gets whether overflow scrolling belongs to the modal window.
        /// </summary>
        public bool allowScrolling { get; }

        /// <summary>
        /// Gets the initial size in unscaled editor units.
        /// </summary>
        public Vector2 initialSize { get; }

        /// <summary>
        /// Gets the minimum size in unscaled editor units.
        /// </summary>
        public Vector2 minimumSize { get; }
    }
}
