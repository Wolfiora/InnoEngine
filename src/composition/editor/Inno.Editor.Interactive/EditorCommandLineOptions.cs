using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using Inno.Rendering;

namespace Inno.Editor.Interactive;

/// <summary>
/// Parses the shared Editor project and verification workflow before platform composition starts.
/// </summary>
public sealed class EditorCommandLineOptions
{
    private EditorCommandLineOptions(string projectDirectory)
    {
        this.projectDirectory = projectDirectory;
    }

    /// <summary>
    /// Gets the caller-selected authoring project.
    /// </summary>
    public string projectDirectory { get; }

    /// <summary>
    /// Gets the optional bounded verification frame count.
    /// </summary>
    public int? smokeFrameLimit { get; private init; }

    /// <summary>
    /// Gets whether the platform window is shown; hidden execution retains the same Editor lifecycle.
    /// </summary>
    public bool windowVisible { get; private init; } = true;

    /// <summary>
    /// Gets an explicit renderer preference, or null for backend policy.
    /// </summary>
    public GraphicsApi? graphicsApi { get; private init; }

    /// <summary>
    /// Gets the absolute consume-only native dependency selection, or null for local source preparation.
    /// </summary>
    public string? nativeDependencies { get; private init; }

    /// <summary>
    /// Parses the common Editor command line without selecting a platform.
    /// </summary>
    /// <param name="arguments">
    /// The project path followed by optional name/value pairs.
    /// </param>
    /// <returns>
    /// The immutable project startup configuration.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The project or an option is missing, repeated or invalid.
    /// </exception>
    public static EditorCommandLineOptions Parse(string[] arguments)
    {
        if (!TryGetRunOptions(
            arguments,
            out string? project,
            out int? smoke,
            out GraphicsApi? graphics,
            out bool visible,
            out string? dependencies
        )) {
            throw new ArgumentException(
                "Usage: Editor <project-directory> [--graphics-api <renderer-id>] [--window-visible <true|false>] [--smoke-frames <positive-count>] [--native-dependencies <absolute-selection>].",
                nameof(arguments)
            );
        }
        return new EditorCommandLineOptions(project)
        {
            smokeFrameLimit = smoke,
            graphicsApi = graphics,
            windowVisible = visible,
            nativeDependencies = dependencies
        };
    }

    private static bool TryGetRunOptions(
        string[] args,
        [NotNullWhen(true)] out string? projectDirectory,
        out int? smokeFrameLimit,
        out GraphicsApi? graphicsApi,
        out bool windowVisible,
        out string? nativeDependencies
    ) {
        ArgumentNullException.ThrowIfNull(args);
        smokeFrameLimit = null;
        graphicsApi = null;
        windowVisible = true;
        nativeDependencies = null;
        bool hasVisibility = false;
        projectDirectory = args.Length > 0 ? args[0] : null;
        if (string.IsNullOrWhiteSpace(projectDirectory) || projectDirectory.StartsWith('-'))
        {
            return false;
        }
        for (int index = 1; index < args.Length; index += 2)
        {
            if (index + 1 >= args.Length)
            {
                return false;
            }
            if (string.Equals(args[index], "--smoke-frames", StringComparison.Ordinal))
            {
                if (smokeFrameLimit is not null
                    || !int.TryParse(args[index + 1], out int parsedFrameLimit)
                    || parsedFrameLimit <= 0
                ) {
                    return false;
                }
                smokeFrameLimit = parsedFrameLimit;
                continue;
            }
            if (string.Equals(args[index], "--graphics-api", StringComparison.Ordinal))
            {
                if (graphicsApi is not null || !TryParseGraphicsApi(args[index + 1], out GraphicsApi parsedApi))
                {
                    return false;
                }
                graphicsApi = parsedApi;
                continue;
            }
            if (string.Equals(args[index], "--window-visible", StringComparison.Ordinal))
            {
                if (hasVisibility || !bool.TryParse(args[index + 1], out windowVisible))
                {
                    return false;
                }
                hasVisibility = true;
                continue;
            }
            if (string.Equals(args[index], "--native-dependencies", StringComparison.Ordinal))
            {
                if (nativeDependencies is not null || !Path.IsPathFullyQualified(args[index + 1]))
                {
                    return false;
                }
                nativeDependencies = Path.GetFullPath(args[index + 1]);
                continue;
            }
            return false;
        }
        return true;
    }

    private static bool TryParseGraphicsApi(
        string value,
        out GraphicsApi api
    ) {
        if (string.Equals(value, "noop", StringComparison.OrdinalIgnoreCase))
        {
            api = default;
            return false;
        }
        api = value.ToLowerInvariant() switch
        {
            "d3d11" => GraphicsApi.direct3D11,
            "d3d12" => GraphicsApi.direct3D12,
            "metal" => GraphicsApi.metal,
            "vulkan" => GraphicsApi.vulkan,
            "opengl" => GraphicsApi.openGL,
            _ => GraphicsApi.TryParse(value, out GraphicsApi parsed) ? parsed : default
        };
        return api.isValid && api != GraphicsApi.noop;
    }
}
