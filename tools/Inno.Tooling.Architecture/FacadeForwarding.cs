using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Inno.Tooling.Architecture;

/// <summary>
/// Follows the actual receiver of a forwarding expression. A lookup in a discarded statement, captured closure
/// or one conditional arm cannot authorize an unrelated static computation.
/// </summary>
internal sealed class FacadeForwarding(CSharpCompilation compilation)
{
    private readonly HashSet<ISymbol> m_visiting = new(SymbolEqualityComparer.Default);

    internal bool Forwards(ISymbol member)
    {
        if (!member.ContainingType.IsStatic && member is not IPropertySymbol { Name: "current" }) return false;
        if (!m_visiting.Add(member)) return false;

        try
        {
            foreach (SyntaxReference reference in member.DeclaringSyntaxReferences)
            {
                SemanticModel? model = GetModel(reference.SyntaxTree);
                if (model is null) return false;

                switch (reference.GetSyntax())
                {
                    case MethodDeclarationSyntax method:
                        return Forwards(model, method.ExpressionBody, method.Body);
                    case PropertyDeclarationSyntax { AccessorList: { } list }:
                        return list.Accessors.All(accessor => Forwards(model, accessor.ExpressionBody, accessor.Body));
                    case PropertyDeclarationSyntax property:
                        return Forwards(model, property.ExpressionBody, null);
                }
            }
            return false;
        }
        finally
        {
            m_visiting.Remove(member);
        }
    }

    private bool Forwards(
        SemanticModel model,
        ArrowExpressionClauseSyntax? arrow,
        BlockSyntax? body
    ) {
        if (arrow is not null) return Resolves(model.GetOperation(arrow.Expression));
        if (body is null || body.Statements.Count == 0) return false;

        // A facade may use a local to perform several operations on the same resolved owner (e.g. level check and dispatch).
        var owners = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (StatementSyntax statement in body.Statements.Take(body.Statements.Count - 1))
        {
            // A disposed owner must fail before the getter exposes it to a facade.
            if (statement is IfStatementSyntax { Else: null } guard
                && guard.Statement is ThrowStatementSyntax or BlockSyntax { Statements: [ThrowStatementSyntax] }
            ) {
                IOperation? condition = model.GetOperation(guard.Condition);
                ThrowStatementSyntax rejection = guard.Statement.DescendantNodesAndSelf().OfType<ThrowStatementSyntax>().First();
                if (!Resolves(condition is IIsPatternOperation match ? match.Value : condition, owners)
                    || !IsRejection(model.GetOperation(rejection), owners)
                ) {
                    return false;
                }

                continue;
            }
            if (model.GetOperation(statement) is not IVariableDeclarationGroupOperation group) return false;

            foreach (IVariableDeclaratorOperation variable in group.Declarations.SelectMany(static item => item.Declarators))
            {
                if (!Resolves(variable.Initializer?.Value, owners)) return false;

                owners.Add(variable.Symbol);
            }
        }
        ExpressionSyntax? expression = body.Statements.Last() switch
        {
            ReturnStatementSyntax statement => statement.Expression,
            ExpressionStatementSyntax statement => statement.Expression,
            _ => null
        };
        return expression is not null && Resolves(model.GetOperation(expression), owners);
    }

    private bool Resolves(
        IOperation? operation,
        HashSet<ISymbol>? owners = null
    ) => operation switch
    {
        IPropertyReferenceOperation property when property.Property.Name == "current" && property.Property.SetMethod is null
            => property.Property.IsStatic && Forwards(property.Property),
        ILocalReferenceOperation local => owners?.Contains(local.Local) == true,
        IPropertyReferenceOperation property => (Resolves(property.Instance, owners) || ForwardsLocal(property.Property))
                                                && property.Arguments.All(argument => IsInput(argument.Value, owners)),
        IInvocationOperation call => (IsBindingResolution(call) || Resolves(call.Instance, owners) || ForwardsLocal(call.TargetMethod))
                                     && call.Arguments.All(argument => IsInput(argument.Value, owners)),
        IFieldReferenceOperation field => Resolves(field.Instance, owners),
        ISimpleAssignmentOperation assignment => Resolves(assignment.Target, owners) && IsInput(assignment.Value, owners),
        IConversionOperation { OperatorMethod: null } conversion => Resolves(conversion.Operand, owners),
        IConditionalOperation conditional => ResolvesConditional(conditional, owners),
        _ => false
    };

