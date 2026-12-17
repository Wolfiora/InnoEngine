using System;
using Xunit;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed partial class EditorRuntimeTests
{
    [Fact]
    public void CompositionOwnedKeyDoesNotInvokeAnEditorShortcut()
    {
        m_actions.argument = "available";
        m_runtime.interactions.For("tests/parameterized").Focus();
        m_runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F9, isTextInput: true));
        Assert.Equal(0, m_actions.parameterizedCount);
        Assert.Equal(0, m_actions.captureCount);
        m_runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F9));
        Assert.Equal(1, m_actions.parameterizedCount);
    }

    [Fact]
    public void MissingPresentationServiceOmitsOnlyItsShortcutBinding()
    {
        Assert.False(m_runtime.interactions.For("tests/host-shortcut").TryGetShortcut("tests.parameterized-shortcut", out _));
        Assert.True(m_runtime.interactions.For("editor/global").Execute("tests.parameterized-shortcut", "explicit").succeeded);
        Assert.Equal("explicit", m_actions.received);
        using EditorInteractionRuntime runtime = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            hostServices: [new TestHostService()]
        );
        runtime.Start();
        EditorInteraction surface = runtime.interactions.For("tests/host-shortcut");
        surface.Focus();
        Assert.True(surface.TryGetShortcut("tests.parameterized-shortcut", out HotKeyGesture gesture));
        Assert.Equal(KeyCode.F10, gesture.key);
        runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F10));
        Assert.Equal("host", m_actions.received);
    }

    [Fact]
    public void ShortcutArgumentsCaptureAfterPreparationAndExplicitCallsUseTheirOwnValues()
    {
        m_actions.argument = "before";
        EditorInteraction surface = m_runtime.interactions.For("tests/parameterized");
        surface.Focus();
        using EventHub events = m_runtime.interactions.events.CreateHub();
        events.Listen<EditorOperationPreparingEvent>(_ => m_actions.argument = "prepared");
        Assert.True(surface.TryGetShortcut("tests.parameterized-shortcut", out HotKeyGesture shortcut));
        Assert.Equal(KeyCode.F9, shortcut.key);
        Assert.Equal("before", m_actions.argument);
        Assert.Equal(0, m_actions.parameterizedCount);
        m_runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F9));
        Assert.Equal("prepared", m_actions.received);
        Assert.Equal(1, m_actions.parameterizedCount);
        int captures = m_actions.captureCount;
        Assert.True(m_runtime.interactions.For("editor/global").Execute("tests.parameterized-shortcut", "explicit").succeeded);
        Assert.Equal("explicit", m_actions.received);
        Assert.Equal(captures, m_actions.captureCount);
    }

    [Fact]
    public void UnavailableShortcutArgumentsDoNotExecuteAndRetireWithTheHost()
    {
        m_runtime.interactions.For("tests/parameterized").Focus();
        m_actions.argument = null;
        m_runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F9));
        Assert.Equal(0, m_actions.parameterizedCount);
        m_actions.argument = "available";
        m_runtime.interactions.For("tests/unrelated").Focus();
        m_runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F9));
        Assert.Equal(0, m_actions.parameterizedCount);
        m_runtime.Dispose();
        Assert.Equal(1, m_actions.disposeCount);
    }
}
