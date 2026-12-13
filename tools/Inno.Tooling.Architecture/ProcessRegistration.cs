using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Inno.Tooling.Architecture;

/// <summary>
/// Recognizes process registrations guarded across load contexts. The same application-domain lock must protect
/// duplicate rejection, construction and publication. Runtime tests cover the ownership and order of release.
/// </summary>
internal sealed class ProcessRegistration(CSharpCompilation compilation)
{
    internal (ISymbol? owner, BaseObjectCreationExpressionSyntax? site) Find(INamedTypeSymbol type)
    {
        foreach (IMethodSymbol method in type.GetMembers().OfType<IMethodSymbol>())
        {
            if (!method.IsStatic || !SymbolEqualityComparer.Default.Equals(method.ReturnType, type)
                || method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not MethodDeclarationSyntax declaration
                || declaration.Body?.Statements is not [LockStatementSyntax guard]
            ) {
                continue;
            }
            SemanticModel model = compilation.GetSemanticModel(guard.SyntaxTree);
            if (model.GetOperation(guard) is not ILockOperation
                {
                    LockedValue: IPropertyReferenceOperation { Property.Name: "CurrentDomain" } domain,
                    Body: IBlockOperation { Operations: [
                        IConditionalOperation check,
                        IVariableDeclarationGroupOperation creation,
                        IExpressionStatementOperation { Operation: IInvocationOperation publish },
                        IReturnOperation { ReturnedValue: ILocalReferenceOperation result }
                    ] }
                }
                || !SymbolEqualityComparer.Default.Equals(
                    domain.Property.ContainingType,
                    compilation.GetTypeByMetadataName("System.AppDomain")
                )
                || !RejectsDuplicate(check, publish)
                || creation.Declarations is not [{ Declarators: [var variable] }]
                || variable.Initializer?.Value is not IObjectCreationOperation instance
                || !SymbolEqualityComparer.Default.Equals(variable.Symbol, result.Local)
                || !SymbolEqualityComparer.Default.Equals(instance.Type, type)
                || instance.Syntax is not BaseObjectCreationExpressionSyntax site
            ) {
                continue;
            }
            return (method, site);
        }
        return (null, null);
    }

    private bool RejectsDuplicate(
        IConditionalOperation check,
        IInvocationOperation publish
    ) {
        if (check.Condition is not IIsPatternOperation { Value: IInvocationOperation read } test
            || test.Pattern is not INegatedPatternOperation { Pattern: IConstantPatternOperation constant }
            || constant.Value.ConstantValue is not { HasValue: true, Value: null }
            || check.WhenTrue is not (IThrowOperation or IBlockOperation { Operations: [IThrowOperation] })
            || check.WhenFalse is not null || !IsApplicationData(read, "GetData") || !IsApplicationData(publish, "SetData")
        ) {
            return false;
        }
        return read.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string key }
               && publish.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string registration }
               && key == registration && publish.Arguments[1].Value.ConstantValue is not { HasValue: true, Value: null };
    }

    private bool IsApplicationData(
        IInvocationOperation call,
        string name
    ) => call.TargetMethod.Name == name
         && SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, compilation.GetTypeByMetadataName("System.AppContext"));
}
