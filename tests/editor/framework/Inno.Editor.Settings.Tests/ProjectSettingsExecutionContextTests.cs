using System;
using System.Threading.Tasks;
using Xunit;
using Inno.Core.Serialization;
using Inno.Core.Settings;

using RuntimeSettings = Inno.Core.Settings.Settings;

namespace Inno.Editor.Settings.Tests;

public sealed class ProjectSettingsExecutionContextTests
{
    private static readonly ProjectSettingID SETTING_ID = new("tests.execution-context");

    private readonly ProjectSettingsExecutionContext m_settingsScope = new();

    [Fact]
    public void SettingsWithoutAnExecutionScopeFailsExplicitly()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            RuntimeSettings.Get<TestSetting>(SETTING_ID));

        Assert.Contains("execution scope is available", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NestedScopesRestoreThePreviousSettingsLookup()
    {
        var outer = new FixedSettingsLookup(11);
        var inner = new FixedSettingsLookup(22);

        using (m_settingsScope.EnterScope(outer))
        {
            Assert.Equal(11, RuntimeSettings.Get<TestSetting>(SETTING_ID).value);
            using (m_settingsScope.EnterScope(inner))
            {
                Assert.Equal(22, RuntimeSettings.Get<TestSetting>(SETTING_ID).value);
            }
            Assert.Equal(11, RuntimeSettings.Get<TestSetting>(SETTING_ID).value);
        }
    }

    [Fact]
    public void ScopesDisposedOutOfOrderAreRejectedWithoutLosingTheActiveLookup()
    {
        var outer = new FixedSettingsLookup(11);
        var inner = new FixedSettingsLookup(22);
        IDisposable outerScope = m_settingsScope.EnterScope(outer);
        IDisposable innerScope = m_settingsScope.EnterScope(inner);

        try
        {
            Assert.Throws<InvalidOperationException>(outerScope.Dispose);
            Assert.Same(inner, ProjectSettingsExecutionContext.current);
        }
        finally
        {
            innerScope.Dispose();
            outerScope.Dispose();
        }
    }

    [Fact]
    public async Task ParallelAsyncFlowsResolveTheirOwnSettingsLookups()
    {
        Task<int> first = ResolveAsync(new FixedSettingsLookup(11));
        Task<int> second = ResolveAsync(new FixedSettingsLookup(22));

        Assert.Equal(11, await first);
        Assert.Equal(22, await second);
    }

    private static async Task<int> ResolveAsync(IProjectSettingsLookup lookup)
    {
        var settingsScope = new ProjectSettingsExecutionContext();
        using IDisposable scope = settingsScope.EnterScope(lookup);
        await Task.Yield();
        return RuntimeSettings.Get<TestSetting>(SETTING_ID).value;
    }

    private sealed class FixedSettingsLookup(int value) : IProjectSettingsLookup
    {
        public Guid ownerID { get; } = Guid.NewGuid();
        public long revision => value;

        public TSetting Get<TSetting>(ProjectSettingID id)
            where TSetting : class, ISerializable
        {
            if (typeof(TSetting) != typeof(TestSetting))
            {
                throw new InvalidOperationException("The requested test setting type is unsupported.");
            }
            return (TSetting)(object)new TestSetting { value = value };
        }

        public bool TryGet<TSetting>(
            ProjectSettingID id,
            out TSetting? setting
        ) where TSetting : class, ISerializable
        {
            setting = Get<TSetting>(id);
            return true;
        }
    }

    private sealed class TestSetting : ISerializable
    {
        [SerializableProperty]
        public int value { get; set; }
    }
}
