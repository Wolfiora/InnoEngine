using Xunit;

namespace Inno.Core.Jobs.Tests;

// The last lease assertion requires exclusive access to the process pool.
[CollectionDefinition(nameof(JobDomainTests), DisableParallelization = true)]
public sealed class FrameWorkerCollection;
