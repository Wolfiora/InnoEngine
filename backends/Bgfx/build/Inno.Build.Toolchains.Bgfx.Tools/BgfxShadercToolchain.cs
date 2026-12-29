using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;

namespace Inno.Build.Toolchains.Bgfx.Tools;

/// <summary>
/// Compiles common Shader IR stages with the BGFX shaderc toolchain.
/// </summary>
public sealed partial class BgfxShadercToolchain : IShaderCompilerToolchain
{
    private readonly BgfxShaderTargetProfile m_targetPlatform;
    private readonly ToolRunner m_tools;
    private readonly BgfxToolArtifactCache? m_cache;

    /// <summary>
    /// Creates a compiler for one explicit offline target platform.
    /// </summary>
    /// <param name="targetPlatform">
    /// Target platform whose shaderc profiles are required.
    /// </param>
    /// <param name="tools">
    /// Frozen host-selected executables, or null to use the application's explicit native deployment.
    /// </param>
    public BgfxShadercToolchain(
        BgfxShaderTargetProfile targetPlatform,
        ToolRunner? tools = null
    ) {
        ArgumentNullException.ThrowIfNull(targetPlatform);
        m_targetPlatform = targetPlatform;
        m_tools = tools ?? new ToolRunner();
        m_cache = m_tools.artifactCacheDirectory is { } directory ? new BgfxToolArtifactCache(directory) : null;
    }

    /// <summary>
    /// Creates a target using this implementation's validated inputs.
    /// </summary>
    /// <param name="capabilities">
    /// The immutable graphics capabilities used to validate the operation.
    /// </param>
    /// <param name="optimize">
    /// Whether the compiler should optimize the generated runtime artifact.
    /// </param>
    /// <param name="debugInformation">
    /// Whether the compiler should retain target debug information.
    /// </param>
    /// <returns>
    /// The validated shader compile target that represents the completed operation.
    /// </returns>
    public ShaderCompileTarget CreateTarget(
        GraphicsCapabilities capabilities,
        bool optimize = true,
        bool debugInformation = false
    ) {
        BgfxShaderCompilerProfile profile = m_targetPlatform.Resolve(capabilities);
        return new ShaderCompileTarget(m_targetPlatform.GetKey(capabilities), capabilities, optimize, debugInformation);
    }

    private async ValueTask<BgfxShadercResult> RunCompilerAsync(
        string source,
        string? varying,
        ShaderStage stage,
        ShaderCompileTarget target,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        BgfxShaderCompilerProfile profile = m_targetPlatform.Resolve(target.capabilities);
        if (!string.Equals(m_targetPlatform.GetKey(target.capabilities), target.profileKey, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Shader target '{target.profileKey}' does not belong to this BGFX toolchain.",
                nameof(target)
            );
        }

        string bgfxShaderInclude = ResolveBgfxShaderInclude();
        string bgfxComputeInclude = Path.Combine(
            Path.GetDirectoryName(bgfxShaderInclude)
            ?? throw new InvalidOperationException("BGFX shader include has no parent directory."),
            "bgfx_compute.sh"
        );
        List<string> options =
        [
            "--type",
            ToShadercStage(stage),
            "--platform",
            profile.shadercPlatform,
            "--profile",
            profile.GetStageProfile(stage)
        ];
        if (profile.defines.Count != 0)
        {
            options.Add("--define");
            options.Add(string.Join(";", profile.defines));
        }
        if (target.optimize)
        {
            options.Add("-O");
            options.Add("3");
        }
        if (target.debugInformation)
        {
            options.Add("--debug");
        }
        options.Add("--keepcomments");
        string? stageVarying = stage != ShaderStage.Compute ? varying : null;
        string? cacheKey = m_cache?.CreateShaderStageKey(
            m_tools.ResolveToolPath(BgfxTool.Shaderc),
            [bgfxShaderInclude, bgfxComputeInclude],
            source,
            stageVarying,
            options
        );
        if (cacheKey is not null && m_cache!.TryRead(cacheKey, out byte[] cached))
        {
            return new BgfxShadercResult(cached, 0, string.Empty, string.Empty);
        }
        string temporaryDirectory = Path.Combine(
            Path.GetTempPath(),
            "InnoEngine",
            "Shaderc",
            Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(temporaryDirectory);
        try
        {
            string sourcePath = Path.Combine(temporaryDirectory, "stage.sc");
            string outputPath = Path.Combine(temporaryDirectory, "stage.bin");
            File.Copy(bgfxShaderInclude, Path.Combine(temporaryDirectory, "bgfx_shader.sh"), overwrite: true);
            File.Copy(bgfxComputeInclude, Path.Combine(temporaryDirectory, "bgfx_compute.sh"), overwrite: true);
            await File.WriteAllTextAsync(sourcePath, source, cancellationToken).ConfigureAwait(false);

            List<string> arguments = ["-f", sourcePath, "-o", outputPath, "-i", temporaryDirectory, .. options];
            if (stageVarying is not null)
            {
                string varyingPath = Path.Combine(temporaryDirectory, "varying.def.sc");
                await File.WriteAllTextAsync(varyingPath, stageVarying, cancellationToken).ConfigureAwait(false);
                arguments.Add("--varyingdef");
                arguments.Add(varyingPath);
            }

            ToolRunResult result = await m_tools.RunAsync(
                BgfxTool.Shaderc,
                arguments,
                temporaryDirectory,
                cancellationToken
            ).ConfigureAwait(false);
            byte[]? bytes = result.succeeded && File.Exists(outputPath)
                            ? await File.ReadAllBytesAsync(outputPath, cancellationToken).ConfigureAwait(false)
                            : null;
            // Only a silent success is reusable: a cached entry replays no compiler output.
            if (cacheKey is not null
                && bytes is { Length: > 0 }
                && string.IsNullOrWhiteSpace(result.standardOutput)
                && string.IsNullOrWhiteSpace(result.standardError)
            ) {
                m_cache!.Write(cacheKey, bytes);
            }
            return new BgfxShadercResult(bytes, result.exitCode, result.standardOutput, result.standardError);
        }
        finally
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, recursive: true);
            }
        }
    }

    private string ResolveBgfxShaderInclude() => m_tools.ResolveShaderInclude("bgfx_shader.sh");

    private static string ToShadercStage(ShaderStage stage)
        => stage switch
    {
        ShaderStage.Vertex => "vertex",
        ShaderStage.Fragment => "fragment",
        ShaderStage.Compute => "compute",
        _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "A single shader stage is required.")
    };
}

internal sealed record BgfxShadercResult(
    byte[]? bytes,
    int exitCode,
    string standardOutput,
    string standardError
);
