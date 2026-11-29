namespace Inno.Core.Input;

/// <summary>
/// Physical positions in the standard gamepad protocol, independent of vendor button labels.
/// Stick axes range from -1 to 1; triggers range from 0 to 1; buttons are 0 or 1.
/// Positive X points right and positive Y points down.
/// </summary>
public enum GamepadControl
{
    /// <summary>
    /// The LeftX control.
    /// </summary>
    LeftX,
    /// <summary>
    /// The LeftY control.
    /// </summary>
    LeftY,
    /// <summary>
    /// The RightX control.
    /// </summary>
    RightX,
    /// <summary>
    /// The RightY control.
    /// </summary>
    RightY,
    /// <summary>
    /// The LeftTrigger control.
    /// </summary>
    LeftTrigger,
    /// <summary>
    /// The RightTrigger control.
    /// </summary>
    RightTrigger,
    /// <summary>
    /// The South control.
    /// </summary>
    South,
    /// <summary>
    /// The East control.
    /// </summary>
    East,
    /// <summary>
    /// The West control.
    /// </summary>
    West,
    /// <summary>
    /// The North control.
    /// </summary>
    North,
    /// <summary>
    /// The Back control.
    /// </summary>
    Back,
    /// <summary>
    /// The Guide control.
    /// </summary>
    Guide,
    /// <summary>
    /// The Start control.
    /// </summary>
    Start,
    /// <summary>
    /// The LeftStick control.
    /// </summary>
    LeftStick,
    /// <summary>
    /// The RightStick control.
    /// </summary>
    RightStick,
    /// <summary>
    /// The LeftShoulder control.
    /// </summary>
    LeftShoulder,
    /// <summary>
    /// The RightShoulder control.
    /// </summary>
    RightShoulder,
    /// <summary>
    /// The DPadUp control.
    /// </summary>
    DPadUp,
    /// <summary>
    /// The DPadDown control.
    /// </summary>
    DPadDown,
    /// <summary>
    /// The DPadLeft control.
    /// </summary>
    DPadLeft,
    /// <summary>
    /// The DPadRight control.
    /// </summary>
    DPadRight,
    /// <summary>
    /// The Misc1 control.
    /// </summary>
    Misc1,
    /// <summary>
    /// The RightPaddle1 control.
    /// </summary>
    RightPaddle1,
    /// <summary>
    /// The LeftPaddle1 control.
    /// </summary>
    LeftPaddle1,
    /// <summary>
    /// The RightPaddle2 control.
    /// </summary>
    RightPaddle2,
    /// <summary>
    /// The LeftPaddle2 control.
    /// </summary>
    LeftPaddle2,
    /// <summary>
    /// The Touchpad control.
    /// </summary>
    Touchpad,
    /// <summary>
    /// The Misc2 control.
    /// </summary>
    Misc2,
    /// <summary>
    /// The Misc3 control.
    /// </summary>
    Misc3,
    /// <summary>
    /// The Misc4 control.
    /// </summary>
    Misc4,
    /// <summary>
    /// The Misc5 control.
    /// </summary>
    Misc5,
    /// <summary>
    /// The Misc6 control.
    /// </summary>
    Misc6
}
