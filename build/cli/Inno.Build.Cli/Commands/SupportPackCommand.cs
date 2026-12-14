using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.SupportPacks;
using Inno.Core.IO;

namespace Inno.Build.Cli;

internal sealed class SupportPackCommand
{
    internal async Task RunAsync(
        BuildCommandContext context,
        BuildCommandLine options,
        CancellationToken cancellationToken
    ) {
        var atomicFile = new AtomicFile();
        string output = options.Read("output", Path.Combine(context.root, "artifacts", "support-packs"));
        using PlayerSupportPackPublication pack = await context.distribution.supportPacks.PublishAsync(
            context.root,
            output,
            context.target,
            context.composition.dotnetHost,
            context.nativeDependencies.Length == 0 ? null : context.nativeDependencies,
            cancellationToken
        ).ConfigureAwait(false);
        string archive = options.Read("archive", string.Empty);
        if (archive.Length != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The publication retains reading rights throughout export; no lease or mutable catalog index is copied.
            string destination = Path.GetFullPath(archive);
            string candidate = destination + ".staging-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    ZipFile.CreateFromDirectory(pack.directory, stream, CompressionLevel.Fastest, includeBaseDirectory: false);
                    stream.Flush(flushToDisk: true);
                }
                cancellationToken.ThrowIfCancellationRequested();
                atomicFile.Install(candidate, destination);
            }
            finally
            {
                if (File.Exists(candidate))
                {
                    File.Delete(candidate);
                }
            }
        }
        Console.WriteLine(pack.directory);
        foreach (string diagnostic in pack.diagnostics)
        {
            Console.Error.WriteLine(diagnostic);
        }
    }
}
