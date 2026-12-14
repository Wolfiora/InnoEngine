using System.Threading;

namespace Inno.Core.Jobs;

internal sealed class WorkerRuntime
{
    internal WorkerRuntime(
        int workerID,
        FrameWorkerManager manager
    ) {
        this.thread = new Thread(() => manager.Run(workerID))
        {
            IsBackground = true,
            Name = $"Inno.JobWorker.{workerID}"
        };
    }

    internal Thread thread { get; }
}
