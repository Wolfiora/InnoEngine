using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.ProjectTests;

[EditorModule("project-tests", order: 230)]
internal sealed class EditorTestModule(
    TypeCatalog types,
    IEditorSceneWorkspace scenes,
    EditorInteractions interactions
) : EditorModule
{
    private EditorTestResult[] m_results = [];

    internal IReadOnlyList<EditorTestResult> results => m_results;

    internal IReadOnlyList<(EditorTestSnapshot snapshot, MethodInfo method, PlayTestAttribute? play)> Discover()
    {
        List<(EditorTestSnapshot, MethodInfo, PlayTestAttribute?)> tests = [];
        foreach (Type type in types.current.types.Select(types.Resolve).Distinct())
        {
            if (!type.IsClass || type.IsAbstract || type.ContainsGenericParameters)
            {
                continue;
            }
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                PlayTestAttribute? play = method.GetCustomAttribute<PlayTestAttribute>(false);
                if (play is null && method.GetCustomAttribute<EditorTestAttribute>(false) is null)
                {
                    continue;
                }
                tests.Add(
                    (
                        new EditorTestSnapshot(
                            type.FullName + "." + method.Name,
                            play is null ? "Editor" : "Play",
                            play?.scene ?? string.Empty,
                            type.Assembly.GetName().Name ?? string.Empty
                        ),
                        method,
                        play
                    )
                );
            }
        }
        return tests.OrderBy(static test => test.Item1.id, StringComparer.Ordinal).ToArray();
    }

    internal IReadOnlyList<EditorTestResult> Run(
        string filter,
        CancellationToken cancellationToken
    ) {
        List<EditorTestResult> results = [];
        foreach ((EditorTestSnapshot snapshot, MethodInfo method, PlayTestAttribute? play) in Discover())
        {
            if (filter.Length != 0 && !snapshot.id.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            EditorTestResult result = Run(snapshot, method, play, cancellationToken);
            results.Add(result);
            interactions.eventJournal.Append(
                "test",
                snapshot.id,
                result.passed ? "Passed" : "Failed",
                new Dictionary<string, string> { ["message"] = result.message }
            );
        }
        m_results = [.. results];
        return m_results;
    }

    private EditorTestResult Run(
        EditorTestSnapshot snapshot,
        MethodInfo method,
        PlayTestAttribute? play,
        CancellationToken cancellationToken
    ) {
        Stopwatch watch = Stopwatch.StartNew();
        long frames = 0;
        try
        {
            if (play is null)
            {
                object instance = Activator.CreateInstance(method.DeclaringType!)!;
                ParameterInfo[] parameters = method.GetParameters();
                object?[] arguments = parameters.Length == 0
                                      ? []
                                      : [new EditorTestContext(interactions, interactions, scenes.scenes.ToArray())];
                Invoke(method, instance, arguments);
            }
            else
            {
                frames = RunPlay(method, play, cancellationToken);
            }
            return new EditorTestResult(snapshot.id, true, string.Empty, string.Empty, frames, watch.Elapsed.TotalMilliseconds);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new EditorTestResult(
                snapshot.id,
                false,
                exception.Message,
                exception.StackTrace ?? string.Empty,
                frames,
                watch.Elapsed.TotalMilliseconds
            );
        }
    }

    private long RunPlay(
        MethodInfo method,
        PlayTestAttribute play,
        CancellationToken cancellationToken
    ) {
        GameScene source = scenes.scenes.FirstOrDefault(scene => play.scene.Length == 0 || scene.name == play.scene)
                           ?? throw new InvalidOperationException($"No open scene is named '{play.scene}'.");
        if (!interactions.TryGetModule(out IEditorPlayTestScope? scope) || scope is null)
        {
            throw new InvalidOperationException("This Editor host does not provide scoped Play tests.");
        }
        long frames = 0;
        scope.Run(
            source,
            play.randomSeed,
            world =>
            {
                var context = new PlayTestContext(world);
                object instance = Activator.CreateInstance(method.DeclaringType!)!;
                Invoke(method, instance, [context]);
                frames = context.frames;
            },
            cancellationToken
        );
        return frames;
    }

    private static void Invoke(
        MethodInfo method,
        object instance,
        object?[] arguments
    ) {
        try
        {
            _ = method.Invoke(instance, arguments);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
        }
    }
}
