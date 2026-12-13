using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Cli;

internal sealed class ProductCleanExecutor
{
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    internal ValueTask<FileLease> AcquireAsync(
        BuildCommandContext context,
        CancellationToken cancellationToken
    ) {
        var leases = new FileLeaseSource();
        return leases.AcquireAsync(
            Path.Combine(
                context.root,
                "artifacts",
                "products",
                "editor",
                context.target.value,
                context.configuration,
                "product.lock"
            ),
            TimeSpan.FromSeconds(10),
            cancellationToken
        );
    }

    internal void Execute(
        ProductCleanPlan plan,
        bool dryRun,
        CancellationToken cancellationToken
    ) {
        var paths = new PathBoundary();
        cancellationToken.ThrowIfCancellationRequested();
        foreach (string directory in plan.directories)
        {
            paths.RequireUnlinkedPath(plan.root, directory);
        }
        foreach (string directory in plan.directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Console.WriteLine($"{(dryRun ? "Would clean" : "Cleaning")} {directory}");
            if (!dryRun)
            {
                m_toolchainEnvironment.DeleteDirectory(directory);
            }
        }
    }
}
