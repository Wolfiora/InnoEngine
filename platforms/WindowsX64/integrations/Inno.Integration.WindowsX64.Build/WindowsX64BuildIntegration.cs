using System;
using Inno.Build.Bindings;
using Inno.Build.Composition;
using Inno.Build.Products.Standard;
using Inno.Build.SupportPacks;
using Inno.Build.Toolchains;
using Inno.Build.WindowsX64;
using Inno.Integration.WindowsX64.Bgfx;

namespace Inno.Integration.WindowsX64.Build;

/// <summary>
/// Composes this platform's binding, component and deployment policies.
/// </summary>
public static class WindowsX64BuildIntegration
{
    /// <summary>
    /// Creates the complete platform registration without discovering tools or writing outputs.
    /// </summary>
    /// <param name="context">
    /// The explicit operation host.
    /// </param>
    /// <returns>
    /// A platform contribution containing its selected native and binding capabilities.
    /// </returns>
    public static BuildPlatformContribution Create(BuildCompositionContext context)
    {
        var standardNativeComponents = new StandardNativeComponents();
        var standardNativeDeployment = new StandardNativeDeployment();
        var standardSupportPackRequirements = new StandardSupportPackRequirements();
        ArgumentNullException.ThrowIfNull(context);
        var generator = new NativeBindingGenerator(WindowsX64BindingProfile.Create());
        ProductNativeBuildPlan player = standardNativeComponents.CreatePlayer(
            WindowsX64BgfxIntegration.nativeProfile,
            WindowsX64NativeProducts.Options,
            WindowsX64NativeLayout.Map
        );
        var validator = new PlayerSupportPackClosureValidator(
            standardSupportPackRequirements.CreateDynamic(player, WindowsX64BuildModule.target.id, ".dll"),
            new WindowsX64SupportPackValidator(),
            standardNativeDeployment.CreateValidator(WindowsX64BuildModule.target.id, ".dll")
        );
        var executor = new ComponentNativeProductExecutor();
        return WindowsX64BuildModule.CreateContribution(
            context,
            new NativeProductContribution(player, executor),
            new NativeProductContribution(
                standardNativeComponents.CreateEditor(
                    WindowsX64BgfxIntegration.nativeProfile,
                    WindowsX64NativeProducts.Options,
                    WindowsX64NativeLayout.Map
                ),
                executor
            ),
            new NativeProductContribution(
                standardNativeComponents.CreateShaderTools(
                    WindowsX64BgfxIntegration.nativeProfile,
                    WindowsX64NativeProducts.Options,
                    WindowsX64NativeLayout.Map
                ),
                executor
            ),
            validator,
            generator
        );
    }
}
