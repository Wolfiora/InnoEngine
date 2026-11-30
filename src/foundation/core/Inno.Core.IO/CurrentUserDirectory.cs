using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Inno.Core.IO;

/// <summary>
/// Creates or restricts a dedicated directory to the current operating-system user.
/// </summary>
/// <remarks>
/// Use only for an explicitly owned private directory, never a shared project or an ancestor containing other owners' data.
/// Directory access protects files published inside it; this does not authenticate remote peers or protect against administrators.
/// </remarks>
public static class CurrentUserDirectory
{
    /// <summary>
    /// Establishes current-user-only directory access before the caller publishes private content.
    /// </summary>
    /// <param name="path">
    /// Dedicated directory path. Its ancestors must already belong to a trusted location selected by the caller.
    /// </param>
    /// <returns>
    /// The absolute directory path. The caller retains ownership of content and its eventual cleanup.
    /// </returns>
    /// <exception cref="IOException">
    /// The final directory is a symbolic link or the filesystem cannot establish the requested access.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// The current identity cannot create or restrict the directory.
    /// </exception>
    public static string Ensure(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string root = Path.GetFullPath(path);
        var directory = new DirectoryInfo(root);
        if (directory.LinkTarget is not null)
        {
            throw new IOException("A private directory cannot be a symbolic link.");
        }
        if (OperatingSystem.IsWindows())
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            SecurityIdentifier user = identity.User ?? throw new UnauthorizedAccessException("The current user has no security identity.");
            var security = new DirectorySecurity();
            security.SetOwner(user);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(
                new FileSystemAccessRule(
                    user,
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow
                )
            );
            directory.Create(security);
            directory.SetAccessControl(security);
        }
        else
        {
            const UnixFileMode C_ACCESS = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(root, C_ACCESS);
            File.SetUnixFileMode(root, C_ACCESS);
        }
        return root;
    }
}
