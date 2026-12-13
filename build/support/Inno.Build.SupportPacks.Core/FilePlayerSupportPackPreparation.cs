using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.SupportPacks;

/// <summary>
/// Prepares file-based product inputs using injected target tools, source locations and native closure.
/// </summary>
public sealed class FilePlayerSupportPackPreparation
{
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly DotNetSdkResolver m_dotNetSdkResolver = new();
    private readonly NativeBindingGenerationDescriptor.Store m_nativeBindingGenerationDescriptorStore = new();
    private readonly NativeDependencyManifest m_nativeDependencyManifest = new();
    private readonly PlayerSupportPackFiles m_playerSupportPackFiles = new();
    private readonly PlayerSupportPackPreparationIdentity.Reader m_playerSupportPackPreparationIdentityReader = new();
    private readonly ProductNativeDeployment m_productNativeDeployment = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();
    private readonly PathBoundary m_paths = new();
    private readonly BuildTargetID m_target;
    private readonly IPlayerSupportPackValidator m_validator;
    private readonly string m_runtimeIdentifier;
    private readonly string m_nativePlatform;
    private readonly string m_nativeExtension;
    private readonly string m_productProject;
    private readonly string m_templateFile;
    private readonly ProductNativeBuildPlan m_nativePlan;
    private readonly INativeProductExecutor m_nativeExecutor;
    private readonly INativeToolchainProvider m_toolchainProvider;
    private readonly IReadOnlyList<string> m_preparationInputs;
    private readonly IReadOnlyList<string> m_linkInputs;
    private readonly BuildHostDescriptor m_host;
    private readonly INativeBindingGenerator m_bindingGenerator;

    /// <summary>
    /// Captures the platform layout and validator without preparing any tools or files.
    /// </summary>
    /// <param name="target">
    /// The publication platform identity.
    /// </param>
    /// <param name="runtimeIdentifier">
    /// The managed SDK runtime target.
    /// </param>
    /// <param name="nativePlatform">
    /// The native toolchain target identity required by this source.
    /// </param>
    /// <param name="nativeExtension">
    /// The runtime library suffix selected by this platform.
    /// </param>
    /// <param name="validator">
    /// The borrowed platform validator used before publication.
    /// </param>
    /// <param name="productProject">
    /// The explicit checkout-relative product project.
    /// </param>
    /// <param name="templateFile">
    /// The explicit checkout-relative publication template.
    /// </param>
    /// <param name="nativePlan">
    /// The frozen product component closure.
    /// </param>
    /// <param name="nativeExecutor">
    /// The product-selected native execution strategy.
    /// </param>
    /// <param name="toolchainProvider">
    /// The SDK provider for the explicit native target.
    /// </param>
    /// <param name="host">
    /// The declared machine executing tools.
    /// </param>
    /// <param name="bindingGenerator">
    /// The borrowed generation service used by the frozen Native operation.
    /// </param>
    /// <param name="preparationInputs">
    /// The platform-owned preparation and validator implementation files included in source identity.
    /// </param>
    /// <param name="linkInputs">
    /// Checkout-relative platform files to freeze and stage alongside the publication template.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A platform identifier or required target string is blank.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The validator is null.
    /// </exception>
    public FilePlayerSupportPackPreparation(
        BuildTargetID target,
        string runtimeIdentifier,
        string nativePlatform,
        string nativeExtension,
        IPlayerSupportPackValidator validator,
        string productProject,
        string templateFile,
        ProductNativeBuildPlan nativePlan,
        INativeProductExecutor nativeExecutor,
        INativeToolchainProvider toolchainProvider,
        BuildHostDescriptor host,
        INativeBindingGenerator bindingGenerator,
        IReadOnlyList<string> preparationInputs,
        params string[] linkInputs
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(target.value);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeIdentifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(nativePlatform);
        ArgumentException.ThrowIfNullOrWhiteSpace(nativeExtension);
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentException.ThrowIfNullOrWhiteSpace(productProject);
        ArgumentException.ThrowIfNullOrWhiteSpace(templateFile);
        ArgumentNullException.ThrowIfNull(nativePlan);
        ArgumentNullException.ThrowIfNull(nativeExecutor);
        ArgumentNullException.ThrowIfNull(toolchainProvider);
        ArgumentNullException.ThrowIfNull(host);
        m_productProject = productProject;
        m_templateFile = templateFile;
        m_nativePlan = nativePlan;
        m_nativeExecutor = nativeExecutor;
        m_toolchainProvider = toolchainProvider;
        ArgumentNullException.ThrowIfNull(bindingGenerator);
        ArgumentNullException.ThrowIfNull(preparationInputs);
        ArgumentNullException.ThrowIfNull(linkInputs);
        m_preparationInputs = Array.AsReadOnly(preparationInputs.ToArray());
        m_linkInputs = Array.AsReadOnly(linkInputs.ToArray());
        m_bindingGenerator = bindingGenerator;
        m_host = host;
        m_target = target;
        m_validator = validator;
        m_runtimeIdentifier = runtimeIdentifier;
        m_nativePlatform = nativePlatform;
        m_nativeExtension = nativeExtension;
    }

