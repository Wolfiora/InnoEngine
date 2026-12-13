using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;

namespace Inno.Build.BrowserWasm32;

/// <summary>
/// Aggregates explicitly selected backend static recipes using a frozen Emscripten SDK.
/// </summary>
public sealed class BrowserWasm32NativeProductExecutor : INativeProductExecutor
{
    private readonly NativeArtifactPublisher m_nativeArtifactPublisher = new();
    private readonly NativeBindingCompilation.Reader m_nativeBindingCompilationReader = new();
    private readonly NativeBindingGenerationDescriptor.Store m_nativeBindingGenerationDescriptorStore = new();
    private readonly NativeBindingPreparation m_nativeBindingPreparation = new();
    private readonly NativeBuildRecipe.Factory m_nativeBuildRecipeFactory = new();
    private readonly NativeCMakeExecutor m_nativeCMakeExecutor = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    /// <summary>
    /// Gets the sole owner of Browser aggregation, ABI constraints and SDK link support.
    /// </summary>
    public static NativeComponentDescriptor componentDescriptor { get; } = new(
        "browser",
        "platforms/BrowserWasm32/build/Inno.Build.BrowserWasm32/Inno.Build.BrowserWasm32.csproj",
        "platforms/BrowserWasm32/build/Inno.Build.BrowserWasm32/Inno.Build.BrowserWasm32.csproj"
    );

