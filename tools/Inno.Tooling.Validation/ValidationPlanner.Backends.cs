using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Tooling.Validation;

internal static partial class ValidationPlanner
{
    internal static async Task<ValidationPlan> BindBackendsAsync(
        ValidationPlan plan,
        string packages,
        string? evidence = null,
        CancellationToken cancellationToken = default
    ) {
        var paths = new PathBoundary();
        var atomicFile = new AtomicFile();
        if (plan.backendStore is null || plan.backendPackages is not null || plan.nativeDependencies is null)
        {
            throw new InvalidDataException("Only a pending backend plan can bind platform packages.");
        }
        BackendPackageReceipt[] receipts = JsonSerializer.Deserialize<BackendPackageReceipt[]>(File.ReadAllBytes(packages))
                                           ?? throw new InvalidDataException("Missing backend acquisition receipts.");
        if (receipts.Any(static item => (
            item is null || string.IsNullOrEmpty(item.target)
            || !item.target.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-')
            || !Digest(item.sha256)
            || !Digest(item.manifestSha256)
        ))
            || receipts.Select(static receipt => receipt.target).Distinct(StringComparer.Ordinal).Count() != receipts.Length
        ) {
            throw new InvalidDataException("Incomplete or duplicate backend acquisition receipts.");
        }
        string store = paths.RequireUnlinkedPath(plan.root, paths.Resolve(plan.root, plan.backendStore));
        var assets = new JsonArray();
        var aggregates = new JsonArray();
        var coverage = new JsonArray();
        var productPayloads = new Dictionary<string, string>(StringComparer.Ordinal);
        var managed = new Dictionary<(string target, string configuration, string owner), string>();
        var payloads = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (BackendPackageReceipt receipt in receipts)
        {
            string directory = paths.Resolve(store, receipt.target);
            string installed = paths.RequireUnlinkedPath(store, Path.Combine(directory, "receipt.json"));
            if (JsonSerializer.Deserialize<BackendPackageReceipt>(File.ReadAllBytes(installed)) != receipt)
            {
                throw new InvalidDataException("Installed backend payload belongs to a different archive: " + receipt.target);
            }
            byte[] manifest = File.ReadAllBytes(paths.RequireUnlinkedPath(store, Path.Combine(directory, "manifest.json")));
            if (Convert.ToHexStringLower(SHA256.HashData(manifest)) != receipt.manifestSha256)
            {
                throw new InvalidDataException("Installed backend inventory changed: " + receipt.target);
            }
            using JsonDocument document = JsonDocument.Parse(manifest);
            JsonElement files = document.RootElement.GetProperty("files");
            JsonElement selection = files.EnumerateArray().Single(item => item.GetProperty("path").GetString() == "native/selection.json");
            byte[] native = File.ReadAllBytes(paths.RequireUnlinkedPath(store, Path.Combine(directory, "native/selection.json")));
            if (Convert.ToHexStringLower(SHA256.HashData(native)) != selection.GetProperty("sha256").GetString())
            {
                throw new InvalidDataException("The native selection changed after installation: " + receipt.target);
            }
            JsonNode catalog = JsonNode.Parse(native) ?? throw new InvalidDataException("Missing native selection.");
            foreach ((string, JsonArray) family in new[] { ("assets", assets), ("aggregates", aggregates), ("requests", coverage) })
            {
            foreach (JsonNode? item in catalog[family.Item1]!.AsArray())
            {
                if (item?["target"]?.GetValue<string>() != receipt.target)
                {
                    throw new InvalidDataException("A native selection names another platform.");
                }
                if (family.Item1 == "requests")
                {
                    string key = receipt.target
                                 + "/"
                                 + item["configuration"]!.GetValue<string>().ToLowerInvariant()
                                 + "/"
                                 + item["product"]!.GetValue<string>();
                    IOrderedEnumerable<string> digests = item["digests"]!
                        .AsArray()
                        .Select(static node => node!.GetValue<string>())
                        .Order(StringComparer.Ordinal);
                    if (!productPayloads.TryAdd(
                        key,
                        ValidationInputs.Identity(digests.Select(static digest => KeyValuePair.Create(digest, digest)))
                    )) {
                        throw new InvalidDataException("Duplicate deployed product request: " + key);
                    }
                }
                family.Item2.Add(item.DeepClone());
            }
            }
            if (document.RootElement.GetProperty("target").GetString() != receipt.target)
            {
                throw new InvalidDataException("The backend inventory declares a different platform.");
            }
            foreach (JsonElement file in files
                .EnumerateArray()
                .Where(item => item.GetProperty("path").GetString()!.StartsWith("managed/", StringComparison.Ordinal))
            ) {
                string owner = file.GetProperty("owner").GetString()!;
                string input = file.GetProperty("input").GetString()!;
                (string target, string, string owner) variant = (receipt.target, file.GetProperty("configuration").GetString()!, owner);
                if (managed.TryGetValue(variant, out string? prior) && prior != input)
                {
                    throw new InvalidDataException("A backend owner has conflicting compiler inputs: " + owner);
                }
                managed[variant] = input;
                string key = receipt.target + "/" + variant.Item2 + "/" + owner;
                if (!payloads.TryGetValue(key, out Dictionary<string, string>? filesByPath))
                {
                    payloads[key] = filesByPath = new(StringComparer.Ordinal);
                }
                filesByPath.Add(file.GetProperty("path").GetString()!, file.GetProperty("sha256").GetString()!);
            }
        }
        string selectionPath = paths.RequireUnlinkedPath(plan.root, paths.Resolve(plan.root, plan.nativeDependencies));
        byte[] selectionBytes = JsonSerializer.SerializeToUtf8Bytes(
            new { layout = "platform-packages", assets, aggregates, requests = coverage }
        );
        string host = plan.backendHost ?? string.Empty;
        ValidationNativeRequest[] requests = plan.nativeRequests ?? [];
        if (!plan.backendRequired && receipts.Length != 0)
        {
            throw new InvalidDataException("An independent managed plan must not acquire backend packages.");
        }
        IEnumerable<(string, string)> contexts = requests.Select(static request => (request.target, request.configuration))
            .Concat(
                plan.contexts.Values.Select(context => (host, context.properties.GetValueOrDefault("Configuration", plan.configuration)))
            )
            .Distinct();
        foreach ((string target, string configuration) in contexts.Where(_ => plan.backendRequired))
        {
            BackendInputPlan expected = await BackendInputsAsync(
                plan,
                target,
                selectionBytes,
                configuration,
                cancellationToken
            ).ConfigureAwait(false);
            if (expected.missingNativeProducts.Length != 0)
            {
                throw new InvalidDataException(
                    $"Missing native product for {target}/{configuration}: {string.Join(", ", expected.missingNativeProducts)}."
                );
            }
            foreach (string owner in expected.required)
            {
                if (!managed.TryGetValue((target, configuration, owner), out string? actual) || actual != expected.projects[owner])
                {
                    throw new InvalidDataException($"Missing or stale backend owner {owner} for {target}/{configuration}.");
                }
            }
        }
        ValidationPlan bound = plan with
        {
            backendPackages = receipts.OrderBy(static receipt => receipt.target, StringComparer.Ordinal).ToArray(),
            backendProductPayloads = productPayloads,
            backendOwnerPayloads = payloads.ToDictionary(
                static pair => pair.Key,
                static pair => ValidationInputs.Identity(pair.Value),
                StringComparer.Ordinal
            )
        };
        if (evidence is not null)
        {
            ValidationResult[] certificates = JsonSerializer.Deserialize<ValidationResult[]>(File.ReadAllBytes(evidence))
                                              ?? throw new InvalidDataException("Missing backend test certification inventory.");
            List<ValidationResult> selected = [];
            foreach (ValidationCheck check in bound.checks.Where(static check => (
                check.kind == "test"
                && check.reusable
                && check.exclusion is null
                && check.owner.StartsWith("tests/backends/", StringComparison.Ordinal)
            ))
            ) {
                string identity = ValidationInputs.CheckIdentity(bound, check, bound.inputs);
                ValidationResult? result = certificates.FirstOrDefault(item => (
                    item.id == check.id && item.inputIdentity == identity
                    && item.status is ("Passed" or "Reused") && item.outputs is { Count: > 0 } && Digest(item.dependencyIdentity)
                ));
                if (result is not null)
                {
                    selected.Add(result);
                }
            }
            bound = bound with { backendTests = selected.ToArray() };
        }
        atomicFile.WriteAllBytes(selectionPath, selectionBytes);
        return bound;

        static bool Digest(string? value) => value is { Length: 64 } && value.All(static c => char.IsAsciiHexDigitLower(c));
    }

