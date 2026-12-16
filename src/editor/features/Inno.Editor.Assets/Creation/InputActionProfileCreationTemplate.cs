using Inno.Core.Input;
using Inno.Input;

namespace Inno.Editor.Assets;

[AssetCreationMenu("inno.input.profile", "Input/Action Profile", ".iasset", "Input Actions")]
internal sealed class InputActionProfileCreationTemplate : AssetCreationTemplate<InputActionProfile>
{
    /// <inheritdoc/>
    protected override InputActionProfile CreateAsset()
        => new()
    {
        maps =
        [
            new InputActionMap
            {
                id = "gameplay",
                actions =
                [
                    new InputActionDefinition
                    {
                        id = "confirm",
                        bindings =
                        [
                            new InputActionBinding
                            {
                                id = "keyboard",
                                deviceID = InputActionBinding.KEYBOARD_ID,
                                controlID = nameof(KeyCode.Enter)
                            },
                            new InputActionBinding
                            {
                                id = "gamepad",
                                deviceID = Gamepad.TYPE_ID,
                                controlID = nameof(GamepadControl.South)
                            }
                        ]
                    }
                ]
            }
        ]
    };
}
