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
public sealed class WindowsX64BuildIntegration
{
    private readonly WindowsX64BuildModule m_module = new();
    private readonly WindowsX64BindingProfile m_bindings = new();
    private readonly WindowsX64NativeLayout m_layout = new();
    private readonly WindowsX64NativeProducts m_products = new();

    /// <summary>
    /// Gets the backend configuration shared by native publication and content compilation in this distribution.
    /// </summary>
    public WindowsX64BgfxIntegration bgfx { get; } = new();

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
            WindowsX64BgfxIntegration.nativeProfile,
            m_products.Options,
            m_layout.Map
        );
        var validator = new PlayerSupportPackClosureValidator(
            standardSupportPackRequirements.CreateDynamic(player, WindowsX64BuildModule.target.id, ".dll"),
            new WindowsX64SupportPackValidator(),
            standardNativeDeployment.CreateValidator(WindowsX64BuildModule.target.id, ".dll")
        );
        var executor = new ComponentNativeProductExecutor();
        return m_module.CreateContribution(
            context,
            new NativeProductContribution(player, executor),
            new NativeProductContribution(
                standardNativeComponents.CreateEditor(WindowsX64BgfxIntegration.nativeProfile, m_products.Options, m_layout.Map),
                executor
            ),
            new NativeProductContribution(
                standardNativeComponents.CreateShaderTools(WindowsX64BgfxIntegration.nativeProfile, m_products.Options, m_layout.Map),
                executor
            ),
            validator,
            generator
        );
    }
}
