using Inno.Core.Input;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Storage;

namespace Inno.Editor.Application.Tests;

[StableTypeID("97b0eea1-4cde-4279-b73e-16fd24ffb19e")]
public sealed class PreviewCounterSystem : GameSystem
{
    [SerializableProperty]
    public int count { get; set; }

    public int previousSave { get; private set; } = -1;
    public bool destroyed { get; private set; }
    public bool keyDown { get; private set; }

    protected override void OnUpdate()
    {
        keyDown = Inno.Input.Input.IsKeyDown(KeyCode.A);
        var key = new StorageKey("preview/counter");
        byte[]? previous = Storage.Storage.ReadAsync(key).GetAwaiter().GetResult();
        previousSave = previous is null ? -1 : previous[0];
        count++;
        Storage.Storage.WriteAsync(key, new byte[] { (byte)count }).GetAwaiter().GetResult();
    }

    protected override void OnDestroy() => destroyed = true;
}
