using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Rendering;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Runtime;

internal sealed class RenderResourceService : RenderResourceProvider, IRenderResourceService, IDisposable
{
    private const ulong UNUSED_FRAME_LIMIT = 240;

    private readonly IRenderDevice m_device;
    private readonly IDiagnosticReporter m_diagnostics;
    private readonly IRenderTargetArtifactProvider? m_targetArtifacts;
    private readonly RenderResourceCache<RenderPersistentResourceID, BufferEntry> m_buffers;
    private readonly RenderResourceCache<RenderPersistentResourceID, TextureEntry> m_textures;
    private readonly RenderResourceCache<RenderPersistentResourceID, GraphicsPipelineEntry> m_graphicsPipelines;
    private readonly RenderResourceCache<RenderPersistentResourceID, ComputePipelineEntry> m_computePipelines;
    private readonly RenderGeometryOwner m_geometry;
    private readonly RenderMaterialOwner m_materials;
    private readonly RenderReadbackOwner m_readbacks;
    private readonly HashSet<RenderPersistentResourceID> m_pendingReleases = [];
    private bool m_mutationAllowed;
    private bool m_graphResourcesBorrowed;
    private RenderTargetArtifactStatus m_outputDependencies;
    private ulong m_frameIndex;
    private bool m_disposed;
    private RenderRetirementQueue? m_retirement;
    private RenderRetirementQueue? m_failedAllocation;

    internal RenderResourceService(
        IRenderDevice device,
        IDiagnosticReporter diagnostics,
        IRenderTargetArtifactProvider? targetArtifacts,
        RenderResourceLimits limits
    ) {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(diagnostics);
        m_device = device;
        m_diagnostics = diagnostics;
        m_targetArtifacts = targetArtifacts;
        Func<bool> deferRetirement = () => m_graphResourcesBorrowed;
        m_readbacks = new(device, limits.pendingReadbacks);
        m_buffers = new(entry => m_device.DestroyBuffer(entry.handle), limits.resourcesPerKind, deferRetirement);
        m_textures = new(entry => m_device.DestroyTexture(entry.handle), limits.resourcesPerKind, deferRetirement);
        m_graphicsPipelines = new(entry => m_device.DestroyGraphicsPipeline(entry.handle), limits.resourcesPerKind, deferRetirement);
        m_computePipelines = new(entry => m_device.DestroyComputePipeline(entry.handle), limits.resourcesPerKind, deferRetirement);
        m_geometry = new(device, diagnostics, limits.resourcesPerKind, deferRetirement);
        m_materials = new(
            device,
            diagnostics,
            targetArtifacts,
            TryResolveTextureArtifact,
            ObserveOutputDependency,
            limits.resourcesPerKind,
            deferRetirement
        );
    }

    /// <summary>
    /// Gets the immutable feature and limit set reported by the active graphics backend.
    /// </summary>
    public GraphicsCapabilities capabilities => m_device.capabilities;

