using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Inno.UI;

/// <summary>
/// Contains incremental resource changes and ordered draw commands for one UI context.
/// </summary>
public sealed class UIRenderFrame
{
    private readonly IReadOnlyList<UIMeshUpdate> m_meshUpdates;
    private readonly IReadOnlyList<UIMeshHandle> m_releasedMeshes;
    private readonly IReadOnlyList<UITextureUpdate> m_textureUpdates;
    private readonly IReadOnlyList<UITextureHandle> m_releasedTextures;
    private readonly IReadOnlyList<UIDrawCommand> m_commands;

    internal UIRenderFrame(
        UIMeshUpdate[] meshUpdates,
        UIMeshHandle[] releasedMeshes,
        UITextureUpdate[] textureUpdates,
        UITextureHandle[] releasedTextures,
        UIDrawCommand[] commands
    ) {
        m_meshUpdates = new ReadOnlyCollection<UIMeshUpdate>(meshUpdates);
        m_releasedMeshes = new ReadOnlyCollection<UIMeshHandle>(releasedMeshes);
        m_textureUpdates = new ReadOnlyCollection<UITextureUpdate>(textureUpdates);
        m_releasedTextures = new ReadOnlyCollection<UITextureHandle>(releasedTextures);
        m_commands = new ReadOnlyCollection<UIDrawCommand>(commands);
    }

    /// <summary>
    /// Gets an empty resource-delta frame.
    /// </summary>
    public static UIRenderFrame empty { get; } = new([], [], [], [], []);

    /// <summary>
    /// Gets created or replaced mesh generations.
    /// </summary>
    public IReadOnlyList<UIMeshUpdate> meshUpdates => m_meshUpdates;

    /// <summary>
    /// Gets mesh generations that must be retired.
    /// </summary>
    public IReadOnlyList<UIMeshHandle> releasedMeshes => m_releasedMeshes;

    /// <summary>
    /// Gets created or replaced texture generations.
    /// </summary>
    public IReadOnlyList<UITextureUpdate> textureUpdates => m_textureUpdates;

    /// <summary>
    /// Gets texture generations that must be retired.
    /// </summary>
    public IReadOnlyList<UITextureHandle> releasedTextures => m_releasedTextures;

    /// <summary>
    /// Gets ordered draws referencing published resources.
    /// </summary>
    public IReadOnlyList<UIDrawCommand> commands => m_commands;

    /// <summary>
    /// Applies changed resources before retiring handles from the same frame.
    /// </summary>
    /// <typeparam name="TMesh">
    /// Representation of a mesh in the consuming renderer.
    /// </typeparam>
    /// <typeparam name="TImage">
    /// Representation of an image in the consuming renderer.
    /// </typeparam>
    /// <param name="meshes">
    /// Retained mesh data for one surface.
    /// </param>
    /// <param name="textures">
    /// Retained image data for the same surface.
    /// </param>
    /// <param name="prepareMesh">
    /// Converts each changed mesh to its retained representation.
    /// </param>
    /// <param name="prepareImage">
    /// Converts each changed texture to its retained representation.
    /// </param>
    public void ApplyTo<TMesh, TImage>(
        IDictionary<UIMeshHandle, TMesh> meshes,
        IDictionary<UITextureHandle, TImage> textures,
        Func<UIMeshUpdate, TMesh> prepareMesh,
        Func<UITextureUpdate, TImage> prepareImage
    ) {
        ArgumentNullException.ThrowIfNull(meshes);
        ArgumentNullException.ThrowIfNull(textures);
        ArgumentNullException.ThrowIfNull(prepareMesh);
        ArgumentNullException.ThrowIfNull(prepareImage);
        foreach (UIMeshUpdate update in meshUpdates)
        {
            meshes[update.mesh] = prepareMesh(update);
        }
        foreach (UITextureUpdate update in textureUpdates)
        {
            textures[update.texture] = prepareImage(update);
        }
        foreach (UIMeshHandle mesh in releasedMeshes)
        {
            meshes.Remove(mesh);
        }
        foreach (UITextureHandle texture in releasedTextures)
        {
            textures.Remove(texture);
        }
    }

    /// <summary>
    /// Creates a command-free frame that deterministically retires plugin-owned resources.
    /// </summary>
    /// <param name="meshes">
    /// Assigned mesh handles to retire.
    /// </param>
    /// <param name="textures">
    /// Assigned texture handles to retire.
    /// </param>
    /// <returns>
    /// An immutable retirement frame.
    /// </returns>
    public static UIRenderFrame CreateRetirement(
        UIMeshHandle[] meshes,
        UITextureHandle[] textures
    ) {
        ArgumentNullException.ThrowIfNull(meshes);
        ArgumentNullException.ThrowIfNull(textures);
        if (Array.Exists(meshes, static value => !value.isValid))
        {
            throw new ArgumentException("Retirement meshes must be assigned.", nameof(meshes));
        }
        if (Array.Exists(textures, static value => !value.isValid))
        {
            throw new ArgumentException("Retirement textures must be assigned.", nameof(textures));
        }
        return new([], (UIMeshHandle[])meshes.Clone(), [], (UITextureHandle[])textures.Clone(), []);
    }
}
