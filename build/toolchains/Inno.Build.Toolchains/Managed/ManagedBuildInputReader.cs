using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

internal sealed class ManagedBuildInputReader
{
    private readonly BuildCacheOwnerCatalog m_buildCacheOwnerCatalog = new();
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly ManagedInputEvaluation.Factory m_managedInputEvaluationFactory = new();
    private readonly ManagedInputEvaluatorPreparation m_managedInputEvaluatorPreparation = new();
    private readonly NativeBuildFingerprint m_nativeBuildFingerprint = new();
    private readonly NativeBuildInput.Resolver m_nativeBuildInputResolver = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    internal async ValueTask<ManagedBuildInputCapture> CaptureAsync(
        NativeBuildContext context,
        DotNetSdkDescriptor sdk,
        string project,
        IReadOnlyDictionary<string, string> properties,
        CancellationToken cancellationToken
    ) {
        using ManagedInputEvaluation evaluation = await m_managedInputEvaluationFactory.OpenAsync(
            context,
            sdk,
            project,
            properties,
            cancellationToken
        ).ConfigureAwait(false);
        context.RecordManagedProcess();
        await m_toolchainEnvironment.RunAsync(
            sdk.hostPath,
            [
                sdk.cliPath,
                "restore",
                project,
                "--disable-build-servers",
                "-m:1",
                "-nodeReuse:false",
                "--nologo",
                "-v:quiet",
                .. evaluation.properties.Select(static pair => "-p:" + pair.Key + "=" + pair.Value)
            ],
            context.engineRoot,
            m_dotNetSdkEnvironment.Create(sdk.hostPath, context.toolchain?.environment),
            cancellationToken
        ).ConfigureAwait(false);
        _ = await EvaluateAsync(context, sdk, project, evaluation.properties, true, cancellationToken).ConfigureAwait(false);
        XElement captured = await EvaluateAsync(
            context,
            sdk,
            project,
            evaluation.properties,
            false,
            cancellationToken
        ).ConfigureAwait(false);
        List<NativeBuildInput> inputs = captured.Elements("Input").Select(element => m_nativeBuildInputResolver.FromPath(
            context.engineRoot,
            (string?)element.Attribute("Path") ?? throw new InvalidDataException("A managed input has no physical location.")
        )).ToList();
        foreach (XElement assets in captured.Elements("Assets"))
        {
            CollectPackageInputs(context, assets, inputs, cancellationToken);
        }
        inputs.AddRange(
            new[]
            {
                sdk.hostPath,
                sdk.cliPath,
                Path.Combine(Path.GetDirectoryName(sdk.cliPath)!, "Roslyn", "bincore")
            }
                .Select(path => m_nativeBuildInputResolver.FromPath(context.engineRoot, path))
        );
        string[] declarations = captured.Elements("Declaration")
            .Select(static element => element.Value)
            .Prepend("sdk=" + sdk.sdkIdentity)
            .Prepend("project=" + project)
            .ToArray();
        // Evaluator implementation participates without depending on unrelated tool assembly MVIDs.
        declarations = declarations
            .Append(
                "evaluator="
            + ((string?)captured.Attribute("EvaluatorFingerprint") ?? throw new InvalidDataException("The evaluator identity is absent."))
            )
            .ToArray();
        string fingerprint = m_nativeBuildFingerprint.Create(context, declarations, inputs, cancellationToken);
        evaluation.Complete(cancellationToken);
        return new ManagedBuildInputCapture(fingerprint, declarations);
    }

