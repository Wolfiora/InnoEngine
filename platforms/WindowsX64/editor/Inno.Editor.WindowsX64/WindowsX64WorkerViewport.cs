using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Inno.Adapter.Presentation;
using Inno.Editor.Avalonia;

namespace Inno.Editor.WindowsX64;

internal sealed class WindowsX64WorkerViewport(
    WindowsX64WorkerFrames frames,
    string viewport
) : AvaloniaWorkerOutput
{
    private AvaloniaViewportComposition? m_target;
    private WindowsX64WorkerImageStaging? m_staging;
    private (Guid sessionID, long generation) m_identity;
    private Task? m_transfer;
    private bool m_active;
    private PresentationFrame m_pending;
    private PresentationFrame? m_presented;
    private string? m_error;

    /// <inheritdoc/>
    public override bool usesComposition => true;

    /// <inheritdoc/>
    public override PresentationFrame? presentedFrame => m_presented;

    /// <inheritdoc/>
    public override string? unavailableReason => m_error;

    /// <inheritdoc/>
    public override bool TryPresent(
        Window window,
        PresentationViewportAttachment attachment,
        AvaloniaViewportComposition? composition
    ) {
        ArgumentNullException.ThrowIfNull(composition);
        (Guid, long) identity = (attachment.output.sessionID, attachment.workerGeneration);
        bool sameTarget = m_identity == identity && m_target == composition;
        if (m_transfer is { IsCompleted: false })
        {
            if (!sameTarget)
            {
                Hide();
            }
            return sameTarget && m_presented.HasValue && m_error is null;
        }
        ObserveTransfer();
        if (!sameTarget)
        {
            if (m_staging is { } previous)
            {
                m_staging = null;
                m_transfer = previous.DisposeAsync().AsTask();
            }
            m_identity = identity;
            m_target = composition;
            m_presented = null;
            m_error = null;
        }
        return Refresh();
    }

    /// <inheritdoc/>
    public override bool Refresh()
    {
        ObserveTransfer();
        if (m_target is not { } target || m_error is not null)
        {
            return false;
        }
        if (!m_active)
        {
            frames.available += OnAvailable;
            m_active = true;
        }
        if (m_transfer is not null || !target.interop.IsCompleted)
        {
            return m_presented.HasValue;
        }
        try
        {
            if (m_staging is null)
            {
                (m_staging, m_error) = WindowsX64WorkerImageStaging.Query(target.interop.GetAwaiter().GetResult());
                if (m_staging is null)
                {
                    return false;
                }
            }
            WindowsX64WorkerImageStaging staging = m_staging;
            WindowsX64WorkerFrames.Image[] images = frames.Take(m_identity.sessionID, m_identity.generation, viewport);
            if (images.Length > 0)
            {
                m_pending = images[^1].frame;
                try
                {
                    m_transfer = target.TransferAsync(surface => PresentAsync(staging, surface, images));
                }
                catch
                {
                    Release(images);
                    throw;
                }
                // An offer may have arrived while the previous surface update was in flight.
                m_transfer.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(ScheduleRefresh);
            }
        }
        catch (Exception failure)
        {
            m_error = $"Windows D3D11 presentation unavailable: {failure.Message}";
            return false;
        }
        return m_presented.HasValue;
    }

    /// <inheritdoc/>
    public override void Hide()
    {
        if (m_active)
        {
            frames.available -= OnAvailable;
            m_active = false;
        }
        ObserveTransfer();
    }

    /// <inheritdoc/>
    public override void Detach()
    {
        // The same worker can reattach after a tab or window move. Its queued
        // offers still own slots until consumed or the process retires.
        Hide();
        m_target = null;
        m_identity = default;
        m_presented = null;
        m_error = null;
        if (m_staging is { } staging)
        {
            m_staging = null;
            if (m_transfer is { IsCompleted: false } transfer)
            {
                m_transfer = RetireStagingAsync(transfer, staging);
            }
            else
            {
                m_transfer = staging.DisposeAsync().AsTask();
            }
        }
        ObserveTransfer();
    }

    /// <inheritdoc/>
    public override async Task RetireAsync()
    {
        if (m_transfer is { } transfer)
        {
            try
            {
                await transfer;
            }
            catch (Exception)
            {
                ObserveTransfer();
            }
        }
        Detach();
        if (m_transfer is { } retirement)
        {
            await retirement;
        }
    }

    /// <inheritdoc/>
    public override void Dispose() => Detach();

    private void OnAvailable(string viewportID)
    {
        if (viewportID == viewport)
        {
            ScheduleRefresh();
        }
    }

    private void ScheduleRefresh() => Dispatcher.UIThread.Post(RefreshIfActive, DispatcherPriority.Render);

    private void RefreshIfActive()
    {
        if (m_active)
        {
            Refresh();
        }
    }

    private void ObserveTransfer()
    {
        if (m_transfer is not { IsCompleted: true } transfer)
        {
            return;
        }
        m_transfer = null;
        try
        {
            transfer.GetAwaiter().GetResult();
            if (m_target is not null && m_staging is not null)
            {
                m_presented = m_pending;
            }
        }
        catch (Exception failure)
        {
            if (m_target is not null)
            {
                m_error = $"Windows D3D11 presentation unavailable: {failure.Message}";
            }
        }
    }

    private static async Task RetireStagingAsync(
        Task transfer,
        WindowsX64WorkerImageStaging staging
    ) {
        try
        {
            await transfer;
        }
        finally
        {
            await staging.DisposeAsync();
        }
    }

    private static async Task PresentAsync(
        WindowsX64WorkerImageStaging staging,
        CompositionDrawingSurface surface,
        WindowsX64WorkerFrames.Image[] images
    ) {
        try
        {
            await staging.PresentAsync(surface, images);
        }
        finally
        {
            Release(images);
        }
    }

    private static void Release(WindowsX64WorkerFrames.Image[] images)
    {
        foreach (WindowsX64WorkerFrames.Image image in images)
        {
            image.Dispose();
        }
    }
}
