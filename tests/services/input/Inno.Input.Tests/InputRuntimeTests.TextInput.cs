using System;
using Xunit;
using Inno.Adapter.Input;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Input.Runtime;

namespace Inno.Input.Tests;

public sealed partial class InputRuntimeTests
{
    [Fact]
    public void LosingWindowFocusCancelsCompositionAndKeepsTheTextOwnerUsable()
    {
        using var source = new EventInputSource(1, supportsTextInput: true);
        using var runtime = new InputRuntime(source.CreateBackend(), new IdentityAllocator(), new EventDispatcher());
        runtime.Attach();
        source.ProcessEvent(new WindowFocusChangedEvent(1, true));
        var area = new TextInputArea(0, 0, 1, 18);
        using TextInputSession text = runtime.BeginTextInput(area);
        source.ProcessEvent(new TextCompositionEvent(1, new TextComposition("ni")));
        runtime.BeginFrame(default);
        Assert.NotNull(runtime.snapshot.composition);
        runtime.EndFrame(default);

        source.ProcessEvent(new WindowFocusChangedEvent(1, false));
        runtime.BeginFrame(default);
        Assert.Null(runtime.snapshot.composition);
        Assert.Contains(runtime.snapshot.changes, change => change.kind == InputChangeKind.CompositionCancelled);
        runtime.EndFrame(default);

        source.ProcessEvent(new WindowFocusChangedEvent(1, true));
        text.Update(area);
        source.ProcessEvent(new TextInputEvent(1, "你"));
        runtime.BeginFrame(default);
        Assert.Equal(text.identity.runtimeIdentity, source.textInputRequest!.owner);
        Assert.Equal("你", Assert.Single(runtime.snapshot.textInput));
        runtime.EndFrame(default);
    }

    [Fact]
    public void TextEntryUsesTheCurrentSessionAndRetiresWithItsOwner()
    {
        using var firstSource = new EventInputSource(1, supportsTextInput: true);
        using var secondSource = new EventInputSource(2, supportsTextInput: true);
        using var first = new InputRuntime(firstSource.CreateBackend(), new IdentityAllocator(), new EventDispatcher());
        using var second = new InputRuntime(secondSource.CreateBackend(), new IdentityAllocator(), new EventDispatcher());
        first.Attach();
        second.Attach();
        var area = new TextInputArea(12f, 34f, 1f, 18f);
        first.BeginFrame(default);
        TextInputSession request = Input.BeginTextInput(area);
        Assert.Equal(area, firstSource.textInputRequest!.area);
        Assert.Equal(request.identity.runtimeIdentity, firstSource.textInputRequest.owner);
        Assert.Null(secondSource.textInputRequest);
        Assert.Throws<InvalidOperationException>(() => Input.BeginTextInput(area));
        request.Update(new TextInputArea(20f, 34f, 1f, 18f));
        Assert.Equal(20f, firstSource.textInputRequest!.area.x);
        first.EndFrame(default);
        first.Dispose();
        Assert.Null(firstSource.textInputRequest);
        Assert.Throws<ObjectDisposedException>(() => request.Update(area));
        request.Dispose();
        Assert.Null(request.identity.runtimeIdentity);
        using TextInputSession other = second.BeginTextInput(area);
        Assert.Equal(area, secondSource.textInputRequest!.area);
    }

    [Fact]
    public void UnsupportedTextEntryAndCompetingSourceOwnersFailExplicitly()
    {
        var area = new TextInputArea(0f, 0f, 1f, 12f);
        using var unsupportedSource = new EventInputSource(1);
        using var unsupported = new InputRuntime(unsupportedSource.CreateBackend(), new IdentityAllocator(), new EventDispatcher());
        unsupported.Attach();
        Assert.Throws<NotSupportedException>(() => unsupported.BeginTextInput(area));
        Assert.Null(unsupportedSource.textInputRequest);
        using var shared = new EventInputSource(1, supportsTextInput: true);
        using IInputBackend first = shared.CreateBackend();
        using IInputBackend second = shared.CreateBackend();
        var identities = new IdentityAllocator();
        var firstOwner = new TextOwner();
        var secondOwner = new TextOwner();
        identities.Register(firstOwner);
        identities.Register(secondOwner);
        var firstRequest = new TextInputRequest(firstOwner.identity.runtimeIdentity!.Value, area);
        var secondRequest = new TextInputRequest(secondOwner.identity.runtimeIdentity!.Value, area);
        first.SetTextInput(firstRequest);
        second.SetTextInput(secondRequest);
        Assert.Throws<InvalidOperationException>(() => _ = shared.textInputRequest);
        second.SetTextInput(null);
        Assert.Equal(firstRequest, shared.textInputRequest);
        shared.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.SetTextInput(firstRequest));
        first.SetTextInput(null);
    }

    private sealed class TextOwner : IdentityObject;
}
