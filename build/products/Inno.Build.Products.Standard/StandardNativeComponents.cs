using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Build.Toolchains;
using Inno.Build.Toolchains.Bgfx;
using Inno.Build.Toolchains.MiniAudio;
using Inno.Build.Toolchains.Sdl3;
using Inno.Build.Toolchains.Text;
using Inno.Build.Toolchains.UI;

namespace Inno.Build.Products.Standard;

/// <summary>
/// Declares the standard product closures while keeping backend selection out of shared build mechanisms.
/// </summary>
public sealed class StandardNativeComponents
{
    private readonly BgfxNativeBuild m_bgfx = new();
    private readonly BgfxToolsBuild m_bgfxTools = new();
    private readonly UIToolchain m_ui = new();
    private readonly TextToolchain m_text = new();
    private readonly Sdl3Toolchain m_sdl3 = new();
    private readonly MiniAudioToolchain m_miniAudio = new();

    private readonly StandardNativeDeployment m_standardNativeDeployment = new();

    /// <summary>
    /// Composes the standard Player's reusable native components with explicit deployment policies.
    /// </summary>
    /// <param name="profile">
    /// The selected integration-owned BGFX SDK invocation for standalone component builds.
    /// </param>
    /// <param name="options">
    /// The platform-owned configuration for each named component.
    /// </param>
    /// <param name="layout">
    /// The platform-owned destination of each component output, or null to exclude it.
    /// </param>
    /// <returns>
    /// A fresh immutable Player plan without resolving tools or touching source files.
    /// </returns>
    public ProductNativeBuildPlan CreatePlayer(
        BgfxNativeBuildProfile profile,
        Func<string, NativeComponentBuildOptions> options,
        Func<string, string, string, string?> layout
    ) => new("player", CreatePlayerSteps(RequireProfile(profile), options, layout), m_standardNativeDeployment.CreateMetadata);

    /// <summary>
    /// Selects only the offline graphics compiler component needed for shader publication.
    /// </summary>
    /// <param name="profile">
    /// The selected integration-owned BGFX SDK invocation for standalone component builds.
    /// </param>
    /// <param name="options">
    /// The platform-owned configuration for each named component.
    /// </param>
    /// <param name="layout">
    /// The platform-owned destination of each component output, or null to exclude it.
    /// </param>
    /// <returns>
    /// An immutable tool product without runtime or Editor presentation dependencies.
    /// </returns>
    public ProductNativeBuildPlan CreateShaderTools(
        BgfxNativeBuildProfile profile,
        Func<string, NativeComponentBuildOptions> options,
        Func<string, string, string, string?> layout
    ) => new("shader-tools", [CreateShaderToolsStep(RequireProfile(profile), options, layout)], m_standardNativeDeployment.CreateMetadata);

    /// <summary>
    /// Composes the shared runtime closure and the Editor's presentation and authoring tools.
    /// </summary>
    /// <param name="profile">
    /// The selected integration-owned BGFX SDK invocation for standalone component builds.
    /// </param>
    /// <param name="options">
    /// The platform-owned configuration for each named component.
    /// </param>
    /// <param name="layout">
    /// The platform-owned destination of each component output, or null to exclude it.
    /// </param>
    /// <returns>
    /// A fresh immutable Editor plan.
    /// </returns>
    public ProductNativeBuildPlan CreateEditor(
        BgfxNativeBuildProfile profile,
        Func<string, NativeComponentBuildOptions> options,
        Func<string, string, string, string?> layout
    ) {
        List<ProductNativeBuildStep> steps = CreatePlayerSteps(RequireProfile(profile), options, layout);
        steps.Add(CreateShaderToolsStep(profile, options, layout));
        return new("editor", steps, m_standardNativeDeployment.CreateMetadata);
    }

    /// <summary>
    /// Declares the real static component closure consumed by an explicit aggregate executor.
    /// </summary>
    /// <param name="options">
    /// The platform-owned configuration for each named component.
    /// </param>
    /// <param name="layout">
    /// The platform-owned destination of each component output, or null to exclude it.
    /// </param>
    /// <returns>
    /// A Player closure with static recipes and no unused standalone producers.
    /// </returns>
    public ProductNativeBuildPlan CreateStaticPlayer(
        Func<string, NativeComponentBuildOptions> options,
        Func<string, string, string, string?> layout
    ) {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(layout);
        List<ProductNativeBuildStep> steps = CreatePlayerSteps(null, options, layout);
        if (steps.Any(static step => step.options.libraryKind != NativeLibraryKind.Static))
        {
            throw new ArgumentException("Static aggregation requires explicit static component linkage.", nameof(options));
        }
        return new("player", steps);
    }

    private BgfxNativeBuildProfile RequireProfile(BgfxNativeBuildProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile;
    }

    private ProductNativeBuildStep CreateShaderToolsStep(
        BgfxNativeBuildProfile profile,
        Func<string, NativeComponentBuildOptions> options,
        Func<string, string, string, string?> layout
    ) => new(
        "bgfx-tools",
        m_bgfxTools.componentDescriptor,
        options("bgfx-tools"),
        [],
        (
            context,
            dependencies,
            token
        ) => m_bgfxTools.BuildAsync(context, profile, token),
        context => m_bgfxTools.CreateRecipe(context, profile),
        (
            relative,
            target
        ) => layout("bgfx-tools", relative, target),
        configuration: "release"
    );

    private List<ProductNativeBuildStep> CreatePlayerSteps(
        BgfxNativeBuildProfile? profile,
        Func<string, NativeComponentBuildOptions> options,
        Func<string, string, string, string?> layout
    ) => [
        new ProductNativeBuildStep(
            "bgfx",
            m_bgfx.componentDescriptor,
            options("bgfx"),
            [],
            profile is null ? null : (
                context,
                dependencies,
                token
            ) => m_bgfx.BuildAsync(context, profile, token),
            profile is null ? null : context => m_bgfx.CreateRecipe(context, profile),
            (
                relative,
                target
            ) => layout("bgfx", relative, target)
        ),
        new ProductNativeBuildStep(
            "sdl3",
            m_sdl3.componentDescriptor,
            options("sdl3"),
            [],
            profile is null ? null : (
                context,
                dependencies,
                token
            ) => m_sdl3.BuildAsync(context, token),
            profile is null ? null : m_sdl3.CreateRecipe,
            (
                relative,
                target
            ) => layout("sdl3", relative, target)
        ),
        new ProductNativeBuildStep(
            "miniaudio",
            m_miniAudio.componentDescriptor,
            options("miniaudio"),
            [],
            profile is null ? null : (
                context,
                dependencies,
                token
            ) => m_miniAudio.BuildAsync(context, token),
            profile is null ? null : m_miniAudio.CreateRecipe,
            (
                relative,
                target
            ) => layout("miniaudio", relative, target)
        ),
        new ProductNativeBuildStep(
            "text",
            m_text.componentDescriptor,
            options("text"),
            [],
            profile is null ? null : (
                context,
                dependencies,
                token
            ) => m_text.BuildAsync(context, token),
            profile is null ? null : m_text.CreateRecipe,
            (
                relative,
                target
            ) => layout("text", relative, target)
        ),
        new ProductNativeBuildStep(
            "ui",
            m_ui.componentDescriptor,
            options("ui"),
            [],
            profile is null ? null : (
                context,
                dependencies,
                token
            ) => m_ui.BuildAsync(context, token),
            profile is null ? null : m_ui.CreateRecipe,
            (
                relative,
                target
            ) => layout("ui", relative, target)
        )
    ];
}
