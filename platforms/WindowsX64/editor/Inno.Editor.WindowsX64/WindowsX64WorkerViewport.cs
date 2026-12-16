using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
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
            return sameTarget && m_presented.HasValue && m_error is null;
        }
        ObserveTransfer();
        if (!sameTarget)
        {
            if (m_identity != identity && m_identity.sessionID != Guid.Empty)
            {
                frames.Drop(m_identity.sessionID, m_identity.generation, viewport);
            }
            m_staging?.Dispose();
            m_staging = null;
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
            if (frames.Take(m_identity.sessionID, m_identity.generation, viewport) is { } image)
            {
                if (staging.GetUnavailableReason(image.frame.transfer) is { } reason)
                {
                    image.Dispose();
                    m_error = reason;
                    return false;
                }
                m_pending = image.frame;
                try
                {
                    m_transfer = target.TransferAsync(surface => PresentAsync(staging, surface, image));
                }
                catch
                {
                    image.Dispose();
                    throw;
                }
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
    public override void Hide() => ObserveTransfer();

    /// <inheritdoc/>
    public override void Detach()
    {
        if (m_identity.sessionID != Guid.Empty)
        {
            frames.Drop(m_identity.sessionID, m_identity.generation, viewport);
        }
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
                staging.Dispose();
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
    }

    /// <inheritdoc/>
    public override void Dispose() => Detach();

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
            if (m_target is not null)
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
            staging.Dispose();
        }
    }

    private static async Task PresentAsync(
        WindowsX64WorkerImageStaging staging,
        CompositionDrawingSurface surface,
        WindowsX64WorkerFrames.Image image
    ) {
        using (image)
        {
            await staging.PresentAsync(
                surface,
                image.frame,
                image.texture.DangerousGetHandle(),
                image.fence.DangerousGetHandle(),
                image.ready,
                image.released
            );
        }
    }
}
