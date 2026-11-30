using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Inno.Adapter.Input;
using Inno.Core.Events;
using Inno.Core.Input;

namespace Inno.Input.Tests;

public sealed partial class InputRuntimeTests
{
    [Fact]
    public void CompositionCommitDoesNotPressConfirmAndRetainsOrderedTransitions()
    {
        using var input = new EventInputBackend(7);
        input.ProcessEvent(new KeyPressedEvent(7, KeyCode.A));
        input.ProcessEvent(new KeyReleasedEvent(7, KeyCode.A));
        input.ProcessEvent(new TextCompositionEvent(7, new TextComposition("ni", 0, 2)));
        input.ProcessEvent(new TextCompositionEvent(7, new TextComposition("你", 0, 1)));
        input.ProcessEvent(new KeyPressedEvent(7, KeyCode.Enter));
        input.ProcessEvent(new TextInputEvent(7, "你"));
        input.ProcessEvent(new KeyReleasedEvent(7, KeyCode.Enter));
        InputSnapshot committed = input.Capture(1);
        Assert.Null(committed.composition);
        Assert.False(committed.WasKeyPressed(KeyCode.Enter));
        Assert.False(committed.WasKeyReleased(KeyCode.Enter));
        Assert.True(committed.WasKeyPressed(KeyCode.A));
        Assert.True(committed.WasKeyReleased(KeyCode.A));
        Assert.Equal("你", Assert.Single(committed.textInput));
        Assert.Equal(new[]
        {
            InputChangeKind.KeyPressed,
            InputChangeKind.KeyReleased,
            InputChangeKind.CompositionStarted,
            InputChangeKind.CompositionUpdated,
            InputChangeKind.TextCommitted
        }, committed.changes.Select(change => change.kind));
        input.ProcessEvent(new KeyPressedEvent(7, KeyCode.Enter));
        Assert.True(input.Capture(2).WasKeyPressed(KeyCode.Enter));
        Assert.Equal(5, committed.changes.Count);
    }

    [Fact]
    public void CompositionIsWindowOwnedAndFocusLossCancelsIt()
    {
        using var first = new EventInputBackend(1);
        using var second = new EventInputBackend(2);
        var composition = new TextCompositionEvent(1, new TextComposition("a😀b", 1, 2));
        first.ProcessEvent(composition);
        second.ProcessEvent(composition);
        InputSnapshot old = first.Capture(1);
        Assert.Equal(2, old.composition!.selectionLength);
        Assert.Null(second.Capture(1).composition);
        first.ProcessEvent(new WindowFocusChangedEvent(1, false));
        InputSnapshot lost = first.Capture(2);
        Assert.Null(lost.composition);
        Assert.Equal(new[] { InputChangeKind.CompositionCancelled, InputChangeKind.FocusLost }, lost.changes.Select(change => change.kind));
        Assert.Equal("a😀b", old.composition.text);
    }

    [Fact]
    public void TextOwnedKeyAfterCompositionEndNeverBecomesGameplayInput()
    {
        using var input = new EventInputBackend(1);
        input.ProcessEvent(new TextInputEvent(1, "你好"));
        input.ProcessEvent(new KeyPressedEvent(1, KeyCode.Enter, isTextInput: true));
        input.ProcessEvent(new KeyReleasedEvent(1, KeyCode.Enter, isTextInput: true));
        InputSnapshot snapshot = input.Capture(1);
        Assert.Empty(snapshot.keysPressed);
        Assert.Equal(InputChangeKind.TextCommitted, Assert.Single(snapshot.changes).kind);
    }

    [Fact]
    public void PointerTransitionsRetainTheirOwnPositionsAndPhysicalModifiers()
    {
        using var input = new EventInputBackend(1);
        input.ProcessEvent(new KeyPressedEvent(1, KeyCode.LeftCtrl, KeyModifier.Control, isTextInput: true));
        input.ProcessEvent(new MouseMovedEvent(1, 20f, 30f));
        input.ProcessEvent(new MouseButtonPressedEvent(1, MouseButton.Left));
        input.ProcessEvent(new MouseMovedEvent(1, 40f, 50f));
        input.ProcessEvent(new MouseButtonReleasedEvent(1, MouseButton.Left));
        InputSnapshot snapshot = input.Capture(1);
        Assert.Equal(20f, snapshot.changes[1].position.x);
        Assert.Equal(40f, snapshot.changes[3].position.x);
        Assert.All(snapshot.changes, change => Assert.Equal(KeyModifier.Control, change.modifiers));
    }

    [Fact]
    public void UnfocusedWindowsRejectKeysAndCompositionUntilFocusReturns()
    {
        using var input = new EventInputBackend(1);
        input.ProcessEvent(new WindowFocusChangedEvent(1, false));
        input.ProcessEvent(new KeyPressedEvent(1, KeyCode.Enter));
        input.ProcessEvent(new TextCompositionEvent(1, new TextComposition("ignored", 0, 0)));
        InputSnapshot unfocused = input.Capture(1);
        Assert.Empty(unfocused.keysPressed);
        Assert.Null(unfocused.composition);
        input.ProcessEvent(new WindowFocusChangedEvent(1, true));
        input.ProcessEvent(new KeyPressedEvent(1, KeyCode.Enter));
        Assert.True(input.Capture(2).WasKeyPressed(KeyCode.Enter));
    }

    [Fact]
    public void RetainedCollectionsCannotBeMutatedAndSelectionCannotSplitSurrogates()
    {
        List<KeyCode> keys = [KeyCode.A];
        List<string> text = ["old"];
        List<InputChange> changes = [new InputChange(InputChangeKind.TextCommitted, text: "old")];
        var snapshot = new InputSnapshot(1, keysPressed: keys, textInput: text, changes: changes);
        keys.Clear();
        text.Clear();
        changes.Clear();
        Assert.True(snapshot.WasKeyPressed(KeyCode.A));
        Assert.Equal("old", Assert.Single(snapshot.textInput));
        Assert.Single(snapshot.changes);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)snapshot.textInput)[0] = "changed");
        Assert.Throws<NotSupportedException>(() => ((IList<InputChange>)snapshot.changes).Clear());
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextComposition("😀", 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextComposition("😀", 0, 1));
    }
}
