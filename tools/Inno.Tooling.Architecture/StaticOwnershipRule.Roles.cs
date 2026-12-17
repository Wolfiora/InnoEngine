using System;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Inno.Tooling.Architecture;

internal sealed partial class StaticOwnershipRule
{
    private void ValidateStaticType(
        INamedTypeSymbol type,
        CancellationToken cancellationToken
    ) {
        ISymbol[] members = type.GetMembers().Where(static member => (
            !member.IsImplicitlyDeclared && member is not IMethodSymbol { AssociatedSymbol: not null }
        )).ToArray();
        if (members.Length == 0)
        {
            Report(type, "ST-01 An empty static type has no responsibility.");
            return;
        }
        if (members.All(static member => member is IFieldSymbol { IsConst: true })) return;

        IMethodSymbol[] methods = members.OfType<IMethodSymbol>().ToArray();
        StaticRole role = Classify(members, methods);
        IMethodSymbol? selected = role == StaticRole.Entry ? EntryPoint(cancellationToken) : null;
        if (members.Any(static member => member is IFieldSymbol { IsConst: true })
            || members.Any(static member => member is INamedTypeSymbol)
        ) {
            Report(type, "ST-02 Constant catalogs must contain only constants. Separate unrelated or nested declarations.");
        }
        if (role == StaticRole.Extensions && !type.Name.EndsWith("Extensions", StringComparison.Ordinal))
        {
            Report(type, "ST-04 Name a class of extension methods for its receiver API with the Extensions suffix.");
        }
        foreach (ISymbol member in members)
        {
            switch (member)
            {
                case IFieldSymbol { IsConst: false } field:
                    ValidateField(field);
                    break;
                case IEventSymbol:
                    Report(member, "SS-06 Static events retain subscriptions. Register through the live owner.");
                    break;
                case IPropertySymbol property:
                    if (role != StaticRole.Facade || !m_facades.Forwards(property))
                    {
                        Report(member, "ST-05 Static property stores state or fails to forward through the live scope.");
                    }
                    break;
                case IMethodSymbol method:
                    ValidateStaticMethod(method, role, selected);
                    break;
            }
        }
    }

    private StaticRole Classify(
        ISymbol[] members,
        IMethodSymbol[] methods
    ) {
        if (methods.Any(static method => method.Name == "Main")) return StaticRole.Entry;
        if (methods.Any(IsInterop)) return StaticRole.Interop;
        if (methods.Any(static method => method.IsExtensionMethod)) return StaticRole.Extensions;
        if (members.Any(member => member is IPropertySymbol or IMethodSymbol && m_facades.Forwards(member)))
        {
            return StaticRole.Facade;
        }

        return StaticRole.Algorithm;
    }

    private void ValidateStaticMethod(
        IMethodSymbol method,
        StaticRole role,
        IMethodSymbol? selected
    ) {
        if (role == StaticRole.Entry)
        {
            if (!SymbolEqualityComparer.Default.Equals(method, selected)
                && (method.Name == "Main" || method.DeclaredAccessibility != Accessibility.Private
                    || method.MethodKind != MethodKind.Ordinary || IsInterop(method) || method.IsExtensionMethod
                    || !SymbolEqualityComparer.Default.Equals(selected?.ContainingType, method.ContainingType))
            ) {
                Report(method, "ST-06 Only the selected executable entry point and its private startup helpers may own startup.");
            }
            return;
        }
        if (role == StaticRole.Facade)
        {
            if (!m_facades.Forwards(method))
            {
                Report(method, "ST-05 Every facade operation must forward through the live execution scope.");
            }
            return;
        }
        if (role == StaticRole.Interop)
        {
            if (!IsInterop(method))
            {
                Report(method, "ST-07 Keep managed operations outside the interop declaration type.");
            }
            return;
        }
        bool extensions = role == StaticRole.Extensions;
        if (extensions && !method.IsExtensionMethod && method.DeclaredAccessibility != Accessibility.Private)
        {
            Report(method, "ST-04 Every exposed method on an extension type must extend a receiver.");
            return;
        }
        if (!m_operations.Accepts(method, extensions))
        {
            Report(
                method,
                extensions
                ? "ST-04 Extension operations require an explicit receiver and dependencies."
                : "ST-03 A static algorithm must compute a result from explicit inputs without side effects."
            );
        }
    }

    private bool IsInterop(IMethodSymbol method)
    {
        if (method.MethodKind != MethodKind.Ordinary || method.IsGenericMethod) return false;

        foreach (AttributeData attribute in method.GetAttributes())
        {
            INamedTypeSymbol? type = attribute.AttributeClass;
            if (type is null || type.Locations.Any(static location => location.IsInSource)) continue;

            if (method.IsExtern && IsType(type, "System.Runtime.InteropServices.DllImportAttribute")) return true;
            if (method.IsPartialDefinition && (IsType(type, "System.Runtime.InteropServices.LibraryImportAttribute")
                                               || IsType(type, "System.Runtime.InteropServices.JavaScript.JSImportAttribute"))
            ) {
                return true;
            }
            if (IsType(type, "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute")
                || IsType(type, "System.Runtime.InteropServices.JavaScript.JSExportAttribute")
            ) {
                return true;
            }
        }
        return false;
    }

    private enum StaticRole
    {
        Algorithm,
        Extensions,
        Facade,
        Entry,
        Interop
    }
}
