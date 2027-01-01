using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Inno.Build.Toolchains;

/// <summary>
/// Freezes a component's input closure, ordered tool selection and intermediate owner.
/// </summary>
public sealed class NativeBuildRecipe
{
    /// <summary>
    /// Creates a complete recipe without inferring implementation identity from an assembly MVID.
    /// </summary>
    /// <param name="owner">
    /// The explicit component descriptor identifying source and intermediate owners.
    /// </param>
    /// <param name="component">
    /// The component's portable artifact path segment.
    /// </param>
    /// <param name="targetID">
    /// The ABI's portable artifact path segment.
    /// </param>
    /// <param name="inputs">
    /// The complete source, generator, executor and SDK input closure.
    /// </param>
    /// <param name="declarations">
    /// Ordered compiler, linker, include-search and non-file inputs; order is significant.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A component or target is not a portable segment, or an input is null.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// A required owner or collection is null.
    /// </exception>
    public NativeBuildRecipe(
        NativeComponentDescriptor owner,
        string component,
        string targetID,
        IEnumerable<NativeBuildInput> inputs,
        IEnumerable<string> declarations
    ) {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(declarations);
        ValidateSegment(component);
        ValidateSegment(targetID);
        NativeBuildInput[] frozenInputs = inputs.ToArray();
        string[] frozenDeclarations = declarations.ToArray();
        if (frozenInputs.Any(static input => input is null)
            || frozenDeclarations.Any(static declaration => declaration is null)
        ) {
            throw new ArgumentException("A recipe cannot contain null inputs or declarations.");
        }
        this.owner = owner;
        this.component = component;
        this.targetID = targetID;
        this.inputs = Array.AsReadOnly(frozenInputs);
        this.declarations = Array.AsReadOnly(frozenDeclarations);
    }

    /// <summary>
    /// Gets the declared intermediate owner independently of assembly location and MVID.
    /// </summary>
    public NativeComponentDescriptor owner { get; }

    /// <summary>
    /// Gets the component's artifact path segment.
    /// </summary>
    public string component { get; }

    /// <summary>
    /// Gets the target ABI's artifact path segment.
    /// </summary>
    public string targetID { get; }

    /// <summary>
    /// Gets the frozen declarations of physical inputs and their logical identities.
    /// </summary>
    public IReadOnlyList<NativeBuildInput> inputs { get; }

    /// <summary>
    /// Gets ordered non-file inputs; callers must explicitly sort unordered metadata before construction.
    /// </summary>
    public IReadOnlyList<string> declarations { get; }

    /// <summary>
    /// Adds one explicitly selected published dependency while preserving the recipe's frozen execution tools.
    /// </summary>
    /// <param name="input">
    /// The dependency file whose bytes participate in compilation.
    /// </param>
    /// <param name="fingerprint">
    /// The immutable dependency artifact identity selected by the product.
    /// </param>
    /// <returns>
    /// A new declaration with the dependency input and identity; this recipe is unchanged.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The dependency identity is empty.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The input is null.
    /// </exception>
    public NativeBuildRecipe WithDependency(
        NativeBuildInput input,
        string fingerprint
    ) {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        return new(
            owner,
            component,
            targetID,
            inputs.Append(input),
            declarations.Append("dependency=" + fingerprint)
        ) { toolchain = toolchain };
    }

