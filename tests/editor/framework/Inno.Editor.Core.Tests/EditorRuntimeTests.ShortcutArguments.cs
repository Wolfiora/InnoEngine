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
        TestShortcutArguments.value = "available";
        m_runtime.interactions.For("tests/parameterized").Focus();
        m_runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F9, isTextInput: true));
        Assert.Equal(0, ParameterizedShortcutAction.executeCount);
        Assert.Equal(0, TestShortcutArguments.captureCount);
        m_runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F9));
        Assert.Equal(1, ParameterizedShortcutAction.executeCount);
    }

    [Fact]
    public void MissingPresentationServiceOmitsOnlyItsShortcutBinding()
    {
        Assert.False(m_runtime.interactions.For("tests/host-shortcut").TryGetShortcut("tests.parameterized-shortcut", out _));
        Assert.True(m_runtime.interactions.For("editor/global").Execute("tests.parameterized-shortcut", "explicit").succeeded);
        Assert.Equal("explicit", ParameterizedShortcutAction.received);
        using EditorInteractionRuntime runtime = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            new TestHostService()
        );
        runtime.Start();
        EditorInteraction surface = runtime.interactions.For("tests/host-shortcut");
        surface.Focus();
        Assert.True(surface.TryGetShortcut("tests.parameterized-shortcut", out HotKeyGesture gesture));
        Assert.Equal(KeyCode.F10, gesture.key);
        runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F10));
        Assert.Equal("host", ParameterizedShortcutAction.received);
    }

    [Fact]
    public void ShortcutArgumentsCaptureAfterPreparationAndExplicitCallsUseTheirOwnValues()
    {
        TestShortcutArguments.value = "before";
        EditorInteraction surface = m_runtime.interactions.For("tests/parameterized");
        surface.Focus();
        using EventHub events = m_runtime.interactions.events.CreateHub();
        events.Listen<EditorOperationPreparingEvent>(_ => TestShortcutArguments.value = "prepared");
        Assert.True(surface.TryGetShortcut("tests.parameterized-shortcut", out HotKeyGesture shortcut));
        Assert.Equal(KeyCode.F9, shortcut.key);
        Assert.Equal("before", TestShortcutArguments.value);
        Assert.Equal(0, ParameterizedShortcutAction.executeCount);
        m_runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F9));
        Assert.Equal("prepared", ParameterizedShortcutAction.received);
        Assert.Equal(1, ParameterizedShortcutAction.executeCount);
        int captures = TestShortcutArguments.captureCount;
        Assert.True(m_runtime.interactions.For("editor/global").Execute("tests.parameterized-shortcut", "explicit").succeeded);
        Assert.Equal("explicit", ParameterizedShortcutAction.received);
        Assert.Equal(captures, TestShortcutArguments.captureCount);
    }

    [Fact]
    public void ShortcutArgumentCapturePinsTheGenerationAndReportsProviderFailures()
    {
        TestShortcutArguments.value = "captured";
        TestShortcutArguments.capturing = () => m_types.Rebuild();
        m_runtime.interactions.For("tests/parameterized").Focus();
        m_runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F9));
        Assert.Equal(0, ParameterizedShortcutAction.executeCount);
        Assert.Contains(
            m_runtime.interactions.GetDiagnostics(),
            diagnostic => diagnostic.diagnostic.code == "EDITOR-ACTION-Failed"
        );
        TestShortcutArguments.capturing = null;
        m_runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F9));
        Assert.Equal("captured", ParameterizedShortcutAction.received);
        Assert.Equal(1, ParameterizedShortcutAction.executeCount);
    }

    [Fact]
    public void UnavailableShortcutArgumentsDoNotExecuteAndRetireWithTheHost()
    {
        m_runtime.interactions.For("tests/parameterized").Focus();
        TestShortcutArguments.value = null;
        m_runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F9));
        Assert.Equal(0, ParameterizedShortcutAction.executeCount);
        TestShortcutArguments.value = "available";
        m_runtime.interactions.For("tests/unrelated").Focus();
        m_runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.F9));
        Assert.Equal(0, ParameterizedShortcutAction.executeCount);
        m_runtime.Dispose();
        Assert.Equal(1, TestShortcutArguments.disposeCount);
    }
}
