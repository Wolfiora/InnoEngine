using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Core.Serialization;
using Inno.Core.Settings;

namespace Inno.Runtime;

/// <summary>
/// Stores the immutable startup contract consumed by a deployed game Player.
/// </summary>
public sealed class GameRuntimeManifest : ISerializable
{
    /// <summary>
    /// Gets or sets the stable lowercase application identifier.
    /// </summary>
    [SerializableProperty]
    public string applicationId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the player-facing product name.
    /// </summary>
    [SerializableProperty]
    public string productName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the writable data folder below local application data; empty uses the application ID.
    /// </summary>
    [SerializableProperty]
    public string persistentDataPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the mount-qualified startup scene path.
    /// </summary>
    [SerializableProperty]
    public string startupScene { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the initial logical window width.
    /// </summary>
    [SerializableProperty]
    public int windowWidth { get; set; } = 1280;

    /// <summary>
    /// Gets or sets the initial logical window height.
    /// </summary>
    [SerializableProperty]
    public int windowHeight { get; set; } = 720;

    /// <summary>
    /// Gets or sets dependency-ordered runtime Plugin setting contributions.
    /// </summary>
    [SerializableProperty]
    public GameRuntimePlugin[] plugins { get; set; } = [];

    /// <summary>
    /// Gets or sets the dependency-ordered managed modules in the frozen Player generation.
    /// </summary>
    [SerializableProperty]
    public GameRuntimeModule[] modules { get; set; } = [];

    /// <summary>
    /// Freezes validated manifest declarations without retaining their mutable arrays or entries.
    /// </summary>
    /// <returns>
    /// An immutable logical deployment; invalid declarations fail before activation.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// A declaration or its ownership and dependencies are invalid.
    /// </exception>
    public GameCodeDeployment CreateDeployment()
    {
        ArgumentNullException.ThrowIfNull(modules);
        return new GameCodeDeployment(
            modules.Select(static module =>
            {
                if (module is null)
                {
                    throw new InvalidDataException("A code deployment contains a null module declaration.");
                }
                module.Validate();
                return new GameCodeModule(
                    module.name,
                    module.domain,
                    module.assemblies.Select(static assembly => new GameCodeAssembly(
                        assembly.name,
                        assembly.contentFingerprint
                    )).ToArray(),
                    module.dependencies
                );
            }).ToArray()
        );
    }

    /// <summary>
    /// Validates startup identity, dimensions, scene, and Plugin ordering.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// Thrown when manifest data cannot be executed safely.
    /// </exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(applicationId)
            || applicationId.Any(static character =>
                !(character is >= 'a' and <= 'z'
                  || character is >= '0' and <= '9'
                  || character is '.' or '_' or '-'))
        ) {
            throw new InvalidDataException("A game application ID must use lowercase portable identifier characters.");
        }
        if (string.IsNullOrWhiteSpace(productName))
        {
            throw new InvalidDataException("A game product name is required.");
        }
        if (persistentDataPath is null)
        {
            throw new InvalidDataException("Game persistent data path cannot be null.");
        }
        var envelope = new RuntimeManifestEnvelope();
        envelope.ValidatePersistentDataPath(persistentDataPath.Length == 0 ? applicationId : persistentDataPath);
        if (string.IsNullOrWhiteSpace(startupScene))
        {
            throw new InvalidDataException("A game startup scene is required.");
        }
        if (windowWidth <= 0 || windowHeight <= 0)
        {
            throw new InvalidDataException("Game window dimensions must be positive.");
        }
        if (plugins is null || modules is null)
        {
            throw new InvalidDataException("Game Plugin contributions and runtime modules cannot be null.");
        }

        var accepted = new HashSet<string>(StringComparer.Ordinal);
        foreach (GameRuntimePlugin plugin in plugins)
        {
            plugin.Validate();
            if (!accepted.Add(plugin.id))
            {
                throw new InvalidDataException($"Game Plugin '{plugin.id}' is declared more than once.");
            }
            string? missing = plugin.dependencies.FirstOrDefault(dependency => !accepted.Contains(dependency));
            if (missing is not null)
            {
                throw new InvalidDataException($"Game Plugin '{plugin.id}' appears before dependency '{missing}'.");
            }
        }

        if (modules.Length == 0)
        {
            throw new InvalidDataException("A game runtime manifest requires a managed module generation.");
        }
        accepted.Clear();
        foreach (GameRuntimeModule module in modules)
        {
            if (module is null)
            {
                throw new InvalidDataException("A game runtime manifest contains a null module.");
            }
            module.Validate();
            if (!accepted.Add(module.name))
            {
                throw new InvalidDataException($"Runtime module '{module.name}' is declared more than once.");
            }
            string? missing = module.dependencies.FirstOrDefault(dependency => !accepted.Contains(dependency));
            if (missing is not null)
            {
                throw new InvalidDataException(
                    $"Runtime module '{module.name}' appears before dependency '{missing}'."
                );
            }
        }
        _ = CreateDeployment();
    }

    /// <summary>
    /// Creates current-generation setting contributors from neutral manifest data.
    /// </summary>
    /// <returns>
    /// Dependency-ordered contributors ready for <see cref="ProjectSettingsStore"/>.
    /// </returns>
    public IReadOnlyList<ProjectSettingsContributor> CreateSettingContributors()
    {
        Validate();
        return plugins.Select(static plugin => new ProjectSettingsContributor(
            plugin.id,
            plugin.dependencies,
            plugin.overrides,
            plugin.settings
        )).ToArray();
    }
}
