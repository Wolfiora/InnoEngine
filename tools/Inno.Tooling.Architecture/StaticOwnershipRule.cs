using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

using OwnerProject = Inno.Tooling.Architecture.ArchitectureRules.ProjectNode;

namespace Inno.Tooling.Architecture;

/// <summary>
/// Checks the complete type symbol once, including members and constructor sites from other partial declarations.
/// Runtime registration, revocation and isolation belong to the declared lifecycle tests.
/// </summary>
internal sealed class StaticOwnershipRule(
    CSharpCompilation compilation,
    ICollection<OwnershipFinding> findings,
    ManagerLifecycleTests evidence,
    OwnerProject project,
    IReadOnlyDictionary<string, OwnerProject> projects
) {
    private readonly HashSet<INamedTypeSymbol> m_seen = new(SymbolEqualityComparer.Default);
    private readonly FacadeForwarding m_facades = new(compilation);

    internal void Validate(
        SemanticModel model,
        CancellationToken cancellationToken
    ) {
        SyntaxNode syntax = model.SyntaxTree.GetRoot(cancellationToken);
        foreach (TypeDeclarationSyntax declaration in syntax.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            INamedTypeSymbol? type = model.GetDeclaredSymbol(declaration, cancellationToken);
            if (type is null || !m_seen.Add(type)) continue;

            if (!type.IsStatic)
            {
                ISymbol? singleton = type.Name.EndsWith("Manager", StringComparison.Ordinal) ? ValidateManager(type) : null;
                ValidateSingletonStorage(type, singleton);
                continue;
            }

            if (!type.GetMembers().Any(static member => (
                !member.IsImplicitlyDeclared
                && member is IMethodSymbol or IPropertySymbol or IEventSymbol or IFieldSymbol { IsConst: false }
            ))) {
                Report(type, "A static type must provide a forwarding facade such as Time or Log.");
            }
            foreach (ISymbol member in type.GetMembers())
            {
                if (!member.IsStatic || member.IsImplicitlyDeclared) continue;

                switch (member)
                {
                    case IFieldSymbol { IsConst: false } field:
                        ValidateField(field);
                        break;
                    case IEventSymbol:
                        Report(member, "Static events retain subscriptions. Register through the live owner.");
                        break;
                    case IPropertySymbol property:
                        if (!m_facades.Forwards(property))
                        {
                            Report(
                                member,
                                "Static property stores state or fails to forward each accessor through the live execution scope."
                            );
                        }
                        break;
                    case IMethodSymbol { AssociatedSymbol: null } method:
                        if (!m_facades.Forwards(method))
                        {
                            Report(member, "Static operation must forward through the live execution scope or move to its instance owner.");
                        }
                        break;
                }
            }
        }
        foreach (InvocationExpressionSyntax invocation in syntax.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression.GetLastToken().ValueText != "SetData"
                || model.GetOperation(invocation, cancellationToken) is not IInvocationOperation call
            ) {
                continue;
            }
            INamedTypeSymbol target = call.TargetMethod.ContainingType;
            ISymbol? owner = model.GetEnclosingSymbol(invocation.SpanStart, cancellationToken);
            if (owner is null) continue;

            if (IsType(target, "System.AppContext") && owner.ContainingType is { } type
                && type.Name.EndsWith("Manager", StringComparison.Ordinal) && type.IsSealed
                && new ProcessRegistration(compilation).Find(type).owner is not null
            ) {
                continue;
            }
            if (IsType(target, "System.Threading.Thread") || IsType(target, "System.AppDomain") || IsType(target, "System.AppContext"))
            {
                Report(owner, $"Ambient storage write through {target}.SetData requires a lifetime owner.", invocation.GetLocation());
            }
        }
    }

    private void ValidateSingletonStorage(
        INamedTypeSymbol type,
        ISymbol? admitted
    ) {
        // Inspect storage once, including auto-property backing fields. A forwarding getter owns no slot.
        foreach (IFieldSymbol field in type.GetMembers().OfType<IFieldSymbol>())
        {
            ISymbol member = field.AssociatedSymbol ?? field;
            if (!field.IsStatic || field.IsConst || member is IEventSymbol || SymbolEqualityComparer.Default.Equals(member, admitted))
            {
                continue;
            }

            ITypeSymbol stored = field.Type;
            if (stored is INamedTypeSymbol { TypeArguments: [var value] } && IsType(stored, "System.Lazy`1"))
            {
                stored = value;
            }
            if (stored.TypeKind is not (TypeKind.Class or TypeKind.Interface)) continue;

            bool self = SymbolEqualityComparer.Default.Equals(stored, type);
            bool named = member.Name.Equals("instance", StringComparison.OrdinalIgnoreCase)
                         || member.Name.Equals("shared", StringComparison.OrdinalIgnoreCase)
                         || member.Name.Equals("singleton", StringComparison.OrdinalIgnoreCase);
            bool restricted = type.TypeKind == TypeKind.Class && type.InstanceConstructors.All(static ctor => (
                ctor.DeclaredAccessibility == Accessibility.Private
            ));
            bool manager = stored.TypeKind == TypeKind.Class && stored.Name.EndsWith("Manager", StringComparison.Ordinal);
            if (manager
                || named && (self || stored.SpecialType == SpecialType.None && stored.Locations.Any(static site => site.IsInSource))
                || restricted && (self || StoresOwner(type, member, stored)) && !CreatesIndependentValues(type)
            ) {
                Report(member, "Static singleton storage requires a process XxxManager with a declared lifetime.");
            }
        }
    }

    // A private constructor may enforce value invariants while a factory or copy operation creates independent values.
    private bool CreatesIndependentValues(INamedTypeSymbol type)
    {
        foreach (IMethodSymbol method in type.GetMembers().OfType<IMethodSymbol>())
        {
            if (method.DeclaredAccessibility == Accessibility.Private || !SymbolEqualityComparer.Default.Equals(method.ReturnType, type))
            {
                continue;
            }
            foreach (SyntaxReference part in method.DeclaringSyntaxReferences)
            {
                SemanticModel model = compilation.GetSemanticModel(part.SyntaxTree);
                SyntaxNode syntax = part.GetSyntax();
                foreach (BaseObjectCreationExpressionSyntax site in syntax.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
                {
                    if (site.Parent is not (ReturnStatementSyntax or ArrowExpressionClauseSyntax)) continue;
                    if (SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(site).Type, type)) return true;
                }
            }
        }
        return false;
    }

    private bool StoresOwner(
        INamedTypeSymbol type,
        ISymbol member,
        ITypeSymbol stored
    ) {
        if (!compilation.ClassifyConversion(type, stored).IsImplicit) return false;

        foreach (SyntaxReference part in type.DeclaringSyntaxReferences)
        {
            SemanticModel model = compilation.GetSemanticModel(part.SyntaxTree);
            SyntaxNode syntax = part.GetSyntax();
            foreach (BaseObjectCreationExpressionSyntax site in syntax.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
            {
                if (!SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(site).Type, type)) continue;

                // A lazy factory can construct the service behind an interface in a different partial declaration.
                SyntaxNode? storage = site.Ancestors().FirstOrDefault(static node => (
                    node is AssignmentExpressionSyntax or VariableDeclaratorSyntax or PropertyDeclarationSyntax
                ));
                ISymbol? target = storage switch
                {
                    AssignmentExpressionSyntax assignment => model.GetSymbolInfo(assignment.Left).Symbol,
                    VariableDeclaratorSyntax variable => model.GetDeclaredSymbol(variable),
                    PropertyDeclarationSyntax property => model.GetDeclaredSymbol(property),
                    _ => null
                };
                if (SymbolEqualityComparer.Default.Equals(target, member)) return true;
            }
        }
        return false;
    }

    private void ValidateField(IFieldSymbol field)
    {
        ITypeSymbol type = field.Type;
        bool ambient = field.GetAttributes().Any(attribute => IsType(attribute.AttributeClass, "System.ThreadStaticAttribute"))
                       || IsType(type, "System.Threading.AsyncLocal`1") || IsType(type, "System.Threading.ThreadLocal`1");
        string reason = ambient
                        ? "Static ambient storage"
                        : field.IsReadOnly && (!type.IsUnmanagedType && type.SpecialType != SpecialType.System_String
                                               || type.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr
                                               || type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
                          ? "Static readonly storage with a potentially mutable referent"
                          : "Static storage";
        Report(field, $"{reason} ({type}) requires an instance owner.");
    }

    private bool IsType(
        ITypeSymbol? type,
        string metadataName
    ) => type is not null
         && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, compilation.GetTypeByMetadataName(metadataName));

    private ISymbol? ValidateManager(INamedTypeSymbol type)
    {
        TypeDeclarationSyntax[] parts = type.DeclaringSyntaxReferences.Select(static part => part.GetSyntax())
            .OfType<TypeDeclarationSyntax>()
            .ToArray();
        (string scope, string tests)[] declarations = parts.SelectMany(evidence.Declarations).ToArray();
        if (!type.IsSealed || type.IsGenericType || type.TypeKind != TypeKind.Class || type.IsRecord
            || type.InstanceConstructors.Any(static constructor => constructor.DeclaredAccessibility != Accessibility.Private)
        ) {
            Report(type, "A manager must be a sealed, non-generic class with private construction.");
        }
        if (declarations.Length != 1 || declarations[0].scope is not ("process" or "shell" or "project" or "session" or "world"))
        {
            Report(type, "Declare one XML lifetime scope (process, shell, project, session or world) and lifecycle tests.");
            return null;
        }
        (string scope, string tests) = declarations[0];
        Dictionary<string, List<string>> testProjects = evidence.Find(tests);
        if (testProjects.Count != 1 || !projects.TryGetValue(testProjects.Keys.Single(), out OwnerProject? testProject)
            || !ReferencesOwner(testProject, [])
        ) {
            Report(
                type,
                $"Lifetime '{scope}' requires one declared xUnit lifecycle test class for registration, isolation and retirement: '{tests}'."
            );
        }
        if (scope != "process") return null;

        ISymbol[] slots = type.GetMembers()
            .OfType<IFieldSymbol>()
            .Where(field => field.IsStatic && field.IsReadOnly && SymbolEqualityComparer.Default.Equals(field.Type, type))
            .Select(static field => field.AssociatedSymbol ?? field)
            .ToArray();
        BaseObjectCreationExpressionSyntax? admitted = null;
        if (slots.Length == 1)
        {
            admitted = slots[0].DeclaringSyntaxReferences.Single().GetSyntax() switch
            {
                VariableDeclaratorSyntax field => field.Initializer?.Value as BaseObjectCreationExpressionSyntax,
                PropertyDeclarationSyntax property => property.Initializer?.Value as BaseObjectCreationExpressionSyntax,
                _ => null
            };
        }
        ISymbol? owner = admitted is null ? null : slots[0];
        if (slots.Length == 0)
        {
            var registration = new ProcessRegistration(compilation);
            (owner, admitted) = registration.Find(type);
        }
        foreach (TypeDeclarationSyntax part in parts)
        {
            SemanticModel model = compilation.GetSemanticModel(part.SyntaxTree);
            foreach (BaseObjectCreationExpressionSyntax site in part.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
            {
                if (model.GetOperation(site) is not IObjectCreationOperation creation
                    || !SymbolEqualityComparer.Default.Equals(creation.Type, type)
                ) {
                    continue;
                }
                if (admitted?.SyntaxTree != site.SyntaxTree || admitted.Span != site.Span)
                {
                    Report(type, "Duplicate or unguarded process singleton construction.", site.GetLocation());
                }
            }
        }
        if (admitted is not null) return owner;

        Report(type, "Process lifetime requires one readonly instance or a guarded process registration.");
        return null;
    }

    private bool ReferencesOwner(
        OwnerProject candidate,
        HashSet<OwnerProject> visited
    ) => candidate == project || visited.Add(candidate) && candidate.references.Any(reference => ReferencesOwner(reference, visited));

    private void Report(
        ISymbol symbol,
        string message,
        Location? location = null
    ) => findings.Add(new OwnershipFinding(location ?? symbol.Locations[0], "R02", symbol.ToDisplayString(), message));
}
