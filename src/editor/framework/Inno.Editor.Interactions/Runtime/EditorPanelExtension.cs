using System;
using System.Numerics;
using Inno.Core.Execution;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes one active dockable panel extension.
/// </summary>
public sealed class EditorPanelExtension
{
    private readonly Action<Exception> m_quarantine;
    private readonly Func<bool> m_takeFocusRequest;
    private readonly EditorPanel m_panel;

    internal EditorPanelExtension(
        string id,
        string title,
        int order,
        string? iconID,
        EditorPanel panel,
        Func<bool> takeFocusRequest,
        Action<Exception> quarantine
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        this.id = id;
        this.title = title;
        this.order = order;
        this.iconID = iconID;
        m_panel = panel;
        m_takeFocusRequest = takeFocusRequest;
        m_quarantine = quarantine;
    }

    /// <summary>
    /// Gets the stable panel identifier.
    /// </summary>
    public string id { get; }

    /// <summary>
    /// Gets the visible panel title.
    /// </summary>
    public string title { get; }

    /// <summary>
    /// Gets the stable panel ordering value.
    /// </summary>
    public int order { get; }

    /// <summary>
    /// Gets the declared Editor icon identifier, or null when the panel uses the host default.
    /// </summary>
    public string? iconID { get; }

    /// <summary>
    /// Gets whether this panel is open in the current extension generation.
    /// </summary>
    public bool isOpen => m_panel.isOpen;

    /// <summary>
    /// Gets whether resources from the previous visible interval have not yet retired.
    /// </summary>
    public bool isClosing => m_panel.isClosing;

    /// <summary>
    /// Gets why the current editor mode does not open interactive content, or null when the mode is supported.
    /// </summary>
    public string? modeUnavailableReason => m_panel.modeUnavailableReason;

    /// <summary>
    /// Determines whether the panel implements the selected presentation contract.
    /// </summary>
    /// <typeparam name="TPanel">
    /// The presentation contract.
    /// </typeparam>
    /// <returns>
    /// Whether the active panel implements the contract.
    /// </returns>
    public bool Supports<TPanel>()
        where TPanel : class => m_panel is TPanel;

    /// <summary>
    /// Invokes a compatible presentation through the panel's quarantine boundary.
    /// </summary>
    /// <typeparam name="TPanel">
    /// The presentation contract.
    /// </typeparam>
    /// <param name="present">
    /// The callback that borrows the active panel.
    /// </param>
    /// <returns>
    /// Whether a compatible panel completed the callback.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The callback is null.
    /// </exception>
    public bool TryPresent<TPanel>(Action<TPanel> present)
        where TPanel : class
    {
        ArgumentNullException.ThrowIfNull(present);
        if (m_panel is not TPanel panel)
        {
            return false;
        }
        try
        {
            present(panel);
            return true;
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            m_quarantine(exception);
            return false;
        }
    }

    /// <summary>
    /// Consumes a pending request to focus this panel window.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> once for each accepted focus request.
    /// </returns>
    public bool TakeFocusRequest() => m_takeFocusRequest();

    /// <summary>
    /// Safely reads the panel window-presentation policy through the active extension boundary.
    /// </summary>
    /// <param name="useWindowPadding">
    /// The requested padding policy, or the safe default when the panel is quarantined.
    /// </param>
    /// <param name="allowScrolling">
    /// The requested scrolling policy, or the safe default when the panel is quarantined.
    /// </param>
    /// <param name="initialSize">
    /// The preferred first-use floating size, or zero when native sizing is requested.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the policy was read without quarantining the panel.
    /// </returns>
    public bool TryGetWindowPresentation(
        out bool useWindowPadding,
        out bool allowScrolling,
        out Vector2 initialSize
    ) {
        try
        {
            useWindowPadding = m_panel.useWindowPadding;
            allowScrolling = m_panel.allowScrolling;
            initialSize = m_panel.initialSize;
            if (!float.IsFinite(initialSize.X) || !float.IsFinite(initialSize.Y) || initialSize.X < 0 || initialSize.Y < 0)
            {
                throw new InvalidOperationException("A panel's initial size must contain finite nonnegative dimensions.");
            }
            return true;
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            useWindowPadding = true;
            allowScrolling = true;
            initialSize = Vector2.Zero;
            m_quarantine(exception);
            return false;
        }
    }

    /// <summary>
    /// Safely draws the panel body and quarantines a failing extension instance.
    /// </summary>
    /// <param name="context">
    /// The active editor context supplied by the presentation backend.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the panel completed drawing without being quarantined.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="context"/> is <see langword="null"/>.
    /// </exception>
    public bool Draw(EditorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            m_panel.Draw(context);
            return true;
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            m_quarantine(exception);
            return false;
        }
    }
}
