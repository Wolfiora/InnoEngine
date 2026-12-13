using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Inno.Tooling.Architecture;

/// <summary>
/// Identifies allocation and scheduling by the framework member that Roslyn bound, including method group
/// conversions. Waiting, observing the current thread and preparing a process description remain caller operations.
/// </summary>
internal sealed class JobAllocationRule(
    CSharpCompilation compilation,
    ICollection<OwnershipFinding> findings
) {
    internal void Validate(
        SemanticModel model,
        CancellationToken cancellationToken
    ) {
        foreach (SyntaxNode node in model.SyntaxTree.GetRoot(cancellationToken).DescendantNodes())
        {
            if (node is BaseObjectCreationExpressionSyntax)
            {
                if (model.GetOperation(node, cancellationToken) is IObjectCreationOperation creation)
                {
                    ValidateTarget(model, node, creation.Constructor);
                }
                continue;
            }

            if (node is not SimpleNameSyntax name || !IsWorkMember(name.Identifier.ValueText)) continue;

            ExpressionSyntax reference = name.Parent is MemberAccessExpressionSyntax access && access.Name == name
                                         ? access
                                         : name;
            if (name.Parent is MemberBindingExpressionSyntax binding) reference = binding;

            if (reference.Parent is InvocationExpressionSyntax invocation && invocation.Expression == reference)
            {
                if (model.GetOperation(invocation, cancellationToken) is IInvocationOperation call)
                {
                    ValidateTarget(model, reference, call.TargetMethod);
                }
                else
                {
                    // A missing package or generator can leave a lambda argument unbound in the pre-build pass.
                    SymbolInfo info = model.GetSymbolInfo(invocation, cancellationToken);
                    if (info.CandidateSymbols.Length > 0 && info.CandidateSymbols.OfType<IMethodSymbol>().All(IsAllocation))
                    {
                        ValidateTarget(model, reference, info.CandidateSymbols[0] as IMethodSymbol);
                    }
                }
            }
            else if (model.GetOperation(reference, cancellationToken) is IMethodReferenceOperation method)
            {
                ValidateTarget(model, reference, method.Method);
            }
        }
    }

    private void ValidateTarget(
        SemanticModel model,
        SyntaxNode node,
        IMethodSymbol? method
    ) {
        if (method is null || !IsAllocation(method)) return;

        string owner = model.GetEnclosingSymbol(node.SpanStart)?.ToDisplayString() ?? compilation.AssemblyName!;
        string member = method.MethodKind == MethodKind.Constructor
                        ? "new " + method.ContainingType
                        : $"{method.ContainingType}.{method.Name}";
        findings.Add(new OwnershipFinding(node.GetLocation(), "R03", owner, $"{member} must allocate work through Inno.Core.Jobs."));
    }

    private bool IsWorkMember(string name)
        => name is "Start" or "UnsafeStart" or "Run" or "StartNew" or "QueueUserWorkItem" or "UnsafeQueueUserWorkItem"
           or "UnsafeQueueNativeOverlapped" or "RegisterWaitForSingleObject" or "UnsafeRegisterWaitForSingleObject"
           or "For" or "ForEach" or "ForAsync" or "ForEachAsync" or "Invoke";

    private bool IsAllocation(IMethodSymbol method)
    {
        INamedTypeSymbol type = method.ContainingType.OriginalDefinition;
        if (type.Locations.Any(static location => location.IsInSource)) return false;

        bool IsFrameworkType(string metadataName)
            => SymbolEqualityComparer.Default.Equals(type, compilation.GetTypeByMetadataName(metadataName));

        return method.Name switch
        {
            ".ctor" or "Start" => IsFrameworkType("System.Threading.Thread") || IsFrameworkType("System.Diagnostics.Process"),
            "UnsafeStart" => IsFrameworkType("System.Threading.Thread"),
            "Run" => IsFrameworkType("System.Threading.Tasks.Task"),
            "StartNew" => IsFrameworkType("System.Threading.Tasks.TaskFactory")
                          || IsFrameworkType("System.Threading.Tasks.TaskFactory`1"),
            "For" or "ForEach" or "ForAsync" or "ForEachAsync" or "Invoke" => IsFrameworkType("System.Threading.Tasks.Parallel"),
            _ => IsWorkMember(method.Name) && IsFrameworkType("System.Threading.ThreadPool")
        };
    }
}
