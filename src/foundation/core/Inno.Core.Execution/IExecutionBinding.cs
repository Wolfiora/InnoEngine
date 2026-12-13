namespace Inno.Core.Execution;

internal interface IExecutionBinding
{
    /// <summary>
    /// Gets whether this binding is assigned, live and accessible on the calling thread.
    /// </summary>
    bool isAccessible { get; }
}
