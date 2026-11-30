using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Runtime;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorModule("project-tests", order: 230)]
internal sealed class EditorTestModule(
    EngineHost engine,
    RuntimeSession editing,
    EditorInteractions interactions
) : EditorModule
{
    private EditorTestResult[] m_results = [];

    internal IReadOnlyList<EditorTestResult> results => m_results;

    internal IReadOnlyList<(EditorTestSnapshot snapshot, MethodInfo method, PlayTestAttribute? play)> Discover()
    {
        List<(EditorTestSnapshot, MethodInfo, PlayTestAttribute?)> tests = [];
        foreach (Type type in engine.types.current.types.Select(engine.types.Resolve).Distinct())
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
        EditorPreviewModule previews
    ) {
        List<EditorTestResult> results = [];
        foreach ((EditorTestSnapshot snapshot, MethodInfo method, PlayTestAttribute? play) in Discover())
        {
            if (filter.Length != 0 && !snapshot.id.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            EditorTestResult result = Run(snapshot, method, play, previews);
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
        EditorPreviewModule previews
    ) {
        Stopwatch watch = Stopwatch.StartNew();
        long frames = 0;
        try
        {
            object instance = Activator.CreateInstance(method.DeclaringType!)!;
            if (play is null)
            {
                ParameterInfo[] parameters = method.GetParameters();
                object?[] arguments = parameters.Length == 0
                                      ? []
                                      : [new EditorTestContext(interactions, interactions, editing.scenes.loadedScenes.ToArray())];
                Invoke(method, instance, arguments);
            }
            else
            {
                frames = RunPlay(method, instance, play, previews);
            }
            return new EditorTestResult(snapshot.id, true, string.Empty, string.Empty, frames, watch.Elapsed.TotalMilliseconds);
        }
        catch (Exception exception)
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
        object instance,
        PlayTestAttribute play,
        EditorPreviewModule previews
    ) {
        GameScene source = editing.scenes.loadedScenes.FirstOrDefault(scene => play.scene.Length == 0 || scene.name == play.scene)
                           ?? throw new InvalidOperationException($"No open scene is named '{play.scene}'.");
        Guid clientID = Guid.NewGuid();
        EditorActionResult started = previews.Start(
            source,
            clientID,
            new EditorPreviewStart { paused = true, randomSeed = play.randomSeed },
            CancellationToken.None
        );
        if (!started.succeeded || started.objects.Count != 1)
        {
            throw new InvalidOperationException("The test preview could not start: " + started.message);
        }
        if (!interactions.TryResolveIdentity(started.objects[0].runtimeIdentity, out var resolved) || resolved is not GameScene preview)
        {
            throw new InvalidOperationException("The test preview scene could not be resolved.");
        }
        var context = new PlayTestContext(previews, clientID, preview);
        try
        {
            Invoke(method, instance, [context]);
            return context.frames;
        }
        finally
        {
            _ = previews.Stop(preview, clientID);
        }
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