    private async ValueTask<XElement> EvaluateAsync(
        NativeBuildContext context,
        DotNetSdkDescriptor sdk,
        string project,
        IReadOnlyDictionary<string, string> properties,
        bool restoreContributions,
        CancellationToken cancellationToken
    ) {
        var directories = new ProcessDirectoryStore();
        string requests = Path.Combine(context.engineRoot, "artifacts", "build-tools", "managed-inputs", "requests");
        m_buildCacheOwnerCatalog.Register(
            context.engineRoot,
            requests,
            "managed-input-requests",
            BuildCacheArtifactRole.ProcessWorkingDirectory,
            cancellationToken
        );
        using ProcessOwnedDirectory requestOwner = await directories.CreateAsync(
            requests,
            cancellationToken
        ).ConfigureAwait(false);
        string request = requestOwner.directory;
        string manifest = Path.Combine(request, "Inputs.xml");
        string entry = Path.Combine(request, "Capture.proj");
        Directory.CreateDirectory(request);
        try
        {
            using ManagedInputEvaluatorPreparation.Result evaluator = await m_managedInputEvaluatorPreparation.PrepareAsync(
                context,
                sdk,
                cancellationToken
            ).ConfigureAwait(false);
            using Stream template = typeof(ManagedBuildInputReader).Assembly.GetManifestResourceStream(
                "Inno.Build.Toolchains.Managed.ManagedBuildInputs.targets"
            )
                                    ?? throw new InvalidOperationException("The managed graph evaluator resource is absent.");
            XElement document = XElement.Load(template);
            using Stream compilerInputs = typeof(ManagedBuildInputReader).Assembly.GetManifestResourceStream(
                "Inno.Build.Toolchains.Managed.ManagedCompilerInputs.targets"
            )
                                          ?? throw new InvalidOperationException("The compiler input target resource is absent.");
            string compilerInputsPath = Path.Combine(request, "CompilerInputs.targets");
            using (FileStream destination = File.Create(compilerInputsPath))
            {
                await compilerInputs.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            }
            document.AddFirst(
                new XElement(
                    "PropertyGroup",
                    new XElement("InnoCompilerInputsTargets", compilerInputsPath),
                    new XElement("InnoInputProject", project),
                    new XElement("InnoRestoreContributions", restoreContributions),
                    new XElement("InnoInputOutput", manifest),
                    new XElement("InnoInputEvaluator", Path.Combine(evaluator.directory, "Outputs", "ManagedInputGraphTask.dll"))
                )
            );
            document.Add(
                new XElement(
                    "ItemGroup",
                    properties.OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(static pair => new XElement(
                            "InnoInputProperty",
                            new XAttribute("Include", pair.Key),
                            new XElement("Value", pair.Value)
                        ))
                )
            );
            await File.WriteAllTextAsync(entry, document.ToString(), cancellationToken).ConfigureAwait(false);
            context.RecordManagedProcess();
            await m_toolchainEnvironment.RunAsync(
                sdk.hostPath,
                [sdk.cliPath, "msbuild", entry, "-t:CaptureManagedInputs", "-nologo", "-v:quiet", "-m:1", "-nodeReuse:false"],
                context.engineRoot,
                m_dotNetSdkEnvironment.Create(sdk.hostPath, context.toolchain?.environment),
                cancellationToken
            ).ConfigureAwait(false);
            XElement captured = XElement.Load(manifest);
            captured.SetAttributeValue("EvaluatorFingerprint", evaluator.fingerprint);
            return captured;
        }
        finally
        {
            requestOwner.Dispose();
        }
    }

    private void CollectPackageInputs(
        NativeBuildContext context,
        XElement selected,
        ICollection<NativeBuildInput> inputs,
        CancellationToken cancellationToken
    ) {
        var paths = new PathBoundary();
        string assets = (string)selected.Attribute("Path")!;
        if (!File.Exists(assets))
        {
            throw new FileNotFoundException("Managed input planning requires the selected project's restored dependency graph.", assets);
        }
        inputs.Add(m_nativeBuildInputResolver.FromPath(context.engineRoot, assets));
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(assets));
        JsonElement root = document.RootElement;
        JsonElement targets = root.GetProperty("targets");
        string selectedTarget = (string)selected.Attribute("Target")!;
        if (!targets.TryGetProperty(selectedTarget, out JsonElement target))
        {
            throw new InvalidDataException(
                $"Restored graph '{assets}' does not contain target '{selectedTarget}'. "
                + "Available targets: " + string.Join(", ", targets.EnumerateObject().Select(static item => item.Name)) + "."
            );
        }
        string[] folders = root.GetProperty("packageFolders").EnumerateObject().Select(static folder => folder.Name).ToArray();
        JsonElement libraries = root.GetProperty("libraries");
        foreach (JsonProperty dependency in target.EnumerateObject())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (dependency.Value.GetProperty("type").GetString() != "package")
            {
                continue;
            }
            JsonElement library = libraries.GetProperty(dependency.Name);
            string location = library.GetProperty("path").GetString()
                              ?? throw new InvalidDataException("A restored package has no physical location.");
            string directory = folders.Select(folder => paths.Resolve(folder, location)).FirstOrDefault(Directory.Exists)
                               ?? throw new DirectoryNotFoundException($"The restored package '{dependency.Name}' is unavailable.");
            var files = new HashSet<string>(StringComparer.Ordinal);
            foreach (string group in new[] { "compile", "runtime", "native", "resource", "runtimeTargets", "build",
                "buildMultiTargeting", "buildTransitive", "contentFiles" }
            ) {
                if (dependency.Value.TryGetProperty(group, out JsonElement entries))
                {
                    foreach (JsonProperty entry in entries.EnumerateObject())
                    {
                        files.Add(entry.Name);
                    }
                }
            }
            foreach (JsonElement entry in library.GetProperty("files").EnumerateArray())
            {
                string file = entry.GetString()!;
                if (file.StartsWith("analyzers/", StringComparison.Ordinal)
                    && !file.Contains("/vb/", StringComparison.Ordinal) && !file.Contains("/fs/", StringComparison.Ordinal)
                ) {
                    files.Add(file);
                }
            }
            foreach (string file in files)
            {
                if (Path.GetFileName(file) == "_._")
                {
                    continue;
                }
                string path = paths.Resolve(directory, file);
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException($"The restored package input '{dependency.Name}/{file}' is absent.", path);
                }
                inputs.Add(m_nativeBuildInputResolver.FromPath(context.engineRoot, path));
            }
        }
    }
}
