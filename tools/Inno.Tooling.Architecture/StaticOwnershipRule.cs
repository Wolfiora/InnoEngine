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

            ISymbol? singleton = null;
            if (!type.IsStatic && type.Name.EndsWith("Manager", StringComparison.Ordinal))
            {
                singleton = ValidateManager(type);
            }
            foreach (ISymbol member in type.GetMembers())
            {
                if (!member.IsStatic || member.IsImplicitlyDeclared || SymbolEqualityComparer.Default.Equals(member, singleton))
                {
                    continue;
                }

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
                        if (!IsRequired(method) && !m_facades.Forwards(method))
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

    private bool IsRequired(IMethodSymbol method)
    {
        if (method.MethodKind is MethodKind.UserDefinedOperator or MethodKind.Conversion || method.IsAbstract)
        {
            return true;
        }

        if (method.GetDllImportData() is not null || method.GetAttributes().Any(attribute => (
            IsType(attribute.AttributeClass, "System.Runtime.InteropServices.LibraryImportAttribute")
            || method.IsPartialDefinition && IsType(attribute.AttributeClass, "System.Runtime.InteropServices.JavaScript.JSImportAttribute")
            || IsType(attribute.AttributeClass, "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute")
            || IsType(attribute.AttributeClass, "System.Runtime.CompilerServices.ModuleInitializerAttribute")
        ))) {
            return true;
        }
        if (method.Name != "Main" || method.ContainingType.IsGenericType) return false;

        string source = method.Locations[0].SourceTree!.FilePath;
        bool entry = source.StartsWith("entry/", StringComparison.Ordinal)
                     || (source.Split('/') is ["platforms", var target, "player", var player, "Program.cs"]
                         && player == "Inno.Player." + target && method.ContainingType.Name == "Program")
                     || source == "build/tasks/Inno.Build.Tasks/ShaderWorker.cs" && method.ContainingType.Name == "ShaderWorker";
        return entry
               && method.Parameters.Length <= 1 && !method.IsGenericMethod
               && (method.Parameters.Length == 0
                   || method.Parameters[0].Type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_String })
               && (method.ReturnsVoid || method.ReturnType.SpecialType == SpecialType.System_Int32
                   || IsType(method.ReturnType, "System.Threading.Tasks.Task")
                   || (IsType(method.ReturnType, "System.Threading.Tasks.Task`1")
                       && method.ReturnType is INamedTypeSymbol { TypeArguments: [{ SpecialType: SpecialType.System_Int32 }] }));
    }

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

        ISymbol[] slots = type.GetMembers().Where(member => (
            member.IsStatic && !member.IsImplicitlyDeclared && member switch
            {
                IFieldSymbol { IsReadOnly: true } field => SymbolEqualityComparer.Default.Equals(field.Type, type),
                IPropertySymbol { SetMethod: null } property => SymbolEqualityComparer.Default.Equals(property.Type, type),
                _ => false
            }
        )).ToArray();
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
