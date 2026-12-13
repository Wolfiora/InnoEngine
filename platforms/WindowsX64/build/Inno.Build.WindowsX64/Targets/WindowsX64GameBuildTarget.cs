using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Managed;

namespace Inno.Build.WindowsX64;

/// <summary>
/// Packages a verified Windows x64 Support Pack as a portable application directory.
/// </summary>
public sealed class WindowsX64GameBuildTarget : IGameBuildTarget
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
    public WindowsX64GameBuildTarget(IPlayerSupportPackValidator supportPackValidator)
    {
        ArgumentNullException.ThrowIfNull(supportPackValidator);
        m_supportPackValidator = supportPackValidator;
    }

    /// <summary>
    /// Gets the Windows x64 target identity.
    /// </summary>
    public BuildTargetID id => WindowsX64BuildModule.target.id;

    /// <inheritdoc/>
    public ManagedDeploymentID defaultManagedDeployment => new ManagedDeploymentID(ManagedDeploymentID.CORE_CLR);

    /// <inheritdoc/>
    public string runtimeIdentifier => "win-x64";

    /// <summary>
    /// Gets the target name presented by authoring hosts.
    /// </summary>
    public string displayName => "Windows (x64)";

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
    /// Composes a Windows application directory in isolated staging.
    /// </summary>
    /// <param name="context">
    /// The verified Support Pack, packaged content, and output staging paths.
    /// </param>
    /// <param name="cancellationToken">
    /// The token that cancels composition before commit.
    /// </param>
    /// <returns>
    /// The staged Windows application directory.
    /// </returns>
    public async ValueTask<string> PackageAsync(
        GameBuildPackageContext context,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(context);
        string application = Path.Combine(context.outputDirectory, context.profile.productName + "-Windows-x64");
        await CopyDirectoryAsync(
            context.managedDeployment.outputDirectory,
            application,
            excludeCompilerReferences: true,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false);
        string player = Path.Combine(application, "Inno.Player.WindowsX64.exe");
        if (!File.Exists(player))
        {
            throw new InvalidDataException("The Windows managed publication does not contain Inno.Player.WindowsX64.exe.");
        }
        File.Move(player, Path.Combine(application, context.profile.productName + ".exe"));
        File.Copy(
            Path.Combine(context.supportPackDirectory, "PlayerLink", "LICENSE.txt"),
            Path.Combine(application, "LICENSE-InnoEngine-Branding.txt")
        );
        await CopyDirectoryAsync(
            context.contentDirectory,
            Path.Combine(application, "Content"),
            excludeCompilerReferences: false,
            cancellationToken: cancellationToken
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
        }
    }

    private static bool IsCompilerReferencePath(string relativePath)
        => relativePath.Equals("References", StringComparison.OrdinalIgnoreCase)
           || relativePath.StartsWith("References" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
