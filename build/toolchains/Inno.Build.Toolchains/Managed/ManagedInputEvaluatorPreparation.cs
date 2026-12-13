using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

internal sealed class ManagedInputEvaluatorPreparation
{
    private readonly BuildArtifactManifest m_buildArtifactManifest = new();
    private readonly BuildArtifactReadLease.Source m_buildArtifactReadLeaseSource = new();
    private readonly BuildArtifactWriteLease.Source m_buildArtifactWriteLeaseSource = new();
    private readonly BuildCacheOwnerCatalog m_buildCacheOwnerCatalog = new();
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly NativeBuildFingerprint m_nativeBuildFingerprint = new();
    private readonly NativeBuildInput.Resolver m_nativeBuildInputResolver = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    internal async ValueTask<Result> PrepareAsync(
        NativeBuildContext context,
        DotNetSdkDescriptor sdk,
        CancellationToken cancellationToken
    ) {
        var leases = new FileLeaseSource();
        var directories = new ProcessDirectoryStore();
        var atomicDirectory = new AtomicDirectory();
        using Stream source = typeof(ManagedInputEvaluatorPreparation).Assembly.GetManifestResourceStream(
            "Inno.Build.Toolchains.Managed.ManagedInputGraphTask.cs.txt"
        )
                              ?? throw new InvalidOperationException("The managed graph evaluator source resource is absent.");
        using var reader = new StreamReader(source);
        string code = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        using Stream compilerInputs = typeof(ManagedInputEvaluatorPreparation).Assembly.GetManifestResourceStream(
            "Inno.Build.Toolchains.Managed.ManagedCompilerInputs.targets"
        )
                                      ?? throw new InvalidOperationException("The compiler input target resource is absent.");
        using var compilerInputsReader = new StreamReader(compilerInputs);
        string compilerInputsCode = await compilerInputsReader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        string sdkRoot = Path.GetDirectoryName(sdk.cliPath)!;
        string[] assemblies =
        [
            "Microsoft.Build.dll",
            "Microsoft.Build.Framework.dll",
            "Microsoft.Build.Utilities.Core.dll",
            "NuGet.Frameworks.dll"
        ];
        NativeBuildInput[] inputs = assemblies
            .Select(name => m_nativeBuildInputResolver.FromPath(context.engineRoot, Path.Combine(sdkRoot, name)))
            .Concat(
                new[]
                {
                    sdk.cliPath,
                    sdk.hostPath,
                    Path.Combine(sdkRoot, "Roslyn", "bincore"),
                    Path.Combine(sdkRoot, "Microsoft.NETCoreSdk.BundledVersions.props")
                }
                    .Select(path => m_nativeBuildInputResolver.FromPath(context.engineRoot, path))
            )
            .ToArray();
        string[] declarations = ["managed-input-evaluator", "net10.0", "Release", sdk.sdkIdentity, code, compilerInputsCode];
        string fingerprint = m_nativeBuildFingerprint.Create(context, declarations, inputs, cancellationToken);
        string directory = Path.Combine(context.engineRoot, "artifacts", "build-tools", "managed-inputs", "evaluators", fingerprint);
        var cache = new BuildCachePublisher(Path.GetDirectoryName(directory)!, BuildCacheArtifactRole.ImmutableArtifact);
        m_buildCacheOwnerCatalog.Register(
            context.engineRoot,
            Path.GetDirectoryName(directory)!,
            "managed-evaluators",
            cache.role,
            cancellationToken
        );
        using FileLease activity = await cache.AcquireUseAsync(cancellationToken).ConfigureAwait(false);
        BuildArtifactReadLease? existing = await m_buildArtifactReadLeaseSource.TryAcquireAsync(
            directory,
            Path.GetDirectoryName(directory)!,
            fingerprint,
            ["Outputs"],
            context,
            cancellationToken
        ).ConfigureAwait(false);
        if (existing is not null)
        {
            try
            {
                cache.Record(directory, directory + ".read.lock", [], sdk.sdkIdentity, null, cancellationToken);
                return new(directory, fingerprint, existing);
            }
            catch
            {
                existing.Dispose();
                throw;
            }
        }
        using (FileLease generation = await leases.AcquireAsync(
            directory + ".generation.lock",
            Timeout.InfiniteTimeSpan,
            cancellationToken
        ).ConfigureAwait(false)
        ) {
            Verify("managed-evaluator-lock");
            if (!m_buildArtifactManifest.IsComplete(directory, fingerprint, ["Outputs"], context))
            {
                using ProcessOwnedDirectory candidateOwner = await directories.CreateAsync(
                    Path.GetDirectoryName(directory)!,
                    cancellationToken
                ).ConfigureAwait(false);
                string candidate = candidateOwner.directory;
                try
                {
                    Directory.CreateDirectory(candidate);
                    string project = Path.Combine(candidate, "ManagedInputGraphTask.csproj");
                    var definition = new XElement(
                        "Project",
                        new XAttribute("Sdk", "Microsoft.NET.Sdk"),
                        new XElement(
                            "PropertyGroup",
                            new XElement("TargetFramework", "net10.0"),
                            new XElement("LangVersion", "14.0"),
                            new XElement("OutputType", "Library"),
                            new XElement("ImplicitUsings", "disable"),
                            new XElement("Nullable", "disable"),
                            new XElement("ImportDirectoryBuildProps", "false"),
                            new XElement("ImportDirectoryBuildTargets", "false"),
                            new XElement("GenerateAssemblyInfo", "false"),
                            new XElement("DebugType", "None"),
                            new XElement("DebugSymbols", "false")
                        ),
                        new XElement(
                            "ItemGroup",
                            assemblies.Select(name => new XElement(
                                "Reference",
                                new XAttribute("Include", Path.GetFileNameWithoutExtension(name)),
                                new XElement("HintPath", Path.Combine(sdkRoot, name)),
                                new XElement("Private", "false")
                            ))
                        )
                    );
                    await File.WriteAllTextAsync(project, definition.ToString(), cancellationToken).ConfigureAwait(false);
                    await File.WriteAllTextAsync(
                        Path.Combine(candidate, "ManagedInputGraphTask.cs"),
                        code,
                        cancellationToken
                    ).ConfigureAwait(false);
                    context.RecordManagedProcess();
                    await m_toolchainEnvironment.RunAsync(
                        sdk.hostPath,
                        [
                            sdk.cliPath,
                            "build",
                            project,
                            "--configuration",
                            "Release",
                            "--output",
                            Path.Combine(candidate, "Outputs"),
                            "--disable-build-servers",
                            "-m:1",
                            "-nodeReuse:false",
                            "--nologo",
                            "-v:quiet"
                        ],
                        context.engineRoot,
                        m_dotNetSdkEnvironment.Create(sdk.hostPath),
                        cancellationToken
                    ).ConfigureAwait(false);
                    Verify("managed-evaluator-build");
                    File.Delete(project);
                    File.Delete(Path.Combine(candidate, "ManagedInputGraphTask.cs"));
                    string intermediate = Path.Combine(candidate, "obj");
                    if (Directory.Exists(intermediate))
                    {
                        Directory.Delete(intermediate, recursive: true);
                    }
                    m_buildArtifactManifest.Write(candidate, fingerprint, ["Outputs"], context);
                    using BuildArtifactWriteLease mutation = await m_buildArtifactWriteLeaseSource.AcquireAsync(
                        directory,
                        Path.GetDirectoryName(directory)!,
                        cancellationToken
                    ).ConfigureAwait(false);
                    try
                    {
                        atomicDirectory.Install(candidate, directory);
                    }
                    catch (DirectoryCleanupException cleanupFailure)
                    {
                        Console.Error.WriteLine(cleanupFailure.Message);
                    }
                }
                finally
                {
                    candidateOwner.Dispose();
                }
            }
        }
        BuildArtifactReadLease reading = await m_buildArtifactReadLeaseSource.AcquireAsync(
            directory,
            Path.GetDirectoryName(directory)!,
            fingerprint,
            ["Outputs"],
            context,
            cancellationToken
        ).ConfigureAwait(false);
        try
        {
            cache.Record(directory, directory + ".read.lock", [], sdk.sdkIdentity, null, cancellationToken);
            return new(directory, fingerprint, reading);
        }
        catch
        {
            reading.Dispose();
            throw;
        }

        void Verify(string phase)
        {
            if (m_nativeBuildFingerprint.Create(
                context.BeginInputVerification(phase),
                declarations,
                inputs,
                cancellationToken
            ) != fingerprint
            ) {
                throw new InvalidOperationException("The managed evaluator's selected SDK changed; no candidate was published.");
            }
        }
    }

    internal sealed class Result(
        string directory,
        string fingerprint,
        BuildArtifactReadLease reading
    ) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose() => reading.Dispose();

        internal string directory { get; } = directory;
        internal string fingerprint { get; } = fingerprint;
    }
}
