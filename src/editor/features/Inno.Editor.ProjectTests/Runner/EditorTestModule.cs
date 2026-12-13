using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Inno.Assets;
using Inno.Assets.Pipeline;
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
    IEditorInteractionHost interactions,
    AssetPipeline assets
) : EditorModule
{
    private readonly AssetExecutionContext m_assetExecutionContext = new();
    private EditorTestResult[] m_results = [];

    internal IReadOnlyList<EditorTestResult> results => m_results;

    internal IReadOnlyList<(
        EditorTestSnapshot snapshot,
        MethodInfo method,
        PlayTestAttribute? play,
        string? declarationFailure
    )> Discover()
    {
        List<(
            EditorTestSnapshot snapshot,
            MethodInfo method,
            PlayTestAttribute? play,
            string? declarationFailure
        )> tests = [];
        TypeCacheSnapshot catalog = types.current;
        foreach (Type type in catalog.types.Select(reference => reference.Resolve(catalog)).Distinct())
        {
            foreach (
                MethodInfo method in type.GetMethods(
                    BindingFlags.Public
                    | BindingFlags.NonPublic
                    | BindingFlags.Instance
                    | BindingFlags.Static
                    | BindingFlags.DeclaredOnly
                )
            ) {
                EditorTestAttribute? editor = method.GetCustomAttribute<EditorTestAttribute>(false);
                PlayTestAttribute? play = method.GetCustomAttribute<PlayTestAttribute>(false);
                if (editor is null && play is null)
                {
                    continue;
                }
                string? declarationFailure = ValidateDeclaration(type, method, editor, play);
                tests.Add(
                    (
                        new EditorTestSnapshot(
                            type.FullName + "." + method.Name,
                            play is null ? "Editor" : "Play",
                            play?.scene ?? string.Empty,
                            type.Assembly.GetName().Name ?? string.Empty
                        ),
                        method,
                        play,
                        declarationFailure
                    )
                );
            }
        }
        HashSet<string> collisions = tests.GroupBy(static test => test.snapshot.id, StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Skip(1).Any())
            .Select(static group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return tests
            .Select(test => (
                collisions.Contains(test.snapshot.id)
                ? (
                    snapshot: QualifyIdentity(test.snapshot, test.method, catalog),
                    test.method,
                    test.play,
                    test.declarationFailure
                )
                : test
            ))
            .OrderBy(static test => test.snapshot.id, StringComparer.Ordinal)
            .ToArray();
    }

    internal (int discovered, int matched, IReadOnlyList<EditorTestResult> results) Run(
        string filter,
        CancellationToken cancellationToken
    ) {
        IReadOnlyList<(
            EditorTestSnapshot snapshot,
            MethodInfo method,
            PlayTestAttribute? play,
            string? declarationFailure
        )> discovered = Discover();
        (
            EditorTestSnapshot snapshot,
            MethodInfo method,
            PlayTestAttribute? play,
            string? declarationFailure
        )[] matched = discovered.Where(
            test => filter.Length == 0 || test.snapshot.id.Contains(filter, StringComparison.OrdinalIgnoreCase)
        ).ToArray();
        var results = new List<EditorTestResult>(matched.Length);
        foreach ((EditorTestSnapshot snapshot, MethodInfo method, PlayTestAttribute? play, string? declarationFailure) in matched)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EditorTestResult result = Run(snapshot, method, play, declarationFailure, cancellationToken);
            results.Add(result);
            interactions.eventJournal.Append(
                "test",
                snapshot.id,
                result.passed ? "Passed" : "Failed",
                new Dictionary<string, string> { ["message"] = result.message }
            );
        }
        m_results = [.. results];
        return (discovered.Count, matched.Length, m_results);
    }

    private EditorTestResult Run(
        EditorTestSnapshot snapshot,
        MethodInfo method,
        PlayTestAttribute? play,
        string? declarationFailure,
        CancellationToken cancellationToken
    ) {
        Stopwatch watch = Stopwatch.StartNew();
        long frames = 0;
        if (declarationFailure is not null)
        {
            return new EditorTestResult(
                snapshot.id,
                false,
                declarationFailure,
                string.Empty,
                frames,
                watch.Elapsed.TotalMilliseconds
            );
        }
        try
        {
            if (play is null)
            {
                using IDisposable assetScope = m_assetExecutionContext.EnterScope(assets.ForScope(AssetDeploymentScope.Tests));
                object? instance = method.IsStatic ? null : Activator.CreateInstance(method.DeclaringType!)!;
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
                using IDisposable assetScope = m_assetExecutionContext.EnterScope(assets.ForScope(AssetDeploymentScope.Tests));
                var context = new PlayTestContext(world);
                object? instance = method.IsStatic ? null : Activator.CreateInstance(method.DeclaringType!)!;
                Invoke(method, instance, [context]);
                frames = context.frames;
            },
            cancellationToken
        );
        return frames;
    }

    private string? ValidateDeclaration(
        Type type,
        MethodInfo method,
        EditorTestAttribute? editor,
        PlayTestAttribute? play
    ) {
        if (editor is not null && play is not null)
        {
            return "A project test method cannot have both [EditorTest] and [PlayTest].";
        }
        if (!method.IsPublic)
        {
            return "A project test method must be public.";
        }
        if (!type.IsClass)
        {
            return "A project test method must be declared on a class.";
        }
        if (type.ContainsGenericParameters || method.ContainsGenericParameters)
        {
            return "A project test method and its declaring class must not contain unbound generic parameters.";
        }
        if (method.IsAbstract)
        {
            return "A project test method cannot be abstract.";
        }
        if (method.IsDefined(typeof(AsyncStateMachineAttribute), inherit: false))
        {
            return "A project test method must be synchronous; async methods are not supported.";
        }
        if (!method.IsStatic && (type.IsAbstract || type.GetConstructor(Type.EmptyTypes) is null))
        {
            return "An instance project test requires a concrete class with a public parameterless constructor.";
        }
        if (method.ReturnType != typeof(void))
        {
            return "A project test method must return void.";
        }

        ParameterInfo[] parameters = method.GetParameters();
        if (play is not null)
        {
            return parameters.Length == 1 && parameters[0].ParameterType == typeof(PlayTestContext)
                   ? null
                   : "A [PlayTest] method must take exactly one PlayTestContext parameter.";
        }
        return parameters.Length == 0
               || (parameters.Length == 1 && parameters[0].ParameterType == typeof(EditorTestContext))
               ? null
               : "An [EditorTest] method must take no parameters or one EditorTestContext parameter.";
    }

    private EditorTestSnapshot QualifyIdentity(
        EditorTestSnapshot snapshot,
        MethodInfo method,
        TypeCacheSnapshot catalog
    ) {
        ParameterInfo[] parameters = method.GetParameters();
        Guid declaringTypeID = catalog.GetTypeRef(method.DeclaringType!).stableID;
        string arity = method.GetGenericArguments().Length.ToString(CultureInfo.InvariantCulture);
        string signature = string.Join("|", parameters.Select(parameter => SignatureType(parameter.ParameterType)));
        string declaration = $"{declaringTypeID:D}|{method.Name}|{arity}|{signature}|{SignatureType(method.ReturnType)}";
        // Case-insensitive filtering must also distinguish declarations that differ only in case.
        string discriminator = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(declaration)));
        string display = string.Join(", ", parameters.Select(static parameter => parameter.ParameterType.Name));
        return snapshot with { id = $"{snapshot.id}({display}) [{snapshot.source}:{discriminator}]" };
    }

    private string SignatureType(Type type)
    {
        if (type.AssemblyQualifiedName is string qualifiedName)
        {
            return qualifiedName;
        }
        if (type.IsGenericParameter)
        {
            string position = type.GenericParameterPosition.ToString(CultureInfo.InvariantCulture);
            return type.DeclaringMethod is null ? $"!{position}" : $"!!{position}";
        }
        if (type.IsConstructedGenericType)
        {
            string arguments = string.Join(",", type.GetGenericArguments().Select(SignatureType));
            return $"{SignatureType(type.GetGenericTypeDefinition())}<{arguments}>";
        }
        if (type.GetElementType() is Type element)
        {
            string suffix = type.IsByRef ? "&" : type.IsPointer ? "*" : $"[{new string(',', type.GetArrayRank() - 1)}]";
            return SignatureType(element) + suffix;
        }
        return type.ToString();
    }

    private void Invoke(
        MethodInfo method,
        object? instance,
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
