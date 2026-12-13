using System;
using System.IO;
using System.Linq;
using System.Text;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.SupportPacks;

internal sealed class PlayerSupportPackPreparationIndex
{
    internal void Write(
        string root,
        string target,
        string preparation,
        string content
    ) {
        var paths = new PathBoundary();
        var atomicFile = new AtomicFile();
        if (!IsIdentity(content))
        {
            throw new InvalidDataException("A prepared Pack index requires a complete content identity.");
        }
        string path = GetPath(root, target, preparation);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        paths.RequireUnlinkedPath(root, path);
        if (!File.Exists(path) || File.ReadAllText(path) != content)
        {
            atomicFile.WriteAllBytes(path, Encoding.UTF8.GetBytes(content));
        }
        new BuildCachePublisher(Path.GetFullPath(root), BuildCacheArtifactRole.ImmutableArtifact)
            .RecordIndex(path, [paths.Resolve(root, target + "/" + content)]);
    }

    internal static string? Read(
        string root,
        string target,
        string preparation
    ) {
        string path = GetPath(root, target, preparation);
        if (!File.Exists(path))
        {
            return null;
        }
        string fingerprint = File.ReadAllText(path);
        return IsIdentity(fingerprint) ? fingerprint : null;
    }

    private static string GetPath(
        string root,
        string target,
        string preparation
    ) {
        var paths = new PathBoundary();
        if (!IsIdentity(preparation))
        {
            throw new InvalidDataException("A prepared Pack index requires a complete source identity.");
        }
        return paths.RequireUnlinkedPath(root, paths.Resolve(root, target + "/.preparations/" + preparation));
    }

    private static bool IsIdentity(string identity)
        => identity.Length == 64
           && !Enumerable.Any(identity, static character => !char.IsAsciiHexDigitLower(character));
}
