using System;
using System.IO;
using System.Threading;
using Microsoft.Build.Framework;
using Inno.Build.Toolchains;
using Inno.Core.IO;

using BuildTask = Microsoft.Build.Utilities.Task;

namespace Inno.Build.TaskHosting;

/// <summary>
/// Schedules bounded cache maintenance after successful Editor builds.
/// </summary>
public sealed class MaintainBuildCachesTask : BuildTask
{
    private readonly BuildMaintenanceApplication m_buildMaintenanceApplication = new();

    /// <summary>
    /// Gets or sets the absolute checkout owning the registered cache catalog.
    /// </summary>
    [Required]
    public string EngineRoot { get; set; } = string.Empty;

    /// <summary>
    /// Attempts maintenance without changing the successful product build outcome.
    /// </summary>
    /// <returns>
    /// True after completed or explicitly deferred automatic maintenance.
    /// </returns>
    public override bool Execute()
    {
        try
        {
            var policy = new BuildCachePolicy();
            string root = Path.GetFullPath(EngineRoot);
            string stamp = Path.Combine(root, "artifacts", "cache-owners", "editor-maintenance.stamp");
            // Only the maintenance schedule is time based. Neither input nor artifact validity uses this stamp.
            using FileLease? schedule = TrySchedule(stamp);
            if (schedule is null)
            {
                return true;
            }
            TimeSpan elapsed = DateTime.UtcNow - File.GetLastWriteTimeUtc(stamp);
            if (elapsed >= TimeSpan.Zero && elapsed < TimeSpan.FromHours(1)
                && new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace >= policy.minimumFreeBytes
            ) {
                return true;
            }
            // Throttle attempts even when the bounded inventory needs another pass. Explicit clean is independent.
            new AtomicFile().WriteAllBytes(stamp, []);
            m_buildMaintenanceApplication.CleanAsync(
                root,
                policy,
                false,
                false,
                null,
                CancellationToken.None
            ).GetAwaiter().GetResult();
            Log.LogMessage(MessageImportance.High, "INNO-CACHE-MAINTENANCE root=Editor budgetSeconds=5");
        }
        catch (Exception failure)
        {
            Log.LogWarning("The product build succeeded; automatic cache maintenance was deferred: {0}", failure.Message);
        }
        return true;
    }

    private static FileLease? TrySchedule(string stamp)
    {
        try
        {
            return FileLease.AcquireAsync(stamp + ".lock", TimeSpan.Zero, CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        }
        catch (TimeoutException)
        {
            return null;
        }
    }
}
