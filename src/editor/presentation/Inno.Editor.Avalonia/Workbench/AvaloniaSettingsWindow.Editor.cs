using Avalonia.Automation;
using Avalonia.Controls;
using Inno.Editor.Settings;
using Inno.Editor.SettingsEditing;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaSettingsWindow
{
    private Control? CreateEditorField(SettingsField field)
    {
        if (field.editor is not { } definition)
        {
            return null;
        }
        EditorSettingObject value = m_session.GetValue(definition);
        Control? control = definition switch
        {
            VerticalSyncSetting => Check(VerticalSyncSetting.Get(value), enabled =>
            {
                VerticalSyncSetting.Set(value, enabled);
                m_session.UpdateDirty(field);
            }),
            ClearConsoleOnPlaySetting => Check(ClearConsoleOnPlaySetting.Get(value), enabled =>
            {
                ClearConsoleOnPlaySetting.Set(value, enabled);
                m_session.UpdateDirty(field);
            }),
            MaximumFrameRateSetting => CreateFrameRateField(field, value),
            _ => null
        };
        if (control is not null)
        {
            AutomationProperties.SetName(control, field.label);
        }
        return control;
    }

    private NumericUpDown CreateFrameRateField(
        SettingsField field,
        EditorSettingObject value
    ) {
        var control = new NumericUpDown
        {
            Minimum = 0,
            Maximum = MaximumFrameRateSetting.C_LIMIT,
            Value = MaximumFrameRateSetting.Get(value),
            Increment = 1,
            FormatString = "0"
        };
        control.ValueChanged += (
            _,
            args
        ) =>
        {
            if (args.NewValue is decimal rate)
            {
                MaximumFrameRateSetting.Set(value, (int)rate);
                m_session.UpdateDirty(field);
                UpdateButtons();
            }
        };
        return control;
    }
}
