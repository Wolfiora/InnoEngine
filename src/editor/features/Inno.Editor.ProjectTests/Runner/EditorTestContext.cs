using System;
using System.Collections.Generic;
using Inno.Scene;

namespace Inno.Editor.ProjectTests;

/// <summary>
/// Gives an Editor test a scene snapshot and generation-bound operations on the workspace owner.
/// </summary>
public sealed class EditorTestContext
{
    private Func<ProjectTestOperation, ProjectTestReply>? m_send;

    internal EditorTestContext(
        Guid generation,
        IReadOnlyList<GameScene> scenes,
        Func<ProjectTestOperation, ProjectTestReply> send
    ) {
        this.generation = generation;
        this.scenes = scenes;
        m_send = send;
    }

    /// <summary>
    /// Gets the assertion operations for this test.
    /// </summary>
    public TestAssert assert { get; } = new();

    /// <summary>
    /// Gets this test catalog's revision.
    /// </summary>
    public Guid generation { get; }

    /// <summary>
    /// Gets the open Edit scenes at the start of the test.
    /// </summary>
    public IReadOnlyList<GameScene> scenes { get; }

    /// <summary>
    /// Captures a page of a declared Editor query.
    /// </summary>
    /// <param name="query">
    /// Query identifier, optional target, argument and page.
    /// </param>
    /// <returns>
    /// A detached JSON snapshot of the declared result.
    /// </returns>
    public string Query(EditorTestCommand query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Send(new ProjectTestOperation(query: query)).json!;
    }

    /// <summary>
    /// Executes a single action or commits multiple transactional updates as one Undo entry.
    /// </summary>
    /// <param name="actions">
    /// Ordered actions targeting this snapshot.
    /// </param>
    public void Execute(params EditorTestCommand[] actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        Send(new ProjectTestOperation(actions: actions));
    }

    internal void Retire() => m_send = null;

    private ProjectTestReply Send(ProjectTestOperation operation)
    {
        ObjectDisposedException.ThrowIf(m_send is null, this);
        ProjectTestReply reply = m_send(operation);
        if (reply.failure is { } failure)
        {
            throw new InvalidOperationException(failure);
        }
        return reply;
    }
}
