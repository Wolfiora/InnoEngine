using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Inno.Tooling.Architecture;

/// <summary>
/// Examines explicit inputs, writes and dependency paths of algorithms and extensions.
/// Live-scope forwarding, entry points and external declarations have separate contracts.
/// </summary>
internal sealed class StaticOperation(CSharpCompilation compilation)
{
    private readonly HashSet<ISymbol> m_visiting = new(SymbolEqualityComparer.Default);

    internal bool Accepts(
        IMethodSymbol method,
        bool extension
    ) {
        if (method.MethodKind != MethodKind.Ordinary || method.Parameters.Length == 0
            || !extension && (method.ReturnsVoid || method.ReturnsByRef || method.IsAsync)
            || method.DeclaringSyntaxReferences is not [var reference]
            || reference.GetSyntax() is not MethodDeclarationSyntax declaration
            || !compilation.ContainsSyntaxTree(reference.SyntaxTree)
        ) {
            return false;
        }
        if (!m_visiting.Add(method)) return true;

        try
        {
            SemanticModel model = compilation.GetSemanticModel(reference.SyntaxTree);
            if (model.GetOperation(declaration) is not IMethodBodyOperation body) return false;

            bool input = false;
            foreach (IOperation operation in body.Descendants())
            {
                switch (operation)
                {
                    case IParameterReferenceOperation parameter:
                        input |= SymbolEqualityComparer.Default.Equals(parameter.Parameter.ContainingSymbol, method);
                        break;
                    case IFieldReferenceOperation { Field: { IsStatic: true, IsConst: false } }:
                    case IPropertyReferenceOperation { Property.IsStatic: true }:
                    case IEventAssignmentOperation or IDynamicInvocationOperation or IInvalidOperation:
                        return false;
                    case IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } argument:
                        if (!extension && !IsLocal(argument.Value)) return false;
                        break;
                    case IAssignmentOperation assignment:
                        if (!extension && !IsLocal(assignment.Target)) return false;
                        break;
                    case IIncrementOrDecrementOperation update:
                        if (!extension && !IsLocal(update.Target)) return false;
                        break;
                    case IInvocationOperation call:
                        if (!AcceptsCall(method, call.TargetMethod, extension)) return false;
                        break;
                    case IObjectCreationOperation creation when !extension && creation.Type?.IsValueType != true:
                        if (creation.Parent is not IThrowOperation) return false;
                        break;
                }
            }
            return input;
        }
        finally
        {
            m_visiting.Remove(method);
        }
    }

    private bool AcceptsCall(
        IMethodSymbol method,
        IMethodSymbol target,
        bool extension
    ) {
        if (target.MethodKind == MethodKind.LocalFunction) return true;

        // Every member in this static class is checked independently, including private helpers.
        INamedTypeSymbol owner = target.ContainingType;
        if (SymbolEqualityComparer.Default.Equals(owner, method.ContainingType)) return true;
        if (extension && !target.IsStatic) return true;
        if (target.ReturnsVoid || target.ReturnsByRef) return false;

        if (target.IsStatic && target.Locations.Any(static location => location.IsInSource))
        {
            return Accepts(target.OriginalDefinition, extension: false);
        }
        if (owner.SpecialType == SpecialType.System_String)
        {
            return target.Name is not ("ToLower" or "ToUpper" or "Format" or "Compare" or "CompareTo" or "StartsWith" or "EndsWith");
        }
        return IsFrameworkType(owner, "System.Math") || IsFrameworkType(owner, "System.MathF")
               || IsFrameworkType(owner, "System.Numerics.BitOperations") || IsFrameworkType(owner, "System.MemoryExtensions")
               || IsFrameworkType(owner, "System.TimeSpan")
               || owner.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_Double
                  && target.Name is not ("Parse" or "TryParse" or "ToString");
    }

    private bool IsFrameworkType(
        INamedTypeSymbol type,
        string name
    ) => SymbolEqualityComparer.Default.Equals(type, compilation.GetTypeByMetadataName(name))
         && !type.Locations.Any(static site => site.IsInSource);

    private static bool IsLocal(IOperation target)
        => target is ILocalReferenceOperation { Local.RefKind: RefKind.None } or IDiscardOperation;
}