    /// <summary>
    /// Gets the platform identity whose closure this source prepares.
    /// </summary>
    public BuildTargetID target => m_target;

    /// <summary>
    /// Resolves tools and validates required source inputs before any staging exists.
    /// </summary>
    /// <param name="context">
    /// The read-only source checkout and explicitly selected managed host.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels discovery before publication is permitted.
    /// </param>
    /// <returns>
    /// A frozen plan borrowing this preparation definition, or a propagated preflight failure.
    /// </returns>
    public async ValueTask<PlayerSupportPackPlan> CreatePlanAsync(
        PlayerSupportPackPlanningContext context,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        string project = m_paths.Resolve(context.engineRoot, m_productProject);
        string template = m_paths.Resolve(context.engineRoot, m_templateFile);
        if (!File.Exists(template))
        {
            throw new FileNotFoundException("The Player publication template is absent.", template);
        }
        NativeBuildContext native = new NativeBuildContext(context.engineRoot, ToolchainLayout.RELEASE_CONFIGURATION)
            .WithBindingGenerator(m_bindingGenerator);
        if (context.nativeDependencies is null)
        {
            native = native.WithToolchain(
                await m_toolchainProvider.ResolveAsync(
                    native,
                    m_host,
                    m_nativePlatform,
                    cancellationToken
                ).ConfigureAwait(false)
            );
        }
        DotNetSdkDescriptor sdk = await m_dotNetSdkResolver.ResolveAsync(
            context.dotnetHost,
            project,
            cancellationToken
        ).ConfigureAwait(false);
        var properties = new Dictionary<string, string>
        {
            ["Configuration"] = "Release",
            ["RuntimeIdentifier"] = m_runtimeIdentifier,
            ["DebugType"] = "None",
            ["DebugSymbols"] = "false",
            ["InnoShaderToolSourceRoot"] = context.engineRoot,
            ["InnoNativeTarget"] = m_target.value,
            ["InnoPrepareProductNative"] = "false"
        };
        if (context.nativeDependencies is not null)
        {
            properties["InnoNativeDependencyManifest"] = context.nativeDependencies;
        }
        PlayerSupportPackPreparationIdentity identity = await m_playerSupportPackPreparationIdentityReader.CaptureAsync(
            native,
            m_nativePlan,
            sdk,
            project,
            properties,
            m_preparationInputs.Concat(m_linkInputs).Append(template).ToArray(),
            cancellationToken
        ).ConfigureAwait(false);
        return new PreparationPlan(this, context.engineRoot, project, sdk, native, identity);
    }

    /// <summary>
    /// Validates the prepared platform inputs before atomic installation.
    /// </summary>
    /// <param name="directory">
    /// The isolated target pack directory.
    /// </param>
    public void Validate(string directory) => m_validator.Validate(directory);

