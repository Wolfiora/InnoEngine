using System;
using Avalonia;
using Avalonia.Styling;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaTheme(Application? application)
{
    private Application? m_application = application;

    internal bool available => m_application is not null;

    internal bool isLight
    {
        get => m_application?.RequestedThemeVariant == ThemeVariant.Light;
        set
        {
            if (m_application is null)
            {
                throw new InvalidOperationException("The desktop presentation is unavailable.");
            }
            m_application.RequestedThemeVariant = value ? ThemeVariant.Light : ThemeVariant.Dark;
        }
    }

    internal void Retire() => m_application = null;
}