    internal static async Task<BackendInputPlan> BackendInputsAsync(
        ValidationPlan plan,
        string target,
        byte[]? selectionBytes = null,
        string? configuration = null,
        CancellationToken cancellationToken = default
    ) {
        var dotNetSdkResolver = new DotNetSdkResolver();
        configuration ??= plan.configuration;
        if (selectionBytes is null && plan.nativeDependencies is not null && File.Exists(Path.Combine(plan.root, plan.nativeDependencies)))
        {
            selectionBytes = File.ReadAllBytes(Path.Combine(plan.root, plan.nativeDependencies));
        }
        string[] missing = await MissingNativeProductsAsync(
            plan,
            target,
            configuration,
            selectionBytes,
            cancellationToken
        ).ConfigureAwait(false);
        if (configuration != plan.configuration && !plan.contexts.ContainsKey("backend-" + configuration.ToLowerInvariant())
            && (plan.nativeRequests ?? []).Any(request => request.target == target && request.configuration == configuration)
            && !plan.checks.Any(check => (
                check.exclusion is null && check.context is not null
                && plan.contexts[check.context].properties.GetValueOrDefault("Configuration") == configuration
            ))
        ) {
            return new(plan.commit, target, configuration, new Dictionary<string, string>(StringComparer.Ordinal), [], [], missing, null);
        }
        ValidationContext graph = configuration == plan.configuration
                                  ? plan.contexts["managed"]
                                  : plan.contexts.GetValueOrDefault("backend-" + configuration.ToLowerInvariant())
                                    ?? throw new InvalidDataException("The SDK graph has no captured configuration " + configuration);
        var owners = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var properties = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var tools = new Dictionary<string, HashSet<BackendNativeProduct>>(StringComparer.Ordinal);
        // All project roots and their evaluated product variants are in the primary SDK capture.
        // Additional execution contexts depend on the selected checks and cannot define package identity.
        foreach (JsonElement snapshot in graph.sdkGraph.EnumerateArray())
        {
            ValidationProject project = ValidationProject.Read(plan.root, snapshot, target);
            if (!owners.TryGetValue(project.path, out HashSet<string>? sources))
            {
                sources = owners[project.path] = new(StringComparer.Ordinal);
                properties[project.path] = new(StringComparer.Ordinal);
                tools[project.path] = [];
            }
            sources.UnionWith(project.inputs);
            foreach (JsonElement variant in snapshot.GetProperty("Variants").EnumerateArray().Append(snapshot))
            {
                JsonElement effective = variant.GetProperty("Properties");
                string? variantTarget = effective.GetProperty("InnoNativeTarget").GetString();
                if (!string.IsNullOrEmpty(variantTarget) && variantTarget != target)
                {
                    continue;
                }
                foreach (JsonElement tool in variant.GetProperty("Items").GetProperty("InnoNativeDependency").EnumerateArray())
                {
                    string? hostTarget = tool.GetProperty("TargetId").GetString();
                    string? toolConfiguration = tool.GetProperty("Configuration").GetString();
                    tools[project.path].Add(
                        new BackendNativeProduct(
                            tool.GetProperty("Identity").GetString()!,
                            string.IsNullOrEmpty(hostTarget) ? plan.backendHost ?? target : hostTarget,
                            (string.IsNullOrEmpty(toolConfiguration) ? configuration : toolConfiguration).ToLowerInvariant()
                        )
                    );
                }
                foreach (string name in new[] {
                    "AssemblyName",
                    "TargetFramework",
                    "RuntimeIdentifier",
                    "DefineConstants",
                    "Nullable",
                    "AllowUnsafeBlocks",
                    "LangVersion",
                    "NETCoreSdkVersion"
                }) {
                    properties[project.path].Add(name + "=" + effective.GetProperty(name).GetString());
                }
                foreach (JsonElement package in variant.GetProperty("Items").GetProperty("PackageReference").EnumerateArray())
                {
                    properties[project.path].Add(
                        "package:" + package.GetProperty("Identity").GetString() + "=" + package.GetProperty("Version").GetString()
                    );
                }
                foreach (JsonElement pack in variant.GetProperty("FrameworkPacks").EnumerateArray())
                {
                    var installed = new DirectoryInfo(pack.GetString()!);
                    properties[project.path].Add("framework:" + installed.Parent!.Name + "=" + installed.Name);
                }
            }
        }

        List<(string product, string fingerprint)> aggregates = [];
        if (selectionBytes is not null)
        {
            using JsonDocument dependencies = JsonDocument.Parse(selectionBytes);
            foreach (string family in new[] { "assets", "aggregates" })
            {
            foreach (JsonElement asset in dependencies.RootElement.GetProperty(family).EnumerateArray())
            {
                    var product = new BackendNativeProduct(
                        asset.GetProperty("product").GetString()!,
                        asset.GetProperty("target").GetString()!,
                        asset.GetProperty("configuration").GetString()!.ToLowerInvariant()
                    );
                    HashSet<string> consumers = tools
                        .Where(pair => pair.Value.Contains(product))
                        .Select(static pair => pair.Key)
                        .ToHashSet(StringComparer.Ordinal);
                if (product.target == target && string.Equals(product.configuration, configuration, StringComparison.OrdinalIgnoreCase))
                {
                    if (family == "aggregates")
                    {
                        aggregates.Add((product.product, asset.GetProperty("fingerprint").GetString()!));
                    }
                    consumers.UnionWith(
                        family == "assets"
                        ? new[] { asset.GetProperty("nativeProject").GetString()!, asset.GetProperty("toolchainProject").GetString()! }
                        : asset.GetProperty("bindings").EnumerateObject().Select(static binding => binding.Name)
                    );
                }
                foreach (string owner in consumers.Where(owners.ContainsKey))
                {
                    owners[owner].UnionWith(asset.GetProperty("sources").EnumerateObject().Select(static source => source.Name));
                    properties[owner].Add(
                        "native:" + asset.GetProperty("component").GetString() + "/" + asset.GetProperty("fingerprint").GetString()
                    );
                }
            }
            }
        }

        DotNetSdkDescriptor sdk = await dotNetSdkResolver.ResolveDirectoryAsync(
            plan.dotnet,
            plan.root,
            cancellationToken
        ).ConfigureAwait(false);
        string sdkRoot = Path.GetDirectoryName(sdk.cliPath)!;
        var common = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["target"] = target,
            ["sdk"] = sdk.sdkIdentity,
            ["configuration"] = configuration
        };
        common["ShouldUnsetParentConfigurationAndPlatform"] = graph.properties["ShouldUnsetParentConfigurationAndPlatform"];
        string? developmentProperties = null;
        if (DevelopmentProject(graph.sdkGraph, plan.root)?.GetProperty("Properties") is JsonElement development
            && development.GetProperty("InnoDevelopmentTarget").GetString() == target
            && development.GetProperty("InnoDevelopmentEditorBuildProperties").GetString() is { Length: > 0 } path
        ) {
            developmentProperties = Path.GetRelativePath(plan.root, path).Replace('\\', '/');
            common["development-context:" + developmentProperties] = plan.inputs[developmentProperties];
            common["development-product-variants"] = "1";
        }
        foreach (string compiler in new[] {
            "Microsoft.Build.dll",
            "Roslyn/bincore/csc.dll",
            "Roslyn/bincore/Microsoft.CodeAnalysis.dll",
            "Roslyn/bincore/Microsoft.CodeAnalysis.CSharp.dll"
        }) {
            using FileStream file = File.OpenRead(Path.Combine(sdkRoot, compiler));
            common[compiler] = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false));
        }
        foreach (KeyValuePair<string, string> pair in plan.inputs.Where(static pair => (
            pair.Key is "global.json" or ".editorconfig" or "Directory.Packages.props"
            || pair.Key.Equals("NuGet.Config", StringComparison.OrdinalIgnoreCase)
        ))) {
            common[pair.Key] = pair.Value;
        }

        string[] submodules = plan.inputSets["native-sources"];
        Dictionary<string, string[]> references = owners.ToDictionary(
            static pair => pair.Key,
            pair => pair.Value.Where(owners.ContainsKey).ToArray(),
            StringComparer.Ordinal
        );
        // The Support Pack passes its aggregate fingerprint to the compiler for the entire product graph.
        ILookup<string, string> variants = aggregates.ToLookup(
            static item => item.product,
            static item => "aggregate:" + item.product + "/" + item.fingerprint
        );
        foreach (JsonElement snapshot in graph.sdkGraph.EnumerateArray())
        {
            JsonElement entry = snapshot.GetProperty("Properties");
            if (entry.GetProperty("InnoProductTarget").GetString() == target
                && entry.GetProperty("InnoProductId").GetString() is { Length: > 0 } product && variants.Contains(product)
            ) {
                string productProject = Path.GetRelativePath(plan.root, snapshot.GetProperty("Path").GetString()!).Replace('\\', '/');
                foreach (string backend in Closure(productProject).Where(IsBackend))
                {
                    properties[backend].UnionWith(variants[product]);
                }
            }
        }
        var direct = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, HashSet<string>> pair in owners)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string source in pair.Value)
            {
                string? key = plan.inputs.ContainsKey(source)
                              ? source
                              : submodules.FirstOrDefault(prefix => source.StartsWith(prefix + "/", StringComparison.Ordinal));
                if (key is null)
                {
                    continue;
                }
                string value = plan.inputs[key];
                current[key] = value.StartsWith("unavailable:", StringComparison.Ordinal) ? value["unavailable:".Length..] : value;
            }
            foreach (string property in properties[pair.Key])
            {
                current["@" + property] = string.Empty;
            }
            direct[pair.Key] = ValidationInputs.Identity(current);
        }
        var identities = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string project in owners.Keys.Where(IsBackend).Order(StringComparer.Ordinal))
        {
            var inputs = new Dictionary<string, string>(common, StringComparer.Ordinal);
            foreach (string dependency in Closure(project))
            {
                inputs[dependency] = direct[dependency];
            }
            identities.Add(project, ValidationInputs.Identity(inputs));
        }

        var required = new HashSet<string>(StringComparer.Ordinal);
        ValidationCheck[] checks = plan.checks.Where(check => (
            check.exclusion is null && (check.context is null
            ? configuration == plan.configuration
            : plan.contexts[check.context].properties.GetValueOrDefault("Configuration", plan.configuration) == configuration)
        )).ToArray();
        foreach (ValidationCheck check in checks.Where(check => owners.ContainsKey(check.owner)))
        {
            required.UnionWith(Closure(check.owner).Where(IsBackend));
        }
        foreach (string project in checks.SelectMany(static check => check.projects ?? []).Where(owners.ContainsKey))
        {
            required.UnionWith(Closure(project).Where(IsBackend));
        }
        const string BUILD = "entry/InnoEngine.Build/InnoEngine.Build.csproj";
        if ((plan.backendHost is null || target == plan.backendHost)
            && plan.nativeRequests is { Length: > 0 }
            && configuration == plan.configuration
            && owners.ContainsKey(BUILD)
        ) {
            required.UnionWith(Closure(BUILD).Where(IsBackend));
        }
        var productInputs = new Dictionary<string, BackendConsumerInputs>(StringComparer.Ordinal);
        foreach (JsonElement snapshot in graph.sdkGraph.EnumerateArray())
        {
            JsonElement product = snapshot.GetProperty("Properties");
            if (product.GetProperty("InnoProductTarget").GetString() != target
                || string.IsNullOrEmpty(product.GetProperty("InnoProductId").GetString())
            ) {
                continue;
            }
            string owner = Path.GetRelativePath(plan.root, snapshot.GetProperty("Path").GetString()!).Replace('\\', '/');
            string[] closure = Closure(owner).Order(StringComparer.Ordinal).ToArray();
            var proofInputs = new Dictionary<string, string>(common, StringComparer.Ordinal)
            {
                ["environment"] = plan.environment,
                ["entry"] = owner
            };
            foreach (string project in closure)
            {
                proofInputs[project] = direct[project];
            }
            foreach (KeyValuePair<string, string> input in plan.inputs.Where(static pair => (
                pair.Key is "tools/Inno.Tooling.Validation/BackendProductBuild.cs" or "tools/Inno.Tooling.Validation/BackendPackageInventory.cs"
                or "build/cli/Inno.Build.Cli/Commands/NativePlatformInputs.cs"
                or ".github/workflows/backend-prebuilts.yml" or ".github/scripts/backend_artifacts.py"
            ))) {
                proofInputs[input.Key] = input.Value;
            }
            productInputs.Add(owner, new BackendConsumerInputs(ValidationInputs.Identity(proofInputs), closure.Where(IsBackend).ToArray()));
        }
        return new(
            plan.commit,
            target,
            configuration,
            identities,
            required.Order(StringComparer.Ordinal).ToArray(),
            checks.Where(static check => check.kind == "test" && check.owner.StartsWith("tests/backends/", StringComparison.Ordinal))
                .Select(static check => check.owner)
                .Order(StringComparer.Ordinal)
                .ToArray(),
            missing,
            developmentProperties,
            productInputs
        );

        IEnumerable<string> Closure(string project)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(project);
            while (pending.TryPop(out string? current))
            {
                if (visited.Add(current))
                {
                    foreach (string dependency in references[current])
                    {
                        pending.Push(dependency);
                    }
                }
            }
            return visited;
        }

        static bool IsBackend(string path) => path.StartsWith("backends/", StringComparison.Ordinal);
    }

    private static async Task<string[]> MissingNativeProductsAsync(
        ValidationPlan plan,
        string target,
        string configuration,
        byte[]? selection,
        CancellationToken cancellationToken
    ) {
        var nativeBuildFingerprint = new NativeBuildFingerprint();
        string[] required = (plan.nativeRequests ?? []).Where(request => request.target == target && request.configuration == configuration)
            .Select(static request => request.product)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (required.Length == 0 || selection is null)
        {
            return required;
        }
        using JsonDocument document = JsonDocument.Parse(selection);
        if (!document.RootElement.TryGetProperty("requests", out JsonElement requests))
        {
            return required;
        }
        ILookup<(string? product, string? digest), JsonElement> available = new[] { "assets", "aggregates" }
            .SelectMany(family => document.RootElement.GetProperty(family).EnumerateArray())
            .Where(asset => asset.GetProperty("target").GetString() == target)
            .ToLookup(asset => (asset.GetProperty("product").GetString(), asset.GetProperty("sha256").GetString()));
        var products = new Dictionary<string, JsonElement[]>(StringComparer.Ordinal);
        foreach (JsonElement request in requests.EnumerateArray())
        {
            if (request.GetProperty("target").GetString() != target || request.GetProperty("configuration").GetString() != configuration)
            {
                continue;
            }
            string product = request.GetProperty("product").GetString()!;
            JsonElement digests = request.GetProperty("digests");
            if (digests.GetArrayLength() == 0 || digests.EnumerateArray().Any(digest => !available.Contains((product, digest.GetString()))))
            {
                throw new InvalidDataException($"Incomplete certified native closure for {target}/{product}/{configuration}.");
            }
            if (!products.TryAdd(
                product,
                digests.EnumerateArray().SelectMany(digest => available[(product, digest.GetString())]).ToArray()
            )) {
                throw new InvalidDataException($"Duplicate native closure for {target}/{product}/{configuration}.");
            }
        }
        if (!required.Any(products.ContainsKey))
        {
            return required;
        }

        // NativeDependencySource signs Git tree entries, including directory trees and unmaterialized submodule pins.
        // Check the recorded inputs before choosing a ZIP. This never opens its payload or invokes a producer.
        string tree = await ValidationProcess.RunAsync(
            "git",
            ["ls-tree", "-r", "-t", "-z", plan.commit],
            plan.root,
            null,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false);
        Dictionary<string, string> entries = tree
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .ToDictionary(entry => entry[(entry.IndexOf('\t') + 1)..], StringComparer.Ordinal);
        string status = await ValidationProcess.RunAsync(
            "git",
            ["status", "--porcelain=v1", "-z", "--no-renames", "--untracked-files=all", "--ignore-submodules=none"],
            plan.root,
            null,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false);
        string[] modified = status.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(entry => entry[3..]).ToArray();
        var fingerprints = new Dictionary<string, string>(StringComparer.Ordinal);
        return required
            .Where(product => !products.TryGetValue(product, out JsonElement[]? assets) || !assets.All(MatchesSources))
            .ToArray();

        bool MatchesSources(JsonElement asset)
        {
            if (!asset.TryGetProperty("sources", out JsonElement sources)
                || sources.ValueKind != JsonValueKind.Object
                || !sources.EnumerateObject().Any()
            ) {
                return false;
            }
            foreach (JsonProperty source in sources.EnumerateObject())
            {
                if (!fingerprints.TryGetValue(source.Name, out string? actual))
                {
                    actual = entries.TryGetValue(source.Name, out string? entry)
                             && !modified.Any(path => path == source.Name || path.StartsWith(source.Name + "/", StringComparison.Ordinal))
                             ? nativeBuildFingerprint.Create([entry], [], cancellationToken)
                             : string.Empty;
                    fingerprints.Add(source.Name, actual);
                }
                if (actual.Length == 0 || source.Value.GetString() != actual)
                {
                    return false;
                }
            }
            return true;
        }
    }

    private sealed record BackendNativeProduct(
        string product,
        string target,
        string configuration
    );
}

internal sealed record BackendInputPlan(
    string commit,
    string target,
    string configuration,
    Dictionary<string, string> projects,
    string[] required,
    string[] tests,
    string[] missingNativeProducts,
    string? developmentProperties,
    Dictionary<string, BackendConsumerInputs>? consumers = null
);

internal sealed record BackendConsumerInputs(
    string identity,
    string[] backendOwners
);
