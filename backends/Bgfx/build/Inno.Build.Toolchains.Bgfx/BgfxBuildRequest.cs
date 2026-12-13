using System;
using System.IO;
using System.Linq;

namespace Inno.Build.Toolchains.Bgfx;

internal sealed class BgfxBuildRequest
{
    private readonly NativeBuildRecipe.Factory m_nativeBuildRecipeFactory = new();

    internal BgfxBuildRequest(
        NativeBuildContext operation,
        BgfxNativeBuildProfile profile,
        bool includeTools
    ) {
        ArgumentNullException.ThrowIfNull(operation);
        NativeToolchainSelection initial = operation.RequireToolchain();
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.targetID != initial.targetID)
        {
            throw new ArgumentException("The BGFX profile does not match the frozen toolchain target.", nameof(profile));
        }
        this.context = operation.WithToolchain(profile.SelectTools(operation, includeTools));
        this.component = includeTools ? BgfxToolsBuild.componentDescriptor : BgfxNativeBuild.componentDescriptor;
        NativeComponentBuildOptions options = context.RequireComponentOptions(component);
        if (options.libraryKind != NativeLibraryKind.Shared || options.cmakeArguments.Count != 0)
        {
            throw new NotSupportedException("The standalone graphics recipe requires shared linkage and its explicit generation profile.");
        }
        this.artifactToken = profile.artifactPathToken;
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactToken);
        string[] arguments = profile.generatorArguments?.ToArray()
                             ?? throw new ArgumentException("The BGFX profile has no generator arguments.", nameof(profile));
        if (arguments.Length == 0 || arguments.Any(static value => value is null))
        {
            throw new ArgumentException("The BGFX profile requires assigned generator arguments.", nameof(profile));
        }
        this.generatorArguments = includeTools
                                  ? ["--with-shared-lib", "--with-tools", .. arguments]
                                  : ["--with-shared-lib", .. arguments];
        this.bindingCmakeArguments = includeTools ? [] : profile.bindingCmakeArguments.ToArray();
        this.invocation = profile.CreateBuildInvocation(context, includeTools)
                          ?? throw new ArgumentException("The BGFX profile returned no SDK invocation.", nameof(profile));
        NativeToolchainSelection tools = context.RequireToolchain();
        this.compiler = tools.ResolveExecutable(invocation.tool);
        this.externalDirectory = Path.Combine(context.engineRoot, "extern");
        string bgfx = Path.Combine(externalDirectory, "bgfx");
        string bx = Path.Combine(externalDirectory, "bx");
        string bimg = Path.Combine(externalDirectory, "bimg");
        BgfxBuildUtils.ValidateSubmodules(bgfx, bx, bimg);
        this.genie = tools.ResolveExecutable("genie");
        string[] declarations =
        [
            "artifact=" + artifactToken,
            .. generatorArguments.Select(static value => "generate=" + value),
            .. bindingCmakeArguments.Select(static value => "bridge=" + value),
            "compiler=" + compiler,
            .. invocation.arguments.Select(static value => "compile=" + value)
        ];
        string implementation = component.GetToolchainRoot(context.engineRoot);
        this.recipe = m_nativeBuildRecipeFactory.CreateForComponent(
            context,
            component,
            includeTools ? "bgfx-tools" : "bgfx",
            tools.targetID,
            new[] { bgfx, bx, bimg, genie }.Concat(
                includeTools
                ? []
                : [Path.Combine(implementation, "Native", "SharedBindings", "CMakeLists.txt")]
            ),
            declarations,
            new[] { "BgfxBuildConstants.cs", "BgfxBuildInvocation.cs", "BgfxBuildRequest.cs", "BgfxBuildSession.cs",
                "BgfxBuildUtils.cs", "BgfxNativeBuild.cs", "BgfxNativeBuildProfile.cs", "BgfxToolsBuild.cs" }
                .Concat(includeTools ? [] : ["BgfxBindingProject.cs"])
                .Select(file => Path.Combine(implementation, file))
        );
    }

    internal NativeBuildContext context { get; }
    internal NativeComponentDescriptor component { get; }
    internal NativeBuildRecipe recipe { get; }
    internal string[] generatorArguments { get; }
    internal string[] bindingCmakeArguments { get; }
    internal BgfxBuildInvocation invocation { get; }
    internal string compiler { get; }
    internal string genie { get; }
    internal string externalDirectory { get; }
    internal string artifactToken { get; }
}
