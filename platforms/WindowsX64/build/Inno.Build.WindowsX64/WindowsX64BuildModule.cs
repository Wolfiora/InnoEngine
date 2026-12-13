using System;
using Inno.Build.Composition;
using Inno.Build.Managed;
using Inno.Build.Toolchains;

namespace Inno.Build.WindowsX64;

/// <summary>
/// Owns the implemented Windows target facts and complete publication contribution.
/// </summary>
public sealed class WindowsX64BuildModule
{
    /// <summary>
    /// Identifies this platform in target, shader and native binding declarations.
    /// </summary>
    public const string TARGET_ID = "windows-x64";

    /// <summary>
    /// Gets the explicit implemented product target, independent of the tool execution host.
    /// </summary>
    public PlatformTargetDescriptor target { get; } = new(
        new BuildTargetID(TARGET_ID),
        "Windows",
        "x64",
        "msvc-x64",
        "win-x64",
        true
    );

    /// <summary>
    /// Contributes the platform's target, product inputs and SDK resolver as one registration.
    /// </summary>
    /// <param name="context">
    /// The borrowed SDK and execution-host selection.
    /// </param>
    /// <param name="nativePlan">
    /// The selected shared Player component closure.
    /// </param>
    /// <param name="editorNativePlan">
    /// The explicitly selected Editor component closure for ordinary product builds.
    /// </param>
    /// <param name="shaderToolsPlan">
    /// The host-executed offline compiler product for this explicit target.
    /// </param>
    /// <param name="supportPackValidator">
    /// The complete borrowed platform and selected component validator.
    /// </param>
    /// <param name="bindingGenerator">
    /// The generator configured by this platform integration.
    /// </param>
    /// <returns>
    /// A complete immutable contribution without starting tools or creating files.
    /// </returns>
    public BuildPlatformContribution CreateContribution(
        BuildCompositionContext context,
        NativeProductContribution nativePlan,
        NativeProductContribution editorNativePlan,
        NativeProductContribution shaderToolsPlan,
        IPlayerSupportPackValidator supportPackValidator,
        INativeBindingGenerator bindingGenerator
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(nativePlan);
        ArgumentNullException.ThrowIfNull(editorNativePlan);
        return new(
            target,
            () => new WindowsX64GameBuildTarget(supportPackValidator),
            new WindowsX64PlayerSupportPackSource(nativePlan, context.host, context.dotnetHost, bindingGenerator, supportPackValidator),
            new WindowsX64NativeToolchainProvider(context.dotnetHost),
            "platforms/WindowsX64/editor/Inno.Editor.WindowsX64/Inno.Editor.WindowsX64.csproj",
            [nativePlan, editorNativePlan, shaderToolsPlan],
            bindingGenerator,
            [new ManagedDeploymentID(ManagedDeploymentID.CORE_CLR), new ManagedDeploymentID(ManagedDeploymentID.NATIVE_AOT)]
        );
    }
}
