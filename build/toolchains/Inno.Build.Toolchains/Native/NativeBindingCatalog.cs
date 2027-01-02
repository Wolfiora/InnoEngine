using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

/// <summary>
/// Reads complete committed binding sets for one registered target without loading generation tools.
/// </summary>
/// <param name="targetID">
/// Registered product target.
/// </param>
/// <param name="abi">
/// Native ABI identifier.
/// </param>
/// <param name="runtime">
/// Managed runtime identifier.
/// </param>
/// <param name="profile">
/// Checkout-relative profile source.
/// </param>
/// <param name="runtimeImports">
/// Whether the profile forces runtime imports.
/// </param>
public sealed partial record NativeBindingCatalog(
    string targetID,
    string abi,
    string runtime,
    string profile,
    bool runtimeImports
) {
    /// <summary>
    /// Creates a portable receipt for a fully staged set. The caller owns publication.
    /// </summary>
    /// <param name="context">
    /// Source checkout and input snapshot.
    /// </param>
    /// <param name="component">
    /// Native owner of the set.
    /// </param>
    /// <param name="options">
    /// Effective product options.
    /// </param>
    /// <param name="directory">
    /// Private candidate directory.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels hashing.
    /// </param>
    public void WriteManifest(
        NativeBuildContext context,
        NativeComponentDescriptor component,
        NativeComponentBuildOptions options,
        string directory,
        CancellationToken cancellationToken
    ) {
        NativeBindingManifest manifest = Capture(context, component, options, directory, cancellationToken);
        File.WriteAllBytes(Path.Combine(directory, NativeBindingManifest.FILE_NAME), manifest.Serialize());
    }

    /// <summary>
    /// Validates all source receipts and records their inputs for the owning product.
    /// </summary>
    /// <param name="context">
    /// The current input verification phase.
    /// </param>
    /// <param name="request">
    /// Complete selection.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels source validation.
    /// </param>
    /// <returns>
    /// A deterministic identity of the selected sets.
    /// </returns>
    public async ValueTask<string> ComputeInputFingerprintAsync(
        NativeBuildContext context,
        NativeBindingGenerationRequest request,
        CancellationToken cancellationToken
    ) {
        using FileLease lease = await AcquireAsync(context.engineRoot, cancellationToken).ConfigureAwait(false);
        List<string> identities = [];
        foreach (NativeComponentDescriptor component in request.components.OrderBy(
            static component => component.id,
            StringComparer.Ordinal
        )) {
            identities.Add(Validate(context, request, component, cancellationToken));
        }
        return new NativeBuildFingerprint().Create(identities, [], cancellationToken);
    }

    /// <summary>
    /// Reads the common package declaration without restoring generation tooling.
    /// </summary>
    /// <param name="root">
    /// Engine checkout.
    /// </param>
    /// <returns>
    /// The declared package version.
    /// </returns>
    public static string GetPackageVersion(string root)
        => XDocument.Load(Path.Combine(root, "build/msbuild/Inno.Packages.props"))
            .Descendants("InnoBgcsPackageVersion")
            .Single().Value;

    /// <summary>
    /// Checks a standalone managed build against the same receipt as product selection.
    /// </summary>
    /// <param name="root">
    /// Engine checkout.
    /// </param>
    /// <param name="project">
    /// Native component project.
    /// </param>
    /// <param name="componentID">
    /// Expected component identity.
    /// </param>
    /// <param name="target">
    /// Expected target.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels validation.
    /// </param>
    /// <returns>
    /// The verified receipt digest.
    /// </returns>
    public static string VerifySource(
        string root,
        string project,
        string componentID,
        string target,
        CancellationToken cancellationToken
    ) {
        string relative = Path.GetRelativePath(root, project).Replace('\\', '/');
        string owner = Path.GetDirectoryName(relative)!.Replace('\\', '/');
        var component = new NativeComponentDescriptor(
            componentID,
            relative,
            relative,
            bindingDefinition: Path.Join(owner, "Bindings", "bindings.props").Replace('\\', '/')
        );
        NativeBindingManifest manifest = NativeBindingManifest.Read(Path.Combine(root, owner, "Generated", target));
        var catalog = new NativeBindingCatalog(
            target,
            manifest.abi,
            manifest.runtime,
            manifest.profile,
            manifest.importMode == "libraryImport"
        );
        var options = new NativeComponentBuildOptions(
            Enum.Parse<NativeLibraryKind>(manifest.linkage),
            inputPaths: manifest.optionInputs,
            bindingLibraryName: manifest.library,
            bindingIncludeDirectories: manifest.includes
        );
        var request = new NativeBindingGenerationRequest(
            [component],
            target,
            componentOptions: new Dictionary<string, NativeComponentBuildOptions> { [relative] = options }
        );
        return catalog.Validate(new NativeBuildContext(root, "release"), request, component, cancellationToken);
    }

    internal string Validate(
        NativeBuildContext context,
        NativeBindingGenerationRequest request,
        NativeComponentDescriptor component,
        CancellationToken cancellationToken
    ) {
        string directory = Path.Combine(component.GetNativeRoot(context.engineRoot), "Generated", targetID);
        try
        {
            if (request.targetID != targetID || context.toolchain is { } toolchain && toolchain.targetID != targetID)
            {
                throw new InvalidDataException("Foreign target requested.");
            }
            NativeComponentBuildOptions options = request.componentOptions[component.nativeProject];
            NativeBindingManifest expected = Capture(context, component, options, directory, cancellationToken);
            string path = Path.Combine(directory, NativeBindingManifest.FILE_NAME);
            context.CaptureInputs([NativeBuildInput.FromPath(context.engineRoot, directory)], cancellationToken);
            byte[] bytes = File.ReadAllBytes(path);
            if (!bytes.AsSpan().SequenceEqual(expected.Serialize()))
            {
                throw new InvalidDataException("Stale inputs, metadata or output inventory at " + path);
            }
            string fingerprint = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (request.expectedFingerprints.TryGetValue(component.nativeProject, out string? selected) && selected != fingerprint)
            {
                throw new InvalidDataException("Selected binding identity changed.");
            }
            return fingerprint;
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or JsonException or KeyNotFoundException)
        {
            throw new InvalidDataException(
                $"Invalid bindings for {component.id}/{targetID} in {directory}. {failure.Message} "
                + $"Run dotnet run --project entry/InnoEngine.Build -- bindings generate --component {component.id} --target {targetID}",
                failure
            );
        }
    }

    private NativeBindingManifest Capture(
        NativeBuildContext context,
        NativeComponentDescriptor component,
        NativeComponentBuildOptions options,
        string directory,
        CancellationToken cancellationToken
    ) {
        string root = context.engineRoot;
        string definition = NativeBindingManifest.Resolve(root, component.bindingDefinition!);
        string inputs = Path.GetDirectoryName(definition)!;
        XDocument properties = XDocument.Load(definition);
        if (properties.Descendants("InnoNativeComponentId").Single().Value != component.id)
        {
            throw new InvalidDataException("Unexpected component in " + definition);
        }
        string config = NativeBindingManifest.Resolve(inputs, properties.Descendants("InnoBindingConfig").Single().Value);
        using JsonDocument settings = JsonDocument.Parse(File.ReadAllBytes(config));
        string library = options.bindingLibraryName ?? settings.RootElement.GetProperty("library").GetProperty("nativeName").GetString()!;
        string mode = runtimeImports ? "libraryImport" : settings.RootElement.GetProperty("api").GetProperty("importMode").GetString()!;
        string native = Path.Combine(directory, "Native");
        SortedDictionary<string, string> outputs = NativeBindingManifest.Inventory(directory, cancellationToken);
        if (!outputs.ContainsKey("Managed/Bindings.cs") || outputs.Keys.Any(static path => (
            path != "Managed/Bindings.cs" && !path.StartsWith("Native/", StringComparison.Ordinal)
        ))
        ) {
            throw new InvalidDataException("Expected one managed binding and its native sources.");
        }
        NativeBindingCompilation compilation = NativeBindingCompilation.Load(native);
        var files = new HashSet<string>(StringComparer.Ordinal) { "Managed/Bindings.cs", "Native/compilation.json" };
        foreach (NativeBindingSourceFile input in compilation.files)
        {
            NativeBindingSourceRoot source = compilation.roots.Single(entry => entry.id == input.rootId);
            if (!source.frozen && input.sha256 is not null)
            {
                throw new InvalidDataException("Binding contains a local SDK digest: " + input.relativePath);
            }
            if (source.generated)
            {
                string path = "Native/" + input.relativePath;
                files.Add(path);
                if (outputs.GetValueOrDefault(path) != input.sha256)
                {
                    throw new InvalidDataException("Changed native output " + path);
                }
            }
        }
        if (!files.SetEquals(outputs.Keys))
        {
            throw new InvalidDataException("Unexpected native files in " + directory);
        }
        string generator = Path.Combine(root, "build/bindings/Inno.Build.Bindings");
        IEnumerable<string> paths = Directory.EnumerateFiles(generator, "*.cs", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(generator, path).Replace('\\', '/').Split('/').Any(static part => part is "bin" or "obj"))
            .Append(Path.Combine(generator, "Inno.Build.Bindings.csproj"))
            .Append(inputs)
            .Append(NativeBindingManifest.Resolve(root, profile))
            .Concat(options.inputPaths.Select(path => NativeBindingManifest.Resolve(root, path)))
            .Concat(
                compilation.roots.Where(static source => source.frozen && !source.generated)
                    .Select(source => NativeBindingManifest.Resolve(root, source.directory))
            );
        NativeInputSnapshot inputsSnapshot = context.CaptureInputs(
            paths.Distinct(StringComparer.Ordinal).Select(path => NativeBuildInput.FromPath(root, path)),
            cancellationToken
        );
        var portable = new NativeInputSnapshot(
            inputsSnapshot.entries.Select(entry =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] content = NativeBindingCompilation.ReadSource(entry.physicalPath, out byte[] observed);
                if (!observed.AsSpan().SequenceEqual(entry.hash))
                {
                    throw new IOException("Input changed during binding verification: " + entry.logicalPath);
                }
                return entry with { hash = SHA256.HashData(content) };
            })
        );
        string identity = NativeBuildFingerprint.Create([component.id, targetID, abi, runtime, library, mode], portable);
        return new(
            1,
            component.id,
            targetID,
            abi,
            runtime,
            library,
            options.libraryKind.ToString(),
            mode,
            GetPackageVersion(root),
            profile,
            options.inputPaths.ToArray(),
            options.bindingIncludeDirectories.ToArray(),
            identity,
            outputs
        );
    }
}
