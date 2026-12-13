using System;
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
            VerticalSyncSetting => Check(m_verticalSyncSetting.Get(value), enabled =>
            {
                m_verticalSyncSetting.Set(value, enabled);
                m_session.UpdateDirty(field);
            }),
            ClearConsoleOnPlaySetting => Check(m_clearConsoleOnPlaySetting.Get(value), enabled =>
            {
                m_clearConsoleOnPlaySetting.Set(value, enabled);
                m_session.UpdateDirty(field);
            }),
            MaximumFrameRateSetting => CreateIntegerField(
                field,
                m_maximumFrameRateSetting.Get(value),
                MaximumFrameRateSetting.LIMIT,
                rate => m_maximumFrameRateSetting.Set(value, rate)
            ),
            CodeAnalysisDelaySetting => CreateIntegerField(
                field,
                m_codeAnalysisDelaySetting.Get(value),
                CodeAnalysisDelaySetting.LIMIT,
                milliseconds => m_codeAnalysisDelaySetting.Set(value, milliseconds)
            ),
            _ => null
        };
        if (control is not null)
        {
            AutomationProperties.SetName(control, field.label);
        }
        return control;
    }

    private NumericUpDown CreateIntegerField(
        SettingsField field,
        int value,
        int maximum,
        Action<int> update
    ) {
        var control = new NumericUpDown
        {
            Minimum = 0,
            Maximum = maximum,
            Value = value,
            Increment = 1,
            FormatString = "0"
        };
        control.ValueChanged += (
            _,
            args
        ) =>
        {
            if (args.NewValue is decimal current)
            {
                update((int)current);
                m_session.UpdateDirty(field);
                UpdateButtons();
            }
        };
        return control;
    }
}
