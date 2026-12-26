using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Tasks;

// Keep edits to ordinary source contents independent of restore and Native selection.
// Membership, project declarations, SDK inputs and generated sources remain structural.
internal sealed class DevelopmentBuildInputs
{
    private readonly PathBoundary m_paths = new();
    private readonly DevelopmentFileSet m_structure;
    private readonly DevelopmentFileSet m_native;
    private readonly DevelopmentFileSet m_source;
    private readonly string m_root;

    internal DevelopmentBuildInputs(
        FileRevisionReader revisions,
        string root
    ) {
        m_root = root;
        m_structure = new DevelopmentFileSet(revisions, root);
        m_native = new DevelopmentFileSet(revisions, root);
        m_source = new DevelopmentFileSet(revisions, root);
    }

    internal void AddProject(
        string sdk,
        string assets,
        string target,
        string assembly,
        string product
    ) {
        m_structure.Declare(assembly);
        m_structure.Declare(target);
        m_structure.Declare(product);
        foreach (string directory in new[] { "src", "entry", "backends", "platforms", "assets", "build" })
        {
            m_structure.Include(
                Path.Combine(m_root, directory),
                directory is "src" or "backends" ? m_source : m_structure,
                excludeBuildOutputs: true
            );
        }
        for (DirectoryInfo? directory = new(m_root); directory is not null; directory = directory.Parent)
        {
            foreach (FileInfo file in directory.EnumerateFiles())
            {
                if (file.Extension is ".props" or ".targets" or ".rsp" or ".sln" or ".slnx"
                    || file.Name is ".editorconfig" or ".globalconfig" or "global.json"
                    || file.Name.Equals("NuGet.Config", StringComparison.OrdinalIgnoreCase)
                ) {
                    m_structure.Add(file.FullName);
                }
            }
        }
        m_structure.Include(sdk);
        string packs = Path.GetFullPath("../../packs", sdk);
        foreach (string pack in Directory.EnumerateDirectories(packs))
        {
            string name = Path.GetFileName(pack);
            if (name.EndsWith(".Ref", StringComparison.Ordinal) || name.StartsWith("Microsoft.NETCore.App.Host.", StringComparison.Ordinal))
            {
                m_structure.Include(pack);
            }
        }
        AddRestore(assets, target);
    }

    internal void AddNative(
        NativeBuildContext context,
        ProductNativeBuildPlan plan,
        CancellationToken cancellationToken
    ) {
        NativeToolchainSelection tools = context.RequireToolchain();
        IReadOnlyList<NativeBuildRecipe> recipes = plan.CreateRecipes(context);
        foreach (string declaration in tools.declarations.Concat(recipes.SelectMany(static recipe => recipe.declarations)))
        {
            m_native.Declare(declaration);
        }
        var physicalPaths = new PhysicalPathResolver();
        foreach (string path in ProductNativePreparation.EnumerateInputs(context, recipes, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string physical = physicalPaths.Resolve(path);
            if (physical != path)
            {
                m_native.Declare(path);
                m_native.Declare(physical);
            }
            m_native.Add(physical);
        }
    }

    internal DevelopmentBuildIdentity Capture(
        ManagedBuildProperties dependencies,
        string[] request,
        IEnumerable<KeyValuePair<string, string>> globals,
        CancellationToken cancellationToken
    ) {
        m_structure.ReadProperties(dependencies, cancellationToken);
        return new DevelopmentBuildIdentity(
            m_structure.Capture(cancellationToken),
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request))),
            dependencies.Capture(globals),
            dependencies.CaptureEnvironment(),
            m_native.Capture(cancellationToken),
            m_source.Capture(cancellationToken)
        );
    }

    private void AddRestore(
        string assets,
        string target
    ) {
        string entry = Path.GetDirectoryName(Path.GetDirectoryName(assets))!;
        m_structure.Add(assets);
        AddProjectRestore(entry, target);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(assets));
        JsonElement root = document.RootElement;
        JsonElement restore = root.GetProperty("project").GetProperty("restore");
        foreach (JsonElement config in restore.GetProperty("configFilePaths").EnumerateArray())
        {
            m_structure.Add(config.GetString()!);
        }
        string[] folders = root.GetProperty("packageFolders").EnumerateObject().Select(static item => item.Name).ToArray();
        foreach (JsonProperty library in root.GetProperty("libraries").EnumerateObject())
        {
            if (library.Value.GetProperty("type").GetString() == "project")
            {
                string project = Path.GetFullPath(library.Value.GetProperty("msbuildProject").GetString()!, entry);
                m_paths.RequireUnlinkedPath(m_root, project);
                AddProjectRestore(Path.GetDirectoryName(project)!, target);
                continue;
            }
            if (library.Value.GetProperty("type").GetString() != "package")
            {
                throw new InvalidDataException("Unsupported restore input " + library.Name);
            }
            string relative = library.Value.GetProperty("path").GetString()!;
            string? directory = folders.Select(folder => m_paths.Resolve(folder, relative)).FirstOrDefault(Directory.Exists);
            if (directory is null)
            {
                throw new DirectoryNotFoundException("Missing restored package " + library.Name);
            }
            m_structure.Include(directory);
        }
    }

    private void AddProjectRestore(
        string project,
        string target
    ) {
        string intermediate = Path.Combine(project, "obj");
        bool restored = false;
        // Analyzer references use the neutral SDK instance. Product references use the
        // target pivot, and the development entry uses both. Capture their actual imports.
        foreach (string path in new[] { intermediate, Path.Combine(intermediate, target) })
        {
            string assets = Path.Combine(path, "project.assets.json");
            if (!File.Exists(assets))
            {
                continue;
            }
            restored = true;
            m_structure.Add(assets);
            foreach (string import in Directory.EnumerateFiles(path, "*.nuget.g.*"))
            {
                m_structure.Add(import);
            }
        }
        if (!restored)
        {
            throw new IOException("Missing SDK restore evidence for " + project);
        }
    }
}
