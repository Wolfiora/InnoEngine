using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Plugins;
using Inno.Runtime;
using Inno.Testing.Scripting;

namespace Inno.Build.Cli.Integration.Tests;

public sealed class ScriptCommandTests : IDisposable
{
    private readonly BuildApplication m_buildApplication = new();
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoScriptCommand", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ScriptExportAndIdeProjectionRequireNoNativeSourceOrToolsTarget()
    {
        Directory.CreateDirectory(Path.Combine(m_root, "Project", "Assets"));
        File.WriteAllText(Path.Combine(m_root, "InnoEngine.sln"), "Microsoft Visual Studio Solution File, Format Version 12.00");
        File.WriteAllText(
            Path.Combine(m_root, "Project", "Assets", "Probe.cs"),
            "using InnoEngine.Scene; public sealed class Probe : GameBehavior { }"
        );
        string unrelatedCatalog = Path.Combine(m_root, "artifacts", "cache-owners");
        Directory.CreateDirectory(unrelatedCatalog);
        File.WriteAllText(Path.Combine(unrelatedCatalog, "unrelated.json"), "unavailable product-cache metadata");
        string host = Path.GetFullPath(
            Path.Combine(
                RuntimeEnvironment.GetRuntimeDirectory(),
                "..",
                "..",
                "..",
                OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
            )
        );
        TextWriter previousError = Console.Error;
        using var errors = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            Console.SetError(errors);
            int result = await m_buildApplication.RunAsync([
                "scripts",
                "--engine-root",
                m_root,
                "--project",
                Path.Combine(m_root, "Project"),
                "--output",
                Path.Combine(m_root, "Scripts"),
                "--dotnet",
                host,
                "--ide"
            ], CancellationToken.None);
            Assert.True(result == 0, errors.ToString());
            Assert.DoesNotContain("automatic cache maintenance", errors.ToString(), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(m_root, "Scripts", "Inno.GameScripts.dll")));
            Assert.True(File.Exists(Path.Combine(m_root, "Project", "Inno.GameScripts.csproj")));
            Assert.NotEmpty(
                Directory.GetFiles(
                    Path.Combine(m_root, "Project", "Library"),
                    "Inno.ScriptApi.Runtime.dll",
                    SearchOption.AllDirectories
                )
            );
            Assert.False(Directory.Exists(Path.Combine(m_root, "artifacts", "native")));
            Assert.False(Directory.Exists(Path.Combine(m_root, "extern")));
        }
        finally
        {
            Console.SetError(previousError);
        }
    }

    [Fact]
    public async Task ScriptExportIncludesInstalledPluginAssembliesOnlyWhenRequested()
    {
        string project = Path.Combine(m_root, "Project");
        string output = Path.Combine(m_root, "Scripts");
        Directory.CreateDirectory(Path.Combine(project, "Assets"));
        Directory.CreateDirectory(Path.Combine(project, "Plugins"));
        File.WriteAllText(Path.Combine(m_root, "InnoEngine.sln"), "Microsoft Visual Studio Solution File, Format Version 12.00");
        File.WriteAllText(
            Path.Combine(project, "Assets", "Probe.cs"),
            "public sealed class Probe { public int Read() => ExportedPlugin.Value; }"
        );
        WritePlugin(Path.Combine(project, "Plugins", "export.iplugin"));
        string[] arguments = ["scripts", "--engine-root", m_root, "--project", project, "--output", output];
        string projectAssembly = Path.Combine(output, "Inno.GameScripts.dll");
        string pluginAssembly = Path.Combine(output, "Inno.Plugin.TestExport.dll");

        int defaultResult = await m_buildApplication.RunAsync(arguments, CancellationToken.None);

        Assert.Equal(0, defaultResult);
        Assert.True(File.Exists(projectAssembly));
        Assert.False(File.Exists(pluginAssembly));

        int result = await m_buildApplication.RunAsync([.. arguments, "--include-plugin-assemblies"], CancellationToken.None);

        Assert.Equal(0, result);
        Assert.True(File.Exists(projectAssembly));
        Assert.True(File.Exists(pluginAssembly));
    }

    [Fact]
    public async Task PrecancelledScriptExportCreatesNoWorkspace()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Equal(
            2,
            await m_buildApplication.RunAsync([
                "scripts",
                "--engine-root",
                m_root,
                "--project",
                Path.Combine(m_root, "Project"),
                "--output",
                Path.Combine(m_root, "Scripts")
            ], cancellation.Token)
        );
        Assert.False(Directory.Exists(m_root));
    }

    public void Dispose()
    {
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    private static void WritePlugin(string path)
    {
        using EngineHost host = new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(PluginManifest).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (Stream manifest = archive.CreateEntry("Plugin.inno").Open())
        {
            var plugin = new PluginManifest
            {
                pluginId = "test.export",
                displayName = "Export test"
            };
            manifest.Write(host.serialization.Serialize(plugin));
        }
        using (Stream source = archive.CreateEntry("Assets/ExportedPlugin.cs").Open())
        {
            source.Write(Encoding.UTF8.GetBytes("public static class ExportedPlugin { public static int Value => 1; }"));
        }
        var asset = new ScriptingAssetSourceMeta
        {
            persistentId = Guid.NewGuid(),
            sourceKind = (int)AssetSourceKind.File,
            importerId = "inno.editor.csharp-script"
        };
        using Stream metadata = archive.CreateEntry("Assets/ExportedPlugin.cs.imeta").Open();
        metadata.Write(host.serialization.Serialize(asset));
    }
}
