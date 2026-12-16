using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Rendering.Composition;
using Inno.Adapter.Presentation;
using Inno.Rendering;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaViewportPresenter(
    IRenderDevice device,
    Func<PersistentTextureHandle, RenderTextureDescriptor> describe,
    Func<RenderTextureDescriptor, AvaloniaSharedImage> allocate,
    Action flushRetirements
) : IDisposable
{
    private const int SLOT_COUNT = 3;

    private static readonly RenderPhaseID COPY_PHASE = new("inno.editor.avalonia.viewport-copy");

    private readonly Dictionary<AvaloniaViewport, View> m_views = [];
    private readonly List<Task> m_retirements = [];
    private PersistentTextureHandle m_completionTexture;
    private Task? m_retirement;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_views.Count != 0 || m_retirements.Count != 0)
        {
            throw new InvalidOperationException("The viewport presenter must retire before it is disposed.");
        }
        if (m_completionTexture.isValid)
        {
            device.DestroyTexture(m_completionTexture);
            m_completionTexture = default;
        }
    }

    internal void Draw(
        AvaloniaViewport viewport,
        PresentationTextureHandle registration,
        PersistentTextureHandle texture
    ) {
        if (!m_views.TryGetValue(viewport, out View? view))
        {
            if (ElementComposition.GetElementVisual(viewport.imageHost) is not { } root)
            {
                return;
            }
            m_views.Add(viewport, view = new View(viewport, root));
        }
        view.registration = registration;
        view.requestedSource = texture;
    }

    internal void ClearDrawRequests()
    {
        foreach (View view in m_views.Values)
        {
            view.requestedSource = default;
        }
    }

    internal void ClearDrawRequests(PresentationTextureHandle registration)
    {
        foreach (View view in m_views.Values)
        {
            if (view.registration == registration)
            {
                view.requestedSource = default;
            }
        }
    }

    internal void PrepareFrame()
    {
        m_retirements.RemoveAll(static retirement => retirement.IsCompletedSuccessfully);
        foreach ((AvaloniaViewport viewport, View view) in m_views)
        {
            AvaloniaViewportComposition composition = view.composition;
            if (!view.requestedSource.isValid)
            {
                composition.Hide();
            }
            else
            {
                composition.Show(viewport.imageRegion);
            }
            if (view.requestedSource.isValid && view.source != view.requestedSource)
            {
                RenderTextureDescriptor descriptor = describe(view.requestedSource);
                RetireSlots(view);
                view.source = view.requestedSource;
                view.descriptor = descriptor;
            }
            foreach (Slot slot in view.slots)
            {
                if (slot.copySubmitted)
                {
                    slot.copySubmitted = false;
                    slot.completion = device.BeginTextureReadback(m_completionTexture);
                }
                if (slot.completion.isValid && device.TryGetTextureReadback(slot.completion, out _))
                {
                    slot.completion = default;
                    slot.ready = true;
                }
            }

            if (!view.requestedSource.isValid || composition.transfer is { IsCompleted: false } || !composition.interop.IsCompleted)
            {
                continue;
            }
            composition.transfer?.GetAwaiter().GetResult();
            ICompositionGpuInterop interop = composition.interop.GetAwaiter().GetResult()
                                             ?? throw new NotSupportedException("GPU composition is unavailable for this Editor window.");
            Slot? latest = view.slots.Where(slot => slot.ready).MaxBy(slot => slot.sequence);
            if (latest is not null)
            {
                foreach (Slot slot in view.slots)
                {
                    slot.ready = false;
                }
                latest.presentation = composition.TransferAsync(surface => latest.image.PresentAsync(interop, surface));
                viewport.RevealImage();
            }
        }
    }

    internal void AddRenderPasses(
        RenderGraphBuilder graph,
        ulong frame
    ) {
        foreach (View view in m_views.Values)
        {
            if (!view.requestedSource.isValid || view.source != view.requestedSource
                || view.descriptor is not { } descriptor || !view.composition.interop.IsCompletedSuccessfully
                || view.composition.interop.Result is null
            ) {
                continue;
            }
            Slot? slot = view.slots.Find(static slot => slot.isAvailable);
            if (slot is null && view.slots.Count < SLOT_COUNT)
            {
                slot = new Slot(allocate(descriptor));
                view.slots.Add(slot);
            }
            if (slot is null || !slot.image.TryBeginCopy())
            {
                continue;
            }

            if (!m_completionTexture.isValid)
            {
                // BGFX has no portable submission fence. A single texel readback orders the
                // producer GPU queue without copying any viewport pixels to CPU memory.
                m_completionTexture = device.CreateTexture(
                    new RenderTextureDescriptor(1, 1, RenderTextureFormat.RGBA8, RenderTextureUsage.Readback),
                    "Avalonia viewport completion"
                );
            }
            RenderTextureHandle source = graph.ImportTexture(view.sourceName, view.source, descriptor);
            RenderTextureHandle destination = graph.ImportTexture(view.sharedImageName, slot.image.texture, slot.image.descriptor);
            var region = new RenderTextureRegion(0, 0, 0, 0, descriptor.width, descriptor.height);
            graph.AddCopyPass(
                view.copyPassName,
                COPY_PHASE,
                (source, destination, region, slot, frame),
                static (
                    copy,
                    pass
                ) =>
                {
                    pass.commands.BlitTexture(copy.source, copy.region, copy.destination, copy.region);
                    copy.slot.sequence = copy.frame;
                    copy.slot.copySubmitted = true;
                }
            ).CopyTexture(source, destination).HasSideEffect();
        }
    }

    internal void Release(AvaloniaViewport viewport)
    {
        if (m_views.Remove(viewport, out View? view))
        {
            RetireSlots(view);
            m_retirements.Add(view.composition.RetireAsync());
        }
    }

    internal Task RetireAsync() => m_retirement ??= RetirePresenterAsync();

    private async Task RetirePresenterAsync()
    {
        foreach (AvaloniaViewport viewport in m_views.Keys.ToArray())
        {
            Release(viewport);
        }
        flushRetirements();
        try
        {
            await Task.WhenAll(m_retirements);
        }
        finally
        {
            m_retirements.Clear();
        }
    }

    private void RetireSlots(View view)
    {
        foreach (Slot slot in view.slots)
        {
            if (slot.completion.isValid)
            {
                device.CancelTextureReadback(slot.completion);
            }
            m_retirements.Add(slot.image.RetireAsync(slot.presentation));
        }
        view.slots.Clear();
    }

    private sealed class View
    {
        internal readonly string sourceName;
        internal readonly string sharedImageName;
        internal readonly string copyPassName;
        internal readonly AvaloniaViewportComposition composition;
        internal readonly List<Slot> slots = [];
        internal PresentationTextureHandle registration;
        internal PersistentTextureHandle requestedSource;
        internal PersistentTextureHandle source;
        internal RenderTextureDescriptor? descriptor;

        internal View(
            AvaloniaViewport viewport,
            CompositionVisual root
        ) {
            this.sourceName = $"{viewport.id} source";
            this.sharedImageName = $"{viewport.id} shared image";
            this.copyPassName = $"Copy {viewport.id} to Avalonia";
            this.composition = new AvaloniaViewportComposition(viewport.imageHost, root);
        }
    }

    private sealed class Slot(AvaloniaSharedImage image)
    {
        internal readonly AvaloniaSharedImage image = image;
        internal Task presentation = Task.CompletedTask;
        internal bool copySubmitted;
        internal bool ready;
        internal ulong sequence;
        internal RenderTextureReadbackHandle completion;
        internal bool isAvailable => !copySubmitted && !ready && !completion.isValid && presentation.IsCompleted;
    }
}
