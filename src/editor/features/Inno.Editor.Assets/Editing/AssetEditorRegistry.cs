using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Core;
using Inno.Extensibility.Types;

namespace Inno.Editor.Assets;

internal sealed class AssetEditorRegistry : TypeRegistry<AssetEditorRegistry.Snapshot>
{
    private readonly EditorTypeSpecificity m_editorTypeSpecificity = new();
    private readonly AssetEditor m_defaultEditor = new DefaultAssetEditor();

    internal AssetEditorRegistry(TypeCatalog types)
        : base(types) {}

    /// <summary>
    /// Builds a validated result from the current immutable input snapshot.
    /// </summary>
    /// <param name="types">
    /// The active type catalog generation used for extension resolution.
    /// </param>
    /// <returns>
    /// The validated snapshot that represents the completed operation.
    /// </returns>
    protected override Snapshot Build(TypeCacheSnapshot types)
    {
        var targets = new EditorTargetDeclarations();
        List<(Type provider, AssetEditorAttribute[] declarations)> providers = [];
        foreach (Type type in types.GetSubTypesOf<AssetEditor>()
            .Union(types.GetTypesWithAttribute<AssetEditorAttribute>())
            .Select(typeRef => typeRef.Resolve(types))
            .Where(static type => type != typeof(DefaultAssetEditor))
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
        ) {
            AssetEditorAttribute[] declarations = type.GetCustomAttributes<AssetEditorAttribute>(false).ToArray();
            if (declarations.Length == 0)
            {
                throw new InvalidOperationException($"Editor '{type.FullName}' requires an AssetEditorAttribute.");
            }
            foreach (AssetEditorAttribute declaration in declarations)
            {
                Type target = declaration.assetType;
                if (!typeof(AssetObject).IsAssignableFrom(target) || target.ContainsGenericParameters)
                {
                    throw new InvalidOperationException($"Asset editor '{type.FullName}' declares invalid asset '{target.FullName}'.");
                }
                targets.Declare<AssetEditor>(type, target, priority: declaration.priority);
            }
            providers.Add((type, declarations));
        }

        List<Registration> registrations = [];
        foreach ((Type provider, AssetEditorAttribute[] declarations) in providers)
        {
            AssetEditor editor = CreateExtension<AssetEditor>(provider);
            foreach (AssetEditorAttribute declaration in declarations)
            {
                registrations.Add(new Registration(declaration.assetType, declaration.useForChildren, declaration.priority, editor));
            }
        }
        return new Snapshot(registrations.ToArray());
    }

    /// <summary>
    /// Releases the generation lease retained by an immutable registry snapshot.
    /// </summary>
    /// <param name="snapshot">
    /// The immutable state snapshot consumed by this operation.
    /// </param>
    protected override void DisposeSnapshot(Snapshot snapshot)
        => DisposeExtensions(snapshot.registrations.Select(static registration => registration.editor));

    internal AssetEditor Resolve(Type? assetType)
    {
        if (assetType is null)
        {
            return m_defaultEditor;
        }
        Registration? best = null;
        int bestDistance = int.MaxValue;
        foreach (Registration registration in current.registrations)
        {
            if (!m_editorTypeSpecificity.TryGet(assetType, registration.assetType, out int distance))
            {
                continue;
            }
            if (distance > 0 && !registration.useForChildren)
            {
                continue;
            }
            if (best is null || distance < bestDistance || distance == bestDistance && registration.priority > best.priority)
            {
                best = registration;
                bestDistance = distance;
            }
        }

        return best?.editor ?? m_defaultEditor;
    }

    internal sealed record Snapshot(Registration[] registrations);

    internal sealed record Registration(
        Type assetType,
        bool useForChildren,
        int priority,
        AssetEditor editor
    );

    private sealed class DefaultAssetEditor : AssetEditor;
}
