using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Inno.Tooling.Architecture;

internal sealed partial class StaticOwnershipRule
{
    private void ValidateAccessors(INamedTypeSymbol type)
    {
        foreach (ISymbol member in type.GetMembers())
        {
            if (!member.IsStatic || member.IsImplicitlyDeclared) continue;

            switch (member)
            {
                case IEventSymbol when !IsRetirementProbe(type, member):
                    Report(member, "SS-06 Static events retain subscriptions. Register through the live owner.");
                    break;
                case IPropertySymbol { SetMethod: not null, IsAbstract: false }:
                    Report(member, "SS-02 Static property setters require a live forwarding facade.");
                    break;
                case IMethodSymbol { MethodKind: MethodKind.StaticConstructor } method:
                    ValidateInitializer(method);
                    break;
                case IMethodSymbol { MethodKind: MethodKind.Ordinary } operation:
                    ValidateServiceDependencies(operation);
                    break;
            }
        }
    }

    private void ValidateServiceDependencies(IMethodSymbol method)
    {
        foreach (SyntaxReference part in method.DeclaringSyntaxReferences)
        {
            SemanticModel? model = null;
            foreach (SimpleNameSyntax name in part.GetSyntax().DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (name.Identifier.ValueText is not ("current" or "Resolve")) continue;

                SyntaxNode expression = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access : name;
                if (expression.Parent is InvocationExpressionSyntax invocation && invocation.Expression == expression)
                {
                    expression = invocation;
                }
                model ??= compilation.GetSemanticModel(part.SyntaxTree);
                if (model.GetOperation(expression) is not { } operation || !CapturesOwner(operation)) continue;

                Report(method, "SM-03 Supply the live service explicitly or move the operation to its owner.", name.GetLocation());
            }
        }
    }

    private void ValidateRetainedValue(
        INamedTypeSymbol type,
        IFieldSymbol field,
        ISymbol member,
        ITypeSymbol stored
    ) {
        if (member is IPropertySymbol { SetMethod: not null } || IsRetirementProbe(type, member)) return;

        if (field.GetAttributes().Any(attribute => IsType(attribute.AttributeClass, "System.ThreadStaticAttribute"))
            || IsType(stored, "System.Threading.AsyncLocal`1") || IsType(stored, "System.Threading.ThreadLocal`1")
        ) {
            Report(member, "SS-07 Static ambient storage must follow a revocable execution owner.");
            return;
        }
        if (!field.IsReadOnly)
        {
            if (!IsAtomicCounter(type, field))
            {
                Report(member, "SS-02 Static mutable storage must belong to its lifetime owner.");
            }
            return;
        }
        if (IsType(field.Type, "System.Lazy`1") && (stored is ITypeParameterSymbol || IsDisposable(stored)))
        {
            Report(member, "SS-04 A deferred service or resource requires an explicit lifetime owner.");
            return;
        }
        if (IsType(stored, "System.Collections.Generic.List`1")
            || IsType(stored, "System.Collections.Generic.Dictionary`2")
               && stored is INamedTypeSymbol { TypeArguments: [var key, _] } && IsType(key, "System.Type")
            || IsWritableCollection(stored)
               && (member.DeclaredAccessibility != Accessibility.Private || References(type, member).Any(WritesOrExposes))
        ) {
            Report(member, "SS-04 Retained mutable collections need an owner. Use immutable data for fixed lookups.");
            return;
        }
        SyntaxNode? initializer = member.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() switch
        {
            VariableDeclaratorSyntax variable => variable.Initializer?.Value,
            PropertyDeclarationSyntax property => property.Initializer?.Value,
            _ => null
        };
        if (initializer is null) return;

        SemanticModel model = compilation.GetSemanticModel(initializer.SyntaxTree);
        if (model.GetOperation(initializer) is not { } value) return;

        if (value.DescendantsAndSelf().Any(StartsWork))
        {
            Report(member, "SS-05 Static initialization cannot own startup work or subscriptions.");
        }
        else if (value.DescendantsAndSelf().Any(CapturesOwner))
        {
            Report(member, "SS-02 Static storage cannot retain the result of a live owner lookup.");
        }
        else if (member.DeclaredAccessibility != Accessibility.Private && IsWritableCollection(value.Type))
        {
            Report(member, "SS-01 A read-only interface cannot hide an exposed mutable collection.");
        }
        else if (value is IObjectCreationOperation && IsDisposable(stored))
        {
            Report(member, "SS-02 The resource needs an instance responsible for disposal.");
        }
    }

    private void ValidateInitializer(IMethodSymbol method)
    {
        foreach (SyntaxReference part in method.DeclaringSyntaxReferences)
        {
            SemanticModel model = compilation.GetSemanticModel(part.SyntaxTree);
            if (model.GetOperation(part.GetSyntax()) is not { } body) continue;

            foreach (IOperation operation in body.Descendants())
            {
                if (StartsWork(operation) || CapturesOwner(operation))
                {
                    Report(method, "SS-05 Move startup work out of static initialization.", operation.Syntax.GetLocation());
                }
            }
        }
    }

