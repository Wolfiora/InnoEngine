using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Cli;

internal sealed class EditorBuildCommand
{
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly ProductCleanExecutor m_productCleanExecutor = new();
    private readonly ProductCleanPlan.Planner m_productCleanPlanPlanner = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    internal async Task RunAsync(
        BuildCommandContext context,
        BuildCommandLine options,
        CancellationToken cancellationToken
    ) {
        string project = await context.PreflightEditorAsync(cancellationToken).ConfigureAwait(false);
        using FileLease ownership = await m_productCleanExecutor.AcquireAsync(context, cancellationToken).ConfigureAwait(false);
        if (options.Has("clean"))
        {
            ProductCleanPlan plan = await m_productCleanPlanPlanner.CreateAsync(context, project, cancellationToken).ConfigureAwait(false);
            m_productCleanExecutor.Execute(plan, false, cancellationToken);
        }
        await m_toolchainEnvironment.RunAsync(
            context.composition.dotnetHost,
            ["build", ..context.ProductArguments(project), "-p:InnoSuppressBuildMaintenance=true"],
            context.root,
            m_dotNetSdkEnvironment.Create(context.composition.dotnetHost),
            cancellationToken
        ).ConfigureAwait(false);
    }
}
