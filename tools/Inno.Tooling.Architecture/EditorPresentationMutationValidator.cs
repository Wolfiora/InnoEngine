using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Inno.Tooling.Architecture;

/// <summary>
/// Rejects live Editor domain writes from presentation code by resolving the actual written symbols.
/// Formal action handlers are the only presentation-assembly owners allowed to perform these writes; drop handlers submit actions.
/// </summary>
internal static class EditorPresentationMutationValidator
{
    private static readonly Dictionary<string, HashSet<string>> WRITERS = new(StringComparer.Ordinal)
    {
        ["Inno.Editor.Scene.SceneEdits"] = new(StringComparer.Ordinal)
        {
            "AddComponent", "AddSystem", "ChangeHierarchy", "ChangeProperties", "ChangeProperty", "CloseScene",
            "CreateGameObject", "CreateScene", "DeleteGameObject", "DeleteGameObjects", "InstantiatePrefab",
            "MoveGameObjects", "RemoveComponent", "RemoveSystem", "RenameGameObject", "RenameScene", "ResetComponent",
            "ResetSystem", "SetComponentIndex", "SetGameObjectActive", "SetGameObjectLayer", "SetGameObjectTag",
            "SetSceneIndex", "SetSystemIndex"
        },
        ["Inno.Editor.Interactions.IEditorHistory"] = new(StringComparer.Ordinal)
        {
            "BeginTransaction", "Execute", "RecordApplied", "Undo", "Redo"
        },
        ["Inno.Editor.Scene.IEditorSceneWorkspace"] = new(StringComparer.Ordinal) { "SavePrefab", "OverwritePrefab", "SaveToDirectory" },
        ["Inno.Editor.Diagnostics.IEditorConsole"] = new(StringComparer.Ordinal) { "Clear" }
    };

    private static readonly HashSet<string> HANDLER_BASES = new(StringComparer.Ordinal)
    {
        "Inno.Editor.Interactions.EditorAction"
    };

    internal static bool ShouldAudit(string relative)
        => relative.StartsWith("src/editor/panels/", StringComparison.Ordinal)
           || relative.StartsWith("src/editor/presentation/", StringComparison.Ordinal);

    internal static void Validate(
        string relative,
        SemanticModel? model,
        ICollection<string> failures
    ) {
        if (model is null)
        {
            return;
        }
        foreach (SimpleNameSyntax name in model.SyntaxTree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
        {
            ISymbol? symbol = model.GetSymbolInfo(name).Symbol;
            if (symbol is not IMethodSymbol method
                || !IsWriter(method)
                || IsFormalHandler(model, name)
                || IsOwnerImplementation(model, name)
            ) {
                continue;
            }
            int line = model.SyntaxTree.GetLineSpan(name.Span).StartLinePosition.Line + 1;
            failures.Add(
                $"{relative}:{line}: presentation cannot call {method.ContainingType.ToDisplayString()}.{method.Name}; "
                + "submit an Editor action that owns the write."
            );
        }
    }

    private static bool IsWriter(IMethodSymbol method)
    {
        IMethodSymbol definition = method.ReducedFrom ?? method.OriginalDefinition;
        if (Matches(definition))
        {
            return true;
        }
        INamedTypeSymbol? type = definition.ContainingType;
        if (type is null)
        {
            return false;
        }
        foreach (INamedTypeSymbol contract in type.AllInterfaces)
        {
            foreach (IMethodSymbol member in contract.GetMembers(definition.Name).OfType<IMethodSymbol>())
            {
                if (Matches(member)
                    && SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), definition)
                ) {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool Matches(IMethodSymbol method)
        => method.ContainingType is { } type
           && WRITERS.TryGetValue(type.OriginalDefinition.ToDisplayString(), out HashSet<string>? members)
           && members.Contains(method.Name);

    private static bool IsFormalHandler(
        SemanticModel model,
        SyntaxNode node
    ) {
        foreach (TypeDeclarationSyntax declaration in node.Ancestors().OfType<TypeDeclarationSyntax>())
        {
            for (INamedTypeSymbol? type = (model.GetDeclaredSymbol(
                declaration
            ) as INamedTypeSymbol)?.BaseType; type is not null; type = type.BaseType
            ) {
                if (HANDLER_BASES.Contains(type.OriginalDefinition.ToDisplayString()))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool IsOwnerImplementation(
        SemanticModel model,
        SyntaxNode node
    ) => node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is { } declaration
         && model.GetDeclaredSymbol(declaration) is IMethodSymbol method
         && (IsWriter(method) || method.ExplicitInterfaceImplementations.Any(Matches));
}
