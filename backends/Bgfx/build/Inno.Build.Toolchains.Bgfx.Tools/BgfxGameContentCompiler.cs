using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;

namespace Inno.Build.Toolchains.Bgfx.Tools;

/// <summary>
/// Produces source-free BGFX shader and texture artifacts for one Player target.
/// </summary>
public sealed class BgfxGameContentCompiler : IGameContentCompiler
{
    private readonly RenderTargetArtifactPath m_renderTargetArtifactPath = new();
    private readonly RenderShaderArtifactCodec m_renderShaderArtifactCodec = new();

    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly AssetPipeline m_assets;
    private readonly TypeCatalog m_types;
    private readonly BgfxShaderTargetProfile m_platform;
    private readonly GraphicsApi[] m_backends;
    private readonly ShaderCompiler m_shaderCompiler;
    private readonly SerializationRegistry m_serialization;
    private readonly ToolRunner m_tools;

    /// <summary>
    /// Creates a compiler using explicit target profiles and the selected runtime API closure.
    /// </summary>
    /// <param name="assets">
    /// The active authoring asset owner.
    /// </param>
    /// <param name="serialization">
    /// The matching serialization registry.
    /// </param>
    /// <param name="types">
    /// The matching extension catalog.
    /// </param>
    /// <param name="platform">
    /// The immutable platform-contributed shader configuration.
    /// </param>
    /// <param name="backends">
    /// The nonempty renderer closure to publish.
    /// </param>
    /// <param name="tools">
    /// Borrowed frozen executables and shader includes; retain their product owner through compilation.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A renderer is missing, duplicated or not deployable.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// A required authoring service, profile, renderer collection, or borrowed tool runner is null.
    /// </exception>
    public BgfxGameContentCompiler(
        AssetPipeline assets,
        SerializationRegistry serialization,
        TypeCatalog types,
        BgfxShaderTargetProfile platform,
        IEnumerable<GraphicsApi> backends,
        ToolRunner tools
    ) {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(backends);
        ArgumentNullException.ThrowIfNull(tools);
        m_tools = tools;
        GraphicsApi[] snapshot = backends.Distinct().ToArray();
        if (snapshot.Length == 0)
        {
            throw new ArgumentException("At least one Player graphics backend is required.", nameof(backends));
        }
        if (snapshot.Contains(GraphicsApi.noop))
        {
            throw new ArgumentException("A deployable Player cannot target the Noop graphics backend.", nameof(backends));
        }
        m_assets = assets;
        m_types = types;
        m_serialization = serialization;
        ArgumentNullException.ThrowIfNull(platform);
        foreach (GraphicsApi backend in snapshot)
        {
            platform.Resolve(backend);
        }
        m_platform = platform;
        m_backends = snapshot;
        m_shaderCompiler = new ShaderCompiler(new BgfxShadercToolchain(m_platform, m_tools));
    }

    /// <inheritdoc/>
    public BuildTargetID target => new(m_platform.id);

