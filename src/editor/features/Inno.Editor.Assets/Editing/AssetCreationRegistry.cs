using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Inno.Assets;
using Inno.Editor.Assets;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;

namespace Inno.Editor.Assets;

internal sealed class AssetCreationRegistry : TypeRegistry<AssetCreationRegistry.Snapshot>
{
    private readonly AssemblyClassifier m_classifier = new();

    internal AssetCreationRegistry(TypeCatalog types)
        : base(types) {}

    internal IReadOnlyList<Registration> templates => current.registrations;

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
        List<Registration> registrations = [];
        var byID = new Dictionary<string, Registration>(StringComparer.Ordinal);
        var byMenuPath = new Dictionary<string, Registration>(StringComparer.OrdinalIgnoreCase);
        foreach (Type type in types
            .GetSubTypesOf<AssetCreationTemplate>()
            .Select(typeRef => typeRef.Resolve(types))
            .Where(static type => !type.IsAbstract && type != typeof(DataAssetCreationTemplate))
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
        ) {
            AssetCreationMenuAttribute declaration = type.GetCustomAttribute<AssetCreationMenuAttribute>(false)
                ?? throw new InvalidOperationException(
                    $"Asset creation template '{type.FullName}' requires " + $"'{typeof(AssetCreationMenuAttribute).FullName}' source metadata."
                );
            AssetCreationTemplate template = CreateExtension<AssetCreationTemplate>(type);
            if (!typeof(AssetObject).IsAssignableFrom(template.assetType) || template.assetType.IsAbstract)
            {
                throw new InvalidOperationException(
                    $"Asset creation template '{type.FullName}' declares invalid asset type " + $"'{template.assetType.FullName}'."
                );
            }

            var registration = new Registration(type, template, declaration);
            if (!byID.TryAdd(declaration.id, registration))
            {
                throw new InvalidOperationException(
                    $"Asset creation template id '{declaration.id}' is registered by both " + $"'{byID[declaration.id].implementationType.FullName}' and '{type.FullName}'."
                );
            }

            if (!byMenuPath.TryAdd(declaration.menuPath, registration))
            {
                throw new InvalidOperationException(
                    $"Asset creation menu path '{declaration.menuPath}' is registered by both " + $"'{byMenuPath[declaration.menuPath].implementationType.FullName}' and '{type.FullName}'."
                );
            }

            registrations.Add(registration);
        }

        HashSet<Type> explicitTypes = registrations.Select(static registration => registration.template.assetType).ToHashSet();
        foreach (TypeRef reference in types.GetSubTypesOf<AssetObject>())
        {
            Type type = reference.Resolve(types);
            if (type.IsAbstract
                || type.ContainsGenericParameters
                || explicitTypes.Contains(type)
                || type.GetConstructor(Type.EmptyTypes) is null
                || !m_classifier.TryGetClassification(type.Assembly, out AssemblyDomain domain, out AssemblyScope scope)
                || domain is not (AssemblyDomain.InnoScripting or AssemblyDomain.InnoPlugin)
            ) {
                continue;
            }
            bool test = type.Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Any(static metadata => metadata.Key == "Inno.ScriptScope" && metadata.Value == "Tests");
            if (test)
            {
                continue;
            }
            string extension = scope == AssemblyScope.Editor ? ".editor.iasset" : ".iasset";
            var declaration = new AssetCreationMenuAttribute(
                $"inno.data.{reference.stableID:D}",
                $"Data/{type.FullName ?? type.Name}",
                extension,
                type.Name,
                groupOrder: 100
            );
            var registration = new Registration(type, new DataAssetCreationTemplate(type), declaration);
            byID.Add(declaration.id, registration);
            if (!byMenuPath.TryAdd(declaration.menuPath, registration))
            {
                throw new InvalidOperationException(
                    $"Asset creation menu path '{declaration.menuPath}' is registered by both "
                    + $"'{byMenuPath[declaration.menuPath].implementationType.FullName}' and '{type.FullName}'."
                );
            }
            registrations.Add(registration);
        }
        Registration[] ordered = registrations
            .OrderBy(static value => value.declaration.groupOrder)
            .ThenBy(static value => value.declaration.itemOrder)
            .ThenBy(static value => value.declaration.menuPath, StringComparer.Ordinal)
            .ToArray();
        return new Snapshot(ordered, byID);
    }

    /// <summary>
    /// Releases the generation lease retained by an immutable registry snapshot.
    /// </summary>
    /// <param name="snapshot">
    /// The immutable state snapshot consumed by this operation.
    /// </param>
    protected override void DisposeSnapshot(Snapshot snapshot)
        => DisposeExtensions(snapshot.registrations.Select(static value => value.template));

    internal bool TryGet(
        string id,
        out Registration? registration
    ) => current.byID.TryGetValue(id, out registration);

    internal sealed record Registration(
        Type implementationType,
        AssetCreationTemplate template,
        AssetCreationMenuAttribute declaration
    );

    internal sealed record Snapshot(
        Registration[] registrations,
        IReadOnlyDictionary<string, Registration> byID
    );
}
