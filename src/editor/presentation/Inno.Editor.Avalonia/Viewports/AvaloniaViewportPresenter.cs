using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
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
            m_views.Add(viewport, view = new View(viewport, root.Compositor));
        }
        view.registration = registration;
        view.requestedSource = texture;
        Rect region = viewport.imageRegion;
        view.visual.Offset = new(region.X, region.Y, 0);
        view.visual.Size = new Vector(region.Width, region.Height);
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
            view.visual.Opacity = view.requestedSource.isValid ? 1f : 0f;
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

            if (!view.requestedSource.isValid || view.presentation is { IsCompleted: false } || !view.interop.IsCompleted)
            {
                continue;
            }
            view.presentation?.GetAwaiter().GetResult();
            ICompositionGpuInterop interop = view.interop.GetAwaiter().GetResult()
                                             ?? throw new NotSupportedException("GPU composition is unavailable for this Editor window.");
            Slot? latest = view.slots.Where(slot => slot.ready).MaxBy(slot => slot.sequence);
            if (latest is not null)
            {
                foreach (Slot slot in view.slots)
                {
                    slot.ready = false;
                }
                latest.presentation = latest.image.PresentAsync(interop, view.surface);
                view.presentation = latest.presentation;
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
                || view.descriptor is not { } descriptor || !view.interop.IsCompletedSuccessfully
                || view.interop.Result is null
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
            if (ElementComposition.GetElementVisual(viewport.imageHost) is not null)
            {
                ElementComposition.SetElementChildVisual(viewport.imageHost, null);
            }
            view.visual.Surface = null;
            RetireSlots(view);
            m_retirements.Add(RetireSurfaceAsync(view.surface, view.presentation));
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

    private static async Task RetireSurfaceAsync(
        CompositionDrawingSurface surface,
        Task? presentation
    ) {
        try
        {
            if (presentation is not null)
            {
                await presentation;
            }
        }
        finally
        {
            surface.Dispose();
        }
    }

    private sealed class View
    {
        internal readonly string sourceName;
        internal readonly string sharedImageName;
        internal readonly string copyPassName;
        internal readonly CompositionDrawingSurface surface;
        internal readonly CompositionSurfaceVisual visual;
        internal readonly Task<ICompositionGpuInterop?> interop;
        internal readonly List<Slot> slots = [];
        internal PresentationTextureHandle registration;
        internal PersistentTextureHandle requestedSource;
        internal PersistentTextureHandle source;
        internal RenderTextureDescriptor? descriptor;
        internal Task? presentation;

        internal View(
            AvaloniaViewport viewport,
            Compositor compositor
        ) {
            this.sourceName = $"{viewport.id} source";
            this.sharedImageName = $"{viewport.id} shared image";
            this.copyPassName = $"Copy {viewport.id} to Avalonia";
            this.surface = compositor.CreateDrawingSurface();
            this.visual = compositor.CreateSurfaceVisual();
            visual.Surface = surface;
            ElementComposition.SetElementChildVisual(viewport.imageHost, visual);
            this.interop = compositor.TryGetCompositionGpuInterop().AsTask();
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