    private bool StartsWork(IOperation operation)
        => operation is IEventAssignmentOperation { Adds: true }
           || operation is IInvocationOperation call
              && (IsType(call.TargetMethod.ContainingType, "System.IO.File")
                  || IsType(call.TargetMethod.ContainingType, "System.Threading.Thread") && call.TargetMethod.Name == "Start"
                  || IsType(call.TargetMethod.ContainingType, "System.Threading.Tasks.Task") && call.TargetMethod.Name == "Run");

    private bool CapturesOwner(IOperation operation)
        => operation is IPropertyReferenceOperation { Property: { IsStatic: true, Name: "current" } property }
           && !property.ContainingType.IsStatic && m_facades.Forwards(property)
           || operation is IInvocationOperation { TargetMethod: { Name: "Resolve", ContainingType: var owner } }
              && IsType(owner, "Inno.Core.Execution.ExecutionBindingManager");

    private bool IsWritableCollection(ITypeSymbol? type)
        => type is IArrayTypeSymbol || IsType(type, "System.Collections.Generic.List`1")
           || IsType(type, "System.Collections.Generic.Dictionary`2") || IsType(type, "System.Collections.Generic.HashSet`1");

    private bool IsDisposable(ITypeSymbol type)
        => type.AllInterfaces.Prepend(type).Any(item => IsType(item, "System.IDisposable") || IsType(item, "System.IAsyncDisposable"));

    private bool WritesOrExposes(IOperation use)
    {
        if (use.Parent is IInvocationOperation { TargetMethod.Name: "Add" or "Remove" or "Clear" or "TryAdd" })
        {
            return true;
        }
        if (use.Parent is IArrayElementReferenceOperation or IPropertyReferenceOperation { Property.IsIndexer: true })
        {
            return use.Parent.Parent is IAssignmentOperation assignment && assignment.Target == use.Parent
                   || use.Parent.Parent is IIncrementOrDecrementOperation;
        }

        // Returning the array behind IReadOnlyList<T> still permits a caller to recover and modify it.
        while (use.Parent is IConversionOperation { OperatorMethod: null })
        {
            use = use.Parent;
        }
        if (use.Parent is not IReturnOperation) return false;

        ISymbol? owner = compilation.GetSemanticModel(use.Syntax.SyntaxTree).GetEnclosingSymbol(use.Syntax.SpanStart);
        return owner is IMethodSymbol { DeclaredAccessibility: not Accessibility.Private };
    }

    private bool IsAtomicCounter(
        INamedTypeSymbol type,
        IFieldSymbol field
    ) {
        if (field.DeclaredAccessibility != Accessibility.Private
            || field.Type.SpecialType is not (SpecialType.System_Int32 or SpecialType.System_Int64)
        ) {
            return false;
        }
        bool used = false;
        foreach (IOperation use in References(type, field))
        {
            if (use.Parent?.Parent is not IInvocationOperation { TargetMethod.Name: "Increment" } call
                || !IsType(call.TargetMethod.ContainingType, "System.Threading.Interlocked")
            ) {
                return false;
            }
            used = true;
        }
        return used;
    }

    // Test-owned bindings and deliberate retention probes must have a matching disposal path.
    private bool IsRetirementProbe(
        INamedTypeSymbol type,
        ISymbol member
    ) {
        if (member.DeclaredAccessibility != Accessibility.Private || !RepositorySourceInventory.IsTestPath(project.relative))
        {
            return false;
        }

        foreach (IOperation use in References(type, member))
        {
            IOperation target = use.Parent is IPropertyReferenceOperation { Property.Name: "Value" } property ? property : use;
            if (target.Parent is not (ISimpleAssignmentOperation { Value.ConstantValue: { HasValue: true, Value: null } }
                                      or IEventAssignmentOperation { Adds: false })
            ) {
                continue;
            }
            SemanticModel model = compilation.GetSemanticModel(use.Syntax.SyntaxTree);
            if (model.GetEnclosingSymbol(use.Syntax.SpanStart) is IMethodSymbol { Name: "Dispose", Parameters.Length: 0 } method
                && IsDisposable(method.ContainingType)
            ) {
                return true;
            }
            if (use.Syntax.FirstAncestorOrSelf<LambdaExpressionSyntax>() is not { } cleanup
                || cleanup.FirstAncestorOrSelf<BaseObjectCreationExpressionSyntax>() is not { Parent: ReturnStatementSyntax } creation
            ) {
                continue;
            }
            if (model.GetTypeInfo(creation).Type is { } result && IsDisposable(result)) return true;
        }
        return false;
    }

    private IEnumerable<IOperation> References(
        INamedTypeSymbol type,
        ISymbol member
    ) {
        foreach (SyntaxReference part in type.DeclaringSyntaxReferences)
        {
            SemanticModel model = compilation.GetSemanticModel(part.SyntaxTree);
            foreach (IdentifierNameSyntax name in part.GetSyntax().DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (name.Identifier.ValueText != member.Name
                    || !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, member)
                ) {
                    continue;
                }
                SyntaxNode expression = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access : name;
                if (model.GetOperation(expression) is { } operation) yield return operation;
            }
        }
    }
}
