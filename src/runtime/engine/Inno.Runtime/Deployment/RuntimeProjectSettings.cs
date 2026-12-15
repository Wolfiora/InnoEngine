using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Content;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Core.Settings;

namespace Inno.Runtime;

/// <summary>
/// Opens immutable project settings from a runtime content deployment.
/// </summary>
public static class RuntimeProjectSettings
{
    /// <summary>
    /// Gets the content key for the Play worker's frozen Plugin contributions.
    /// </summary>
    public const string PLUGIN_SETTINGS_KEY = "PlayPluginSettings";

    private const string PLUGIN_SETTINGS_FIELD = "plugins";

    /// <summary>
    /// Loads the deployed project document and composes its settings with the active contributors.
    /// </summary>
    /// <param name="content">
    /// The verified content store that contains the project document.
    /// </param>
    /// <param name="host">
    /// The runtime host that owns the active type and serialization generation.
    /// </param>
    /// <param name="defaultProjectID">
    /// The project namespace when the document does not override it.
    /// </param>
    /// <param name="context">
    /// The complete serialization context supplied by the runtime asset owner.
    /// </param>
    /// <param name="contributors">
    /// The dependency-ordered default settings contributions.
    /// </param>
    /// <returns>
    /// A caller-owned settings store.
    /// </returns>
    public static ProjectSettingsStore Open(
        IRuntimeContentStore content,
        EngineHost host,
        ProjectID defaultProjectID,
        SerializationContext context,
        IReadOnlyList<ProjectSettingsContributor> contributors
    ) {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(host);
        var settings = new ProjectSettingsStore(
            new ReadOnlyByteDocumentStore(SettingsFileNames.PROJECT, Read(content, SettingsFileNames.PROJECT)),
            host.types,
            host.serialization,
            defaultProjectID,
            context
        );
        try
        {
            settings.Rebuild(contributors);
            return settings;
        }
        catch
        {
            settings.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Writes the dependency-ordered Plugin contributions of a Play generation in the Player manifest format.
    /// </summary>
    /// <param name="writer">
    /// The writer that produces the <see cref="PLUGIN_SETTINGS_KEY"/> document.
    /// </param>
    /// <param name="plugins">
    /// The active Plugin contributions.
    /// </param>
    public static void WritePlayContributors(
        SerializationWriter writer,
        IReadOnlyList<GameRuntimePlugin> plugins
    ) {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(plugins);
        GameRuntimePlugin[] snapshot = plugins.ToArray();
        GameRuntimePlugin.ValidateContributions(snapshot);
        writer.Write(PLUGIN_SETTINGS_FIELD, snapshot);
    }

    /// <summary>
    /// Reads the default settings contributions packaged with a Play generation.
    /// </summary>
    /// <param name="content">
    /// The verified Play content store.
    /// </param>
    /// <param name="serialization">
    /// The active runtime serialization registry.
    /// </param>
    /// <returns>
    /// An independently owned dependency-ordered snapshot.
    /// </returns>
    public static IReadOnlyList<ProjectSettingsContributor> ReadPlayContributors(
        IRuntimeContentStore content,
        SerializationRegistry serialization
    ) {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(serialization);
        GameRuntimePlugin[] plugins = serialization.Decode(
            Read(content, PLUGIN_SETTINGS_KEY),
            static reader => reader.Read<GameRuntimePlugin[]>(PLUGIN_SETTINGS_FIELD)
        );
        return GameRuntimePlugin.CreateSettingContributors(plugins);
    }

    private static byte[] Read(
        IRuntimeContentStore content,
        string key
    ) {
        using ContentReadLease lease = content.Acquire(new ContentKey(key));
        using Stream stream = lease.OpenRead();
        var bytes = new byte[checked((int)lease.entry.length)];
        stream.ReadExactly(bytes);
        return bytes;
    }
}
