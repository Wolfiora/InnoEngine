using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Inno.Assets.Pipeline;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaAssetEditor : UserControl
{
    private readonly Func<AssetEditorInput, CancellationToken, Task<AssetEditorPage>> m_edit;
    private readonly Func<Guid, string, byte[]?> m_image;
    private readonly AvaloniaFormFields m_fields;
    private readonly Func<Guid>? m_revision;
    private readonly Func<string, Control>? m_property;
    private readonly Dictionary<(Guid asset, string output), Bitmap> m_images = [];
    private readonly List<AssetEditorInput> m_inputs = [];
    private readonly List<Row> m_rows = [];
    private readonly StackPanel m_content = new() { Spacing = 4 };

    private readonly TextBlock m_error = new()
    {
        Classes = { "inspector-validation" },
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false
    };

    private readonly DispatcherTimer m_timer = new() { Interval = TimeSpan.FromSeconds(1d / 30) };
    private CancellationTokenSource? m_lifetime;
    private long m_lastFrame;
    private Guid m_lastRevision;
    private bool m_playing;
    private bool m_presenting;
    private bool m_busy;

    internal AvaloniaAssetEditor(
        Func<AssetEditorInput, CancellationToken, Task<AssetEditorPage>> edit,
        Func<Guid, string, byte[]?> image,
        Func<DragEventArgs, Guid?> resolveAssetDrag,
        Func<Guid>? revision = null,
        Func<string, Control>? property = null
    ) {
        m_edit = edit;
        m_image = image;
        m_fields = new AvaloniaFormFields(resolveAssetDrag);
        m_revision = revision;
        m_property = property;
        Content = new StackPanel { Children = { m_error, m_content } };
        m_timer.Tick += (
            _,
            _
        ) =>
        {
            if (!IsEffectivelyVisible)
            {
                m_lastFrame = Stopwatch.GetTimestamp();
                return;
            }
            if (m_busy)
            {
                return;
            }
            try
            {
                if (m_playing || m_revision?.Invoke() != m_lastRevision)
                {
                    RequestRefresh();
                }
            }
            catch (Exception error) when (
                error is InvalidOperationException or IOException or UnauthorizedAccessException or KeyNotFoundException
            )
            {
                ReportError(error);
            }
        };
        SizeChanged += (
            _,
            args
        ) =>
        {
            if (args.WidthChanged)
            {
                RequestRefresh();
            }
        };
    }

    internal bool groupHeadings { get; init; }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
    {
        base.OnAttachedToVisualTree(args);
        m_lifetime = new CancellationTokenSource();
        RequestRefresh();
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
    {
        CancellationTokenSource? lifetime = m_lifetime;
        m_lifetime = null;
        m_timer.Stop();
        m_playing = false;
        m_inputs.Clear();
        lifetime?.Cancel();
        lifetime?.Dispose();
        foreach (Bitmap bitmap in m_images.Values)
        {
            bitmap.Dispose();
        }
        m_images.Clear();
        m_rows.Clear();
        m_content.Children.Clear();
        base.OnDetachedFromVisualTree(args);
    }

    internal void RequestRefresh() => Enqueue(new AssetEditorInput());

    private void ReportError(Exception error)
    {
        m_playing = false;
        m_timer.Stop();
        m_error.Text = error.Message;
        m_error.IsVisible = true;
    }

    private void Enqueue(AssetEditorInput input)
    {
        if (m_lifetime is null || m_presenting && input.phase is not ("release" or "cancel"))
        {
            return;
        }
        // Collapse redundant redraws and cumulative drag samples without crossing an input boundary.
        if (m_inputs.Count > 0 && m_inputs[^1].control == input.control
            && (
                input.control.Length == 0
                || input.phase == "drag" && m_inputs[^1].phase == "drag" && input.path.Length == 0 && m_inputs[^1].path.Length == 0
            )
        ) {
            m_inputs[^1] = input;
        }
        else
        {
            m_inputs.Add(input);
        }
        if (!m_busy)
        {
            m_busy = true;
            Dispatcher.UIThread.Post(() => _ = ProcessInputsAsync());
        }
    }

    private async Task ProcessInputsAsync()
    {
        try
        {
            while (m_inputs.Count > 0 && m_lifetime is not null)
            {
                CancellationToken token = m_lifetime.Token;
                AssetEditorInput input = m_inputs[0];
                m_inputs.RemoveAt(0);
                long now = Stopwatch.GetTimestamp();
                float elapsed = m_playing ? (float)Stopwatch.GetElapsedTime(m_lastFrame, now).TotalSeconds : 0;
                m_lastFrame = now;
                try
                {
                    if (!m_playing && input.control.Length == 0 && m_revision is not null)
                    {
                        m_lastRevision = m_revision();
                    }
                    AssetEditorInput sample = input with
                    {
                        width = Bounds.Width > 0 ? (float)Bounds.Width : input.width,
                        elapsed = elapsed
                    };
                    AssetEditorPage page = await m_edit(sample, token);
                    if (token.IsCancellationRequested)
                    {
                        continue;
                    }
                    if (input.control.Length > 0 && input.phase is not ("press" or "drag"))
                    {
                        // Show in-progress strokes immediately. Other controls refresh from their committed value.
                        if (m_inputs.Count == 0)
                        {
                            m_inputs.Add(new AssetEditorInput());
                        }
                        continue;
                    }
                    m_presenting = true;
                    Present(page.items);
                    m_error.IsVisible = false;
                    if (m_playing && !page.playing)
                    {
                        m_lastRevision = m_revision?.Invoke() ?? Guid.Empty;
                    }
                    m_playing = page.playing;
                    m_timer.Interval = m_playing ? TimeSpan.FromSeconds(1d / 30) : TimeSpan.FromMilliseconds(200);
                    m_timer.IsEnabled = m_playing || m_revision is not null;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    if (!token.IsCancellationRequested)
                    {
                        ReportError(error);
                        foreach (Row row in m_rows)
                        {
                            row.submitted = null;
                        }
                        if (m_revision is not null)
                        {
                            m_timer.Interval = TimeSpan.FromMilliseconds(200);
                            m_timer.Start();
                        }
                    }
                }
                finally
                {
                    m_presenting = false;
                }
            }
        }
        finally
        {
            m_busy = false;
        }
    }

    private void Present(AssetEditorItem[] items)
    {
        var images = new HashSet<(Guid asset, string output)>();
        foreach (AssetEditorItem item in items)
        {
            (Guid asset, string output) key = (item.assetID, item.value);
            if (item.kind == "image" && images.Add(key)
                && !m_images.ContainsKey(key) && m_image(item.assetID, item.value) is { Length: > 0 } bytes
            ) {
                using var stream = new MemoryStream(bytes, writable: false);
                m_images.Add(key, new Bitmap(stream));
            }
        }
        int index = 0;
        int rootIndex = 0;
        int fieldIndex = 0;
        StackPanel fields = m_content;
        for (int i = 0; i < items.Length; i++)
        {
            AssetEditorItem item = items[i];
            Row row = GetRow(index++, item);
            if (row.group is { } group)
            {
                fields = group;
                fieldIndex = 0;
            }
            StackPanel parent = row.group is null ? fields : m_content;
            int position = parent == m_content ? rootIndex++ : fieldIndex++;
            if (row.view.Parent != parent)
            {
                (row.view.Parent as StackPanel)?.Children.Remove(row.view);
                parent.Children.Insert(position, row.view);
            }
            else if (parent.Children[position] != row.view)
            {
                parent.Children.Move(parent.Children.IndexOf(row.view), position);
            }
            if (row.field is Drawing drawing)
            {
                int end = Array.FindIndex(items, i + 1, static next => next.kind == "end");
                if (end < 0)
                {
                    throw new InvalidDataException("An asset editor canvas is missing its end marker.");
                }
                drawing.Present(item, items[(i + 1)..end]);
                i = end;
            }
            else
            {
                UpdateRow(row, item);
            }
        }
        while (m_rows.Count > index)
        {
            Control retired = m_rows[index].view;
            (retired.Parent as StackPanel)?.Children.Remove(retired);
            m_rows.RemoveAt(index);
        }
        foreach ((Guid asset, string output) retired in m_images.Keys.Where(id => !images.Contains(id)).ToArray())
        {
            m_images[retired].Dispose();
            m_images.Remove(retired);
        }
    }

    private Row GetRow(
        int index,
        AssetEditorItem item
    ) {
        // Keep the same native control across frame changes, including the pointer capture owner.
        int previous = m_rows.FindIndex(index, row => row.item.kind == item.kind && row.item.id == item.id);
        if (previous == index)
        {
            return m_rows[index];
        }
        Row row;
        if (previous < 0)
        {
            row = CreateRow(item);
        }
        else
        {
            row = m_rows[previous];
            m_rows.RemoveAt(previous);
        }
        m_rows.Insert(index, row);
        return row;
    }

    private Row CreateRow(AssetEditorItem item)
    {
        Control field = item.kind switch
        {
            "property" when m_property is not null => new ContentControl(),
            "heading" => AvaloniaInspectorControls.CreateDocumentHeading(item.label),
            "label" => new TextBlock { TextWrapping = TextWrapping.Wrap },
            "button" => new Button { HorizontalAlignment = HorizontalAlignment.Stretch },
            "number" or "text" => new TextBox(),
            "slider" => new Slider(),
            "toggle" => new CheckBox(),
            "choice" or "asset" => new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch },
            "image" => new Image { Stretch = Stretch.Uniform },
            "canvas" => new Drawing(m_images, Enqueue),
            _ => throw new InvalidDataException($"Unknown asset editor field '{item.kind}'.")
        };
        TextBlock? label = null;
        Control view = field switch
        {
            TextBox or CheckBox or Slider or ComboBox => AvaloniaInspectorControls.CreatePropertyRow(
                item.label,
                field,
                configureLabel: caption => label = caption
            ),
            Drawing => new Viewbox { Child = field, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly },
            _ => field
        };
        StackPanel? group = null;
        if (groupHeadings && item.kind == "heading")
        {
            group = new StackPanel { Classes = { "inspector-group-fields" } };
            view = AvaloniaInspectorControls.CreatePropertyGroup(field, group);
        }
        var row = new Row(item, field, view, label) { group = group };
        switch (field)
        {
            case CheckBox check:
                check.IsCheckedChanged += (
                    _,
                    _
                ) => Enqueue(new AssetEditorInput(item.id, check.IsChecked == true ? "true" : "false"));
                break;
            case Button button:
                button.Click += (
                    _,
                    _
                ) => Enqueue(new AssetEditorInput(item.id, "click", reference: row.item.assetID));
                break;
            case Slider slider:
                bool dragging = false;
                bool canceled = false;
                void SendValue(string? phase)
                {
                    string value = slider.Value.ToString("R", CultureInfo.InvariantCulture);
                    Enqueue(new AssetEditorInput(item.id, value) { phase = phase });
                }
                slider.AddHandler(PointerPressedEvent, (
                    _,
                    args
                ) =>
                {
                    if (args.GetCurrentPoint(slider).Properties.IsLeftButtonPressed)
                    {
                        canceled = false;
                        dragging = true;
                        SendValue("press");
                    }
                }, RoutingStrategies.Tunnel, handledEventsToo: true);
                slider.AddHandler(PointerReleasedEvent, (
                    _,
                    _
                ) =>
                {
                    if (dragging)
                    {
                        dragging = false;
                        SendValue("release");
                    }
                    canceled = false;
                }, RoutingStrategies.Tunnel, handledEventsToo: true);
                slider.KeyDown += (
                    _,
                    args
                ) =>
                {
                    if (dragging && args.Key == Key.Escape)
                    {
                        canceled = true;
                        dragging = false;
                        SendValue("cancel");
                        args.Handled = true;
                    }
                };
                slider.AddHandler(PointerCaptureLostEvent, (
                    _,
                    _
                ) =>
                {
                    if (dragging)
                    {
                        dragging = false;
                        SendValue("cancel");
                    }
                    canceled = false;
                }, handledEventsToo: true);
                slider.ValueChanged += (
                    _,
                    _
                ) =>
                {
                    if (!canceled)
                    {
                        SendValue(dragging ? "drag" : null);
                    }
                };
                break;
            case TextBox text:
                BindText(row, text);
                break;
            case ComboBox picker:
                if (item.kind == "asset")
                {
                    m_fields.BindAssetDrop(picker, id => Array.IndexOf(row.item.choices ?? [], id), RequestRefresh);
                    picker.DropDownOpened += (
                        _,
                        _
                    ) => RequestRefresh();
                }
                picker.SelectionChanged += (
                    _,
                    _
                ) =>
                {
                    int index = picker.SelectedIndex;
                    if (index >= 0 && !m_presenting)
                    {
                        Guid reference = row.item.choices is { } choices && index < choices.Length ? choices[index] : default;
                        Enqueue(new AssetEditorInput(item.id, index.ToString(CultureInfo.InvariantCulture), reference: reference));
                    }
                };
                break;
        }
        return row;
    }

    private void BindText(
        Row row,
        TextBox text
    ) {
        void Commit()
        {
            string value = text.Text ?? string.Empty;
            if (m_presenting || value == row.item.value || value == row.submitted)
            {
                return;
            }
            if (row.item.kind == "number")
            {
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                    || !double.IsFinite(number)
                ) {
                    text.Classes.Set("invalid", true);
                    return;
                }
                if (row.item.bounds is [float minimum, float maximum])
                {
                    number = Math.Clamp(number, minimum, maximum);
                }
                value = number.ToString("R", CultureInfo.InvariantCulture);
                text.Text = value;
            }
            text.Classes.Set("invalid", false);
            row.submitted = value;
            Enqueue(new AssetEditorInput(row.item.id, value));
        }
        text.LostFocus += (
            _,
            _
        ) => Commit();
        text.KeyDown += (
            _,
            args
        ) =>
        {
            if (args.Key == Key.Enter)
            {
                Commit();
                args.Handled = true;
            }
            else if (args.Key == Key.Escape)
            {
                text.Text = row.item.value;
                text.Classes.Set("invalid", false);
                args.Handled = true;
            }
        };
    }

    private void UpdateRow(
        Row row,
        AssetEditorItem item
    ) {
        AssetEditorItem previous = row.item;
        row.item = item;
        if (row.group is null)
        {
            row.view.IsEnabled = item.enabled;
        }
        else
        {
            row.field.IsEnabled = item.enabled;
        }
        if (row.label is not null && row.label.Text != item.label)
        {
            row.label.Text = item.label;
            ToolTip.SetTip(row.label, item.label);
        }
        AutomationProperties.SetName(row.field, item.label);
        if (item.id.Length > 0 && m_inputs.Any(input => input.control == item.id))
        {
            return;
        }
        switch (row.field)
        {
            case ContentControl property when item.kind == "property":
                if (property.Content is null || previous.value != item.value || previous.label != item.label)
                {
                    property.Content = m_property!(item.label);
                }
                break;
            case TextBlock block:
                block.Text = item.label;
                break;
            case CheckBox check:
                check.IsChecked = string.Equals(item.value, "true", StringComparison.OrdinalIgnoreCase);
                break;
            case Button button:
                button.Content = item.label;
                break;
            case TextBox text:
                if (!text.IsKeyboardFocusWithin || text.Text == row.submitted)
                {
                    if (text.Text != item.value)
                    {
                        text.Text = item.value;
                    }
                    text.Classes.Set("invalid", false);
                }
                row.submitted = null;
                break;
            case Slider slider:
                if (item.bounds is [float minimum, float maximum])
                {
                    slider.Minimum = minimum;
                    slider.Maximum = maximum;
                }
                slider.Value = double.Parse(item.value, CultureInfo.InvariantCulture);
                break;
            case ComboBox picker:
                if (item.kind == "asset")
                {
                    if ((item.choices?.Length ?? 0) != (item.options?.Length ?? 0))
                    {
                        throw new InvalidDataException("An asset picker must supply one reference per option.");
                    }
                    picker.PlaceholderText = item.assetID == Guid.Empty ? "None" : "Missing";
                }
                if (picker.ItemsSource is null || !(previous.options ?? []).SequenceEqual(item.options ?? []))
                {
                    picker.ItemsSource = item.options ?? [];
                }
                picker.SelectedIndex = item.kind == "asset"
                                       ? Array.IndexOf(item.choices ?? [], item.assetID)
                                       : int.Parse(item.value, CultureInfo.InvariantCulture);
                break;
            case Image image:
                image.Source = m_images.GetValueOrDefault((item.assetID, item.value));
                break;
        }
    }

    private sealed class Row(
        AssetEditorItem item,
        Control field,
        Control view,
        TextBlock? label
    ) {
        internal AssetEditorItem item { get; set; } = item;
        internal Control field { get; } = field;
        internal Control view { get; } = view;
        internal TextBlock? label { get; } = label;
        internal StackPanel? group { get; init; }
        internal string? submitted { get; set; }
    }

    private sealed class Drawing(
        IReadOnlyDictionary<(Guid asset, string output), Bitmap> images,
        Action<AssetEditorInput> send
    ) : Control
    {
        private AssetEditorItem[] m_items = [];
        private string? m_pressed;
        private Point m_origin;
        private Point m_position;

        /// <inheritdoc/>
        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            foreach (AssetEditorItem item in m_items)
            {
                if (item.bounds is not [float x, float y, float w, float h, ..] || item.kind == "hit")
                {
                    continue;
                }
                var rect = new Rect(x, y, w, h);
                if (item.kind == "image")
                {
                    if (images.TryGetValue((item.assetID, item.value), out Bitmap? bitmap))
                    {
                        var source = new Rect(bitmap.Size);
                        if (item.bounds is [_, _, _, _, float left, float top, float width, float height])
                        {
                            double scaleX = bitmap.Size.Width / bitmap.PixelSize.Width;
                            double scaleY = bitmap.Size.Height / bitmap.PixelSize.Height;
                            source = new Rect(left * scaleX, top * scaleY, width * scaleX, height * scaleY);
                        }
                        context.DrawImage(bitmap, source, rect);
                    }
                    continue;
                }
                IBrush brush = Color.TryParse(item.value, out Color color) ? new SolidColorBrush(color) : Brushes.White;
                switch (item.kind)
                {
                    case "line":
                        context.DrawLine(new Pen(brush), new Point(x, y), new Point(w, h));
                        break;
                    case "rect":
                        context.DrawRectangle(null, new Pen(brush), rect);
                        break;
                    case "fill":
                        context.FillRectangle(brush, rect);
                        break;
                    case "button":
                    case "caption":
                        bool button = item.kind == "button";
                        if (button)
                        {
                            context.DrawRectangle(Brushes.DimGray, new Pen(brush), rect, 3, 3);
                        }
                        var text = new FormattedText(
                            item.label,
                            CultureInfo.CurrentCulture,
                            FlowDirection.LeftToRight,
                            Typeface.Default,
                            12,
                            item.enabled ? brush : Brushes.Gray
                        );
                        using (context.PushClip(rect))
                        {
                            double left = button ? rect.Center.X - text.Width / 2 : x;
                            context.DrawText(text, new Point(left, rect.Center.Y - text.Height / 2));
                        }
                        break;
                }
            }
        }

        /// <inheritdoc/>
        protected override void OnPointerPressed(PointerPressedEventArgs args)
        {
            Point point = args.GetPosition(this);
            if (m_pressed is not null || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                return;
            }
            for (int i = m_items.Length - 1; i >= 0; i--)
            {
                AssetEditorItem item = m_items[i];
                if (item.kind is "hit" or "button" && item.enabled
                    && item.bounds is [float x, float y, float w, float h, ..]
                    && new Rect(x, y, w, h).Contains(point)
                ) {
                    Focusable = true;
                    Focus();
                    m_origin = point;
                    m_position = point;
                    m_pressed = item.id;
                    args.Pointer.Capture(this);
                    SendGesture("press");
                    args.Handled = true;
                    break;
                }
            }
        }

        /// <inheritdoc/>
        protected override void OnPointerMoved(PointerEventArgs args)
        {
            if (args.Pointer.Captured == this && m_pressed is not null)
            {
                m_position = args.GetPosition(this);
                SendGesture("drag");
                args.Handled = true;
            }
        }

        /// <inheritdoc/>
        protected override void OnPointerReleased(PointerReleasedEventArgs args)
        {
            if (args.Pointer.Captured == this && m_pressed is not null)
            {
                m_position = args.GetPosition(this);
                SendGesture("release");
                args.Pointer.Capture(null);
                args.Handled = true;
            }
        }

        /// <inheritdoc/>
        protected override void OnKeyDown(KeyEventArgs args)
        {
            if (args.Key == Key.Escape && m_pressed is not null)
            {
                SendGesture("cancel");
                args.Handled = true;
            }
            base.OnKeyDown(args);
        }

        /// <inheritdoc/>
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs args)
        {
            if (m_pressed is not null)
            {
                SendGesture("cancel");
            }
            base.OnPointerCaptureLost(args);
        }

        internal void Present(
            AssetEditorItem canvas,
            AssetEditorItem[] items
        ) {
            if (canvas.bounds is not [float width, float height] || width <= 0 || height <= 0)
            {
                throw new InvalidDataException("An asset editor canvas requires a positive width and height.");
            }
            Width = width;
            Height = height;
            ClipToBounds = true;
            IsEnabled = canvas.enabled;
            m_items = items;
            InvalidateVisual();
        }

        private void SendGesture(string phase)
        {
            Vector offset = m_position - m_origin;
            send(new AssetEditorInput(m_pressed!, phase, (float)offset.X, (float)offset.Y) { phase = phase });
            if (phase is "release" or "cancel")
            {
                m_pressed = null;
            }
        }
    }
}