    private async ValueTask ExecuteAsync(
        PlayerSupportPackBuildContext context,
        string project,
        NativeBuildContext native,
        PlayerSupportPackPreparationIdentity identity,
        CancellationToken cancellationToken
    ) {
        using ProductNativeBuildResult products = identity.nativeDependencies is string manifest
            ? await m_nativeDependencyManifest.AcquireAsync(
                native.engineRoot,
                manifest,
                m_target.value,
                native.configuration,
                m_nativePlan,
                cancellationToken
            ).ConfigureAwait(false)
            : await m_nativeExecutor.BuildAsync(native, m_nativePlan, cancellationToken).ConfigureAwait(false);
        using ManagedBuildExecution execution = await identity.CreateExecutionAsync(cancellationToken).ConfigureAwait(false);
        context = new PlayerSupportPackBuildContext(execution.engineRoot, context.stagingDirectory, context.sdk);
        project = execution.project;
        string bindingSelection = Path.Combine(Path.GetDirectoryName(execution.project)!, "obj", "support-pack", "BindingSelection.props");
        m_nativeBindingGenerationDescriptorStore.WriteSelection(
            bindingSelection,
            m_nativePlan.steps
                .Select((
                    step,
                    index
                ) => (step, product: products[index]))
                .Where(static pair => pair.product.bindingGeneration is not null)
                .ToDictionary(
                    static pair => pair.step.component.nativeProject,
                    static pair => pair.product.bindingGeneration!,
                    StringComparer.Ordinal
                ),
            m_nativePlan.steps
                .Where((
                    step,
                    index
                ) => products[index].bindingGeneration is not null)
                .ToDictionary(static step => step.component.nativeProject, static step => step.options.libraryKind, StringComparer.Ordinal)
        );
        string[] properties =
        [
            "-p:Configuration=Release",
            "-p:RuntimeIdentifier=" + m_runtimeIdentifier,
            "-p:DebugType=None",
            "-p:DebugSymbols=false",
            "-p:InnoNativeTarget=" + m_target.value,
            "-p:InnoPrepareProductNative=false",
            "-p:InnoShaderToolSourceRoot=" + native.engineRoot,
            "-p:InnoNativeBindingSelection=" + bindingSelection,
            ..(identity.nativeDependencies is string selection
               ? new[] { "-p:InnoNativeDependencyManifest=" + selection }
               : Array.Empty<string>())
        ];
        await m_toolchainEnvironment.RunAsync(
            context.sdk.hostPath,
            [context.sdk.cliPath, "build", project, "--disable-build-servers", "-m:1", "-nodeReuse:false", "--nologo", .. properties],
            context.engineRoot,
            m_dotNetSdkEnvironment.Create(context.sdk.hostPath),
            cancellationToken
        ).ConfigureAwait(false);
        string buildOutput = (await m_toolchainEnvironment.CaptureOutputAsync(
            context.sdk.hostPath,
            [
                context.sdk.cliPath,
                "msbuild",
                project,
                "-getProperty:TargetDir",
                "-p:DesignTimeBuild=true",
                "-nologo",
                .. properties
            ],
            context.engineRoot,
            m_dotNetSdkEnvironment.Create(context.sdk.hostPath),
            cancellationToken
        ).ConfigureAwait(false)).Trim();
        m_playerSupportPackFiles.CopyReferences(
            buildOutput,
            Path.Combine(context.stagingDirectory, "References"),
            Path.GetFileNameWithoutExtension(project)
        );
        await CopyNativeRuntimeAsync(products, context.stagingDirectory, cancellationToken).ConfigureAwait(false);
        string link = Path.Combine(context.stagingDirectory, "PlayerLink");
        Directory.CreateDirectory(link);
        File.Copy(m_paths.Resolve(context.engineRoot, m_templateFile), Path.Combine(link, "Player.csproj"));
        foreach (string input in m_linkInputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string source = m_paths.Resolve(context.engineRoot, input);
            File.Copy(source, Path.Combine(link, Path.GetFileName(source)));
        }
        await m_playerSupportPackFiles.CopyPlayerSourcesAsync(
            context,
            project,
            link,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false);
        await m_playerSupportPackFiles.CopyCompositionInputsAsync(
            context,
            project,
            link,
            properties,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false);
        string references = Path.Combine(link, "References");
        Directory.CreateDirectory(references);
        foreach (string reference in Directory.EnumerateFiles(Path.Combine(context.stagingDirectory, "References"), "*.dll"))
        {
            File.Copy(reference, Path.Combine(references, Path.GetFileName(reference)));
        }
        await CopyNativeToTemplateAsync(context.stagingDirectory, link, cancellationToken).ConfigureAwait(false);
        await execution.VerifyAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask CopyNativeRuntimeAsync(
        IReadOnlyList<NativeBuildProduct> products,
        string staging,
        CancellationToken cancellationToken
    ) {
        foreach (NativeBuildProduct product in products)
        {
            if (product.targetID != m_nativePlatform)
            {
                throw new InvalidDataException(
                    $"Native product '{product.component}' targets '{product.targetID}', not '{m_nativePlatform}'."
                );
            }
            if (!product.files.Any(file => string.Equals(Path.GetExtension(file), m_nativeExtension, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException(
                    $"Native runtime product '{product.component}' and '{m_target}' is empty."
                );
            }
        }
        await m_productNativeDeployment.StageAsync(products, m_nativePlan, staging, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask CopyNativeToTemplateAsync(
        string staging,
        string playerDirectory,
        CancellationToken cancellationToken
    ) {
        string nativeRoot = Path.Combine(staging, "native");
        foreach (string input in Directory.EnumerateFiles(nativeRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string destination = Path.Combine(playerDirectory, "native", Path.GetRelativePath(nativeRoot, input));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using FileStream source = File.OpenRead(input);
            await using var output = new FileStream(destination, FileMode.CreateNew);
            await source.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(destination, File.GetUnixFileMode(input));
            }
        }
    }

    private sealed class PreparationPlan(
        FilePlayerSupportPackPreparation owner,
        string engineRoot,
        string project,
        DotNetSdkDescriptor sdk,
        NativeBuildContext native,
        PlayerSupportPackPreparationIdentity identity
    ) : PlayerSupportPackPlan(owner.target, identity.fingerprint)
    {
        /// <inheritdoc/>
        public override ValueTask VerifyInputsAsync(CancellationToken cancellationToken) => identity.VerifyAsync(cancellationToken);

        /// <inheritdoc/>
        public override ValueTask PrepareAsync(
            string stagingDirectory,
            CancellationToken cancellationToken
        ) => owner.ExecuteAsync(
            new PlayerSupportPackBuildContext(engineRoot, stagingDirectory, sdk),
            project,
            native,
            identity,
            cancellationToken
        );
    }
}
