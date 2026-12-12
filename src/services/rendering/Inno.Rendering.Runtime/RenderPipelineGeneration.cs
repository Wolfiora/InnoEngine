using System;
using System.Collections.Generic;
using Inno.Core.Execution;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Runtime;

internal sealed class RenderPipelineGeneration : IDisposable
{
    private readonly LifetimeScope m_lifetime = new();
    private readonly List<ConfiguredFeature> m_features = [];

    internal RenderPipelineGeneration(
        long typeCacheVersion,
        RenderPipeline pipeline
    ) {
        this.typeCacheVersion = typeCacheVersion;
        this.pipeline = m_lifetime.Own(pipeline);
    }

    /// <summary>
    /// Retires features before their pipeline, preserving the remaining ownership while work is pending.
    /// </summary>
    public void Dispose() => m_lifetime.Dispose();

    internal long typeCacheVersion { get; }
    internal RenderPipeline pipeline { get; }
    internal IReadOnlyList<ConfiguredFeature> features => m_features;

    internal void AddFeature(
        RenderFeatureConfiguration configuration,
        RenderPipelineFeature feature
    ) {
        if (feature is IDisposable resource)
        {
            m_lifetime.Own(resource);
        }
        m_features.Add(new ConfiguredFeature(configuration, feature));
    }

    internal readonly record struct ConfiguredFeature(
        RenderFeatureConfiguration configuration,
        RenderPipelineFeature feature
    );
}
