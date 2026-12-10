using System;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal sealed class InspectorColorPicker : StackPanel
{
    private const double WIDTH = 244;
    private readonly ComboBox m_mode = new() { ItemsSource = new[] { "RGB", "HSB" }, SelectedIndex = 0 };
    private readonly TextBox[] m_channels = new TextBox[4];
    private readonly TextBlock[] m_labels = new TextBlock[4];
    private readonly TextBox m_hex = CreateInput("Hex");
    private readonly InspectorColorSurface m_spectrum;
    private readonly InspectorColorSurface m_hue;
    private readonly InspectorColorSurface m_alpha;
    private readonly InspectorColorSurface m_preview = new(InspectorColorSurfaceKind.Preview) { Width = 36, Height = 36, radius = 18 };
    private readonly Action<Color> m_changed;
    private HsvColor m_color;
    private TextBox? m_active;
    private string? m_activeBaseline;

    internal InspectorColorPicker(
        Color initial,
        Color[] recent,
        Action<Color> changed
    ) {
        Width = WIDTH;
        Spacing = 8;
        Focusable = true;
        m_color = initial.ToHsv();
        m_changed = changed;
        m_spectrum = new InspectorColorSurface(InspectorColorSurfaceKind.Spectrum)
        {
            Height = WIDTH,
            sampled = (
                s,
                y
            ) => Change(new HsvColor(m_color.A, m_color.H, s, 1 - y))
        };
        m_hue = new InspectorColorSurface(InspectorColorSurfaceKind.Hue)
        {
            Height = 14,
            sampled = (
                h,
                _
            ) => Change(new HsvColor(m_color.A, h * 359.999, m_color.S, m_color.V))
        };
        m_alpha = new InspectorColorSurface(InspectorColorSurfaceKind.Alpha)
        {
            Height = 14,
            sampled = (
                a,
                _
            ) => Change(new HsvColor(a, m_color.H, m_color.S, m_color.V))
        };
        AutomationProperties.SetName(m_spectrum, "Saturation and brightness");
        AutomationProperties.SetName(m_hue, "Hue");
        AutomationProperties.SetName(m_alpha, "Opacity");
        Children.Add(m_spectrum);

        var sliders = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { m_hue, m_alpha } };
        var previews = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 9 };
        previews.Children.Add(m_preview);
        previews.Children.Add(sliders);
        Grid.SetColumn(sliders, 1);
        Children.Add(previews);

        var fields = new Grid { ColumnDefinitions = new ColumnDefinitions("62,*,*,*,*"), ColumnSpacing = 5 };
        m_mode.Classes.Add("inspector-color-input");
        m_mode.VerticalAlignment = VerticalAlignment.Bottom;
        AutomationProperties.SetName(m_mode, "Color model");
        fields.Children.Add(m_mode);
        for (int i = 0; i < m_channels.Length; i++)
        {
            var caption = new TextBlock { Classes = { "inspector-color-caption" } };
            TextBox channel = CreateInput(string.Empty);
            m_labels[i] = caption;
            m_channels[i] = channel;
            Watch(channel);
            var column = new StackPanel { Spacing = 2, Children = { caption, channel } };
            fields.Children.Add(column);
            Grid.SetColumn(column, i + 1);
        }
        Children.Add(fields);
        m_mode.SelectionChanged += (
            _,
            _
        ) => Refresh();

        Watch(m_hex);
        var hexRow = new Grid { ColumnDefinitions = new ColumnDefinitions("62,*"), ColumnSpacing = 5 };
        hexRow.Children.Add(new TextBlock { Text = "Hex", VerticalAlignment = VerticalAlignment.Center });
        hexRow.Children.Add(m_hex);
        Grid.SetColumn(m_hex, 1);
        Children.Add(hexRow);

        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        var captionRow = new TextBlock { Text = "Recent", Classes = { "inspector-color-caption" } };
        Children.Add(captionRow);
        Children.Add(swatches);
        if (recent.Length == 0)
        {
            swatches.Children.Add(new TextBlock { Text = "No recent colors", Classes = { "inspector-color-caption" } });
        }
        foreach (Color color in recent)
        {
            var surface = new InspectorColorSurface(InspectorColorSurfaceKind.Preview) { Width = 20, Height = 17 };
            surface.SetColor(color.ToHsv());
            var swatch = new Button { Classes = { "inspector-color-recent" }, Content = surface };
            AutomationProperties.SetName(swatch, Hex(color));
            swatch.Click += (
                _,
                _
            ) => Change(color.ToHsv());
            swatches.Children.Add(swatch);
        }
        Refresh();
    }

    internal bool isModeOpen => m_mode.IsDropDownOpen;

    internal bool AcceptText() => m_active is null || ApplyText(m_active);

    internal static string Hex(Color color)
        => color.A == byte.MaxValue
           ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
           : $"#{color.R:X2}{color.G:X2}{color.B:X2}{color.A:X2}";

    internal static bool TryParseHex(
        string value,
        byte alpha,
        out Color color
    ) {
        string digits = value.Trim().TrimStart('#');
        if (digits.Length is 6 or 8 && uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint number))
        {
            if (digits.Length == 8)
            {
                alpha = (byte)number;
                number >>= 8;
            }
            color = Color.FromArgb(alpha, (byte)(number >> 16), (byte)(number >> 8), (byte)number);
            return true;
        }
        color = default;
        return false;
    }

    private void Watch(TextBox input)
    {
        input.GotFocus += (
            _,
            _
        ) =>
        {
            m_active = input;
            m_activeBaseline = input.Text;
        };
        input.LostFocus += (
            _,
            _
        ) =>
        {
            if (m_active == input)
            {
                ApplyText(input);
                m_active = null;
                Refresh();
            }
        };
    }

    private bool ApplyText(TextBox input)
    {
        if (input.Text == m_activeBaseline)
        {
            return true;
        }
        Color rgb = m_color.ToRgb();
        if (input == m_hex)
        {
            if (!TryParseHex(input.Text ?? string.Empty, rgb.A, out Color parsed))
            {
                return false;
            }
            Change(parsed.ToHsv());
        }
        else
        {
            if (!double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || !double.IsFinite(value)
            ) {
                return false;
            }
            int channel = Array.IndexOf(m_channels, input);
            if (channel == 3)
            {
                Change(new HsvColor(Math.Clamp(value / 100, 0, 1), m_color.H, m_color.S, m_color.V));
            }
            else if (m_mode.SelectedIndex == 1)
            {
                Change(
                    new HsvColor(
                        m_color.A,
                        channel == 0 ? Math.Clamp(value, 0, 360) : m_color.H,
                        channel == 1 ? Math.Clamp(value / 100, 0, 1) : m_color.S,
                        channel == 2 ? Math.Clamp(value / 100, 0, 1) : m_color.V
                    )
                );
            }
            else
            {
                byte component = (byte)Math.Round(Math.Clamp(value, 0, 255));
                Change(
                    Color.FromArgb(
                        rgb.A,
                        channel == 0 ? component : rgb.R,
                        channel == 1 ? component : rgb.G,
                        channel == 2 ? component : rgb.B
                    ).ToHsv()
                );
            }
        }
        m_activeBaseline = input.Text;
        return true;
    }

    private void Change(HsvColor color)
    {
        Color previous = m_color.ToRgb();
        m_color = color;
        Refresh();
        Color current = color.ToRgb();
        if (current != previous)
        {
            m_changed(current);
        }
    }

    private void Refresh()
    {
        m_spectrum.SetColor(m_color);
        m_hue.SetColor(m_color);
        m_alpha.SetColor(m_color);
        m_preview.SetColor(m_color);
        bool hsb = m_mode.SelectedIndex == 1;
        Color rgb = m_color.ToRgb();
        string[] names = hsb ? ["H°", "S%", "B%", "A%"] : ["R", "G", "B", "A%"];
        double[] values = hsb
                          ? [m_color.H, 100 * m_color.S, 100 * m_color.V, 100 * m_color.A]
                          : [rgb.R, rgb.G, rgb.B, 100 * m_color.A];
        for (int i = 0; i < names.Length; i++)
        {
            m_labels[i].Text = names[i];
            AutomationProperties.SetName(m_channels[i], names[i]);
            if (m_channels[i] != m_active)
            {
                m_channels[i].Text = values[i].ToString("0.#", CultureInfo.InvariantCulture);
            }
        }
        if (m_hex != m_active)
        {
            m_hex.Text = Hex(rgb);
        }
    }

    private static TextBox CreateInput(string name)
    {
        var input = new TextBox { Classes = { "inspector-color-input" }, TextAlignment = TextAlignment.Center };
        AutomationProperties.SetName(input, name);
        return input;
    }
}
