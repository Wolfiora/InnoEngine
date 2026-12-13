using System.Collections.Generic;
using Inno.Rendering;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Runtime;

public sealed partial class RenderRuntime
{
    private sealed class RenderFrameScratch
    {
        internal readonly List<RenderContributorSnapshot.Entry> contributors = [];
        internal readonly List<ScheduledWork> scheduled = [];
        internal readonly Dictionary<RenderTexture, RenderTargetArtifactStatus> outputDependencies = [];
        internal readonly List<KeyValuePair<RenderPipelineAsset, GenerationCacheEntry>> generations = [];
        internal readonly List<RenderExtensionRegistry.RenderModelEntry> applicableModels = [];
        internal readonly List<RenderExtensionRegistry.RenderModelEntry> orderedModels = [];
        internal readonly List<RenderRequest> modelRequests = [];
        internal readonly RenderPresentationComposer presentation = new();
        internal readonly List<RenderOverlay> overlayCandidates = [];
        internal readonly List<RenderLayerCompositor.OverlayLayer> overlays = [];
        internal readonly List<OverlayVersionKey> staleOverlayVersions = [];

        internal void Clear()
        {
            contributors.Clear();
            scheduled.Clear();
            outputDependencies.Clear();
            generations.Clear();
            presentation.Clear();
            applicableModels.Clear();
            orderedModels.Clear();
            modelRequests.Clear();
            overlayCandidates.Clear();
            overlays.Clear();
            staleOverlayVersions.Clear();
        }
    }
}
