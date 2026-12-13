using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Xunit;
using Inno.Plugins;
using Inno.Scripting.Api;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

public sealed class AuthoringWorkerTests : ScriptingPipelineFixture
{
    [Fact]
    public void PluginContributionsAreIsolatedAndCommandsAreRevokedAtPublication()
    {
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        Install("Initial");
        Publish();
        ScriptAuthoringSession session = reload.authoring;
        using Process previous = Process.GetProcessById(session.processID!.Value);
        Assert.NotEqual(Environment.ProcessId, previous.Id);
        AuthoringManifest initial = session.manifest!;
        Assert.Equal("Initial", Assert.Single(initial.commands).title);
        Assert.Equal("sample.data", Assert.Single(initial.importers).id);
        Assert.All(initial.types, fact =>
            Assert.DoesNotContain(m_fixture.host.types.current.types, type => type.stableID == fact.id));
        var query = new AuthoringQuery(initial.revision, 1, Guid.NewGuid(), "[]", "6");
        Assert.Equal(new AuthoringEdit("value", "6"), Assert.Single(Execute()));
        AuthoringEdit[] Execute() => session.ExecuteAsync("sample.edit", query).GetAwaiter().GetResult();
        Install("Replacement");
        Publish();
        Assert.False(reload.retirement.IsCompleted);
        Assert.False(previous.HasExited);
        Assert.Equal("Replacement", Assert.Single(session.manifest!.commands).title);
        CompleteUnloadVerification(reload);
        Assert.True(previous.HasExited);
        Assert.Equal("Replacement", Assert.Single(session.manifest!.commands).title);
        Assert.Throws<InvalidOperationException>(() => session.ExecuteAsync("sample.edit", query).GetAwaiter().GetResult());
        using Process replacement = Process.GetProcessById(session.processID!.Value);
        File.Delete(Path.Combine(m_fixture.projectRoot, "Plugins", "example.iplugin"));
        Publish();
        CompleteUnloadVerification(reload);
        Assert.True(replacement.HasExited);
        Assert.Empty(session.manifest!.commands);
        Assert.Empty(session.manifest.importers);
        Assert.Empty(m_fixture.activePlugins);

        void Publish()
        {
            Assert.True(m_fixture.RefreshPlugins());
            ScriptCompilationResult result = m_fixture.CompilePendingPluginReload(reload);
            Assert.True(result.success, FormatDiagnostics(result));
            Assert.True(reload.ApplyPendingReload());
        }

        void Install(string title)
        {
            string source = $$"""
                using InnoEditor.Authoring;

                public sealed class Example : IAuthoringHandler, IAuthoringImporter, System.IDisposable
                {
                    public AuthoringCommand command => new("sample.edit", "{{title}}", "scene/properties", "scene/set-properties");

                    public AuthoringImporter importer => new("sample.data", [".sampledata"]);

                    public AuthoringEdit[] Execute(AuthoringQuery query) => [new("value", query.input)];

                    public byte[] Import(AuthoringSource source) => source.content;

                    public void Dispose()
                    {
                        if (command.title == "Initial")
                        {
                            System.Threading.Thread.Sleep(5000);
                        }
                    }
                }
                """;
            WritePluginPackage(
                m_fixture.projectRoot,
                "example.iplugin",
                m_fixture.host.serialization,
                new PluginManifest { pluginId = "example.authoring", displayName = title },
                new Dictionary<string, byte[]>
                {
                    ["Assets/Example.editor.cs"] = Encoding.UTF8.GetBytes(source),
                    ["Assets/Example.editor.cs.imeta"] = CreateScriptSourceMeta(
                        m_fixture.host.serialization,
                        Guid.Parse("782fc5bf-29f4-411f-8628-effcfe515a40")
                    )
                }
            );
        }
    }
}
