using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaStatistics : ScrollViewer
{
    private readonly TextBlock m_timing = new();
    private readonly Trend m_frameTimes = new();
    private readonly Trend m_frameRates = new();
    private readonly StackPanel m_features = new() { Spacing = 4 };
    private IReadOnlyList<EditorStatistic>? m_previous;
    private float m_nextRefresh;

    internal AvaloniaStatistics()
    {
        var body = new StackPanel { Margin = new Thickness(12), Spacing = 4 };
        body.Children.Add(Heading("Frame Timing"));
        body.Children.Add(m_timing);
        body.Children.Add(new TextBlock { Text = "Frame time (ms)" });
        body.Children.Add(m_frameTimes);
        body.Children.Add(new TextBlock { Text = "Frames per second" });
        body.Children.Add(m_frameRates);
        body.Children.Add(m_features);
        Content = body;
    }

    /// <inheritdoc/>
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    internal void Advance(EditorContext context)
    {
        float time = context.frame.totalTime;
        if (time < m_nextRefresh)
        {
            return;
        }
        m_nextRefresh = time + 0.25f;
        EditorStatistics statistics = context.statistics;
        m_timing.Text = $"{time:F2} s   |   {statistics.frameDeltaTime * 1000f:F2} ms   |   {statistics.framesPerSecond:F1} FPS";
        m_frameTimes.Update(statistics.frameTimes);
        m_frameRates.Update(statistics.frameRates);
        IReadOnlyList<EditorStatistic> snapshot = statistics.GetSnapshot();
        if (ReferenceEquals(snapshot, m_previous))
        {
            return;
        }
        m_previous = snapshot;
        m_features.Children.Clear();
        EditorStatisticGroupID? previousGroup = null;
        foreach (EditorStatistic statistic in snapshot)
        {
            if (statistic.groupID != previousGroup)
            {
                m_features.Children.Add(Heading(statistic.groupName));
                previousGroup = statistic.groupID;
            }
            m_features.Children.Add(new TextBlock
            {
                Text = $"{statistic.label}  {statistic.value}",
                TextWrapping = TextWrapping.Wrap
            });
        }
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold };

    private sealed class Trend : Control
    {
        private readonly Pen m_pen = new(Brushes.CornflowerBlue, 1.5);
        private float[] m_samples = [];

        internal Trend()
        {
            Height = 36;
        }

        /// <inheritdoc/>
        public override void Render(DrawingContext context)
        {
            if (m_samples.Length < 2)
            {
                return;
            }
            float maximum = 1f;
            foreach (float sample in m_samples)
            {
                maximum = MathF.Max(maximum, sample);
            }
            var path = new StreamGeometry();
            double step = Bounds.Width / (m_samples.Length - 1);
            using (StreamGeometryContext geometry = path.Open())
            {
                geometry.BeginFigure(new Point(0, Y(0)), isFilled: false);
                for (int index = 1; index < m_samples.Length; index++)
                {
                    geometry.LineTo(new Point(index * step, Y(index)));
                }
                geometry.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, m_pen, path);

            double Y(int index) => Bounds.Height * (1 - m_samples[index] / maximum);
        }

        internal void Update(ReadOnlySpan<float> samples)
        {
            if (!samples.SequenceEqual(m_samples))
            {
                m_samples = samples.ToArray();
                InvalidateVisual();
            }
        }
    }
}
