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

// 启动窗口
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Glimpseon.Core;
using Glimpseon.Core.Win32;

namespace Glimpseon.UI;

public partial class SplashWindow : Window
{
    private double _currentProgress;
    private double _targetProgress;
    private DispatcherTimer? _animTimer;
    private readonly System.Diagnostics.Stopwatch _animWatch = System.Diagnostics.Stopwatch.StartNew();
    private double _lastAnimSeconds;
    private readonly List<(double Value, TaskCompletionSource Tcs)> _progressWaiters = new();

    // 进度动画
    private const double MaxProgressPerSecond = 180;
    private const double MinProgressPerSecond = 30;
    private const double ProgressResponse = 20;
    private const double MaxAnimStepSeconds = 0.03;

    private static bool MicaSupported =>
        OperatingSystem.IsWindows() && Environment.OSVersion.Version.Build >= 22000;

    public SplashWindow(string version, string iconPath)
    {
        InitializeComponent();
        ConfigureBackdrop();
        VersionLabel.Text = version;
        StatusLabel.Text = AppUtils.Tr("splash.initializing");
        TidLabel.Text = $"TID {Telemetry.TelemetryId}";
        TidLabel.IsVisible = Telemetry.TelemetryId.Length > 0;
        LoadIcon(iconPath);
        CenterOnScreen();

        Opened += (_, _) =>
        {
            ApplySurface();
            ApplyMicaBackdrop();
        };
        Activated += (_, _) => ApplyMicaBackdrop();
        ActualThemeVariantChanged += (_, _) =>
        {
            ApplySurface();
            ApplyMicaBackdrop();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ActualTransparencyLevelProperty)
            {
                ApplySurface();
            }
        };
    }

    // 云母底或纯色回退
    private void ConfigureBackdrop()
    {
        TransparencyBackgroundFallback = Brushes.Transparent;
        TransparencyLevelHint = MicaSupported
            ?
            [
                WindowTransparencyLevel.Mica,
                WindowTransparencyLevel.AcrylicBlur,
                WindowTransparencyLevel.Blur,
            ]
            :
            [
                WindowTransparencyLevel.AcrylicBlur,
                WindowTransparencyLevel.Blur,
                WindowTransparencyLevel.Transparent,
            ];
        // 无边框圆角
        Win32Properties.SetWindowCornerPreference(this, Win32Properties.WindowCornerPreference.Round);
        ApplySurface();
    }

    private void ApplySurface()
    {
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        var mica = MicaSupported && ActualTransparencyLevel == WindowTransparencyLevel.Mica;
        if (mica)
        {
            // 云母底透出 深色压暗
            Background = dark
                ? new SolidColorBrush(Color.FromArgb(0x70, 0x10, 0x10, 0x12))
                : Brushes.Transparent;
            ContentBorder.Background = Brushes.Transparent;
        }
        else
        {
            Background = Brushes.Transparent;
            ContentBorder.Background = new SolidColorBrush(dark
                ? Color.FromRgb(0x1B, 0x1B, 0x1B)
                : Color.FromRgb(0xF7, 0xF7, 0xF7));
        }
        Log.Info($"[启动窗口] 材质={ActualTransparencyLevel} 云母={(mica ? "开" : "关")} 深色={dark}");
    }

    private void ApplyMicaBackdrop()
    {
        if (!MicaSupported)
        {
            return;
        }
        Native.ApplyMica(TryGetPlatformHandle()?.Handle ?? nint.Zero, ActualThemeVariant == ThemeVariant.Dark);
    }

    private void LoadIcon(string iconPath)
    {
        try
        {
            var bitmap = AppIconCache.GetBitmap();
            if (bitmap is not null)
            {
                IconImage.Source = bitmap;
            }
            else
            {
                Log.Warning($"启动窗口图标不可用: {iconPath}");
            }
        }
        catch (Exception e)
        {
            Log.Warning($"启动窗口图标加载失败: {e.Message}");
        }
    }

    public void CenterOnScreen()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null)
        {
            return;
        }
        var rect = screen.WorkingArea;
        var scaling = screen.Scaling;
        Position = new Avalonia.PixelPoint(
            (int)((rect.X + rect.Width / 2 - Width * scaling / 2)),
            (int)((rect.Y + rect.Height / 2 - Height * scaling / 2)));
    }

    public void UpdateStatus(string status)
    {
        StatusLabel.Text = status;
        Log.Debug($"启动窗口状态更新: {status}");
    }

    public void SetProgress(double value)
    {
        var clamped = Math.Clamp(value, 0, 100);
        if (clamped <= _targetProgress)
        {
            CompleteReachedWaiters();
            return;
        }
        _targetProgress = clamped;
        if (_animTimer is null)
        {
            _animTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(8) };
            _animTimer.Tick += AdvanceProgress;
        }
        if (!_animTimer.IsEnabled)
        {
            _lastAnimSeconds = _animWatch.Elapsed.TotalSeconds;
            _animTimer.Start();
        }
    }

    // 等待进度到位
    public Task WaitForProgressAsync(double value)
    {
        if (_currentProgress >= value - 0.001)
        {
            return Task.CompletedTask;
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _progressWaiters.Add((value, tcs));
        return tcs.Task;
    }

    private void AdvanceProgress(object? sender, EventArgs e)
    {
        var now = _animWatch.Elapsed.TotalSeconds;
        var dt = Math.Clamp(now - _lastAnimSeconds, 0.001, MaxAnimStepSeconds);
        _lastAnimSeconds = now;
        if (_currentProgress < _targetProgress)
        {
            var diff = _targetProgress - _currentProgress;
            var speed = Math.Clamp(diff * ProgressResponse, MinProgressPerSecond, MaxProgressPerSecond);
            _currentProgress = Math.Min(_targetProgress, _currentProgress + speed * dt);
            if (_targetProgress - _currentProgress <= 0.001)
            {
                _currentProgress = _targetProgress;
            }
            ProgressBar.Value = _currentProgress;
            CompleteReachedWaiters();
        }
        if (_currentProgress >= _targetProgress)
        {
            _currentProgress = _targetProgress;
            ProgressBar.Value = _currentProgress;
            CompleteReachedWaiters();
            _animTimer?.Stop();
        }
    }

    private void CompleteReachedWaiters()
    {
        if (_progressWaiters.Count == 0)
        {
            return;
        }
        for (var i = _progressWaiters.Count - 1; i >= 0; i--)
        {
            if (_currentProgress >= _progressWaiters[i].Value - 0.001)
            {
                _progressWaiters[i].Tcs.TrySetResult();
                _progressWaiters.RemoveAt(i);
            }
        }
    }
}
