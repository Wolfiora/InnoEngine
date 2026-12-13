using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Composition;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Cli;

internal sealed record ProductCleanPlan(
    string root,
    string[] directories
) {
    internal sealed class Planner
    {
        private readonly PathBoundary m_paths = new();

        private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
        private readonly ToolchainEnvironment m_toolchainEnvironment = new();

        internal async Task<ProductCleanPlan> CreateAsync(
            BuildCommandContext context,
            string project,
            CancellationToken cancellationToken
        ) {
            List<string> projects = [project];
            foreach (BuildPlatformContribution platform in context.distribution.platforms)
            {
                if (platform.descriptor.id == context.target && platform.editorProject is not null)
                {
                    projects.Add(Path.GetFullPath(platform.editorProject, context.root));
                }
            }
            List<string> directories = [];
            foreach (string selected in projects)
            {
                string result = await m_toolchainEnvironment.CaptureOutputAsync(
                    context.composition.dotnetHost,
                    [
                        "msbuild",
                        selected,
                        "-nologo",
                        "-getProperty:TargetDir,IntermediateOutputPath",
                        "-p:Configuration=" + context.configuration
                    ],
                    context.root,
                    m_dotNetSdkEnvironment.Create(context.composition.dotnetHost),
                    cancellationToken
                ).ConfigureAwait(false);
                using JsonDocument document = JsonDocument.Parse(result);
                JsonElement properties = document.RootElement.GetProperty("Properties");
                string owner = Path.GetDirectoryName(selected)!;
                directories.Add(Resolve(owner, "bin", properties.GetProperty("TargetDir").GetString()!));
                directories.Add(Resolve(owner, "obj", properties.GetProperty("IntermediateOutputPath").GetString()!));
            }
            return new ProductCleanPlan(context.root, directories.ToArray());
        }

        private string Resolve(
            string owner,
            string category,
            string output
        ) {
            ArgumentException.ThrowIfNullOrWhiteSpace(output);
            string root = Path.Combine(owner, category);
            string path = Path.GetFullPath(output, owner).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string relative = Path.GetRelativePath(root, path);
            if (Path.IsPathRooted(relative) || relative == "." || relative == ".."
                || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ) {
                throw new InvalidOperationException($"The selected product output is outside its '{category}' owner: '{path}'.");
            }
            return m_paths.RequireUnlinkedPath(root, path);
        }
    }
}
