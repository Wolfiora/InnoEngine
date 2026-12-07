using System;
using System.Collections.Generic;
using System.Reflection;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Editor.Core;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog
{
    internal EditorPanelContent? OpenPropertyDrawer(
        EditorObjectReference target,
        string property,
        string valueJson
    ) {
        Snapshot snapshot = extensions;
        Type? targetType = ResolveDrawerTarget(target)?.GetType();
        if (targetType is null
            || !snapshot.drawers.TryGetValue((targetType, property), out DrawerRegistration? registration)
            || snapshot.quarantinedDrawers.Contains(registration.drawer)
        ) {
            return null;
        }

        var content = new EditorPanelContent();
        snapshot.openDrawers.Add(content, (registration, target));
        try
        {
            registration.drawer.Build(content, target, valueJson);
            content.Complete();
            return content;
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            QuarantineDrawer(snapshot, registration, exception);
            return null;
        }
    }

    internal bool AdvancePropertyDrawer(EditorPanelContent content)
    {
        Snapshot snapshot = extensions;
        if (!snapshot.openDrawers.TryGetValue(content, out var state))
        {
            return false;
        }
        if (ResolveDrawerTarget(state.target) is null)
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
            QuarantineDrawer(snapshot, state.registration, exception);
            return false;
        }
    }

    internal void ClosePropertyDrawer(EditorPanelContent content)
    {
        _ = m_active?.openDrawers.Remove(content);
        content.Retire();
    }

    private IdentityObject? ResolveDrawerTarget(EditorObjectReference target)
        => m_interactions.TryResolveIdentity(target.runtimeIdentity, out IdentityObject? resolved)
           && resolved?.identity.persistentID == target.persistentID ? resolved : null;

    private void QuarantineDrawer(
        Snapshot snapshot,
        DrawerRegistration registration,
        Exception exception
    ) {
        snapshot.quarantinedDrawers.Add(registration.drawer);
        foreach ((EditorPanelContent content, var state) in snapshot.openDrawers)
        {
            if (ReferenceEquals(state.registration.drawer, registration.drawer))
            {
                snapshot.openDrawers.Remove(content);
                content.Retire();
            }
        }
        LogError("Inspector drawer '{0}' failed and was quarantined: {1}", registration.type.FullName ?? registration.type.Name, exception);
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
        var registrations = new Dictionary<(Type target, string property), DrawerRegistration>();
        foreach (TypeRef typeRef in types.GetTypesWithAttribute<EditorPropertyDrawerAttribute>())
        {
            Type type = typeRef.Resolve(types);
            if (!activator.CanCreate(type))
            {
                continue;
            }
            EditorPropertyDrawerAttribute declaration = type.GetCustomAttribute<EditorPropertyDrawerAttribute>(false)!;
            (Type target, string property) key = (declaration.targetType, declaration.property);
            if (registrations.ContainsKey(key))
            {
                throw new InvalidOperationException(
                    $"Two Inspector drawers declare '{declaration.targetType.FullName}.{declaration.property}'."
                );
            }
            registrations.Add(key, new DrawerRegistration(type, activator.CreateExtension<EditorPropertyDrawer>(type)));
        }
        return registrations;
    }

    internal sealed record DrawerRegistration(
        Type type,
        EditorPropertyDrawer drawer
    );
}
