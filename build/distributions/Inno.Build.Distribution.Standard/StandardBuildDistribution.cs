using System;
#if INNO_BINDING_MAINTENANCE
using Inno.Build.Bindings;
#endif
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Inno.Build.Composition;
using Inno.Build.Managed;
using Inno.Build.Managed.DotNet;
using Inno.Build.SupportPacks;
using Inno.Build.Toolchains;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Integration.BrowserWasm32.Bgfx;
using Inno.Integration.BrowserWasm32.Build;
using Inno.Integration.MacOSArm64.Bgfx;
using Inno.Integration.MacOSArm64.Build;
using Inno.Integration.WindowsX64.Bgfx;
using Inno.Integration.WindowsX64.Build;

namespace Inno.Build.Distribution.Standard;

/// <summary>
/// Binds platform publication and backend configuration once at the standard distribution boundary.
/// </summary>
public sealed class StandardBuildDistribution
{
#if INNO_BINDING_MAINTENANCE
    /// <summary>
    /// Composes generation tools only inside the explicit maintenance build.
    /// </summary>
    /// <param name="targetID">
    /// Registered target to prepare.
    /// </param>
    /// <returns>
    /// A generator with the platform's own plugins and compiler profile.
    /// </returns>
    public static INativeBindingGenerator CreateGenerator(string targetID)
    {
        NativeBindingProfile[] profiles =
        [
            new WindowsX64BindingProfile().Create(),
            new MacOSArm64BindingProfile().Create(),
            new BrowserWasm32BindingProfile().Create()
        ];
        return new NativeBindingGenerator(profiles.Single(profile => profile.targetID == targetID));
    }
#endif

    private readonly IReadOnlyDictionary<BuildTargetID, BgfxShaderTargetProfile> m_shaders;

    private StandardBuildDistribution(
        BuildDistribution build,
        IReadOnlyDictionary<BuildTargetID, BgfxShaderTargetProfile> shaders
    ) {
        this.build = build;
        m_shaders = shaders;
    }

    /// <summary>
    /// Gets the neutral distribution borrowed by product hosts and shared pipeline mechanisms.
    /// </summary>
    public BuildDistribution build { get; }

    /// <summary>
    /// Resolves explicitly registered shader configuration independently of tool execution target.
    /// </summary>
    /// <param name="target">
    /// The artifact's actual publication target.
    /// </param>
    /// <returns>
    /// The borrowed immutable configuration; unavailable targets fail before native preparation.
    /// </returns>
    /// <exception cref="NotSupportedException">
    /// The distribution has no shader configuration for this target.
    /// </exception>
    public BgfxShaderTargetProfile ResolveShaderTarget(BuildTargetID target)
        => m_shaders.TryGetValue(target, out BgfxShaderTargetProfile? profile)
           ? profile
           : throw new NotSupportedException($"No shader configuration is registered for '{target}'.");

    /// <summary>
    /// Composes one explicit binding per implemented platform without resolving tools.
    /// </summary>
    /// <param name="context">
    /// The explicitly selected SDK and execution host.
    /// </param>
    /// <param name="tools">
    /// Borrowed frozen content-compilation tools, or null to consume this application's explicit deployment.
    /// </param>
    /// <returns>
    /// A frozen standard distribution with backend configuration bound to the same platform identities.
    /// </returns>
    public static StandardBuildDistribution Create(
        BuildCompositionContext context,
        ToolRunner? tools = null
    ) {
        ArgumentNullException.ThrowIfNull(context);
        tools ??= new ToolRunner(context.host.services.workspaces);
        var browser = new BrowserWasm32BuildIntegration();
        var windows = new WindowsX64BuildIntegration();
        var mac = new MacOSArm64BuildIntegration();
        (BuildPlatformContribution platform, BgfxShaderTargetProfile shaders, GameContentCompilerFactory compiler)[] bindings =
        [
            (windows.Create(context), windows.bgfx.shaderProfile, windows.bgfx.CreateContentCompilerFactory(tools)),
            (mac.Create(context), mac.bgfx.shaderProfile, mac.bgfx.CreateContentCompilerFactory(tools)),
            (browser.Create(context), browser.bgfx.shaderProfile, browser.bgfx.CreateContentCompilerFactory(tools))
        ];
        foreach ((BuildPlatformContribution platform, BgfxShaderTargetProfile shaders, GameContentCompilerFactory _) in bindings)
        {
            if (platform.descriptor.id.value != shaders.id)
            {
                throw new InvalidOperationException("Platform publication and shader target identities disagree.");
            }
        }
        string[] Runtimes(ManagedDeploymentID deployment)
            => bindings
                .Where(binding => binding.platform.managedDeployments.Contains(deployment))
                .Select(static binding => binding.platform.descriptor.runtimeIdentifier)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        var build = new BuildDistribution(
            bindings.Select(static binding => new GameBuildContribution(binding.platform, binding.compiler)).ToArray(),
            [
                new CoreClrDeploymentCompiler(
                    context.dotnetHost,
                    Runtimes(ManagedDeploymentID.coreClr),
                    context.host.services.workspaces
                ),
                new MonoWasmDeploymentCompiler(
                    context.dotnetHost,
                    Runtimes(ManagedDeploymentID.monoWasm),
                    context.host.services.workspaces,
                    aheadOfTime: false
                ),
                new MonoWasmDeploymentCompiler(
                    context.dotnetHost,
                    Runtimes(ManagedDeploymentID.monoWasmAot),
                    context.host.services.workspaces,
                    aheadOfTime: true
                ),
                new NativeAotDeploymentCompiler(
                    context.dotnetHost,
                    Runtimes(ManagedDeploymentID.nativeAot),
                    context.host.services.workspaces
                )
            ]
        );
        return new(
            build,
            new ReadOnlyDictionary<BuildTargetID, BgfxShaderTargetProfile>(
                bindings.ToDictionary(static binding => binding.platform.descriptor.id, static binding => binding.shaders)
            )
        );
    }
}
