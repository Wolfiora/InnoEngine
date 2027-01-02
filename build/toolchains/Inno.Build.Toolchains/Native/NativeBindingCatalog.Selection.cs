using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

public sealed partial record NativeBindingCatalog
{
    internal async ValueTask<NativeBindingGenerationResult> SelectAsync(
        NativeBuildContext context,
        NativeBindingGenerationRequest request,
        CancellationToken cancellationToken
    ) {
        string root = context.engineRoot;
        string owner = Path.Combine(root, "artifacts", "bindings");
        var cache = new BuildCachePublisher(owner, BuildCacheArtifactRole.ImmutableArtifact);
        new BuildCacheOwnerCatalog().Register(root, owner, "bindings", BuildCacheArtifactRole.ImmutableArtifact, cancellationToken);
        using FileLease activity = await cache.AcquireUseAsync(cancellationToken).ConfigureAwait(false);
        using FileLease lease = await AcquireAsync(root, cancellationToken).ConfigureAwait(false);
        var selections = new Dictionary<string, NativeBindingGenerationDescriptor>(StringComparer.Ordinal);
        List<IDisposable> readers = [];
        try
        {
            foreach (NativeComponentDescriptor component in request.components)
            {
                string id = Validate(context, request, component, cancellationToken);
                string source = Path.Combine(component.GetNativeRoot(root), "Generated", targetID);
                string directory = Path.Combine(owner, component.id, targetID, id);
                BuildArtifactReadLease? reader = await BuildArtifactReadLease.TryAcquireAsync(
                    directory,
                    owner,
                    id,
                    ["Native", "Generated"],
                    context,
                    cancellationToken
                ).ConfigureAwait(false);
                if (reader is null)
                {
                    using (BuildArtifactWriteLease mutation = await BuildArtifactWriteLease.AcquireAsync(
                        directory,
                        owner,
                        cancellationToken
                    ).ConfigureAwait(false)
                    ) {
                        using ProcessOwnedDirectory stage = await ProcessOwnedDirectory.CreateAsync(
                            owner,
                            cancellationToken
                        ).ConfigureAwait(false);
                        string candidate = Path.Combine(stage.directory, "selection");
                        NativeBindingManifest manifest = NativeBindingManifest.Read(source);
                        foreach ((string name, string digest) in manifest.outputs)
                        {
                            string original = NativeBindingManifest.Resolve(source, name);
                            string relative = name == "Managed/Bindings.cs" ? "Generated/Bindings.cs" : name;
                            string path = Path.Combine(candidate, relative);
                            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                            File.Copy(original, path);
                            using FileStream stream = File.OpenRead(path);
                            if (Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream)) != digest)
                            {
                                throw new InvalidDataException("Binding changed while copying " + original);
                            }
                        }
                        new BuildArtifactManifest().Write(candidate, id, ["Native", "Generated"], context);
                        new AtomicDirectory().Install(candidate, directory);
                    }
                    reader = await BuildArtifactReadLease.AcquireAsync(
                        directory,
                        owner,
                        id,
                        ["Native", "Generated"],
                        context,
                        cancellationToken
                    ).ConfigureAwait(false);
                }
                readers.Add(reader);
                cache.Record(directory, directory + ".read.lock", [], component.id + "/" + targetID, targetID, cancellationToken);
                selections.Add(component.nativeProject, new NativeBindingGenerationDescriptor
                {
                    fingerprint = id,
                    usesRuntimeImports = runtimeImports,
                    artifactDirectory = directory,
                    artifactOwnerDirectory = owner,
                    bindingsPath = Path.Combine(directory, "Generated", "Bindings.cs"),
                    nativeDirectory = Path.Combine(directory, "Native")
                });
            }
            NativeBuildContext fresh = context.BeginInputVerification("committed-binding-selection");
            foreach (NativeComponentDescriptor component in request.components)
            {
                if (Validate(fresh, request, component, cancellationToken) != selections[component.nativeProject].fingerprint)
                {
                    throw new InvalidDataException("Committed binding changed during selection: " + component.id);
                }
            }
            return new(selections, readers);
        }
        catch
        {
            foreach (IDisposable reader in readers)
            {
                reader.Dispose();
            }
            throw;
        }
    }

    internal static async ValueTask<FileLease> AcquireAsync(
        string root,
        CancellationToken cancellationToken
    ) {
        string owner = Path.Combine(root, "artifacts", "build-tools", "bindings");
        FileLease lease = await FileLease.AcquireAsync(
            Path.Combine(owner, "publication.lock"),
            Timeout.InfiniteTimeSpan,
            cancellationToken
        ).ConfigureAwait(false);
        if (File.Exists(Path.Combine(owner, "pending.json")))
        {
            lease.Dispose();
            throw new InvalidDataException($"Interrupted binding publication. Inspect {owner}/pending.json before recovery.");
        }
        return lease;
    }
}
