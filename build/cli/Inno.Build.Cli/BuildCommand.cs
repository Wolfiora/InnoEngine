using System;
using System.Collections.Generic;
using System.IO;
using Inno.Assets;
using Inno.Build.Managed;
using Inno.Core.Settings;

namespace Inno.Build.Cli;

internal sealed class BuildCommand
{
    private readonly IReadOnlyDictionary<string, string> m_values;

    private BuildCommand(
        BuildCommandKind kind,
        IReadOnlyDictionary<string, string> values
    ) {
        this.kind = kind;
        m_values = values;
        if (kind == BuildCommandKind.Game)
        {
            _ = Require(values, "target");
        }
        this.projectDirectory = Require(values, "project");
        this.supportPackRoot = kind == BuildCommandKind.Game
                               ? Require(values, "support-packs")
                               : values.GetValueOrDefault("support-packs", Path.Combine(AppContext.BaseDirectory, "SupportPacks"));
    }

    internal BuildCommandKind kind { get; }

    internal string projectDirectory { get; }

    internal string supportPackRoot { get; }

    internal string? engineRoot => m_values.ContainsKey("engine-root") ? Require(m_values, "engine-root") : null;

    internal BuildTargetID toolsTarget => new(Require(m_values, "tools-target"));

    internal string? nativeDependencies => m_values.GetValueOrDefault("native-dependencies");

    internal string? dotnetHost => m_values.GetValueOrDefault("dotnet");

    internal BuildTargetID gameTarget => new(Require(m_values, "target"));

    internal string? profilePath => m_values.GetValueOrDefault("profile");

    internal AssetPath sampleSource => AssetPath.Parse(Require(m_values, "source"));

    internal string outputDirectory => Require(m_values, "output");

    internal bool generateIdeProjects => m_values.ContainsKey("ide");

    internal bool includePluginAssemblies => m_values.ContainsKey("include-plugin-assemblies");

    internal GameBuildRequest CreateGameRequest(BuildProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (m_values.TryGetValue("startup-scene", out string? scene))
        {
            profile.startupScene = AssetPath.Parse(scene).ToString();
        }
        if (m_values.TryGetValue("target", out string? target))
        {
            profile.target = new BuildTargetID(target);
        }
        if (m_values.TryGetValue("deployment", out string? deployment))
        {
            profile.managedDeployment = new ManagedDeploymentID(deployment);
        }
        return new GameBuildRequest
        {
            profile = profile,
            outputDirectory = Require(m_values, "output")
        };
    }

    internal PluginBuildRequest CreatePluginRequest(ProjectID projectID)
        => new()
    {
        pluginID = projectID.value,
        displayName = Require(m_values, "display-name"),
        outputPath = Require(m_values, "output"),
        dependencies = m_values.TryGetValue("dependencies", out string? dependencyList)
                       ? dependencyList.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                       : [],
        includeDependencies = m_values.ContainsKey("include-dependencies")
    };

    private string Require(
        IReadOnlyDictionary<string, string> values,
        string key
    ) => values.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
         ? value
         : throw new ArgumentException($"Required argument '--{key}' is missing.");

    internal sealed class Parser
    {
        internal BuildCommand Parse(IReadOnlyList<string> args)
        {
            if (args.Count == 0 || args[0] is "help" or "--help" or "-h")
            {
                throw new ArgumentException(Usage());
            }
            BuildCommandKind kind = args[0] switch
            {
                "game" => BuildCommandKind.Game,
                "plugin" => BuildCommandKind.Plugin,
                "import-sample" => BuildCommandKind.ImportSample,
                "scripts" => BuildCommandKind.Scripts,
                _ => throw new ArgumentException($"Unknown command '{args[0]}'.{Environment.NewLine}{Usage()}")
            };
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int index = 1; index < args.Count; index++)
            {
                string argument = args[index];
                if (!argument.StartsWith("--", StringComparison.Ordinal))
                {
                    throw new ArgumentException($"Unexpected argument '{argument}'.");
                }
                string key = argument[2..];
                if (key is "include-dependencies" or "ide" or "include-plugin-assemblies")
                {
                    values.Add(key, bool.TrueString);
                    continue;
                }
                if (++index >= args.Count || args[index].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new ArgumentException($"Argument '--{key}' requires a value.");
                }
                values.Add(key, args[index]);
            }
            string[] specific = kind switch
            {
                BuildCommandKind.Game => ["target", "profile", "deployment", "startup-scene"],
                BuildCommandKind.Plugin => ["display-name", "dependencies", "include-dependencies"],
                BuildCommandKind.ImportSample => ["source"],
                BuildCommandKind.Scripts => ["ide", "include-plugin-assemblies"],
                _ => []
            };
            string[] preparation = kind is BuildCommandKind.Game or BuildCommandKind.Plugin
                                   ? ["tools-target", "support-packs", "native-dependencies"]
                                   : [];
            var allowed = new HashSet<string>(
                ["engine-root", "dotnet", "project", "output", ..preparation, ..specific],
                StringComparer.Ordinal
            );
            foreach (string key in values.Keys)
            {
                if (!allowed.Contains(key))
                {
                    throw new ArgumentException($"Unknown argument '--{key}' for '{args[0]}'.");
                }
            }
            return new BuildCommand(kind, values);
        }

        private string Usage()
            => "Usage:\n"
            + "  Project commands accept [--engine-root <checkout>] for an executable outside the source checkout.\n"
            + "  InnoEngine.Build game --tools-target <native-target> --project <dir> --support-packs <dir> --output <dir> [--profile <BuildProfile.inno>] --target <target> [--deployment <provider-id>] [--startup-scene <scene>]\n"
            + "  InnoEngine.Build plugin --tools-target <native-target> --project <dir> --output <package.iplugin> --display-name <name> [--dependencies <id,id>] [--include-dependencies]\n"
            + "  InnoEngine.Build import-sample --project <dir> --source <plugin-id::~Sample> [--dotnet <SDK>]\n"
            + "  InnoEngine.Build scripts --project <dir> --output <dir> [--dotnet <SDK>] [--ide] [--include-plugin-assemblies]";
    }
}

internal enum BuildCommandKind
{
    Game,
    Plugin,
    ImportSample,
    Scripts
}
