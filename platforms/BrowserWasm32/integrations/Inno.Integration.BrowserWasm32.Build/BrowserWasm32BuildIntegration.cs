using System;
using Inno.Build.Bindings;
using Inno.Build.BrowserWasm32;
using Inno.Build.Composition;
using Inno.Build.Products.Standard;
using Inno.Build.SupportPacks;
using Inno.Build.Toolchains;
using Inno.Integration.BrowserWasm32.Bgfx;

namespace Inno.Integration.BrowserWasm32.Build;

/// <summary>
/// Composes this platform's binding, component and deployment policies.
/// </summary>
public sealed class BrowserWasm32BuildIntegration
{
    private readonly BrowserWasm32BuildModule m_module = new();
    private readonly BrowserWasm32BindingProfile m_bindings = new();
    private readonly BrowserWasm32NativeLayout m_layout = new();
    private readonly BrowserWasm32LinkerSettings m_linker = new();

    /// <summary>
    /// Gets the backend configuration shared by native publication and content compilation in this distribution.
    /// </summary>
    public BrowserWasm32BgfxIntegration bgfx { get; } = new();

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
        var standardSupportPackRequirements = new StandardSupportPackRequirements();
        ArgumentNullException.ThrowIfNull(context);
        var generator = new NativeBindingGenerator(m_bindings.Create());
        var products = new BrowserWasm32NativeProducts();
        ProductNativeBuildPlan player = standardNativeComponents.CreateStaticPlayer(products.Options, m_layout.Map);
        var validator = new PlayerSupportPackClosureValidator(
            standardSupportPackRequirements.CreateStatic(player, BrowserWasm32BuildModule.target.id, m_linker.plan),
            new BrowserWasm32SupportPackValidator(),
            null
        );
        return m_module.CreateContribution(context, player, validator, generator);
    }
}
