using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Adapter.Storage;
using Inno.Core.Input;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Input.Runtime;

namespace Inno.Input.Tests;

public sealed partial class InputRuntimeTests
{
    [Fact]
    public async Task PlayerOverridesRoundTripWithoutModifyingTheirAuthoredProfile()
    {
        using var modules = new ModuleHost(new ModuleHostOptions
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(InputPlayerBindings).Assembly)
        });
        using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
        using var serialization = new SerializationRegistry(types, new ReflectionSerializationMetadataSource());
        using var storage = new TransientApplicationStorage();
        InputActionProfile authored = Profile(new InputActionDefinition
        {
            id = "jump",
            bindings =
            [
                new InputActionBinding
                {
                    id = "primary",
                    deviceID = InputActionBinding.KEYBOARD_ID,
                    controlID = nameof(KeyCode.Space)
                }
            ]
        });
        List<string> messages = [];
        Assert.Same(authored, await InputPlayerBindings.LoadAsync(storage, serialization, authored, messages.Add));
        var assignment = new InputPlayerBindings.Assignment
        {
            actionID = "jump",
            bindingID = "primary",
            deviceID = InputActionBinding.KEYBOARD_ID,
            controlID = nameof(KeyCode.Enter)
        };
        await InputPlayerBindings.SaveAsync(storage, serialization, authored, [assignment]);
        assignment.controlID = nameof(KeyCode.A);
        Assert.Throws<InvalidOperationException>(
            () => InputPlayerBindings.SaveAsync(storage, serialization, authored, [assignment, assignment])
        );
        InputActionProfile merged = await InputPlayerBindings.LoadAsync(storage, serialization, authored, messages.Add);
        Assert.Equal(nameof(KeyCode.Space), authored.maps[0].actions[0].bindings[0].controlID);
        Assert.Equal(nameof(KeyCode.Enter), merged.maps[0].actions[0].bindings[0].controlID);
        Assert.Empty(messages);

        authored.maps[0].actions[0].bindings[0].id = "different";
        merged = await InputPlayerBindings.LoadAsync(storage, serialization, authored, messages.Add);
        Assert.Equal(nameof(KeyCode.Space), merged.maps[0].actions[0].bindings[0].controlID);
        Assert.Contains("jump/primary", Assert.Single(messages));
    }
}
