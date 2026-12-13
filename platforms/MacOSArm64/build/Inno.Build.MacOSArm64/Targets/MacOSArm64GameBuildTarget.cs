using System;
using System.IO;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Managed;

namespace Inno.Build.MacOSArm64;

/// <summary>
/// Packages a verified macOS ARM64 Support Pack as a native application bundle.
/// </summary>
public sealed class MacOSArm64GameBuildTarget : IGameBuildTarget
{
    private readonly IPlayerSupportPackValidator m_supportPackValidator;

    /// <summary>
    /// Creates a platform packager with the complete validator selected by its distribution.
    /// </summary>
    /// <param name="supportPackValidator">
    /// The borrowed platform and component-closure validator.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The validator is null.
    /// </exception>
    public MacOSArm64GameBuildTarget(IPlayerSupportPackValidator supportPackValidator)
    {
        ArgumentNullException.ThrowIfNull(supportPackValidator);
        m_supportPackValidator = supportPackValidator;
    }

    /// <summary>
    /// Gets the macOS ARM64 target identity.
    /// </summary>
    public BuildTargetID id => MacOSArm64BuildModule.target.id;

    /// <inheritdoc/>
    public ManagedDeploymentID defaultManagedDeployment => new ManagedDeploymentID(ManagedDeploymentID.CORE_CLR);

    /// <inheritdoc/>
    public string runtimeIdentifier => "osx-arm64";

    /// <summary>
    /// Gets the target name presented by authoring hosts.
    /// </summary>
    public string displayName => "macOS (Apple silicon)";

    /// <summary>
    /// Validates the target closure before runtime script compilation.
    /// </summary>
    /// <param name="directory">
    /// The Support Pack directory selected by the build catalog.
    /// </param>
    /// <exception cref="System.IO.InvalidDataException">
    /// The required platform inputs are incomplete or incompatible.
    /// </exception>
    public void Validate(string directory) => m_supportPackValidator.Validate(directory);

    /// <summary>
    /// Composes a macOS application bundle in isolated staging.
    /// </summary>
    /// <param name="context">
    /// The verified Support Pack, packaged content, and output staging paths.
    /// </param>
    /// <param name="cancellationToken">
    /// The token that cancels composition before commit.
    /// </param>
    /// <returns>
    /// The staged application bundle path.
    /// </returns>
    public async ValueTask<string> PackageAsync(
        GameBuildPackageContext context,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(context);
        string application = Path.Combine(context.outputDirectory, context.profile.productName + ".app");
        string contents = Path.Combine(application, "Contents");
        string executableRoot = Path.Combine(contents, "MacOS");
        string resources = Path.Combine(contents, "Resources");
        await CopyDirectoryAsync(
            context.managedDeployment.outputDirectory,
            executableRoot,
            excludeCompilerReferences: true,
            cancellationToken: cancellationToken
        )
            .ConfigureAwait(false);
        string player = Path.Combine(executableRoot, "Inno.Player.MacOSArm64");
        if (!File.Exists(player))
        {
            throw new InvalidDataException("The macOS managed publication does not contain Inno.Player.MacOSArm64.");
        }
        File.Move(player, Path.Combine(executableRoot, context.profile.productName));
        await CopyDirectoryAsync(
            context.contentDirectory,
            Path.Combine(resources, "Content"),
            excludeCompilerReferences: false,
            cancellationToken: cancellationToken
        )
            .ConfigureAwait(false);
        string playerLink = Path.Combine(context.supportPackDirectory, "PlayerLink");
        File.Copy(Path.Combine(playerLink, "logo.icns"), Path.Combine(resources, "logo.icns"));
        File.Copy(Path.Combine(playerLink, "LICENSE.txt"), Path.Combine(resources, "LICENSE-InnoEngine-Branding.txt"));
        string product = SecurityElement.Escape(context.profile.productName) ?? context.profile.productName;
        string identifier = SecurityElement.Escape(context.profile.applicationId) ?? context.profile.applicationId;
        await File
            .WriteAllTextAsync(
                Path.Combine(contents, "Info.plist"),
                $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0"><dict>
                  <key>CFBundleExecutable</key><string>{product}</string>
                  <key>CFBundleIdentifier</key><string>{identifier}</string>
                  <key>CFBundleName</key><string>{product}</string>
                  <key>CFBundlePackageType</key><string>APPL</string>
                  <key>CFBundleIconFile</key><string>logo.icns</string>
                  <key>NSHighResolutionCapable</key><true/>
                </dict></plist>
                """,
                cancellationToken
            )
            .ConfigureAwait(false);
        return application;
    }

    private static async ValueTask CopyDirectoryAsync(
        string source,
        string destination,
        bool excludeCompilerReferences,
        CancellationToken cancellationToken
    ) {
        Directory.CreateDirectory(destination);
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relativePath = Path.GetRelativePath(source, directory);
            if (excludeCompilerReferences && IsCompilerReferencePath(relativePath))
            {
                continue;
            }
            Directory.CreateDirectory(Path.Combine(destination, relativePath));
        }
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relativePath = Path.GetRelativePath(source, file);
            if (excludeCompilerReferences && IsCompilerReferencePath(relativePath))
            {
                continue;
            }
            string target = Path.Combine(destination, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 131_072, true);
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131_072, true);
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(target, File.GetUnixFileMode(file));
            }
        }
    }

    private static bool IsCompilerReferencePath(string relativePath)
        => relativePath.Equals("References", StringComparison.OrdinalIgnoreCase)
           || relativePath.StartsWith("References" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