    /// <summary>
    /// Validates a compiled shader artifact against the current graphics device.
    /// </summary>
    /// <param name="artifact">
    /// The resolved immutable artifact payload returned to the caller.
    /// </param>
    public void ValidateShaderArtifact(RenderShaderArtifact artifact)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(artifact);
        if (!m_mutationAllowed)
        {
            throw new InvalidOperationException("Shader artifact validation requires an open frame before graph execution.");
        }
        m_materials.ValidateArtifact(artifact);
    }

    /// <summary>
    /// Creates runtime pipeline and binding resources for the material before first use.
    /// </summary>
    /// <param name="material">
    /// The material consumed by prewarm material; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The selected variant's available, pending, unavailable, or failed target artifact state.
    /// </returns>
    public RenderTargetArtifactStatus PrewarmMaterial(MaterialAsset material)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(material);
        ShaderAsset shader = material.shader
                             ?? throw new ArgumentException("A material must reference a shader before prewarming.", nameof(material));
        RenderShaderVariant variant = RenderShaderVariant.FromMaterial(material);
        if (m_targetArtifacts is null)
        {
            throw new InvalidOperationException("No render target artifact provider is configured for this runtime.");
        }
        return m_targetArtifacts.GetShaderArtifact(shader, variant, m_device.capabilities, out _);
    }

    /// <summary>
    /// Creates runtime GPU resources for the texture before its first render use.
    /// </summary>
    /// <param name="texture">
    /// The texture consumed by prewarm texture; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public void PrewarmTexture(TextureAsset texture)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(texture);
        PrewarmTextureArtifact(texture.GetTextureArtifactReference());
    }

    /// <summary>
    /// Queues target conversion for one stable texture artifact slot.
    /// </summary>
    /// <param name="texture">
    /// Stable artifact reference to prepare.
    /// </param>
    public void PrewarmTextureArtifact(RenderTextureArtifactReference texture)
    {
        ThrowIfDisposed();
        if (texture.assetID == Guid.Empty || string.IsNullOrWhiteSpace(texture.slot.id))
        {
            throw new ArgumentException("A valid texture artifact reference is required.", nameof(texture));
        }
        if (m_targetArtifacts is null)
        {
            throw new InvalidOperationException("No render target artifact provider is configured for this runtime.");
        }
        if (!TryGetResidentTexture(texture, out _, out _))
        {
            _ = m_targetArtifacts.GetTextureArtifact(texture, out _);
        }
    }

    /// <summary>
    /// Acquires caller-owned access to buffer until the returned lifetime is released.
    /// </summary>
    /// <param name="id">
    /// The stable identity used to locate the requested value.
    /// </param>
    /// <param name="revision">
    /// The revision consumed by acquire buffer; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="descriptor">
    /// The descriptor consumed by acquire buffer; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="initialData">
    /// The initial data consumed by acquire buffer; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="name">
    /// The human-readable name used for presentation and diagnostics.
    /// </param>
    /// <returns>
    /// The validated persistent buffer handle that represents the completed operation.
    /// </returns>
    public PersistentBufferHandle AcquireBuffer(
        RenderPersistentResourceID id,
        long revision,
        PersistentBufferDescriptor descriptor,
        ReadOnlyMemory<byte> initialData,
        string name
    ) {
        ThrowIfDisposed();
        RequireID(id);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (m_buffers.TryGetValue(id, out BufferEntry? current)
            && current.revision == revision
            && BufferDescriptorsEqual(current.descriptor, descriptor)
        ) {
            current.lastUsedFrame = m_frameIndex;
            return current.handle;
        }

        m_buffers.RequireCapacity(id);
        PersistentBufferHandle candidate = m_device.CreateBuffer(descriptor, initialData.Span, name);
        var replacement = new BufferEntry(candidate, descriptor, revision, m_frameIndex);
        m_buffers.Replace(id, replacement);
        m_buffers.Drain();
        return candidate;
    }

    /// <summary>
    /// Acquires caller-owned access to texture until the returned lifetime is released.
    /// </summary>
    /// <param name="id">
    /// The stable identity used to locate the requested value.
    /// </param>
    /// <param name="revision">
    /// The revision consumed by acquire texture; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="descriptor">
    /// The descriptor consumed by acquire texture; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="subresources">
    /// The subresources consumed by acquire texture; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="name">
    /// The human-readable name used for presentation and diagnostics.
    /// </param>
    /// <returns>
    /// The validated persistent texture handle that represents the completed operation.
    /// </returns>
    public PersistentTextureHandle AcquireTexture(
        RenderPersistentResourceID id,
        long revision,
        RenderTextureDescriptor descriptor,
        IReadOnlyList<RenderTextureSubresourceData> subresources,
        string name
    ) {
        ThrowIfDisposed();
        RequireID(id);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(subresources);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (subresources.Count == 0)
        {
            throw new ArgumentException("A raw texture requires at least one subresource upload.", nameof(subresources));
        }
        if (m_textures.TryGetValue(id, out TextureEntry? current)
            && current.kind == TextureEntryKind.Raw
            && current.revision == revision
            && descriptor.Equals(current.descriptor)
        ) {
            current.lastUsedFrame = m_frameIndex;
            return current.handle;
        }

        m_textures.RequireCapacity(id);
        PersistentTextureHandle candidate = m_device.CreateTexture(descriptor, name);
        try
        {
            foreach (RenderTextureSubresourceData subresource in subresources)
            {
                if (subresource.mipLevel >= descriptor.mipCount
                    || (subresource.mipLevel < descriptor.mipCount
                        && subresource.arrayLayer
                           >= descriptor.GetSubresourceLayerCount(subresource.mipLevel))
                ) {
                    throw new ArgumentException(
                        "A texture upload addresses a mip or layer outside its descriptor.",
                        nameof(subresources)
                    );
                }
                m_device.UpdateTexture(candidate, subresource.data.Span, subresource.mipLevel, subresource.arrayLayer);
            }
        }
        catch (Exception failure)
        {
            DiscardAllocation(() => m_device.DestroyTexture(candidate), failure);
            throw;
        }

        var replacement = new TextureEntry(candidate, TextureEntryKind.Raw, descriptor, revision, m_frameIndex);
        m_textures.Replace(id, replacement);
        m_textures.Drain();
        return candidate;
    }

    /// <summary>
    /// Acquires caller-owned access to ktx texture until the returned lifetime is released.
    /// </summary>
    /// <param name="id">
    /// The stable identity used to locate the requested value.
    /// </param>
    /// <param name="revision">
    /// The revision consumed by acquire ktx texture; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="containerData">
    /// The container data consumed by acquire ktx texture; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="sRgb">
    /// Whether s rgb behavior is enabled while acquire ktx texture executes.
    /// </param>
    /// <param name="name">
    /// The human-readable name used for presentation and diagnostics.
    /// </param>
    /// <returns>
    /// The validated persistent texture handle that represents the completed operation.
    /// </returns>
    public PersistentTextureHandle AcquireKtxTexture(
        RenderPersistentResourceID id,
        long revision,
        ReadOnlyMemory<byte> containerData,
        bool sRgb,
        string name
    ) {
        ThrowIfDisposed();
        RequireID(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (containerData.IsEmpty)
        {
            throw new ArgumentException("A KTX resource cannot be empty.", nameof(containerData));
        }
        if (m_textures.TryGetValue(id, out TextureEntry? current)
            && current.kind == TextureEntryKind.Ktx
            && current.revision == revision
            && current.sRgb == sRgb
        ) {
            current.lastUsedFrame = m_frameIndex;
            return current.handle;
        }

        m_textures.RequireCapacity(id);
        PersistentTextureHandle candidate = m_device.CreateTexture(
            RenderTextureContainer.Ktx,
            containerData.Span,
            sRgb,
            name
        );
        var replacement = new TextureEntry(
            candidate,
            TextureEntryKind.Ktx,
            descriptor: null,
            revision,
            m_frameIndex,
            sRgb
        );
        m_textures.Replace(id, replacement);
        m_textures.Drain();
        return candidate;
    }

    /// <summary>
    /// Updates texture state from the current authoritative inputs.
    /// </summary>
    /// <param name="texture">
    /// The texture consumed by update texture; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="region">
    /// The region consumed by update texture; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="data">
    /// The complete immutable byte payload consumed by this operation.
    /// </param>
    public void UpdateTexture(
        PersistentTextureHandle texture,
        RenderTextureRegion region,
        ReadOnlyMemory<byte> data
    ) {
        ThrowIfDisposed();
        if (!texture.isValid)
        {
            throw new ArgumentException("A valid persistent texture is required.", nameof(texture));
        }
        if (data.IsEmpty)
        {
            throw new ArgumentException("Texture update data cannot be empty.", nameof(data));
        }
        m_device.UpdateTextureRegion(texture, region, data.Span);
    }

    /// <summary>
    /// Reads and validates the texture async value from its authoritative source.
    /// </summary>
    /// <param name="texture">
    /// The texture consumed by read texture async; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="mipLevel">
    /// The mip level consumed by read texture async; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="cancellationToken">
    /// The token that cancels the operation before it commits.
    /// </param>
    /// <returns>
    /// An asynchronous operation that completes after all requested work has finished.
    /// </returns>
    public ValueTask<RenderTextureReadbackResult> ReadTextureAsync(
        PersistentTextureHandle texture,
        int mipLevel = 0,
        CancellationToken cancellationToken = default
    ) {
        ThrowIfDisposed();
        return m_readbacks.ReadAsync(texture, mipLevel, cancellationToken);
    }

    /// <summary>
    /// Attempts to resolve graphics material without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="material">
    /// The material consumed by try resolve graphics material; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="contractID">
    /// The contract id consumed by try resolve graphics material; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="passRoleID">
    /// The pass role id consumed by try resolve graphics material; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="vertexLayout">
    /// The vertex layout consumed by try resolve graphics material; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="overrides">
    /// The overrides consumed by try resolve graphics material; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="materialPass">
    /// The material pass consumed by try resolve graphics material; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryResolveGraphicsMaterial(
        MaterialAsset material,
        ShaderContractID contractID,
        ShaderPassRoleID passRoleID,
        RenderVertexLayout? vertexLayout,
        MaterialPropertyBlock? overrides,
        out RenderMaterialPass? materialPass
    ) {
        ThrowIfDisposed();
        return m_materials.TryResolveMaterial(
            material,
            contractID,
            passRoleID,
            ShaderProgramKind.Raster,
            vertexLayout,
            overrides,
            out materialPass
        );
    }

    /// <summary>
    /// Attempts to resolve material artifact without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="scope">
    /// The scope consumed by try resolve material artifact; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="artifact">
    /// The resolved immutable artifact payload returned to the caller.
    /// </param>
    /// <param name="material">
    /// The material consumed by try resolve material artifact; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="contractID">
    /// The contract id consumed by try resolve material artifact; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="passRoleID">
    /// The pass role id consumed by try resolve material artifact; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="programKind">
    /// The program kind consumed by try resolve material artifact; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="vertexLayout">
    /// The vertex layout consumed by try resolve material artifact; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="overrides">
    /// The overrides consumed by try resolve material artifact; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="diagnostics">
    /// The diagnostics consumed by try resolve material artifact; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="materialPass">
    /// The material pass consumed by try resolve material artifact; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the operation succeeds or its condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryResolveMaterialArtifact(
        RenderPersistentResourceID scope,
        RenderShaderArtifact artifact,
        MaterialAsset material,
        ShaderContractID contractID,
        ShaderPassRoleID passRoleID,
        ShaderProgramKind programKind,
        RenderVertexLayout? vertexLayout,
        MaterialPropertyBlock? overrides,
        IDiagnosticReporter diagnostics,
        out RenderMaterialPass? materialPass
    ) {
        ThrowIfDisposed();
        RequireID(scope);
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(diagnostics);
        if (m_targetArtifacts is null)
        {
            throw new InvalidOperationException("No render target artifact decoder is configured.");
        }
        if (!Enum.IsDefined(programKind))
        {
            throw new ArgumentOutOfRangeException(nameof(programKind));
        }
        if (programKind == ShaderProgramKind.Compute && vertexLayout is not null)
        {
            throw new ArgumentException("A compute program cannot consume a vertex layout.", nameof(vertexLayout));
        }
        return m_materials.TryResolveMaterial(
            material,
            contractID,
            passRoleID,
            programKind,
            vertexLayout,
            overrides,
            out materialPass,
            artifact,
            scope.value,
            diagnostics
        );
    }

    /// <summary>
    /// Attempts to resolve compute material without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="material">
    /// The material consumed by try resolve compute material; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="contractID">
    /// The contract id consumed by try resolve compute material; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="passRoleID">
    /// The pass role id consumed by try resolve compute material; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="overrides">
    /// The overrides consumed by try resolve compute material; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="materialPass">
    /// The material pass consumed by try resolve compute material; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryResolveComputeMaterial(
        MaterialAsset material,
        ShaderContractID contractID,
        ShaderPassRoleID passRoleID,
        MaterialPropertyBlock? overrides,
        out RenderMaterialPass? materialPass
    ) {
        ThrowIfDisposed();
        return m_materials.TryResolveMaterial(
            material,
            contractID,
            passRoleID,
            ShaderProgramKind.Compute,
            vertexLayout: null,
            overrides,
            out materialPass
        );
    }

    /// <summary>
    /// Attempts to resolve geometry without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="geometry">
    /// The geometry consumed by try resolve geometry; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="resolvedGeometry">
    /// The resolved geometry consumed by try resolve geometry; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryResolveGeometry(
        GeometryAsset geometry,
        out RenderGeometry? resolvedGeometry
    ) {
        ThrowIfDisposed();
        return m_geometry.TryResolve(geometry, out resolvedGeometry);
    }

    /// <summary>
    /// Attempts to resolve texture without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="texture">
    /// The texture consumed by try resolve texture; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="resolvedTexture">
    /// The resolved texture consumed by try resolve texture; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryResolveTexture(
        TextureAsset texture,
        out PersistentTextureHandle resolvedTexture
    ) {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(texture);
        Guid id = texture.identity.persistentID;
        if (id == Guid.Empty)
        {
            ObserveOutputDependency(RenderTargetArtifactStatus.Unavailable);
            resolvedTexture = default;
            Publish("RENDER_TEXTURE_ID_MISSING", "Texture must have a persistent asset identity.", texture.assetPath.ToString());
            return false;
        }
        return TryResolveTextureArtifact(texture.GetTextureArtifactReference(), out resolvedTexture);
    }

    /// <summary>
    /// Resolves one stable texture artifact slot into a generation-scoped sampled texture.
    /// </summary>
    /// <param name="texture">
    /// Stable texture artifact reference.
    /// </param>
    /// <param name="resolvedTexture">
    /// Receives the current or last-good GPU texture when successful.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when current or last-good texture content is usable.
    /// </returns>
    public bool TryResolveTextureArtifact(
        RenderTextureArtifactReference texture,
        out PersistentTextureHandle resolvedTexture
    ) {
        ThrowIfDisposed();
        resolvedTexture = default;
        if (texture.assetID == Guid.Empty || string.IsNullOrWhiteSpace(texture.slot.id))
        {
            ObserveOutputDependency(RenderTargetArtifactStatus.Unavailable);
            return false;
        }

        if (TryGetResidentTexture(texture, out RenderPersistentResourceID resourceID, out resolvedTexture))
        {
            return true;
        }
        bool sRgb = texture.slot.colorSpace == TextureColorSpace.Srgb;
        try
        {
            ReadOnlyMemory<byte> artifact = ReadOnlyMemory<byte>.Empty;
            RenderTargetArtifactStatus status = m_targetArtifacts is null
                                                ? RenderTargetArtifactStatus.Unavailable
                                                : m_targetArtifacts.GetTextureArtifact(texture, out artifact);
            string sourceID = $"{texture.assetID:D}:{texture.slot.id}";
            if (status != RenderTargetArtifactStatus.Unavailable)
            {
                m_diagnostics.Resolve("RENDER_TEXTURE_TARGET_UNAVAILABLE", sourceID);
            }
            if (status != RenderTargetArtifactStatus.Ready)
            {
                ObserveOutputDependency(status);
                if (status == RenderTargetArtifactStatus.Unavailable)
                {
                    Publish(
                        "RENDER_TEXTURE_TARGET_UNAVAILABLE",
                        m_targetArtifacts is null
                        ? "No render target artifact provider is configured for this runtime."
                        : $"No deployed target texture artifact exists for '{sourceID}'.",
                        sourceID
                    );
                }
                if (m_textures.TryGetValue(resourceID, out TextureEntry? lastGood))
                {
                    lastGood.lastUsedFrame = m_frameIndex;
                    resolvedTexture = lastGood.handle;
                    return true;
                }
                return false;
            }
            if (artifact.IsEmpty)
            {
                throw new InvalidOperationException(
                    $"Target artifact provider returned an empty ready texture for '{sourceID}'."
                );
            }
            resolvedTexture = AcquireKtxTexture(resourceID, texture.contentRevision, artifact, sRgb, sourceID);
            m_diagnostics.Resolve("RENDER_TEXTURE_RESOLVE_FAILED", sourceID);
            return true;
        }
        catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            ObserveOutputDependency(RenderTargetArtifactStatus.Failed);
            Publish(
                "RENDER_TEXTURE_RESOLVE_FAILED",
                $"Texture artifact '{texture.assetID:D}:{texture.slot.id}' kept its last-good GPU resource: {exception.Message}",
                $"{texture.assetID:D}:{texture.slot.id}"
            );
            if (m_textures.TryGetValue(resourceID, out TextureEntry? lastGood))
            {
                lastGood.lastUsedFrame = m_frameIndex;
                resolvedTexture = lastGood.handle;
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Acquires caller-owned access to graphics pipeline until the returned lifetime is released.
    /// </summary>
    /// <param name="id">
    /// The stable identity used to locate the requested value.
    /// </param>
    /// <param name="revision">
    /// The revision consumed by acquire graphics pipeline; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="descriptor">
    /// The descriptor consumed by acquire graphics pipeline; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="name">
    /// The human-readable name used for presentation and diagnostics.
    /// </param>
    /// <returns>
    /// The validated graphics pipeline handle that represents the completed operation.
    /// </returns>
    public GraphicsPipelineHandle AcquireGraphicsPipeline(
        RenderPersistentResourceID id,
        long revision,
        GraphicsPipelineDescriptor descriptor,
        string name
    ) {
        ThrowIfDisposed();
        RequireID(id);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (m_graphicsPipelines.TryGetValue(id, out GraphicsPipelineEntry? current)
            && current.revision == revision
        ) {
            current.lastUsedFrame = m_frameIndex;
            return current.handle;
        }

        m_graphicsPipelines.RequireCapacity(id);
        GraphicsPipelineHandle candidate = m_device.CreateGraphicsPipeline(descriptor, name);
        var replacement = new GraphicsPipelineEntry(candidate, revision, m_frameIndex);
        m_graphicsPipelines.Replace(id, replacement);
        m_graphicsPipelines.Drain();
        return candidate;
    }

    /// <summary>
    /// Acquires caller-owned access to compute pipeline until the returned lifetime is released.
    /// </summary>
    /// <param name="id">
    /// The stable identity used to locate the requested value.
    /// </param>
    /// <param name="revision">
    /// The revision consumed by acquire compute pipeline; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="descriptor">
    /// The descriptor consumed by acquire compute pipeline; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="name">
    /// The human-readable name used for presentation and diagnostics.
    /// </param>
    /// <returns>
    /// The validated compute pipeline handle that represents the completed operation.
    /// </returns>
    public ComputePipelineHandle AcquireComputePipeline(
        RenderPersistentResourceID id,
        long revision,
        ComputePipelineDescriptor descriptor,
        string name
    ) {
        ThrowIfDisposed();
        RequireID(id);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (m_computePipelines.TryGetValue(id, out ComputePipelineEntry? current)
            && current.revision == revision
        ) {
            current.lastUsedFrame = m_frameIndex;
            return current.handle;
        }

        m_computePipelines.RequireCapacity(id);
        ComputePipelineHandle candidate = m_device.CreateComputePipeline(descriptor, name);
        var replacement = new ComputePipelineEntry(candidate, revision, m_frameIndex);
        m_computePipelines.Replace(id, replacement);
        m_computePipelines.Drain();
        return candidate;
    }

    /// <summary>
    /// Releases the caller-owned value lifetime and its retained resources.
    /// </summary>
    /// <param name="id">
    /// The stable identity used to locate the requested value.
    /// </param>
    public void Release(RenderPersistentResourceID id)
    {
        ObjectDisposedException.ThrowIf(m_disposed || m_retirement is not null, this);
        RequireID(id);
        if (!m_mutationAllowed)
        {
            if (m_materials.HasScope(id.value) || m_graphicsPipelines.TryGetValue(id, out _)
                || m_computePipelines.TryGetValue(id, out _) || m_buffers.TryGetValue(id, out _) || m_textures.TryGetValue(id, out _)
            ) {
                m_pendingReleases.Add(id);
            }
            return;
        }
        ThrowIfDisposed();
        ReleaseNow(id);
    }

    /// <summary>
    /// Releases the resources owned by this instance.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        if (m_retirement is null)
        {
            m_retirement = new RenderRetirementQueue();
            m_retirement.Add(m_readbacks.Dispose);
            if (m_failedAllocation is not null)
            {
                m_retirement.Add(m_failedAllocation.Dispose);
            }
            m_retirement.Add(m_materials.Dispose);
            m_retirement.Add(m_geometry.Dispose);
            m_retirement.Add(m_graphicsPipelines.Dispose);
            m_retirement.Add(m_computePipelines.Dispose);
            m_retirement.Add(m_buffers.Dispose);
            m_retirement.Add(m_textures.Dispose);
        }
        try
        {
            m_retirement.Dispose();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch
        {
            CompleteRetirement();
            throw;
        }
        CompleteRetirement();
    }

    internal RenderResourceStatistics statistics
        => new()
    {
        activeResources = m_buffers.count
                          + m_textures.count
                          + m_graphicsPipelines.count
                          + m_computePipelines.count
                          + m_materials.count
                          + m_geometry.count,
        retiringResources = m_buffers.pendingCount
                            + m_textures.pendingCount
                            + m_graphicsPipelines.pendingCount
                            + m_computePipelines.pendingCount
                            + m_materials.retiringCount
                            + m_geometry.retiringCount,
        rejectedResources = m_buffers.rejectedCount
                            + m_textures.rejectedCount
                            + m_graphicsPipelines.rejectedCount
                            + m_computePipelines.rejectedCount
                            + m_materials.rejectedCount
                            + m_geometry.rejectedCount,
        pendingReadbacks = m_readbacks.count,
        peakReadbacks = m_readbacks.peakCount,
        rejectedReadbacks = m_readbacks.rejectedCount
    };

    internal RenderTargetArtifactStatus outputDependencies => m_outputDependencies;

    internal void BeginFrame(ulong frameIndex)
    {
        m_mutationAllowed = true;
        ThrowIfDisposed();
        m_frameIndex = frameIndex;
        m_geometry.BeginFrame(frameIndex);
        m_materials.BeginFrame(frameIndex);
        m_readbacks.Update();
        foreach (RenderPersistentResourceID id in m_pendingReleases)
        {
            ReleaseNow(id);
        }
        m_pendingReleases.Clear();
    }

    internal void BeginGraphResourceUse() => m_graphResourcesBorrowed = true;

    internal void EndGraphResourceUse() => m_graphResourcesBorrowed = false;

    internal void EndMutation() => m_mutationAllowed = false;

    internal void BeginMutation() => m_mutationAllowed = true;

    internal void BeginOutput() => m_outputDependencies = RenderTargetArtifactStatus.Ready;

    internal void RestoreOutputDependencies(RenderTargetArtifactStatus priorDependencies)
        => m_outputDependencies = priorDependencies;

    internal bool TryBorrowTexture(
        RenderPersistentResourceID id,
        long revision,
        out PersistentTextureHandle texture,
        [NotNullWhen(true)] out RenderTextureDescriptor? descriptor
    ) {
        ThrowIfDisposed();
        if (m_textures.TryGetValue(id, out TextureEntry? entry)
            && entry.kind == TextureEntryKind.Raw
            && entry.revision == revision
            && entry.descriptor is { } current
        ) {
            entry.lastUsedFrame = m_frameIndex;
            texture = entry.handle;
            descriptor = current;
            return true;
        }
        texture = default;
        descriptor = null;
        return false;
    }

    internal void SweepUnused()
    {
        ThrowIfDisposed();
        if (m_frameIndex < UNUSED_FRAME_LIMIT)
        {
            return;
        }
        ulong oldest = m_frameIndex - UNUSED_FRAME_LIMIT;
        m_materials.Sweep(oldest);
        m_geometry.Sweep(oldest);
        m_graphicsPipelines.Sweep(entry => entry.lastUsedFrame < oldest);
        m_computePipelines.Sweep(entry => entry.lastUsedFrame < oldest);
        m_buffers.Sweep(entry => entry.lastUsedFrame < oldest);
        m_textures.Sweep(entry => entry.lastUsedFrame < oldest);
    }

    internal static RenderTargetArtifactStatus CombineOutputDependencies(
        RenderTargetArtifactStatus left,
        RenderTargetArtifactStatus right
    ) => (left, right) switch
    {
        (RenderTargetArtifactStatus.Failed, _) or (_, RenderTargetArtifactStatus.Failed) => RenderTargetArtifactStatus.Failed,
        (RenderTargetArtifactStatus.Unavailable, _) or (_, RenderTargetArtifactStatus.Unavailable)
            => RenderTargetArtifactStatus.Unavailable,
        (RenderTargetArtifactStatus.Pending, _) or (_, RenderTargetArtifactStatus.Pending) => RenderTargetArtifactStatus.Pending,
        _ => RenderTargetArtifactStatus.Ready
    };

    private void ObserveOutputDependency(RenderTargetArtifactStatus status)
        => m_outputDependencies = CombineOutputDependencies(m_outputDependencies, status);

    private void ReleaseNow(RenderPersistentResourceID id)
    {
        m_materials.ReleaseScope(id.value);
        m_graphicsPipelines.Release(id);
        m_computePipelines.Release(id);
        m_buffers.Release(id);
        m_textures.Release(id);
    }

    private void CompleteRetirement() => m_disposed = true;

    private void Publish(
        string code,
        string message,
        string? source
    ) => m_diagnostics.Publish(new Diagnostic(code, message, DiagnosticSeverity.Error, source));

    private bool TryGetResidentTexture(
        RenderTextureArtifactReference texture,
        out RenderPersistentResourceID resourceID,
        out PersistentTextureHandle handle
    ) {
        resourceID = new RenderPersistentResourceID($"asset:{texture.assetID:D}:texture:{texture.slot.id}");
        if (m_textures.TryGetValue(resourceID, out TextureEntry? current)
            && current.kind == TextureEntryKind.Ktx
            && current.revision == texture.contentRevision
            && current.sRgb == (texture.slot.colorSpace == TextureColorSpace.Srgb)
        ) {
            current.lastUsedFrame = m_frameIndex;
            handle = current.handle;
            return true;
        }
        handle = default;
        return false;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(m_disposed || m_retirement is not null, this);
        if (m_failedAllocation is not null)
        {
            m_failedAllocation.Dispose();
            m_failedAllocation = null;
        }
        m_materials.Drain();
        m_geometry.Drain();
        m_graphicsPipelines.Drain();
        m_computePipelines.Drain();
        m_buffers.Drain();
        m_textures.Drain();
    }

    private void DiscardAllocation(
        Action release,
        Exception failure
    ) {
        m_failedAllocation = new RenderRetirementQueue();
        m_failedAllocation.Add(release);
        try
        {
            m_failedAllocation.Dispose();
        }
        catch (Exception retirement)
        {
            throw new AggregateException("GPU allocation and retirement failed.", failure, retirement);
        }
        m_failedAllocation = null;
    }

    private static bool BufferDescriptorsEqual(
        PersistentBufferDescriptor left,
        PersistentBufferDescriptor right
    ) => left.buffer.Equals(right.buffer)
         && Equals(left.vertexLayout, right.vertexLayout)
         && left.indexFormat == right.indexFormat;

    private static void RequireID(RenderPersistentResourceID id)
    {
        if (!id.isValid)
        {
            throw new ArgumentException("A persistent render resource ID must be valid.", nameof(id));
        }
    }

    private enum TextureEntryKind
    {
        Raw,
        Ktx
    }

    private sealed class BufferEntry
    {
        internal BufferEntry(
            PersistentBufferHandle handle,
            PersistentBufferDescriptor descriptor,
            long revision,
            ulong lastUsedFrame
        ) {
            this.handle = handle;
            this.descriptor = descriptor;
            this.revision = revision;
            this.lastUsedFrame = lastUsedFrame;
        }

        internal PersistentBufferHandle handle { get; }
        internal PersistentBufferDescriptor descriptor { get; }
        internal long revision { get; }
        internal ulong lastUsedFrame { get; set; }
    }

    private sealed class TextureEntry
    {
        internal TextureEntry(
            PersistentTextureHandle handle,
            TextureEntryKind kind,
            RenderTextureDescriptor? descriptor,
            long revision,
            ulong lastUsedFrame,
            bool sRgb = false
        ) {
            this.handle = handle;
            this.kind = kind;
            this.descriptor = descriptor;
            this.revision = revision;
            this.lastUsedFrame = lastUsedFrame;
            this.sRgb = sRgb;
        }

        internal PersistentTextureHandle handle { get; }
        internal TextureEntryKind kind { get; }
        internal RenderTextureDescriptor? descriptor { get; }
        internal long revision { get; }
        internal bool sRgb { get; }
        internal ulong lastUsedFrame { get; set; }
    }

    private sealed class GraphicsPipelineEntry
    {
        internal GraphicsPipelineEntry(
            GraphicsPipelineHandle handle,
            long revision,
            ulong lastUsedFrame
        ) {
            this.handle = handle;
            this.revision = revision;
            this.lastUsedFrame = lastUsedFrame;
        }

        internal GraphicsPipelineHandle handle { get; }
        internal long revision { get; }
        internal ulong lastUsedFrame { get; set; }
    }

    private sealed class ComputePipelineEntry
    {
        internal ComputePipelineEntry(
            ComputePipelineHandle handle,
            long revision,
            ulong lastUsedFrame
        ) {
            this.handle = handle;
            this.revision = revision;
            this.lastUsedFrame = lastUsedFrame;
        }

        internal ComputePipelineHandle handle { get; }
        internal long revision { get; }
        internal ulong lastUsedFrame { get; set; }
    }
}