    /// <summary>
    /// Declares a component's source, execution and SDK inputs before binding outputs need to exist.
    /// The artifact publisher attaches the exact selected generation before hashing or compiling.
    /// </summary>
    /// <param name="context">
    /// The operation's checkout and previously selected host tools.
    /// </param>
    /// <param name="owner">
    /// The component project whose implementation participates in recipe identity.
    /// </param>
    /// <param name="component">
    /// The native component artifact segment.
    /// </param>
    /// <param name="targetID">
    /// The selected target ABI.
    /// </param>
    /// <param name="inputPaths">
    /// All handwritten native sources, component tools and build definitions.
    /// Selected managed bindings and generated bridges are attached by the publisher.
    /// </param>
    /// <param name="declarations">
    /// Ordered component arguments and generation identities.
    /// </param>
    /// <param name="implementationPaths">
    /// The complete explicit implementation inputs used by this component, excluding unrelated product code.
    /// </param>
    /// <param name="sourceExclusions">
    /// Checkout-relative directory exclusions for composite recipes. Single components use their own source declaration.
    /// </param>
    /// <returns>
    /// The frozen component declaration, without generating bindings or reading generated output.
    /// Unrelated build and Editor implementation assemblies do not affect it.
    /// </returns>
    /// <exception cref="FileNotFoundException">
    /// A required executor or component project is absent from the checkout.
    /// </exception>
    public static NativeBuildRecipe CreateForComponent(
        NativeBuildContext context,
        NativeComponentDescriptor owner,
        string component,
        string targetID,
        IEnumerable<string> inputPaths,
        IEnumerable<string> declarations,
        IEnumerable<string> implementationPaths,
        IEnumerable<string>? sourceExclusions = null
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentNullException.ThrowIfNull(declarations);
        ArgumentNullException.ThrowIfNull(implementationPaths);
        NativeComponentBuildOptions options = context.RequireComponentOptions(owner);
        context.toolchain?.linkPlan.GetFileExtension(options.libraryKind);
        string projectFile = Path.GetFullPath(owner.toolchainProject, context.engineRoot);
        if (!File.Exists(projectFile))
        {
            throw new FileNotFoundException("A native recipe owner project is unavailable.", projectFile);
        }
        string[] exclusions = (sourceExclusions ?? owner.staticBuild?.excludedDirectories ?? [])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        IEnumerable<NativeBuildInput> sources = inputPaths.Select(path =>
        {
            NativeBuildInput input = NativeBuildInput.FromPath(context.engineRoot, path);
            string prefix = input.logicalPath + "/";
            return input with
            {
                excludedDirectories = exclusions.Select(static directory => "engine/" + directory)
                    .Where(directory => directory.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(directory => directory[prefix.Length..])
                    .ToArray()
            };
        });
        List<string> paths =
        [
            ..options.inputPaths.Select(path => Path.GetFullPath(path, context.engineRoot)),
            ..(context.toolchain?.inputPaths ?? []),
            projectFile
        ];
        paths.AddRange(implementationPaths);
        string commonRoot = Path.Combine(context.engineRoot, "build", "toolchains", "Inno.Build.Toolchains");
        paths.AddRange(
            new[] {
                "NativeBuildContext.cs",
                "ToolchainEnvironment.cs",
                "ToolchainLayout.cs",
                "BuildArtifactManifest.cs",
                "ToolchainWorkingDirectory.cs"
            }
                .Select(file => Path.Combine(commonRoot, file))
        );
        paths.AddRange(
            new[]
            {
                "NativeArtifactPublisher.cs",
                "ProductNativeCacheLookup.cs",
                "NativeBuildFingerprint.cs",
                "NativeBuildInput.cs",
                "NativeWorkspaceIdentity.cs",
                "NativeBindingInputPaths.cs",
                "NativeBuildInputState.cs",
                "NativeInputSnapshot.cs",
                "NativeInputReadCache.cs",
                "NativeInputVerificationScope.cs",
                "NativeBuildPhaseStatistics.cs",
                "NativeBuildProduct.cs",
                "NativeBuildStatistics.cs",
                "NativeToolchainSelection.cs",
                "NativeBuildRecipe.cs",
                "ProductNativeBuildResult.cs",
                "NativeArtifact.cs",
                "NativeCompilerInputs.cs",
                "NativeLinkPlan.cs",
                "NativeCMakeExecutor.cs",
                "NativeCMakeSource.cs",
                "NativeComponentBuildOptions.cs",
                "ProductNativeBuildStep.cs",
                "ProductNativeBuildPlan.cs",
                "NativeInputMaterializer.cs",
                "NativeBindingGenerationDescriptor.cs",
                "NativeBindingGenerationResult.cs",
                "NativeBindingPreparation.cs",
                "NativeBindingCatalog.cs",
                "NativeBindingCatalog.Selection.cs",
                "NativeBindingManifest.cs",
                "NativeComponentDescriptor.cs",
                "NativeStaticBuildDefinition.cs",
                "NativeToolchainPreparation.cs",
                "BuildHostDescriptor.cs",
                "NativeBindingCompilation.cs",
                "NativeBindingSourceRoot.cs",
                "NativeBindingSourceFile.cs",
                "NativeBindingIncludeDirectory.cs",
                "NativeBindingCMake.cs"
            }.Select(file => Path.Combine(commonRoot, "Native", file))
        );
        paths.AddRange(
            new[] { "BuildHostServices.cs", "IToolchainWorkspaceProvider.cs", "PhysicalToolchainWorkspaceProvider.cs" }
                .Select(file => Path.Combine(commonRoot, "Host", file))
        );
        paths.AddRange((context.toolchain?.host.services.inputPaths ?? []).Select(path => Path.GetFullPath(path, context.engineRoot)));
        paths.Add(Path.Combine(commonRoot, "Managed", "DotNetSdkEnvironment.cs"));
        paths.Add(Path.Combine(commonRoot, "Cache", "BuildArtifactReadLease.cs"));
        paths.Add(Path.Combine(commonRoot, "Cache", "BuildArtifactWriteLease.cs"));
        paths.Add(Path.Combine(commonRoot, "Cache", "BuildCachePublisher.cs"));
        paths.Add(Path.Combine(commonRoot, "Cache", "BuildCacheFileInventory.cs"));
        paths.Add(Path.Combine(commonRoot, "Cache", "BuildCacheCleanupPlan.cs"));
        string ioRoot = Path.Combine(context.engineRoot, "src", "foundation", "core", "Inno.Core.IO");
        paths.AddRange(
            new[]
            {
                "AtomicDirectory.cs",
                "AtomicFile.cs",
                "DirectoryCleanupException.cs",
                "FileSystemRename.cs",
                "FileLease.cs",
                "PathBoundary.cs",
                "ProcessOwnerStamp.cs",
                "ProcessOwnerState.cs",
                "ProcessOwnedDirectory.cs",
                "ProcessOwnedDirectoryDescriptor.cs",
                "CoordinatedFileLease.cs"
            }
                .Select(file => Path.Combine(ioRoot, file))
        );
        return new NativeBuildRecipe(
            owner,
            component,
            targetID,
            sources.Concat(paths.Select(path => NativeBuildInput.FromPath(context.engineRoot, path))),
            new[] { component, targetID, context.configuration, "executionRoot=" + context.engineRoot }.Concat(declarations)
                .Concat(exclusions.Select(static path => "exclude-directory=" + path))
                .Concat(options.declarations)
                .Concat(context.toolchain?.declarations ?? [])
        ) { toolchain = context.toolchain };
    }

    internal NativeToolchainSelection? toolchain { get; private init; }

    /// <summary>
    /// Freezes the selected output bytes and generation identity into the executable recipe.
    /// </summary>
    internal NativeBuildRecipe WithBindingGeneration(
        string engineRoot,
        NativeBindingGenerationDescriptor generation
    ) {
        IEnumerable<NativeBuildInput> generated = [NativeBuildInput.FromPath(engineRoot, generation.bindingsPath)];
        if (generation.nativeDirectory.Length > 0)
        {
            generated = generated.Append(NativeBuildInput.FromPath(engineRoot, generation.nativeDirectory))
                .Concat(
                    NativeBindingCompilation.Load(generation.nativeDirectory)
                        .GetInputs(engineRoot, generation.nativeDirectory, toolchain?.compilerInputs)
                );
        }
        return new NativeBuildRecipe(
            owner,
            component,
            targetID,
            inputs.Concat(generated),
            declarations.Append("bindings=" + generation.fingerprint)
                .Append("bindingNativeRoot=" + generation.nativeDirectory)
        ) { toolchain = toolchain };
    }

    private static void ValidateSegment(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value is "." or ".." || value.Any(static character => (
            !char.IsAsciiLetterOrDigit(character)
            && character is not ('-' or '_' or '.')
        ))) {
            throw new ArgumentException("Native component and target identities must be single path segments.", nameof(value));
        }
    }
}
