using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;

namespace Inno.Build.Cli;

internal sealed class BindingCommand
{
    internal const string USAGE = "bindings list | validate|generate|check|diff (--component ID|--all-components) "
                                  + "(--target ID|--development-target|--all-targets) [--force for generate]";

    internal async Task<int> RunAsync(
        string[] arguments,
        CancellationToken cancellationToken
    ) {
        if (arguments.Length == 0 || arguments[0] is "help" or "--help" or "-h")
        {
            Console.WriteLine(USAGE);
            return arguments.Length == 0 ? 1 : 0;
        }
        string verb = arguments[0];
        BuildCommandLine options = BuildCommandLine.Parse(arguments[1..]);
        options.Validate(
            "component",
            "all-components",
            "target",
            "development-target",
            "all-targets",
            "force",
            "tools-target",
            "dotnet",
            "configuration",
            "engine-root"
        );
        int componentCount = new[] { "component", "all-components" }.Count(options.Has);
        int targetCount = new[] { "target", "all-targets", "development-target" }.Count(options.Has);
        if (verb is not ("list" or "validate" or "generate" or "check" or "diff")
            || componentCount > 1 || targetCount > 1
            || verb != "list" && (targetCount != 1 || componentCount != 1)
            || verb != "generate" && options.Has("force")
        ) {
            throw new ArgumentException(USAGE);
        }
        var operation = new BuildCommandContext(options);
        string componentID = options.Has("component") ? options.Require("component") : string.Empty;
        string target = options.Has("development-target")
                        ? operation.toolsTarget.value
                        : options.Has("target") ? options.Require("target") : string.Empty;
        List<NativeBindingGenerationRequest> requests = [];
        foreach (BuildPlatformContribution platform in operation.distribution.platforms)
        {
            string id = platform.descriptor.id.value;
            if (target.Length != 0 && id != target)
            {
                continue;
            }
            ProductNativeBuildStep[] steps = platform.nativeProducts.Values.SelectMany(static product => product.plan.steps)
                .Where(
                    step => step.component.bindingDefinition is not null && (componentID.Length == 0 || step.component.id == componentID)
                )
                .OrderBy(static step => step.component.id, StringComparer.Ordinal)
                .ToArray();
            if (steps.Length == 0)
            {
                throw new ArgumentException($"No registered binding for {id}/{componentID}.");
            }
            var selected = new Dictionary<string, NativeComponentBuildOptions>(StringComparer.Ordinal);
            foreach (ProductNativeBuildStep step in steps)
            {
                NativeComponentBuildOptions current = step.options;
                if (!selected.TryAdd(step.component.nativeProject, current))
                {
                    NativeComponentBuildOptions previous = selected[step.component.nativeProject];
                    if (previous.libraryKind != current.libraryKind || previous.bindingLibraryName != current.bindingLibraryName
                        || !previous.bindingIncludeDirectories.SequenceEqual(current.bindingIncludeDirectories)
                    ) {
                        throw new InvalidOperationException($"Conflicting binding variants for {id}/{step.component.id}.");
                    }
                }
            }
            var request = new NativeBindingGenerationRequest(
                steps.Select(static step => step.component).DistinctBy(static owner => owner.nativeProject),
                id,
                componentOptions: selected,
                force: verb is "check" or "diff" || options.Has("force")
            );
            requests.Add(request);
            if (verb == "list")
            {
                foreach (NativeComponentDescriptor component in request.components)
                {
                    string source = Path.Combine(component.GetNativeRoot(operation.root), "Generated", id);
                    IEnumerable<string> products = platform.nativeProducts
                        .Where(pair => pair.Value.plan.steps.Any(step => step.component.id == component.id))
                        .Select(static pair => pair.Key.ToString())
                        .Order(StringComparer.Ordinal);
                    Console.WriteLine($"{component.id} {id} {source} products={string.Join(',', products)}");
                }
            }
            if (verb == "validate")
            {
                string fingerprint = await operation.distribution.ResolveBindingCatalog(id).ComputeInputFingerprintAsync(
                    new NativeBuildContext(operation.root, operation.configuration.ToLowerInvariant()),
                    request,
                    cancellationToken
                ).ConfigureAwait(false);
                Console.WriteLine($"Validated {request.components.Count} committed binding sets for {id} ({fingerprint}).");
            }
        }
        if (requests.Count == 0)
        {
            throw new ArgumentException("Unknown binding target: " + target);
        }
        if (verb is "list" or "validate")
        {
            return 0;
        }
#if INNO_BINDING_MAINTENANCE
        var contexts = new Dictionary<string, NativeBuildContext>(StringComparer.Ordinal);
        foreach (NativeBindingGenerationRequest request in requests)
        {
            var context = new NativeBuildContext(operation.root, operation.configuration.ToLowerInvariant());
            NativeToolchainSelection tools = await operation.distribution.ResolveNativeToolchain(request.targetID)
                .ResolveAsync(context, operation.composition.host, request.targetID, cancellationToken)
                .ConfigureAwait(false);
            contexts.Add(request.targetID, context.WithToolchain(tools));
        }
        using var batch = new Inno.Build.Bindings.BindingSourcePublication(operation.root);
        foreach (NativeBindingGenerationRequest request in requests)
        {
            batch.Capture(contexts[request.targetID], request);
        }
        foreach (NativeBindingGenerationRequest request in requests)
        {
            NativeBuildContext context = contexts[request.targetID];
            NativeBindingCatalog catalog = operation.distribution.ResolveBindingCatalog(request.targetID);
            Console.WriteLine($"Preparing {request.components.Count} binding sets for {request.targetID}.");
            using NativeBindingGenerationResult result = await StandardBuildDistribution.CreateGenerator(request.targetID)
                .GenerateAsync(context, request, cancellationToken).ConfigureAwait(false);
            foreach (NativeComponentDescriptor component in request.components)
            {
                batch.Stage(context, catalog, component, request.componentOptions[component.nativeProject], result[component.nativeProject],
                    cancellationToken);
            }
        }
        foreach (string change in batch.changes)
        {
            Console.WriteLine(change);
        }
        if (verb == "generate")
        {
            await batch.CommitAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }
        if (batch.changes.Count != 0)
        {
            Console.Error.WriteLine($"INNO-BINDING-DRIFT {batch.changes.Count} files differ from fresh generation.");
            return 1;
        }
        Console.WriteLine("All selected binding sets match fresh generation.");
        return 0;
#else
        var environment = new ToolchainEnvironment();
        await environment.RunAsync(
            operation.composition.dotnetHost,
            [
                "run",
                "--project",
                "entry/InnoEngine.Build",
                "--property:InnoBindingMaintenance=true",
                "--artifacts-path",
                Path.Combine(operation.root, "artifacts", "build-tools", "binding-maintenance"),
                "--",
                "bindings",
                ..arguments
            ],
            operation.root,
            null,
            Console.Out,
            Console.Error,
            cancellationToken
        ).ConfigureAwait(false);
        return 0;
#endif
    }
}