    // A live receiver does not justify an unrelated operation hidden inside an argument or a branch condition.
    private bool IsInput(
        IOperation operation,
        HashSet<ISymbol>? owners
    ) => operation switch
    {
        IPropertyReferenceOperation property => Resolves(property, owners) || IsValueDefault(property.Property),
        IFieldReferenceOperation field => field.Field.IsConst || Resolves(field, owners),
        IInvocationOperation => Resolves(operation, owners),
        IConversionOperation { OperatorMethod: not null } or IBinaryOperation { OperatorMethod: not null }
        or IUnaryOperation { OperatorMethod: not null } => false,
        IAssignmentOperation or IIncrementOrDecrementOperation or IDelegateCreationOperation or IAwaitOperation
        or IObjectCreationOperation or IAnonymousObjectCreationOperation or IDynamicInvocationOperation => false,
        _ => operation.ChildOperations.All(child => IsInput(child, owners))
    };

    // Facades can supply protocol identifiers and default options declared by ordinary value APIs.
    private bool IsValueDefault(IPropertySymbol property)
    {
        if (!property.IsStatic || property.SetMethod is not null || !property.Type.IsValueType) return false;

        foreach (SyntaxReference reference in property.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not PropertyDeclarationSyntax declaration) continue;

            ExpressionSyntax? value = declaration.Initializer?.Value ?? declaration.ExpressionBody?.Expression;
            if (value is null || GetModel(reference.SyntaxTree) is not { } model) continue;

            IOperation? operation = model.GetOperation(value);
            return operation is IDefaultValueOperation
                   || operation is IObjectCreationOperation { Initializer: null } creation
                      && creation.Arguments.All(static argument => argument.Value.ConstantValue.HasValue);
        }
        return false;
    }

    private SemanticModel? GetModel(SyntaxTree tree)
    {
        Compilation? owner = compilation.ContainsSyntaxTree(tree)
                             ? compilation
                             : compilation.References.OfType<CompilationReference>()
                                 .Select(static item => item.Compilation)
                                 .FirstOrDefault(project => project.ContainsSyntaxTree(tree));
        return owner?.GetSemanticModel(tree);
    }

    private bool ResolvesConditional(
        IConditionalOperation conditional,
        HashSet<ISymbol>? owners
    ) {
        if (conditional.Condition is IIsPatternOperation { Pattern: IDeclarationPatternOperation { DeclaredSymbol: { } local } } match
            && Resolves(match.Value, owners)
        ) {
            var matched = new HashSet<ISymbol>(SymbolEqualityComparer.Default) { local };
            return Resolves(conditional.WhenTrue, matched) && IsRejection(conditional.WhenFalse, owners);
        }
        return IsInput(conditional.Condition, owners)
               && Resolves(conditional.WhenTrue, owners) && Resolves(conditional.WhenFalse, owners);
    }

    private bool IsBindingResolution(IInvocationOperation call)
    {
        if (call.TargetMethod is not { Name: "Resolve", Arity: 2, Parameters.Length: 0, IsStatic: false }
            || call.Instance is not IPropertyReferenceOperation
            {
                Property: { Name: "instance", IsStatic: true, SetMethod: null } singleton
            }
        ) {
            return false;
        }
        INamedTypeSymbol manager = call.TargetMethod.ContainingType;
        return manager.ContainingAssembly.Name == "Inno.Core.Execution"
               && SymbolEqualityComparer.Default.Equals(singleton.ContainingType, manager)
               && SymbolEqualityComparer.Default.Equals(
                   manager,
                   manager.ContainingAssembly.GetTypeByMetadataName("Inno.Core.Execution.ExecutionBindingManager")
               );
    }

    private bool IsRejection(
        IOperation? operation,
        HashSet<ISymbol>? owners
    ) {
        if (operation is IConversionOperation { OperatorMethod: null } converted) operation = converted.Operand;
        if (operation is not IThrowOperation rejection) return false;

        IOperation? exception = rejection.Exception;
        if (exception is IConversionOperation { OperatorMethod: null } cast) exception = cast.Operand;
        return exception is IObjectCreationOperation { Initializer: null } creation
               && creation.Arguments.All(argument => IsInput(argument.Value, owners));
    }

    private bool ForwardsLocal(ISymbol member)
        => member.IsStatic && SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, compilation.Assembly)
           && Forwards(member.OriginalDefinition);
}
