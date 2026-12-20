// Glimpseon
// Copyright (C) 2026 HelloGaoo
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

// NetworkPingWidget
using System.Net.NetworkInformation;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Glimpseon.Core;

namespace Glimpseon.UI;

/// <summary>网络延迟 周期 ping 与最近样本柱状图</summary>
public sealed class NetworkPingWidget : WidgetCardBase
{
    private const int MaxSamples = 30;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private readonly string _host;
    private readonly TextBlock _title = new()
    {
        FontSize = WidgetType.Title,
        FontWeight = WidgetWeight.Title,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _status = new()
    {
        FontSize = WidgetType.Micro,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _value = new()
    {
        FontFamily = WidgetFonts.Num,
        FontWeight = WidgetWeight.Display,
        FontSize = 34,
        VerticalAlignment = VerticalAlignment.Bottom,
    };
    private readonly TextBlock _unit = new()
    {
        FontSize = WidgetType.Label,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(WidgetSpace.GapXs, 0, 0, 4),
    };
    private readonly TextBlock _address = new()
    {
        FontSize = WidgetType.Micro,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 5),
        MaxWidth = 160,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly TextBlock _foot = new()
    {
        FontSize = WidgetType.Micro,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly PingBars _chart = new();

    private readonly List<double?> _samples = new();
    private CancellationTokenSource? _cts;
    private int _sent;
    private int _lost;

    public NetworkPingWidget(ComponentDefinition definition, JsonElement? config) : base(definition)
    {
        _host = ReadString(config, "host", "223.5.5.5");
        _title.Text = AppUtils.Tr("ping.title");
        _unit.Text = "ms";
        _address.Text = _host;

        var head = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
            Children = { _title },
        };
        Grid.SetColumn(_status, 1);
        head.Children.Add(_status);

        var valueRow = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("Auto,Auto,*,Auto"),
            Children = { _value, _unit },
        };
        // 单位必须落在第 1 列 否则与读数叠在同一格
        Grid.SetColumn(_unit, 1);
        Grid.SetColumn(_address, 3);
        valueRow.Children.Add(_address);

        var root = new Grid
        {
            Margin = new Thickness(WidgetSpace.Pad, WidgetSpace.PadCompact, WidgetSpace.Pad, WidgetSpace.PadCompact),
            RowDefinitions = RowDefinitions.Parse("Auto,Auto,*,Auto"),
            RowSpacing = WidgetSpace.GapXs,
            Children = { head },
        };
        Grid.SetRow(valueRow, 1);
        Grid.SetRow(_chart, 2);
        Grid.SetRow(_foot, 3);
        root.Children.Add(valueRow);
        root.Children.Add(_chart);
        root.Children.Add(_foot);
        Card.Child = root;
        Content = Card;

        _chart.DarkProvider = () => CardIsDark;
        ActualThemeVariantChanged += (_, _) =>
        {
            if (ShouldApplyThemeChange())
            {
                ApplyPalette();
            }
        };
        AppearanceChanged += ApplyPalette;

        if (PreviewSamples.Active)
        {
            SeedPreview();
        }
        ApplyPalette();
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (PreviewSamples.Active || _cts is not null)
        {
            return;
        }
        _cts = new CancellationTokenSource();
        _ = SampleLoopAsync(_cts.Token);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        base.OnDetachedFromVisualTree(e);
    }

    private async Task SampleLoopAsync(CancellationToken token)
    {
        await SampleOnceAsync(token);
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await SampleOnceAsync(token);
        }
    }

