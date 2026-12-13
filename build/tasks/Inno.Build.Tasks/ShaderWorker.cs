using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;
using Inno.Build.Toolchains.Bgfx;
using Inno.Build.Toolchains.Bgfx.Shaders;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Core.IO;
using Inno.Core.Jobs;
using Inno.Rendering;

namespace Inno.Build.Tasks;

/// <summary>
/// Imports a single graph in the private task runtime. The launching task retains the tool product
/// and candidate directory until the worker exits and validates the source again before publication.
/// </summary>
internal sealed class ShaderWorker
{
    private void Compile(string[] arguments)
    {
        if (arguments is not [
            var root, var toolsTarget, var target, var api, var assets, var fingerprint, var shader, var output, .. var tools
        ]
        ) {
            throw new ArgumentException("A shader request requires a target, frozen sources, output and tools.", nameof(arguments));
        }
        var environment = new StandardBuildEnvironment();
        BuildCompositionContext execution = environment.Capture(AppContext.BaseDirectory, new BuildTargetID(toolsTarget));
        var factory = new StandardBuildDistribution.Factory();
        BgfxShaderTargetProfile platform = factory.Create(execution).ResolveShaderTarget(new BuildTargetID(target));
        var parser = new GraphicsApiParser();
        if (!parser.TryParse(api, out GraphicsApi renderer))
        {
            throw new ArgumentException("The shader rendering API is invalid.", nameof(arguments));
        }

        var source = new ShaderBuildInputs(assets);
        if (source.fingerprint != fingerprint)
        {
            throw new InvalidDataException("Shader sources changed before worker admission.");
        }
        string extension = execution.host.services.executableExtension;
        Dictionary<BgfxTool, string> executables = [];
        foreach (BgfxTool tool in Enum.GetValues<BgfxTool>())
        {
            string name = tool.ToString().ToLowerInvariant() + extension;
            executables.Add(tool, tools.Single(path => Path.GetFileName(path) == name));
        }
        string includes = Path.GetDirectoryName(tools.Single(path => Path.GetFileName(path) == "bgfx_shader.sh"))!;
        var runner = new ToolRunner(executables, includes, execution.host.services.workspaces);
        var caches = new StandardBuildCaches();
        using ProcessOwnedDirectory compilation = caches.CreateShaderWorkspaceAsync(root, CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        var builder = new ShaderArtifactBuilder(source);
        builder.CompileGraphicsProgram(compilation, shader, platform, renderer, output, runner, CancellationToken.None);
    }

    private static int Main(string[] arguments)
    {
        try
        {
            using IDisposable jobs = JobResourceManager.instance.EnterEntry(CancellationToken.None);
            new ShaderWorker().Compile(arguments);
            return 0;
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }
    }
}
