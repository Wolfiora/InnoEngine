using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Editor.Core;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog
{
    internal Type? ResolveDeclaredType(Guid typeID)
        => extensions.typeSnapshot.TryGetTarget(out TypeCacheSnapshot? types)
           && new TypeRef(typeID).TryResolve(types, out Type? type)
           ? type
           : null;

    internal EditorPanelContent? OpenPropertyDrawer(
        Type targetType,
        EditorInspectorTarget target,
        string property,
        string valueJson,
        Action<string> setValue,
        Func<bool> isCurrent
    ) {
        Snapshot snapshot = extensions;
        if (!snapshot.drawers.TryGetValue((targetType, property), out DrawerRegistration? registration))
        {
            return null;
        }
        return OpenInspectorContent(
            snapshot,
            registration.drawer,
            isCurrent,
            content => registration.drawer.Build(
                content,
                target,
                valueJson,
                value =>
                {
                    if (ReferenceEquals(m_active, snapshot) && snapshot.openDrawers.ContainsKey(content) && isCurrent())
                    {
                        setValue(value);
                    }
                }
            )
        );
    }

    internal bool HasInspector(
        Type targetType,
        Guid assetID
    ) {
        Snapshot snapshot = extensions;
        if (TryGetDataInspector(snapshot, assetID, out _, out _))
        {
            return true;
        }
        return TryFindInspector(snapshot, targetType, out InspectorRegistration? registration)
               && !snapshot.quarantinedInspectors.Contains(registration.inspector);
    }

    internal EditorPanelContent? OpenInspector(
        Type targetType,
        EditorInspectorTarget target,
        Func<bool> isCurrent
    ) {
        Snapshot snapshot = extensions;
        if (TryGetDataInspector(snapshot, target.assetID, out IEditorDataInspector? owner, out AuthoringInspector[]? fields))
        {
            Guid generation = snapshot.generation;
            return OpenInspectorContent(
                snapshot,
                fields,
                () => isCurrent() && snapshot.generation == generation,
                content => owner.Build(content, target, fields)
            );
        }
        if (!TryFindInspector(snapshot, targetType, out InspectorRegistration? registration))
        {
            return null;
        }
        return OpenInspectorContent(snapshot, registration.inspector, isCurrent, content =>
        {
            registration.inspector.Build(content, target, m_context);
            return true;
        });
    }

    internal bool AdvancePropertyDrawer(EditorPanelContent content)
    {
        Snapshot snapshot = extensions;
        if (!snapshot.openDrawers.TryGetValue(content, out var state))
        {
            return false;
        }
        if (!state.isCurrent())
        {
            ClosePropertyDrawer(content);
            return false;
        }
        try
        {
            content.Advance();
            return true;
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            QuarantineInspectorContent(snapshot, state.extension, exception);
            return false;
        }
    }

    internal void ClosePropertyDrawer(EditorPanelContent content)
    {
        _ = m_active?.openDrawers.Remove(content);
        content.Retire();
    }

    private bool TryGetDataInspector(
        Snapshot snapshot,
        Guid assetID,
        [NotNullWhen(true)] out IEditorDataInspector? owner,
        [NotNullWhen(true)] out AuthoringInspector[]? fields
    ) {
        owner = null;
        fields = null;
        if (assetID == Guid.Empty || m_dataInspectors.Count == 0)
        {
            return false;
        }
        owner = snapshot.localModules.Select(item => item.module).OfType<IEditorDataInspector>().SingleOrDefault();
        return owner is not null && m_dataInspectors.TryGetValue(owner.GetDataType(assetID), out fields);
    }

    private EditorPanelContent? OpenInspectorContent(
        Snapshot snapshot,
        object extension,
        Func<bool> isCurrent,
        Func<EditorPanelContent, bool> build
    ) {
        if (snapshot.quarantinedInspectors.Contains(extension) || !isCurrent())
        {
            return null;
        }
        var content = new EditorPanelContent();
        try
        {
            if (!build(content))
            {
                content.Retire();
                return null;
            }
            content.Complete();
            snapshot.openDrawers.Add(content, (extension, isCurrent));
            return content;
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            content.Retire();
            QuarantineInspectorContent(snapshot, extension, exception);
            return null;
        }
    }

    private void QuarantineInspectorContent(
        Snapshot snapshot,
        object extension,
        Exception exception
    ) {
        snapshot.quarantinedInspectors.Add(extension);
        foreach ((EditorPanelContent content, var state) in snapshot.openDrawers)
        {
            if (ReferenceEquals(state.extension, extension))
            {
                snapshot.openDrawers.Remove(content);
                content.Retire();
            }
        }
        LogError("Inspector extension '{0}' failed and was quarantined: {1}", extension.GetType().FullName!, exception);
    }

    private static void RetireDrawers(Snapshot? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }
        foreach (EditorPanelContent content in snapshot.openDrawers.Keys)
        {
            content.Retire();
        }
        snapshot.openDrawers.Clear();
    }

    private static Dictionary<(Type target, string property), DrawerRegistration> CreateDrawerRegistrations(
        TypeCacheSnapshot types,
        EditorExtensionActivator activator
    ) {
        var targets = new EditorTargetDeclarations();
        var providers = new Dictionary<(Type target, string property), Type>();
        IEnumerable<TypeRef> candidates = types.GetSubTypesOf<EditorPropertyDrawer>()
            .Union(types.GetTypesWithAttribute<EditorPropertyDrawerAttribute>());
        foreach (TypeRef typeRef in candidates)
        {
            Type type = typeRef.Resolve(types);
            if (!activator.CanCreate(type))
            {
                continue;
            }
            EditorPropertyDrawerAttribute[] declarations = [.. type.GetCustomAttributes<EditorPropertyDrawerAttribute>(false)];
            if (declarations.Length == 0)
            {
                throw new InvalidOperationException($"Editor '{type.FullName}' requires an EditorPropertyDrawerAttribute.");
            }
            foreach (EditorPropertyDrawerAttribute declaration in declarations)
            {
                targets.Declare<EditorPropertyDrawer>(type, declaration.targetType, declaration.property);
                providers.Add((declaration.targetType, declaration.property), type);
            }
        }
        return providers.ToDictionary(
            static pair => pair.Key,
            pair => new DrawerRegistration(pair.Value, activator.CreateExtension<EditorPropertyDrawer>(pair.Value))
        );
    }

    private static Dictionary<Type, InspectorRegistration> CreateInspectorRegistrations(
        TypeCacheSnapshot types,
        EditorExtensionActivator activator
    ) {
        var targets = new EditorTargetDeclarations();
        var providers = new Dictionary<Type, (Type type, bool includeDerived)>();
        IEnumerable<TypeRef> candidates = types.GetSubTypesOf<EditorInspector>()
            .Union(types.GetTypesWithAttribute<EditorInspectorAttribute>());
        foreach (TypeRef typeRef in candidates)
        {
            Type type = typeRef.Resolve(types);
            if (!activator.CanCreate(type))
            {
                continue;
            }
            EditorInspectorAttribute declaration = type.GetCustomAttribute<EditorInspectorAttribute>(false)
                ?? throw new InvalidOperationException($"Editor '{type.FullName}' requires an EditorInspectorAttribute.");
            targets.Declare<EditorInspector>(type, declaration.targetType);
            providers.Add(declaration.targetType, (type, declaration.includeDerived));
        }
        return providers.ToDictionary(
            static pair => pair.Key,
            pair => new InspectorRegistration(pair.Value.includeDerived, activator.CreateExtension<EditorInspector>(pair.Value.type))
        );
    }

    private static bool TryFindInspector(
        Snapshot snapshot,
        Type targetType,
        [NotNullWhen(true)] out InspectorRegistration? registration
    ) {
        for (Type? candidate = targetType; candidate is not null; candidate = candidate.BaseType)
        {
            if (snapshot.inspectors.TryGetValue(candidate, out registration)
                && (candidate == targetType || registration.includeDerived)
            ) {
                return true;
            }
        }
        registration = null;
        return false;
    }

    internal sealed record DrawerRegistration(
        Type type,
        EditorPropertyDrawer drawer
    );

    internal sealed record InspectorRegistration(
        bool includeDerived,
        EditorInspector inspector
    );
}
