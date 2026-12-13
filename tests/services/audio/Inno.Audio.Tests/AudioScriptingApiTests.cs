using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio.Runtime;
using Inno.Build;
using Inno.Core.IO;
using Inno.Core.Identity;
using Inno.Core.Settings;
using Inno.Plugins;
using Inno.Plugins.Authoring;
using Inno.Runtime;
using Inno.Scripting.Compiler;

namespace Inno.Audio.Tests;

public sealed class AudioScriptingApiTests
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();

    [Fact]
    public async Task FacadeMixerProviderAndSceneComponentsCompileThroughLogicalNamespace()
    {
        string projectRoot = Path.Combine(Path.GetTempPath(), "InnoAudioScriptingTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(projectRoot, "Assets"));
        Directory.CreateDirectory(Path.Combine(projectRoot, "Plugins"));
        Directory.CreateDirectory(Path.Combine(projectRoot, "Library"));
        try
        {
            _ = typeof(Audio);
            _ = typeof(AudioProjectSettings);
            var identities = new IdentityAllocator();
            using IDisposable identityScope = identities.EnterScope();
            using EngineHost host = new EngineHostBuilder()
                .UseMetadataSources(
                    new DotNetAssemblyCatalogSource(typeof(AudioScriptingApiTests).Assembly),
                    new ReflectionTypeCatalogSource(),
                    new ReflectionSerializationMetadataSource()
                )
                .Build();
            var pluginSources = new PluginSourceService(
                host.serialization,
                Path.Combine(projectRoot, "Plugins"),
                Path.Combine(projectRoot, "Library")
            );
            PluginScanResult scan = pluginSources.Scan();
            using var assets = new AssetPipeline(
                host.modules,
                host.types,
                host.serialization,
                identities,
                host.diagnostics,
                host.logs,
                AssetPipelineOptions.Create(
                    Path.Combine(projectRoot, "Assets"),
                    Path.Combine(projectRoot, "Library")
                ) with
                {
                    enableFileSystemWatcher = false
                }
            );
            using var settings = new ProjectSettingsStore(
                new FileByteDocumentStore(Path.GetFullPath(Path.Combine(projectRoot, "Settings.Project.inno"))),
                host.types,
                host.serialization,
                new ProjectID("tests.audio.scripting"),
                m_assetSerializationContext.Create(assets)
            );
            using var plugins = new PluginEnvironment(
                assets,
                settings,
                host.serialization,
                Path.Combine(projectRoot, "Plugins"),
                Path.Combine(projectRoot, "Library"),
                scan,
                host.modules.generations
            );
            string dotnetHost = Path.Combine(
                Path.GetFullPath("../../..", RuntimeEnvironment.GetRuntimeDirectory()),
                OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
            );
            var compiler = new ScriptCompiler(
                new ScriptCompilerOptions
                {
                    projectRootDirectory = projectRoot,
                    compilationEnvironment = new SdkScriptCompilationEnvironment(dotnetHost, projectRoot)
                },
                assets,
                plugins
            );
            File.WriteAllText(Path.Combine(projectRoot, "Assets", "AudioProbe.cs"), """
                using InnoEngine.Audio;

                public sealed class ScriptAudioProbe
                {
                    public AudioVoiceHandle Play(AudioClipAsset clip)
                        => Audio.Play(clip);
                }

                [AudioMixerFeatureExtension("tests.audio.feature")]
                public sealed class ScriptAudioFeature : AudioMixerFeature
                {
                    public override void Build(
                        AudioMixerBuilder builder,
                        SerializedAudioExtensionState state)
                    {
                        builder.AddBus(new AudioBusID("tests.audio.bus"), AudioBusID.master);
                    }
                }

                [AudioContentProviderExtension("tests.audio.provider")]
                public sealed class ScriptAudioProvider : AudioContentProvider
                {
                    public override void Submit(AudioContentProviderContext context)
                    {
                    }
                }
                """);
            assets.Rescan();

            ScriptCompilationResult result = await compiler.CompileAuthoringGenerationAsync();

            Assert.True(
                result.success,
                string.Join(
                    Environment.NewLine,
                    result.diagnostics.Select(static diagnostic => $"{diagnostic.id}: {diagnostic.message}")
                )
            );
        }
        finally
        {
            if (Directory.Exists(projectRoot))
            {
                Directory.Delete(projectRoot, recursive: true);
            }
        }
    }
}
