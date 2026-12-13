using System;
using Inno.Build.Bindings;
using Inno.Build.Composition;
using Inno.Build.MacOSArm64;
using Inno.Build.Products.Standard;
using Inno.Build.SupportPacks;
using Inno.Build.Toolchains;
using Inno.Integration.MacOSArm64.Bgfx;

namespace Inno.Integration.MacOSArm64.Build;

/// <summary>
/// Composes this platform's binding, component and deployment policies.
/// </summary>
public sealed class MacOSArm64BuildIntegration
{
    private readonly MacOSArm64BuildModule m_module = new();
    private readonly MacOSArm64BindingProfile m_bindings = new();
    private readonly MacOSArm64NativeLayout m_layout = new();
    private readonly MacOSArm64NativeProducts m_products = new();

    /// <summary>
    /// Gets the backend configuration shared by native publication and content compilation in this distribution.
    /// </summary>
    public MacOSArm64BgfxIntegration bgfx { get; } = new();

    /// <summary>
    /// Creates the complete platform registration without discovering tools or writing outputs.
    /// </summary>
    /// <param name="context">
    /// The explicit operation host.
    /// </param>
    /// <returns>
    /// A platform contribution containing its selected native and binding capabilities.
    /// </returns>
    public BuildPlatformContribution Create(BuildCompositionContext context)
    {
        var standardNativeComponents = new StandardNativeComponents();
        var standardNativeDeployment = new StandardNativeDeployment();
        var standardSupportPackRequirements = new StandardSupportPackRequirements();
        ArgumentNullException.ThrowIfNull(context);
        var generator = new NativeBindingGenerator(m_bindings.Create());
        ProductNativeBuildPlan player = standardNativeComponents.CreatePlayer(
            MacOSArm64BgfxIntegration.nativeProfile,
            m_products.Options,
            m_layout.Map
        );
        var validator = new PlayerSupportPackClosureValidator(
            standardSupportPackRequirements.CreateDynamic(player, MacOSArm64BuildModule.target.id, ".dylib"),
            new MacOSArm64SupportPackValidator(),
            standardNativeDeployment.CreateValidator(MacOSArm64BuildModule.target.id, ".dylib")
        );
        var executor = new ComponentNativeProductExecutor();
        return m_module.CreateContribution(
            context,
            new NativeProductContribution(player, executor),
            new NativeProductContribution(
                standardNativeComponents.CreateEditor(MacOSArm64BgfxIntegration.nativeProfile, m_products.Options, m_layout.Map),
                executor
            ),
            new NativeProductContribution(
                standardNativeComponents.CreateShaderTools(MacOSArm64BgfxIntegration.nativeProfile, m_products.Options, m_layout.Map),
                executor
            ),
            validator,
            generator
        );
    }
}
