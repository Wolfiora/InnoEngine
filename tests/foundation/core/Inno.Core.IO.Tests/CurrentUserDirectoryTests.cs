using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

namespace Inno.Core.IO.Tests;

public sealed class CurrentUserDirectoryTests : IDisposable
{
    private readonly CurrentUserDirectory m_userDirectory = new();
    private readonly AtomicFile m_atomicFile = new();
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoPrivateDirectory", Guid.NewGuid().ToString("N"));

    [Fact]
    public void PrivatePublicationRestrictsAccessAndPreservesExistingContent()
    {
        Assert.Equal(Path.GetFullPath(m_root), m_userDirectory.Ensure(m_root));
        string content = Path.Combine(m_root, "session.json");
        m_atomicFile.WriteAllBytes(content, "private"u8, overwrite: false);
        m_userDirectory.Ensure(m_root);
        Assert.Equal("private", File.ReadAllText(content));
        if (OperatingSystem.IsWindows())
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            DirectorySecurity security = new DirectoryInfo(m_root).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            Assert.Equal(identity.User, security.GetOwner(typeof(SecurityIdentifier)));
            AuthorizationRuleCollection rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
            FileSystemAccessRule rule = Assert.IsType<FileSystemAccessRule>(Assert.Single(rules));
            Assert.Equal(identity.User, rule.IdentityReference);
            Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
            Assert.Equal(FileSystemRights.FullControl, rule.FileSystemRights);
        }
        else
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(m_root)
            );
        }
        Assert.Throws<IOException>(() => m_userDirectory.Ensure(content));
        Assert.Equal("private", File.ReadAllText(content));
    }

    public void Dispose()
    {
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }
}
