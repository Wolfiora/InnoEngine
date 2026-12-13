using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Inno.Scripting.Api;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptDeploymentContractValidator
{
    private readonly SymbolDisplayFormat m_signature = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters
                         | SymbolDisplayGenericsOptions.IncludeTypeConstraints
                         | SymbolDisplayGenericsOptions.IncludeVariance,
        memberOptions: SymbolDisplayMemberOptions.IncludeAccessibility
                       | SymbolDisplayMemberOptions.IncludeModifiers
                       | SymbolDisplayMemberOptions.IncludeType
                       | SymbolDisplayMemberOptions.IncludeExplicitInterface
                       | SymbolDisplayMemberOptions.IncludeParameters
                       | SymbolDisplayMemberOptions.IncludeContainingType
                       | SymbolDisplayMemberOptions.IncludeConstantValue
                       | SymbolDisplayMemberOptions.IncludeRef,
        delegateStyle: SymbolDisplayDelegateStyle.NameAndSignature,
        extensionMethodStyle: SymbolDisplayExtensionMethodStyle.StaticMethod,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType
                          | SymbolDisplayParameterOptions.IncludeName
                          | SymbolDisplayParameterOptions.IncludeParamsRefOut
                          | SymbolDisplayParameterOptions.IncludeDefaultValue
                          | SymbolDisplayParameterOptions.IncludeOptionalBrackets,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        kindOptions: SymbolDisplayKindOptions.IncludeTypeKeyword | SymbolDisplayKindOptions.IncludeMemberKeyword,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
                              | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
                              | SymbolDisplayMiscellaneousOptions.UseSpecialTypes
    );

    internal SyntaxTree[] EraseAnnotations(
        CSharpCompilation compilation,
        ScriptApiProfile api,
        CancellationToken cancellationToken
    ) {
        Type[] types = api.exports
            .SelectMany(export => export.assembly
                .GetCustomAttributes(typeof(ScriptingApiExportAttribute), false)
                .Cast<ScriptingApiExportAttribute>())
            .Where(export => export.scope == ScriptingApiScope.Authoring)
            .Select(export => export.type)
            .Distinct()
            .ToArray();
        HashSet<string> names = types.Select(type => type.FullName!).ToHashSet(StringComparer.Ordinal);
        HashSet<string> namespaces = types.Select(type => type.Namespace!).ToHashSet(StringComparer.Ordinal);
        return compilation.SyntaxTrees.Select(tree =>
        {
            var rewriter = new ScriptAuthoringAnnotationRewriter(compilation.GetSemanticModel(tree), names, namespaces);
            return tree.WithRootAndOptions(rewriter.Visit(tree.GetRoot(cancellationToken))!, tree.Options);
        }).ToArray();
    }

    internal IReadOnlyList<ScriptDiagnostic> Validate(
        ScriptApiProfile profile,
        ScriptApiReferenceSet api,
        ScriptDeploymentReferenceSet deployment,
        CancellationToken cancellationToken
    ) {
        MetadataReference[] expectedReferences = api.runtimeReferencePaths
            .Select(static path => MetadataReference.CreateFromFile(path))
            .ToArray();
        CSharpCompilation projection = CSharpCompilation.Create(
            "Inno.ScriptContract.Projection",
            references: api.environment.frameworkReferences.Concat(expectedReferences)
        );
        MetadataReference[] implementationReferences = api.environment.builder.GetImplementationPaths(profile, api.environment)
            .Select(static path => MetadataReference.CreateFromFile(path))
            .ToArray();
        CSharpCompilation expected = CSharpCompilation.Create(
            "Inno.ScriptContract.Expected",
            references: api.environment.frameworkReferences.Concat(implementationReferences)
        );
        CSharpCompilation actual = CSharpCompilation.Create(
            "Inno.ScriptContract.SelectedPlayer",
            references: api.environment.frameworkReferences.Concat(deployment.references)
        );
        Dictionary<string, IAssemblySymbol> projectedAssemblies = GetAssemblies(projection, expectedReferences);
        Dictionary<string, IAssemblySymbol> expectedAssemblies = GetAssemblies(expected, implementationReferences);
        Dictionary<string, IAssemblySymbol> actualAssemblies = GetAssemblies(actual, deployment.references);
        HashSet<Type> authoringTypes = profile.exports
            .SelectMany(static export => export.assembly.GetCustomAttributes<ScriptingApiExportAttribute>())
            .Where(static export => export.scope == ScriptingApiScope.Authoring)
            .Select(static export => export.type)
            .ToHashSet();
        List<ScriptDiagnostic> diagnostics = [];
        foreach ((string dependency, string owner) in deployment.missingDependencies)
        {
            diagnostics.Add(Mismatch(dependency, $"Target Player assembly '{owner}' requires missing runtime assembly '{dependency}'."));
        }
        foreach (ScriptApiAssembly assembly in profile.exports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScriptApiTypeExport[] runtimeExports = assembly.exports.Where(export => !authoringTypes.Contains(export.type)).ToArray();
            if (runtimeExports.Length == 0)
            {
                continue;
            }
            string name = assembly.assembly.GetName().Name!;
            if (!actualAssemblies.TryGetValue(name, out IAssemblySymbol? target))
            {
                diagnostics.Add(Mismatch(name, "The selected Player has no assembly for this Runtime script API owner."));
                continue;
            }
            IAssemblySymbol source = expectedAssemblies[name];
            foreach (ScriptApiTypeExport export in runtimeExports)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string typeName = export.type.FullName!;
                INamedTypeSymbol? sourceType = source.GetTypeByMetadataName(typeName);
                INamedTypeSymbol? projectedType = projectedAssemblies[name].GetTypeByMetadataName(typeName);
                INamedTypeSymbol? targetType = target.GetTypeByMetadataName(typeName);
                if (sourceType is null || projectedType is null)
                {
                    throw new InvalidOperationException($"The formal Runtime script projection is missing '{name}:{typeName}'.");
                }
                if (targetType is null || sourceType.ToDisplayString(m_signature) != targetType.ToDisplayString(m_signature)
                    || sourceType.TypeKind != targetType.TypeKind || sourceType.IsReadOnly != targetType.IsReadOnly
                    || sourceType.IsRefLikeType != targetType.IsRefLikeType
                    || sourceType.BaseType?.ToDisplayString(m_signature) != targetType.BaseType?.ToDisplayString(m_signature)
                    || sourceType.EnumUnderlyingType?.SpecialType != targetType.EnumUnderlyingType?.SpecialType
                ) {
                    diagnostics.Add(Mismatch(name, $"Runtime script type '{typeName}' is missing or has a different declaration."));
                    continue;
                }

                HashSet<string> targetMembers = targetType.GetMembers()
                    .Where(IsContractMember)
                    .Select(member => member.ToDisplayString(m_signature))
                    .ToHashSet(StringComparer.Ordinal);
                HashSet<string> targetInterfaces = targetType.AllInterfaces
                    .Select(type => type.ToDisplayString(m_signature))
                    .ToHashSet(StringComparer.Ordinal);
                foreach (INamedTypeSymbol contract in sourceType.AllInterfaces)
                {
                    if (!targetInterfaces.Contains(contract.ToDisplayString(m_signature)))
                    {
                        diagnostics.Add(Mismatch(name, $"Runtime script type '{typeName}' no longer implements '{contract}'."));
                    }
                }
                // Projection selects author-visible members; source metadata preserves init, readonly and record semantics.
                HashSet<string?> projectedMembers = projectedType.GetMembers()
                    .Where(IsContractMember)
                    .Select(static member => member.GetDocumentationCommentId())
                    .ToHashSet(StringComparer.Ordinal);
                foreach (ISymbol member in sourceType.GetMembers().Where(IsContractMember))
                {
                    if (!projectedMembers.Contains(member.GetDocumentationCommentId()))
                    {
                        continue;
                    }
                    string signature = member.ToDisplayString(m_signature);
                    if (!targetMembers.Contains(signature))
                    {
                        diagnostics.Add(Mismatch(name, $"Runtime script member '{signature}' is missing or has a different declaration."));
                    }
                }
            }
        }
        return diagnostics;
    }

    private Dictionary<string, IAssemblySymbol> GetAssemblies(
        CSharpCompilation compilation,
        IReadOnlyList<MetadataReference> references
    ) => references.Select(compilation.GetAssemblyOrModuleSymbol)
        .OfType<IAssemblySymbol>()
        .ToDictionary(static assembly => assembly.Identity.Name, StringComparer.OrdinalIgnoreCase);

    private bool IsContractMember(ISymbol member)
        => member is not INamedTypeSymbol
           && member.DeclaredAccessibility is Accessibility.Public
              or Accessibility.Protected or Accessibility.ProtectedOrInternal;

    private ScriptDiagnostic Mismatch(
        string owner,
        string detail
    ) => new(
        "INNO2013",
        Inno.Core.Diagnostics.DiagnosticSeverity.Error,
        $"Selected Player API '{owner}' does not match the formal Runtime script projection. {detail} "
        + "Prepare the Player Support Pack from the matching engine inputs.",
        owner + ".dll",
        0,
        0
    );
}
