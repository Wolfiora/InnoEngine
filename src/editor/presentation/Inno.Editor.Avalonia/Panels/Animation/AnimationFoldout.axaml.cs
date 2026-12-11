using Avalonia.Automation;
using Avalonia.Controls;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationFoldout : UserControl
{
    internal AnimationFoldout(
        string title,
        Control body
    ) {
        InitializeComponent();
        HeaderButton.Content = title;
        AutomationProperties.SetName(HeaderButton, title);
        BodyHost.Child = body;
    }
}