    /// <summary>
    /// Captures the active Asset generation and compiles every required runtime variant.
    /// </summary>
    /// <param name="context">
    /// The target staging path and immutable build generation services.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation observed before every compiler invocation and artifact write.
    /// </param>
    /// <returns>
    /// An operation that completes when the source-free target closure is staged.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when an asset has no stable identity, source mount, or valid target compilation result.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The build context is null.
    /// </exception>
    public async ValueTask CompileAsync(
        GameBuildContentContext context,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (context.profile.target != target)
        {
            throw new ArgumentException("The content context target does not match the compiler.", nameof(context));
        }
        ContentSnapshot snapshot = CaptureSnapshot();
        string outputRoot = Path.GetFullPath(context.outputDirectory);
        Directory.CreateDirectory(outputRoot);
        foreach (GraphicsApi backend in m_backends.Order())
        {
            GraphicsCapabilities capabilities = m_platform.Resolve(backend).capabilities;
            ShaderCompileTarget target = m_shaderCompiler.CreateTarget(
                capabilities,
                optimize: true,
                debugInformation: false
            );
            foreach (ShaderInput shader in snapshot.shaders)
            {
                foreach (RenderShaderVariant variant in shader.variants.OrderBy(static value => value.value, StringComparer.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ShaderCompilationResult result = await m_shaderCompiler
                        .CompileGraphAsync(
                            shader.asset,
                            target,
                            variant,
                            m_types,
                            m_serialization,
                            m_assetSerializationContext.Create(m_assets),
                            m_assets,
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    if (!result.succeeded)
                    {
                        string diagnostics = string.Join(
                            Environment.NewLine,
                            result.diagnostics.Select(static value => $"[{value.code}] {value.message}")
                        );
                        throw new InvalidOperationException(
                            $"Shader '{shader.asset.assetPath}' failed target compilation for '{backend}':{Environment.NewLine}"
                            + diagnostics
                        );
                    }
                    string destination = ResolveOutput(
                        outputRoot,
                        m_renderTargetArtifactPath.GetShaderPath(shader.asset.identity.persistentID, backend, variant)
                    );
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    await File
                        .WriteAllBytesAsync(
                            destination,
                            m_renderShaderArtifactCodec.Encode(result.artifact!.CreateRuntimeArtifact()),
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                }
            }
        }

        var textureCompiler = new BgfxTextureTargetCompiler(m_tools);
        foreach (TextureInput texture in snapshot.textures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] bytes;
            using (ArtifactLease source = m_assets.AcquireArtifact(
                texture.reference.assetID,
                texture.reference.slot.sourceOutputName
            )) {
                using Stream encoded = source.OpenRead();
                bytes = await textureCompiler
                    .CompileKtxAsync(encoded, texture.reference.slot.colorSpace, cancellationToken)
                    .ConfigureAwait(false);
            }
            string destination = ResolveOutput(outputRoot, m_renderTargetArtifactPath.GetTexturePath(texture.reference));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await File.WriteAllBytesAsync(destination, bytes, cancellationToken).ConfigureAwait(false);
        }
    }

    private ContentSnapshot CaptureSnapshot()
    {
        if (!m_assets.isInitialized)
        {
            throw new InvalidOperationException("BGFX target compilation requires an active authoring Asset database.");
        }
        Dictionary<AssetSourceID, AssetSourceMount> mounts = m_assets.sourceMounts.ToDictionary(
            static mount => mount.id
        );
        var shaders = new Dictionary<Guid, ShaderInput>();
        var textures = new Dictionary<TextureArtifactKey, TextureInput>();
        List<(ShaderAsset shader, RenderShaderVariant variant)> materialVariants = [];
        AssetFileEntry[] entries = m_assets.GetFileSystemEntries(includeDirectories: false)
            .OrderBy(static entry => entry.assetPath.ToString(), StringComparer.Ordinal)
            .ToArray();
        foreach (AssetFileEntry entry in entries)
        {
            if (!m_assets.TryGetAssetType(entry.assetPath, out Type? assetType) || assetType is null)
            {
                continue;
            }
            if (typeof(MaterialAsset).IsAssignableFrom(assetType))
            {
                MaterialAsset material = m_assets.Load<MaterialAsset>(entry.assetPath);
                if (material.shader is not null)
                {
                    materialVariants.Add((material.shader, RenderShaderVariant.FromMaterial(material)));
                }
            }
            if (typeof(ShaderAsset).IsAssignableFrom(assetType))
            {
                ShaderAsset shader = m_assets.Load<ShaderAsset>(entry.assetPath);
                // Passless graphs are reusable authoring nodes, not executable shaders.
                if (shader.definition is { passes.Length: > 0 })
                {
                    AddShader(shaders, mounts, shader, RenderShaderVariant.empty);
                }
            }
            if (typeof(IRenderTextureArtifactSource).IsAssignableFrom(assetType))
            {
                AssetObject asset = m_assets.Load(entry.assetPath, assetType);
                AddTextures(textures, asset, ((IRenderTextureArtifactSource)asset).textureArtifacts);
            }
            else if (m_assets.TryGetInfo(entry.assetPath, out AssetInfo? info) && info is not null
                     && info.stableAssetTypeID != Guid.Empty && !m_types.TryResolve(new TypeRef(info.stableAssetTypeID), out _)
                     && m_assets.TryGetArtifact(info.persistentID, RenderTextureArtifactManifest.OUTPUT_NAME, out _)
            ) {
                // Only the authoring worker owns this type. Use its committed image slots with the same target compiler.
                AssetObject asset = m_assets.Load(entry.assetPath, assetType);
                AddTextures(textures, asset, RenderTextureArtifactManifest.Read(m_assets, info.persistentID));
            }
        }
        foreach ((ShaderAsset shader, RenderShaderVariant variant) in materialVariants)
        {
            AddShader(shaders, mounts, shader, variant);
        }
        return new ContentSnapshot(
            shaders.Values.OrderBy(static value => value.asset.identity.persistentID).ToArray(),
            textures.Values
                .OrderBy(static value => value.reference.assetID)
                .ThenBy(static value => value.reference.slot.id, StringComparer.Ordinal)
                .ToArray()
        );
    }

    private static void AddTextures(
        IDictionary<TextureArtifactKey, TextureInput> textures,
        AssetObject asset,
        IReadOnlyList<RenderTextureArtifactSlot> declarations
    ) {
        Guid id = RequireIdentity(asset);
        var slots = new HashSet<string>(StringComparer.Ordinal);
        foreach (RenderTextureArtifactSlot slot in declarations)
        {
            if (string.IsNullOrWhiteSpace(slot.id) || string.IsNullOrWhiteSpace(slot.sourceOutputName)
                || !Enum.IsDefined(slot.colorSpace)
            ) {
                throw new InvalidOperationException(
                    $"Texture source asset '{asset.assetPath}' declares an invalid artifact slot."
                );
            }
            if (!slots.Add(slot.id))
            {
                throw new InvalidOperationException(
                    $"Texture source asset '{asset.assetPath}' declares duplicate slot '{slot.id}'."
                );
            }
            var reference = new RenderTextureArtifactReference(id, asset.contentVersion, slot);
            textures.Add(new TextureArtifactKey(id, slot.id), new TextureInput(reference));
        }
    }

    private static void AddShader(
        IDictionary<Guid, ShaderInput> shaders,
        IReadOnlyDictionary<AssetSourceID, AssetSourceMount> mounts,
        ShaderAsset shader,
        RenderShaderVariant variant
    ) {
        Guid id = RequireIdentity(shader);
        if (!shaders.TryGetValue(id, out ShaderInput? input))
        {
            RequireMount(mounts, shader.assetPath);
            input = new ShaderInput(shader);
            shaders.Add(id, input);
        }
        input.variants.Add(variant);
    }

    private static Guid RequireIdentity(AssetObject asset)
    {
        Guid id = asset.identity.persistentID;
        if (id == Guid.Empty)
        {
            throw new InvalidOperationException($"Runtime asset '{asset.assetPath}' has no persistent identity.");
        }
        return id;
    }

    private static void RequireMount(
        IReadOnlyDictionary<AssetSourceID, AssetSourceMount> mounts,
        AssetPath path
    ) {
        if (!mounts.ContainsKey(path.source))
        {
            throw new InvalidOperationException($"Asset source mount '{path.source}' is not active.");
        }
    }

    private static string ResolveOutput(
        string root,
        string relativePath
    ) {
        string result = Path.GetFullPath(Path.Combine(root, relativePath));
        string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
                                      ? StringComparison.OrdinalIgnoreCase
                                      : StringComparison.Ordinal;
        if (!result.StartsWith(prefix, comparison))
        {
            throw new InvalidOperationException("A target artifact path escaped its staging directory.");
        }
        return result;
    }

    private sealed record ContentSnapshot(
        ShaderInput[] shaders,
        TextureInput[] textures
    );

    private sealed class ShaderInput
    {
        internal ShaderInput(ShaderAsset asset)
        {
            this.asset = asset;
        }

        internal ShaderAsset asset { get; }
        internal HashSet<RenderShaderVariant> variants { get; } = [];
    }

    private readonly record struct TextureArtifactKey(
        Guid assetID,
        string slotID
    );

    private sealed record TextureInput(RenderTextureArtifactReference reference);
}