    /// <summary>
    /// Publishes one exact static closure without discovering components or reselecting tools.
    /// </summary>
    /// <param name="context">
    /// The owned checkout and previously resolved Emscripten selection.
    /// </param>
    /// <param name="plan">
    /// The frozen product component graph with backend-owned static definitions.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels generation and drains active compilation before returning.
    /// </param>
    /// <returns>
    /// The immutable complete native closure and corresponding managed binding selection.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The tools, target or static component capability are incompatible.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// A component produces an incomplete or foreign archive closure.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Preparation was canceled before publication.
    /// </exception>
    public async Task<ProductNativeBuildResult> BuildAsync(
        NativeBuildContext context,
        ProductNativeBuildPlan plan,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();
        NativeToolchainSelection tools = context.RequireToolchain();
        if (tools.targetID != BrowserWasm32BuildModule.target.id.value || context.configuration != "release")
        {
            throw new InvalidOperationException("Browser static publication requires an explicit Release wasm32 selection.");
        }
        foreach (ProductNativeBuildStep step in plan.steps)
        {
            if (step.options.libraryKind != NativeLibraryKind.Static || step.component.staticBuild is null)
            {
                throw new InvalidOperationException($"Component '{step.id}' has no selected static build capability.");
            }
        }

        NativeBindingGenerationResult generations = await m_nativeBindingPreparation.PrepareAsync(
            context,
            plan.steps.Select(static step => step.component).ToArray(),
            plan.steps.ToDictionary(static step => step.component.nativeProject, static step => step.options, StringComparer.Ordinal),
            cancellationToken
        ).ConfigureAwait(false);
        try
        {
            context = context
                .WithBindings(generations)
                .WithComponentOptions(componentDescriptor, new NativeComponentBuildOptions(NativeLibraryKind.Static));
            string owner = componentDescriptor.GetToolchainRoot(context.engineRoot);
            string[] inputs = plan.steps
                .SelectMany(step => step.component.staticBuild!.inputPaths
                    .Append(step.component.staticBuild.cmakeFile)
                    .Select(path => Path.GetFullPath(path, context.engineRoot))
                    .Concat(step.options.inputPaths.Select(path => Path.GetFullPath(path, context.engineRoot))))
                .Concat(generations.Values.Select(static generation => generation.bindingsPath))
                .Concat(
                    generations.Values.Where(static generation => generation.nativeDirectory.Length != 0)
                        .Select(static generation => generation.nativeDirectory)
                )
                .Concat(
                    generations.Values.Where(static generation => generation.nativeDirectory.Length != 0)
                        .SelectMany(generation => m_nativeBindingCompilationReader.Load(generation.nativeDirectory)
                            .GetInputs(context.engineRoot, generation.nativeDirectory)
                            .Select(static input => input.physicalPath))
                )
                .Append(Path.Combine(owner, "Native", "CMakeLists.txt"))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            string[] declarations = plan.steps.Select(step => step.id + "=" + step.component.staticBuild!.cmakeFile)
                .Concat(
                    plan.steps.SelectMany(step => step.component.staticBuild!.logicalOutputs
                        .Select(BrowserWasm32LinkerSettings.Create().GetStaticFileName)
                        .Select(name => step.id + ":archive=" + name))
                )
                .Concat(
                    plan.steps.SelectMany(static step => new[]
                    {
                        step.id + ":library=" + step.options.libraryKind,
                        step.id + ":native-source=" + step.component.staticBuild!.nativeSourceDirectory
                    }
                        .Concat(step.options.cmakeArguments.Select(argument => step.id + ":argument=" + argument)))
                )
                .Concat(
                    generations.OrderBy(static pair => pair.Key, StringComparer.Ordinal)
                        .Select(static pair => pair.Key + "=" + pair.Value.fingerprint)
                )
                .Append("product=" + plan.productID)
                .ToArray();
            NativeBuildRecipe recipe = m_nativeBuildRecipeFactory.CreateForComponent(
                context,
                componentDescriptor,
                "browser",
                tools.targetID,
                inputs,
                declarations,
                [Path.Combine(owner, "Native", "BrowserWasm32NativeProductExecutor.cs")]
            );
            NativeBuildProduct product = await m_nativeArtifactPublisher.PublishAsync(
                context,
                recipe,
                async (
                    @scoped,
                    output,
                    token
                ) =>
                {
                    string intermediate = scoped.GetNativeBuildRoot(componentDescriptor);
                    Directory.CreateDirectory(intermediate);
                    string selection = Path.Combine(intermediate, "Components.cmake");
                    NativeCMakeSource sources = await m_nativeCMakeExecutor.PrepareSourceAsync(
                        @scoped,
                        componentDescriptor,
                        token
                    ).ConfigureAwait(false);
                    WriteComponentSelection(selection, scoped.engineRoot, sources, plan, generations);
                    string build = await m_nativeCMakeExecutor.BuildAsync(
                        scoped,
                        componentDescriptor,
                        Path.Combine(owner, "Native"),
                        null,
                        [
                            "-DINNO_COMPONENT_SELECTION=" + selection,
                            "-DCMAKE_INSTALL_PREFIX=" + output,
                            "-DPython3_EXECUTABLE=" + tools.ResolveExecutable("python")
                        ],
                        token
                    ).ConfigureAwait(false);
                    await m_toolchainEnvironment.RunAsync(
                        scoped,
                        tools.ResolveExecutable("cmake"),
                        ["--install", build, "--component", "Inno"],
                        scoped.engineRoot,
                        tools.environment,
                        token
                    ).ConfigureAwait(false);
                    ValidateNativeOutputs(output, tools.targetID, plan);
                    m_nativeBindingGenerationDescriptorStore.WriteSelection(
                        Path.Combine(output, "Metadata", "BindingSelection.props"),
                        generations,
                        plan.steps.Where(step => generations.ContainsKey(step.component.nativeProject))
                            .ToDictionary(
                                static step => step.component.nativeProject,
                                static step => step.options.libraryKind,
                                StringComparer.Ordinal
                            )
                    );
                },
                describeOutputs: static (
                    @scoped,
                    output
                ) => Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories)
                    .Select(file => new NativeArtifact(
                        Path.GetRelativePath(output, file),
                        file,
                        Path.GetExtension(file) == ".a" ? NativeArtifactRole.StaticArchive : NativeArtifactRole.SupportFile
                    ))
                    .ToArray(),
                cancellationToken: cancellationToken
            ).ConfigureAwait(false);
            return new ProductNativeBuildResult([product], generations, Path.Combine(product.directory, "Outputs"), recipe);
        }
        catch
        {
            generations.Dispose();
            throw;
        }
    }

    private static void WriteComponentSelection(
        string path,
        string engineRoot,
        NativeCMakeSource sources,
        ProductNativeBuildPlan plan,
        IReadOnlyDictionary<string, NativeBindingGenerationDescriptor> generations
    ) {
        var text = new StringBuilder();
        int index = 0;
        foreach (ProductNativeBuildStep step in plan.steps)
        {
            string scope = "inno_component_" + index++;
            text.AppendLine("function(" + scope + ")");
            text.AppendLine("set(INNO_LIBRARY_KIND STATIC)");
            foreach (string argument in step.options.cmakeArguments)
            {
                string definition = sources.ResolveDefinition(argument);
                int separator = definition.IndexOf('=');
                string name = definition[2..separator].Split(':')[0];
                text.AppendLine("set(" + name + " " + CMakeLiteral(definition[(separator + 1)..]) + ")");
            }
            text.AppendLine("set(INNO_COMPONENT_ID " + CMakeLiteral(step.id) + ")");
            if (step.component.staticBuild!.nativeSourceDirectory is string nativeSource)
            {
                text.AppendLine(
                    "set(INNO_COMPONENT_NATIVE " + CMakeLiteral(sources.ResolvePath(Path.GetFullPath(nativeSource, engineRoot))) + ")"
                );
            }
            text.AppendLine(
                "include(" + CMakeLiteral(sources.ResolvePath(Path.GetFullPath(step.component.staticBuild!.cmakeFile, engineRoot))) + ")"
            );
            text.AppendLine("endfunction()");
            text.AppendLine(scope + "()");
        }
        File.WriteAllText(path, text.ToString());
    }

    private static void ValidateNativeOutputs(
        string directory,
        string targetID,
        ProductNativeBuildPlan plan
    ) {
        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (ProductNativeBuildStep step in plan.steps)
        {
            foreach (string archive in step.component.staticBuild!.logicalOutputs.Select(
                BrowserWasm32LinkerSettings.Create().GetStaticFileName
            )) {
                string path = Path.Combine(directory, step.id, targetID, archive);
                if (!File.Exists(path) || new FileInfo(path).Length == 0)
                {
                    throw new InvalidDataException($"Component '{step.id}' did not produce its required archive '{archive}'.");
                }
                expected.Add(path);
            }
        }
        if (!expected.SetEquals(Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)))
        {
            throw new InvalidDataException("The static candidate contains outputs outside its frozen component closure.");
        }
    }

    private static string CMakeLiteral(string value)
    {
        string portable = value.Replace('\\', '/');
        int delimiter = 0;
        while (portable.Contains("]" + new string('=', delimiter) + "]", StringComparison.Ordinal))
        {
            delimiter++;
        }
        var equals = new string('=', delimiter);
        return "[" + equals + "[" + portable + "]" + equals + "]";
    }
}
