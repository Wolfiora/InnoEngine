using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;

namespace Inno.Build.BrowserWasm32;

/// <summary>
/// Selects Emscripten from the Browser product's actual SDK workload for an explicit wasm32 target.
/// </summary>
public sealed class EmscriptenNativeToolchainProvider : INativeToolchainProvider
{
    private readonly NativeToolchainPreparation m_nativeToolchainPreparation = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();
    private readonly BrowserWasm32LinkerSettings m_linker = new();
    private readonly EmscriptenToolchainResolver m_resolver = new();
    private readonly string m_dotnetHost;

    /// <summary>
    /// Captures the SDK executable selected by the build host without probing installed SDK versions.
    /// </summary>
    /// <param name="dotnetHost">
    /// The host-selected SDK executable or explicit command.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The SDK command is blank.
    /// </exception>
    public EmscriptenNativeToolchainProvider(string dotnetHost)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dotnetHost);
        m_dotnetHost = dotnetHost;
    }

    /// <inheritdoc/>
    public async ValueTask<NativeToolchainSelection> ResolveAsync(
        NativeBuildContext context,
        BuildHostDescriptor host,
        string targetID,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(host);
        cancellationToken.ThrowIfCancellationRequested();
        if (targetID != BrowserWasm32BuildModule.TARGET_ID || host.system is not ("Windows" or "MacOS"))
        {
            throw new PlatformNotSupportedException($"Emscripten cannot build '{targetID}' on {host.system}/{host.architecture}.");
        }
        string project = Path.Combine(
            context.engineRoot,
            "platforms",
            "BrowserWasm32",
            "build",
            "Inno.Build.BrowserWasm32",
            "Templates",
            "BrowserWasm32Player.project.xml"
        );
        IReadOnlyDictionary<string, string> sdk = await m_resolver.ResolveAsync(
            m_dotnetHost,
            project,
            cancellationToken
        ).ConfigureAwait(false);
        Dictionary<string, string> environment = m_nativeToolchainPreparation.CreateEnvironment();
        foreach ((string name, string value) in sdk)
        {
            environment[name] = value;
        }
        var tools = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["clang"] = Path.Combine(sdk["DOTNET_EMSCRIPTEN_LLVM_ROOT"], "clang" + host.services.executableExtension),
            ["clang++"] = Path.Combine(sdk["DOTNET_EMSCRIPTEN_LLVM_ROOT"], "clang++" + host.services.executableExtension),
            ["cmake"] = m_toolchainEnvironment.ResolveExecutable("cmake"),
            ["ninja"] = m_toolchainEnvironment.ResolveExecutable("ninja"),
            ["dotnet"] = sdk["DOTNET_HOST_PATH"],
            ["python"] = sdk["EMSDK_PYTHON"],
            ["node"] = sdk["EMSDK_NODE"]
        };
        string toolchain = Path.Combine(sdk["EMSCRIPTEN"], "cmake", "Modules", "Platform", "Emscripten.cmake");
        return m_nativeToolchainPreparation.Freeze(
            targetID,
            host,
            tools,
            environment,
            [
                Path.GetDirectoryName(sdk["EMSCRIPTEN"])!,
                Path.Combine(Path.GetDirectoryName(sdk["EMSCRIPTEN"])!, "bin"),
                Path.GetDirectoryName(sdk["EMSDK_PYTHON"])!,
                Path.Combine(sdk["EM_CACHE"], "sysroot", "include")
            ],
            ["-G", "Ninja", "-DCMAKE_MAKE_PROGRAM=" + tools["ninja"], "-DCMAKE_TOOLCHAIN_FILE=" + toolchain],
            m_linker.plan,
            multiConfiguration: false,
            compilerInputs: new NativeCompilerInputs(
                tools["clang"],
                tools["clang++"],
                Path.Combine(sdk["EM_CACHE"], "sysroot")
            )
        );
    }
}
