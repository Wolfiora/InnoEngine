using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Holds the drawing surface and its in-flight transfer for an Avalonia viewport.
/// </summary>
public sealed class AvaloniaViewportComposition
{
    private readonly Control m_host;
    private readonly CompositionDrawingSurface m_surface;
    private readonly CompositionSurfaceVisual m_visual;
    private Task? m_transfer;
    private Task? m_retirement;

    internal AvaloniaViewportComposition(
        Control host,
        CompositionVisual root
    ) {
        m_host = host;
        this.compositor = root.Compositor;
        m_surface = compositor.CreateDrawingSurface();
        this.interop = compositor.TryGetCompositionGpuInterop().AsTask();
        m_visual = compositor.CreateSurfaceVisual();
        m_visual.Surface = m_surface;
    }

    /// <summary>
    /// Gets the GPU interop for the same compositor as the drawing surface.
    /// </summary>
    public Task<ICompositionGpuInterop?> interop { get; }

    /// <summary>
    /// Starts a single frame transfer and holds the drawing surface until it finishes.
    /// </summary>
    /// <param name="transfer">
    /// The platform operation that imports and transfers the frame.
    /// </param>
    /// <returns>
    /// The completion of the platform transfer.
    /// </returns>
    public Task TransferAsync(Func<CompositionDrawingSurface, Task> transfer)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        ObjectDisposedException.ThrowIf(m_retirement is not null, this);
        if (m_transfer is { IsCompleted: false })
        {
            throw new InvalidOperationException("A viewport frame is already being transferred.");
        }
        return m_transfer = transfer(m_surface);
    }

    internal Compositor compositor { get; }
    internal Task? transfer => m_transfer;

    internal void Show(Rect region)
    {
        m_visual.Offset = new(region.X, region.Y, 0);
        m_visual.Size = new Vector(region.Width, region.Height);
        if (ElementComposition.GetElementChildVisual(m_host) != m_visual)
        {
            ElementComposition.SetElementChildVisual(m_host, m_visual);
        }
    }

    internal void Hide()
    {
        if (ElementComposition.GetElementChildVisual(m_host) == m_visual)
        {
            ElementComposition.SetElementChildVisual(m_host, null);
        }
    }

    internal Task RetireAsync() => m_retirement ??= RetireSurfaceAsync();

    private async Task RetireSurfaceAsync()
    {
        Hide();
        m_visual.Surface = null;
        try
        {
            if (m_transfer is not null)
            {
                await m_transfer;
            }
        }
        catch (Exception)
        {
            // The frame owner observes the transfer result separately from surface retirement.
        }
        finally
        {
            m_surface.Dispose();
        }
    }
}
