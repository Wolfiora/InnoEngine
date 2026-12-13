using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.IO;
using Inno.Editor.ScriptExecution;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Adapter.Rendering.Bgfx.Native.Tests;

public sealed class ExecutionRenderingTests
{
    private const string ROLE = "--execution-rendering";
    private const string PIPELINE = "tests.execution.rendering";

    private static readonly Guid BUILD = typeof(ExecutionRenderingTests).Module.ModuleVersionId;

    private readonly ProcessDirectoryStore m_directories = new();

    [Fact]
    public async Task DesktopWorkerReturnsAnImageToItsSupervisor()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows())
        {
            return;
        }
        string project = Directory.CreateTempSubdirectory("InnoExecutionRendering").FullName;
        try
        {
            await using var supervisor = new ScriptExecutionSupervisor(BUILD, () => CreateLaunch(project));
            var identity = new ScriptExecutionIdentity(BUILD, Guid.NewGuid(), 1);
            ProcessOwnedDirectory artifacts = await m_directories.CreateAsync(
                Path.Combine(project, "Library", "Artifacts", "ScriptExecution")
            );
            Assert.True(await supervisor.StageAsync(identity, artifacts, PrepareAsync));
            Assert.True(supervisor.TryPublish(identity, expectedActive: null));

            ScriptExecutionRenderedFrame? image = null;
            int frame = 0;
            for (; frame < 12 && image is null; frame++)
            {
                (bool admitted, image) = await supervisor.AdvanceWithOutputAsync(identity, 0.016f, (1280, 720));
                Assert.True(admitted);
            }
            Assert.NotNull(image);
            Assert.Equal(identity, image.identity);
            Assert.InRange(image.frameNumber, 1, frame);
            Assert.Equal(1280, image.width);
            Assert.Equal(720, image.height);
            Assert.Equal(new byte[] { 255, 0, 255, 255 }, image.pixels.Span[..4].ToArray());
            foreach ((int width, int height) size in new[] { (320, 240), (640, 360), (1280, 720) })
            {
                long previous = image.frameNumber;
                image = null;
                for (int attempt = 0; attempt < 12 && image is null; attempt++)
                {
                    (bool admitted, image) = await supervisor.AdvanceWithOutputAsync(identity, 0.016f, size);
                    Assert.True(admitted);
                }
                Assert.NotNull(image);
                Assert.True(image.frameNumber > previous);
                Assert.Equal(size, (image.width, image.height));
                Assert.Equal(new byte[] { 255, 0, 255, 255 }, image.pixels.Span[..4].ToArray());
                Assert.Equal(new byte[] { 255, 0, 255, 255 }, image.pixels.Span[^4..].ToArray());
            }
            Assert.True(await supervisor.RetireSessionAsync(identity.sessionID));
            Assert.Equal((false, null), await supervisor.AdvanceWithOutputAsync(identity, 0.016f, (1280, 720)));
            Assert.False(Directory.Exists(artifacts.directory));

            async Task PrepareAsync(
                ScriptExecutionChannel channel,
                CancellationToken cancellationToken
            ) {
                byte[] content = [1, 2, 3];
                const string FILE = "closure.bin";
                await File.WriteAllBytesAsync(Path.Combine(artifacts.directory, FILE), content, cancellationToken);
                string digest = Convert.ToHexString(SHA256.HashData(content));
                var generation = new ScriptExecutionGeneration(
                    digest,
                    Guid.ParseExact(Path.GetFileName(artifacts.directory), "N"),
                    new Dictionary<string, string> { [FILE] = digest },
                    []
                );
                await generation.PrepareAsync(channel, cancellationToken);
                var scenes = new ScriptExecutionSceneSet(null, []) { outputSize = (1280, 720) };
                await scenes.RestoreAsync(channel, cancellationToken);
            }
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    internal static bool TryRunWorker(string[] arguments)
    {
        if (arguments is not [ROLE, string project, ScriptExecutionWorker.ARGUMENT])
        {
            return false;
        }
        new EditorScriptExecution().Run(
            BUILD,
            project,
            static () => new EngineHostBuilder().UseMetadataSources(
                new DotNetAssemblyCatalogSource(typeof(ExecutionRenderingTests).Assembly),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            ).Build(),
            static (
                _,
                _
            ) => throw new InvalidOperationException("The test closure contains no modules."),
            static () => (
                new BgfxDevice(new BgfxDeviceOptions
                {
                    preferredBackend = OperatingSystem.IsMacOS()
                                       ? new GraphicsApi(GraphicsApi.METAL_ID)
                                       : new GraphicsApi(GraphicsApi.DIRECT3D11_ID),
                    forceSingleThreaded = true
                }),
                new BgfxCompositionProgramProvider()
            ),
            cancellationToken: CancellationToken.None
        );
        return true;
    }

    private static ProcessStartInfo CreateLaunch(string project)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            CreateNoWindow = true
        };
        start.ArgumentList.Add(typeof(ExecutionRenderingTests).Assembly.Location);
        start.ArgumentList.Add(ROLE);
        start.ArgumentList.Add(project);
        return start;
    }

    [RenderModelExtension("tests.execution.rendering.model")]
    private sealed class ClearModel : IRenderModel
    {
        public bool CanRender(RenderOutputSession session) => true;

        public RenderModelOutput Build(RenderOutputSession session)
            => new("Execution clear", new RenderPipelineAsset { pipelineTypeId = PIPELINE }, new RenderFrameData());

        public void Dispose() {}
    }

    [RenderPipelineExtension(PIPELINE)]
    private sealed class ClearPipeline : RenderPipeline
    {
        public override void Build(RenderPipelineContext context)
            => context.graph
                .AddRasterPass(
                    "Execution clear",
                    new RenderPhaseID(PIPELINE),
                    0,
                    static (
                        _,
                        _
                    ) => {}
                )
                .UseColorAttachment(context.outputTexture, 0, RenderLoadAction.Clear, clearColor: new RenderClearColor(1f, 0f, 1f, 1f));
    }
}