    private async Task SampleOnceAsync(CancellationToken token)
    {
        double? latency = null;
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(_host, 2000);
            if (reply.Status == IPStatus.Success)
            {
                latency = reply.RoundtripTime;
            }
        }
        catch (Exception e)
        {
            Log.Debug($"[Ping] {_host} 失败: {e.Message}");
        }
        if (token.IsCancellationRequested)
        {
            return;
        }
        await Dispatcher.UIThread.InvokeAsync(() => Push(latency));
    }

    private void Push(double? latency)
    {
        _sent++;
        if (latency is null)
        {
            _lost++;
        }
        _samples.Add(latency);
        if (_samples.Count > MaxSamples)
        {
            _samples.RemoveAt(0);
        }
        _chart.Push(latency);
        UpdateReadout();
    }

    private void SeedPreview()
    {
        for (var i = 0; i < 24; i++)
        {
            var value = 24 + 10 * Math.Sin(i * 0.55) + Random.Shared.Next(-4, 5);
            _samples.Add(i == 9 ? null : Math.Max(8, value));
        }
        _sent = _samples.Count;
        _lost = _samples.Count(v => v is null);
        foreach (var sample in _samples)
        {
            _chart.Push(sample);
        }
        UpdateReadout();
    }

    private void UpdateReadout()
    {
        var last = _samples.Count > 0 ? _samples[^1] : null;
        _value.Text = last is null ? "--" : Math.Round(last.Value).ToString("0");
        var avg = _samples.Where(v => v is not null).Select(v => v!.Value).DefaultIfEmpty().Average();
        var loss = _sent > 0 ? _lost * 100.0 / _sent : 0;
        _foot.Text = $"{AppUtils.Tr("ping.avg", ("value", Math.Round(avg)))} · {AppUtils.Tr("ping.loss", ("percent", Math.Round(loss)))}";
        _status.Text = last is null
            ? AppUtils.Tr("ping.timeout")
            : AppUtils.Tr(avg < 80 ? "ping.good" : avg < 150 ? "ping.fair" : "ping.poor");
        ApplyPalette();
    }

    private void ApplyPalette()
    {
        var p = WidgetSurfacePalette.Resolve(CardIsDark);
        _title.Foreground = CardInk.Muted(p);
        _foot.Foreground = CardInk.Muted(p);
        _address.Foreground = CardInk.Faint(p);
        _unit.Foreground = CardInk.Muted(p);
        _value.Foreground = CardInk.Fg(p);
        var avg = _samples.Where(v => v is not null).Select(v => v!.Value).DefaultIfEmpty().Average();
        _status.Foreground = (_samples.Count > 0 ? _samples[^1] : null) is null
            ? CardInk.Danger()
            : avg < 80 ? CardAccent.Brush() : avg < 150 ? CardInk.Warn() : CardInk.Danger();
        _chart.InvalidateVisual();
    }

    /// <summary>延迟柱状图 超时留缺口</summary>
    private sealed class PingBars : Control
    {
        private readonly List<double?> _values = new();
        private double _scale = 100;

        public Func<bool>? DarkProvider { get; set; }

        public void Push(double? value)
        {
            _values.Add(value);
            if (_values.Count > MaxSamples)
            {
                _values.RemoveAt(0);
            }
            var max = _values.Where(v => v is not null).Select(v => v!.Value).DefaultIfEmpty(0).Max();
            _scale = Math.Max(100, Math.Ceiling(max * 1.2 / 50) * 50);
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var w = Bounds.Width;
            var h = Bounds.Height;
            if (w <= 1 || h <= 8)
            {
                return;
            }
            var dark = DarkProvider?.Invoke() ?? ThemeSense.IsDark(this);
            var p = WidgetSurfacePalette.Resolve(dark);
            var baseline = h - 1;
            context.DrawLine(new Pen(new SolidColorBrush(p.Line, 0.45), 1),
                new Point(0, baseline), new Point(w, baseline));

            var step = w / MaxSamples;
            var bar = Math.Max(1, step * 0.62);
            var start = MaxSamples - _values.Count;
            for (var i = 0; i < _values.Count; i++)
            {
                var x = (start + i) * step + (step - bar) / 2;
                if (_values[i] is not { } value)
                {
                    context.DrawRectangle(new SolidColorBrush(CardInk.Danger().Color, 0.30), null,
                        new Rect(x, baseline - 2, bar, 2), 1, 1);
                    continue;
                }
                var bh = Math.Min(1, value / _scale) * (h - 2);
                var color = value < 60 ? CardAccent.Value
                    : value < 120 ? Color.Parse("#f0a33a")
                    : Color.Parse("#e5484d");
                context.DrawRectangle(new SolidColorBrush(color,
                    i == _values.Count - 1 ? 1 : 0.72), null,
                    new Rect(x, baseline - bh, bar, bh), 1, 1);
            }
        }
    }
}
