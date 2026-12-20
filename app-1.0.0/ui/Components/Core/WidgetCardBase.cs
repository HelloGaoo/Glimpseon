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

// WidgetCardBase
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Glimpseon.Core;


namespace Glimpseon.UI;

/// <summary>卡片底座</summary>
public abstract class WidgetCardBase : DraggableContainer
{
    protected readonly Border Card;

    // 外观覆盖
    protected int? CfgRadius;
    private int? CfgOpacity;

    protected WidgetCardBase(ComponentDefinition definition)
    {
        Width = definition.DefaultWidth;
        Height = definition.DefaultHeight;
        // 像素对齐
        UseLayoutRounding = true;

        Card = new Border
        {
            BorderThickness = new Thickness(1),
            // 裁剪溢出
            ClipToBounds = true,
        };
        ApplyTypography();
        ApplyCardStyle();
        // 毛玻璃跟随几何
        GeometryChanged += RefreshGlass;
        // 移动重判明暗
        GeometryChanged += () => UpdateGlassInk();
        // 换内容重包
        Card.PropertyChanged += OnCardPropertyChanged;
        // 主题切换重算
        ActualThemeVariantChanged += (_, _) =>
        {
            if (!ShouldApplyThemeChange())
            {
                return;
            }
            ApplyCardStyle();
        };
    }

    // 忽略主题过渡
    protected bool ShouldApplyThemeChange()
    {
        var variant = ActualThemeVariant;
        return VisualRoot is not null
            && (variant == ThemeVariant.Light || variant == ThemeVariant.Dark);
    }

    private bool _configHooked;

    // 合并刷新
    private bool _styleQueued;
    private bool _interactionEnabled = true;

    private void OnIntConfigChanged(int _) => QueueApplyStyle();

    private void QueueApplyStyle()
    {
        if (_styleQueued)
        {
            return;
        }
        _styleQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _styleQueued = false;
            if (VisualRoot is not null)
            {
                ApplyCardStyle();
            }
        }, DispatcherPriority.Background);
    }

    // 编辑态禁命中
    public override void SetInteractionEnabled(bool enabled)
    {
        _interactionEnabled = enabled;
        ApplyContentHitTest();
    }

    private void ApplyContentHitTest()
    {
        if (Card.Child is Control child)
        {
            child.IsHitTestVisible = _interactionEnabled;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!GlimpseonMain.JankTraceEnabled)
        {
            return base.MeasureOverride(availableSize);
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var size = base.MeasureOverride(availableSize);
        if (sw.ElapsedMilliseconds >= 2)
        {
            GlimpseonMain.JankLog($"[JANK] Measure {GetType().Name} {sw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
        }
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!GlimpseonMain.JankTraceEnabled)
        {
            return base.ArrangeOverride(finalSize);
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var size = base.ArrangeOverride(finalSize);
        if (sw.ElapsedMilliseconds >= 2)
        {
            GlimpseonMain.JankLog($"[JANK] Arrange {GetType().Name} {sw.ElapsedMilliseconds}ms t={GlimpseonMain.JankNow}");
        }
        return size;
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_configHooked)
        {
            return;
        }
        Config.ComponentCardOpacity.ValueChanged += OnIntConfigChanged;
        Config.ComponentCardRadius.ValueChanged += OnIntConfigChanged;
        Config.ComponentCardShadow.ValueChanged += OnIntConfigChanged;
        Config.ComponentCardBlur.ValueChanged += OnIntConfigChanged;
        Config.ComponentCardBorder.ValueChanged += OnIntConfigChanged;
        Config.ComponentCardMaterial.ValueChanged += OnMaterialConfigChanged;
        Config.GlassScrimMode.ValueChanged += OnIntConfigChanged;
        Config.GlassScrimStrength.ValueChanged += OnIntConfigChanged;
        HomeView.BackdropChanged += OnBackdropChanged;
        _configHooked = true;
        _backdropLuma = null;
        ApplyCardStyle();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (_configHooked)
        {
            Config.ComponentCardOpacity.ValueChanged -= OnIntConfigChanged;
            Config.ComponentCardRadius.ValueChanged -= OnIntConfigChanged;
            Config.ComponentCardShadow.ValueChanged -= OnIntConfigChanged;
            Config.ComponentCardBlur.ValueChanged -= OnIntConfigChanged;
            Config.ComponentCardBorder.ValueChanged -= OnIntConfigChanged;
            Config.ComponentCardMaterial.ValueChanged -= OnMaterialConfigChanged;
            Config.GlassScrimMode.ValueChanged -= OnIntConfigChanged;
            Config.GlassScrimStrength.ValueChanged -= OnIntConfigChanged;
            HomeView.BackdropChanged -= OnBackdropChanged;
            _configHooked = false;
        }
        base.OnDetachedFromVisualTree(e);
    }

    // 文本基线
    private void ApplyTypography()
    {
        Card.SetValue(Avalonia.Controls.Documents.TextElement.FontFamilyProperty, WidgetFonts.Ui);
        Card.SetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty, WidgetType.Body);
        Card.SetValue(Avalonia.Controls.Documents.TextElement.FontWeightProperty, WidgetWeight.Body);
        // 等宽数字
        Card.SetValue(Avalonia.Controls.Documents.TextElement.FontFeaturesProperty,
            new FontFeatureCollection(new[] { FontFeature.Parse("tnum") }));
    }

    // 注入组件配置
    public void ApplyComponentConfig(JsonElement? config)
    {
        CfgRadius = null;
        CfgOpacity = null;
        ReadBgOverride(config);
        // 挂载时应用样式
        if (VisualRoot is not null)
        {
            ApplyCardStyle();
        }
    }

    // 读取外观覆盖
    protected void ReadBgOverride(JsonElement? config)
    {
        if (config is not { ValueKind: JsonValueKind.Object } obj)
        {
            return;
        }
        if (obj.TryGetProperty("corner_radius", out var r) && r.ValueKind == JsonValueKind.Number)
        {
            CfgRadius = r.GetInt32();
        }
        if (obj.TryGetProperty("bg_opacity", out var o) && o.ValueKind == JsonValueKind.Number)
        {
            CfgOpacity = Math.Clamp(o.GetInt32(), 0, 100);
        }
    }

    protected double EffectiveRadius =>
        CfgRadius is { } r ? Math.Max(0, r) : Math.Max(0, Config.ComponentCardRadius.Value);

    // 卡片明暗
    internal bool CardIsDark { get; private set; }

    private const double ScrimFactor = 0.6;

    private static double ScrimAlpha =>
        Math.Clamp(Config.GlassScrimStrength.Value, 0, 60) / 100.0 * ScrimFactor;

    private static Color MaterialTone(Color surface, int mode, bool themeDark) => mode switch
    {
        1 => Color.FromRgb(246, 246, 246),
        2 => Color.FromRgb(16, 18, 22),
        3 => surface,
        _ => themeDark ? surface : Lighten(surface, 0.82),
    };

    // 毛玻璃画刷复用
    private ImageBrush? _glassBrush;

    // 卡片表面
    protected virtual void ApplyCardStyle()
    {
        var themeDark = WindowThemeDark();
        var alpha = Math.Clamp((CfgOpacity ?? Config.ComponentCardOpacity.Value) / 100.0, 0, 1);
        // 底色跟随主题
        var surface = WidgetSurfacePalette.Resolve(themeDark).Card;
        // 预览不叠材质
        var material = PreviewSamples.Active
            ? 0
            : Math.Clamp(Config.ComponentCardMaterial.Value, 0, 2);
        var blur = Config.ComponentCardBlur.Value;
        var staticGlass = material == 0 && blur > 0 && HomeView.GlassBackdrop is not null;
        var scrimMode = Math.Clamp(Config.GlassScrimMode.Value, 0, 3);
        var scrimStrength = ScrimAlpha;

        if (material > 0)
        {
            // 玻璃/亚克力 仅首页组件
            Card.Background = Brushes.Transparent;
            var tone = MaterialTone(surface, scrimMode, themeDark);
            _materialTint = Color.FromArgb((byte)Math.Round(alpha * 255), tone.R, tone.G, tone.B);
            CardIsDark = ResolveMaterialDark(tone, alpha, material, scrimMode);
            EnsureMaterialLayer(material);
        }
        else
        {
            RemoveMaterialLayer();
            if (staticGlass)
            {
                // 壁纸切片
                _glassBrush ??= new ImageBrush { Stretch = Stretch.Fill };
                _glassBrush.Source = HomeView.GlassBackdrop;
                _glassBrush.Opacity = alpha;
                Card.Background = _glassBrush;
                CardIsDark = HomeView.GlassBackdropDark;
                RefreshGlass();
            }
            else
            {
                var darkSurface = themeDark;
                // 玻璃底色混入卡面
                if (scrimMode != 3 && scrimStrength > 0)
                {
                    var light = scrimMode == 1 || (scrimMode == 0 && !darkSurface);
                    surface = Common.ShiftColor(surface, light ? scrimStrength : -scrimStrength);
                }
                CardIsDark = darkSurface;
                var a = (byte)Math.Round(alpha * 255);
                Card.Background = new SolidColorBrush(Color.FromArgb(a, surface.R, surface.G, surface.B));
            }
        }

        var glassLook = material > 0 || staticGlass;

        var p = WidgetSurfacePalette.Resolve(CardIsDark);
        var borderMode = Config.ComponentCardBorder.Value;
        var edgeColor = CardIsDark ? Colors.White : Colors.Black;
        var accent = Common.ParseAccentColor(Config.ThemeColor.Value);

        var borderWidth = borderMode switch { 0 => 0.0, 2 => 1.6, 3 => 1.4, _ => 1 };
        Card.BorderThickness = new Thickness(borderWidth);
        Card.BorderBrush = borderMode switch
        {
            3 => new SolidColorBrush(accent, 0.90),
            4 => new SolidColorBrush(edgeColor, CardIsDark ? (glassLook ? 0.45 : 0.34) : 0.22),
            2 => new SolidColorBrush(edgeColor, CardIsDark ? (glassLook ? 0.30 : 0.24) : 0.16),
            _ => new SolidColorBrush(edgeColor, glassLook ? 0.10 : CardIsDark ? 0.09 : 0.07),
        };
        Card.CornerRadius = new CornerRadius(EffectiveRadius);
        CardRadius = EffectiveRadius;

        // 阴影与描边独立
        var shadows = new List<BoxShadow>();
        switch (Config.ComponentCardShadow.Value)
        {
            case 2:
                shadows.Add(new BoxShadow { OffsetY = 3, Blur = 2, Color = Color.FromArgb(150, 0, 0, 0) });
                break;
            case 1:
                shadows.Add(new BoxShadow
                {
                    OffsetY = 6,
                    Blur = 20,
                    Color = Color.FromArgb(glassLook || CardIsDark ? (byte)78 : (byte)40, 0, 0, 0),
                });
                break;
        }
        switch (borderMode)
        {
            // 发光
            case 3:
                shadows.Add(new BoxShadow { Blur = 24, Spread = 3, Color = Color.FromArgb(84, accent.R, accent.G, accent.B) });
                shadows.Add(new BoxShadow { Blur = 6, Color = Color.FromArgb(140, accent.R, accent.G, accent.B) });
                break;
            // 双框
            case 4:
                shadows.Add(new BoxShadow { OffsetY = 0, Blur = 0, Spread = 3, Color = Color.FromArgb(58, 0, 0, 0) });
                break;
        }
        Card.BoxShadow = shadows.Count switch
        {
            0 => default(BoxShadows),
            1 => new BoxShadows(shadows[0]),
            _ => new BoxShadows(shadows[0], shadows.Skip(1).ToArray()),
        };
        // 自动字色
        var ink = p.Text;
        Card.SetValue(Avalonia.Controls.Documents.TextElement.ForegroundProperty,
            new SolidColorBrush(ink));

        // 通知子组件
        AppearanceChanged?.Invoke();
    }

    /// <summary>外观变更</summary>
    public event Action? AppearanceChanged;

    // 纯白视为未设置
    protected static Color? ConfiguredInk(string? hex)
    {
        var c = TryParseColor(hex);
        return c is { R: 255, G: 255, B: 255 } ? null : c;
    }

    // 窗口主题
    private bool WindowThemeDark()
    {
        if (TopLevel.GetTopLevel(this) is { } top)
        {
            return top.ActualThemeVariant == ThemeVariant.Dark;
        }
        return Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
    }

    // 对齐壁纸切片
    private void RefreshGlass()
    {
        if (_glassBrush?.Source is null)
        {
            return;
        }
        if (TopLevel.GetTopLevel(this) is not { } tl)
        {
            return;
        }
        var winW = tl.Bounds.Width;
        var winH = tl.Bounds.Height;
        if (winW <= 1 || winH <= 1)
        {
            return;
        }
        var origin = this.TranslatePoint(new Point(0, 0), tl);
        if (origin is null)
        {
            return;
        }
        var x = Math.Clamp(origin.Value.X / winW, 0, 0.999);
        var y = Math.Clamp(origin.Value.Y / winH, 0, 0.999);
        var w = Math.Clamp(Math.Max(1, VisualWidth) / winW, 0.001, 1 - x);
        var h = Math.Clamp(Math.Max(1, VisualHeight) / winH, 0.001, 1 - y);
        _glassBrush.SourceRect = new RelativeRect(x, y, w, h, RelativeUnit.Relative);
    }

    // 材质层

    private Panel? _materialHost;
    private Control? _materialSurface;
    private Border? _materialScrim;
    private Border? _materialVeil;
    private Control? _materialContent;
    private int _materialKind;
    private bool _materialSwitching;
    private bool _inkGuarded;
    private bool _backdropQueued;
    private double? _backdropLuma;
    private Color _materialTint = Colors.Transparent;

    private void OnMaterialConfigChanged(int _)
    {
        _backdropLuma = null;
        QueueApplyStyle();
    }

    // 壁纸变更重采样
    private void OnBackdropChanged()
    {
        _backdropLuma = null;
        if (PreviewSamples.Active || _backdropQueued)
        {
            return;
        }
        _backdropQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _backdropQueued = false;
            if (VisualRoot is null)
            {
                return;
            }
            // 玻璃重采样
            if (_materialContent is Visual content)
            {
                Cupertino.Controls.GlassSurface.PulseBehind(content);
            }
            ApplyCardStyle();
        }, DispatcherPriority.Background);
    }

    // 明暗翻转才重刷
    private void UpdateGlassInk()
    {
        if (_inkGuarded || Config.ComponentCardMaterial.Value <= 0)
        {
            return;
        }
        var mode = Math.Clamp(Config.GlassScrimMode.Value, 0, 3);
        if (mode is 1 or 2)
        {
            return;
        }
        if (ComputeMaterialDark() == CardIsDark)
        {
            return;
        }
        _inkGuarded = true;
        ApplyCardStyle();
        _inkGuarded = false;
    }

    // 材质明暗
    private bool ResolveMaterialDark(Color tint, double alpha, int material, int mode)
    {
        if (mode == 1)
        {
            return false;
        }
        if (mode == 2)
        {
            return true;
        }
        var tintLuma = Luminance(tint) / 255.0;
        if (alpha >= 0.35)
        {
            return tintLuma < 0.58;
        }
        var luma = alpha * tintLuma + (1 - alpha) * ResolveBackdropLuma();
        if (material == 2)
        {
            luma = Math.Min(1, luma + 0.05);
        }
        return luma < 0.5;
    }

    // 提亮
    private static Color Lighten(Color c, double amount)
    {
        static byte Mix(byte v, double a) => (byte)Math.Round(v + (255 - v) * a);
        return Color.FromRgb(Mix(c.R, amount), Mix(c.G, amount), Mix(c.B, amount));
    }

    private bool ComputeMaterialDark()
    {
        var themeDark = WindowThemeDark();
        var surface = WidgetSurfacePalette.Resolve(themeDark).Card;
        var alpha = Math.Clamp((CfgOpacity ?? Config.ComponentCardOpacity.Value) / 100.0, 0, 1);
        var material = Math.Clamp(Config.ComponentCardMaterial.Value, 0, 2);
        var mode = Math.Clamp(Config.GlassScrimMode.Value, 0, 3);
        var tone = MaterialTone(surface, mode, themeDark);
        return ResolveMaterialDark(tone, alpha, material, mode);
    }

    private double ResolveBackdropLuma()
    {
        if (TopLevel.GetTopLevel(this) is not { } tl
            || tl.Bounds.Width <= 1
            || tl.Bounds.Height <= 1
            || VisualWidth <= 1
            || VisualHeight <= 1)
        {
            return _backdropLuma ?? 0.5;
        }
        var origin = this.TranslatePoint(new Point(0, 0), tl);
        if (origin is null)
        {
            return _backdropLuma ?? 0.5;
        }
        var x = Math.Clamp(origin.Value.X / tl.Bounds.Width, 0, 0.999);
        var y = Math.Clamp(origin.Value.Y / tl.Bounds.Height, 0, 0.999);
        var w = Math.Clamp(Math.Max(1, VisualWidth) / tl.Bounds.Width, 0.001, 1 - x);
        var h = Math.Clamp(Math.Max(1, VisualHeight) / tl.Bounds.Height, 0.001, 1 - y);
        _backdropLuma = HomeView.SampleBackdropLuminance(new Rect(x, y, w, h));
        return _backdropLuma.Value;
    }

    private void OnCardPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_materialSwitching || e.Property != Decorator.ChildProperty)
        {
            return;
        }
        ApplyContentHitTest();
        var material = PreviewSamples.Active ? 0 : Config.ComponentCardMaterial.Value;
        if (material <= 0)
        {
            return;
        }
        if (Card.Child is null || ReferenceEquals(Card.Child, _materialHost))
        {
            return;
        }
        // 内容换源重包
        _materialHost = null;
        _materialSurface = null;
        _materialScrim = null;
        _materialContent = null;
        _materialKind = 0;
        EnsureMaterialLayer(Config.ComponentCardMaterial.Value);
    }

    // 垫材质层
    private void EnsureMaterialLayer(int material)
    {
        if (Card.Child is null)
        {
            return;
        }
        if (_materialHost is not null && _materialKind == material)
        {
            UpdateMaterialSurface();
            return;
        }
        RemoveMaterialLayer();
        if (Card.Child is null)
        {
            return;
        }
        _materialContent = Card.Child;
        _materialSwitching = true;
        Card.Child = null;
        _materialSurface = CreateMaterialSurface(material);
        _materialScrim = new Border { IsHitTestVisible = false };
        _materialVeil = new Border { IsHitTestVisible = false };
        _materialHost = new Panel { Children = { _materialSurface, _materialScrim, _materialVeil, _materialContent } };
        _materialKind = material;
        Card.Child = _materialHost;
        _materialSwitching = false;
        UpdateMaterialSurface();
        ApplyContentHitTest();
    }

    private void RemoveMaterialLayer()
    {
        if (_materialHost is null)
        {
            return;
        }
        var host = _materialHost;
        var content = _materialContent;
        _materialSwitching = true;
        host.Children.Clear();
        if (ReferenceEquals(Card.Child, host))
        {
            Card.Child = null;
            Card.Child = content;
        }
        else if (host.Parent is Panel parent && content is not null)
        {
            // 原位换回
            var index = parent.Children.IndexOf(host);
            if (index >= 0)
            {
                parent.Children.RemoveAt(index);
                parent.Children.Insert(index, content);
            }
        }
        _materialHost = null;
        _materialSurface = null;
        _materialScrim = null;
        _materialVeil = null;
        _materialContent = null;
        _materialKind = 0;
        _materialSwitching = false;
        ApplyContentHitTest();
    }

    private void UpdateMaterialSurface()
    {
        var radius = new CornerRadius(EffectiveRadius);
        // 底色减半
        var shaderTint = Color.FromArgb((byte)Math.Round(_materialTint.A * 0.5),
            _materialTint.R, _materialTint.G, _materialTint.B);
        switch (_materialSurface)
        {
            case Cupertino.Controls.GlassSurface liquid:
                liquid.CornerRadius = radius;
                liquid.Tint = shaderTint;
                // 强度驱动模糊
                liquid.BlurRadius = MaterialBlur(16, 1);
                break;
            case Fluid.Avalonia.Acrylic.AcrylicSurface acrylic:
                acrylic.CornerRadius = radius;
                acrylic.TintColor = shaderTint;
                acrylic.BlurRadius = MaterialBlur(8, 0.5);
                break;
        }
        if (_materialScrim is not null)
        {
            _materialScrim.CornerRadius = radius;
        }
        if (_materialVeil is not null)
        {
            _materialVeil.CornerRadius = radius;
        }
        UpdateMaterialScrim();
    }

    // 叠底色
    private void UpdateMaterialScrim()
    {
        if (_materialScrim is null)
        {
            return;
        }
        // 压实材质
        var tintAlpha = _materialTint.A / 255.0;
        _materialScrim.Background = tintAlpha <= 0
            ? null
            : new SolidColorBrush(Color.FromArgb(
                (byte)Math.Round(tintAlpha * 255 * 0.8), _materialTint.R, _materialTint.G, _materialTint.B));
        if (_materialVeil is null)
        {
            return;
        }
        var mode = Math.Clamp(Config.GlassScrimMode.Value, 0, 3);
        var strength = ScrimAlpha;
        if (mode == 3 || strength <= 0)
        {
            _materialVeil.Background = null;
            return;
        }
        var light = mode == 1 || (mode == 0 && !CardIsDark);
        _materialVeil.Background = new SolidColorBrush(light ? Colors.White : Colors.Black, strength);
    }

    // 材质模糊
    private static double MaterialBlur(double defaultRadius, double scale)
    {
        var blur = Config.ComponentCardBlur.Value;
        return blur > 0 ? blur * scale : defaultRadius;
    }

    private Control CreateMaterialSurface(int material)
    {
        var radius = new CornerRadius(EffectiveRadius);
        if (material == 1)
        {
            // 玻璃
            return new Cupertino.Controls.GlassSurface
            {
                CornerRadius = radius,
                IsLive = false,
                // 关闭自适应
                IsAdaptive = false,
                BlurRadius = MaterialBlur(16, 1),
                GlassThickness = 8,
                RefractionStrength = 10,
                ChromaticAberration = 0.25,
                DepthEffect = 0.2,
                Saturation = 1.2,
                LightIntensity = 0.6,
                FresnelStrength = 0.7,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false,
            };
        }
        return new Fluid.Avalonia.Acrylic.AcrylicSurface
        {
            CornerRadius = radius,
            BlurRadius = MaterialBlur(8, 0.5),
            Vibrancy = 1.35,
            RefractionAmount = 10,
            HighlightEnabled = true,
            ShadowEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };
    }

    private static double Luminance(Color c) => c.R * 0.299 + c.G * 0.587 + c.B * 0.114;

    // 解析色值
    protected static Color? TryParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return null;
        }
        try
        {
            return Color.Parse(hex);
        }
        catch
        {
            return null;
        }
    }

    // 读取布尔配置
    protected static bool ReadBool(JsonElement? config, string key, bool fallback)
    {
        if (config is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(key, out var v))
        {
            return v.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => fallback,
            };
        }
        return fallback;
    }

    // 读取字符串配置
    protected static string ReadString(JsonElement? config, string key, string fallback)
    {
        if (config is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(key, out var v)
            && v.ValueKind == JsonValueKind.String
            && v.GetString() is { } text
            && !string.IsNullOrWhiteSpace(text))
        {
            return text;
        }
        return fallback;
    }

    // 读取原始字符串
    protected static string ReadRawString(JsonElement? config, string key, string fallback)
    {
        if (config is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(key, out var v)
            && v.ValueKind == JsonValueKind.String)
        {
            return v.GetString() ?? fallback;
        }
        return fallback;
    }

    // 读取数值配置
    protected static double ReadNumber(JsonElement? config, string key, double fallback)
    {
        if (config is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(key, out var v)
            && v.ValueKind == JsonValueKind.Number
            && v.TryGetDouble(out var number))
        {
            return number;
        }
        return fallback;
    }

    // 展开层

    /// <summary>启用展开层</summary>
    protected void EnableExpansion(string title, Func<Control> buildContent)
    {
        var btn = new Button
        {
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(13),
            Content = FAIcons.IconGlyph("E8A7", 12),
            Opacity = WidgetInk.FaintOpacity,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
        };
        ToolTip.SetTip(btn, title);
        // 拦截拖拽
        btn.AddHandler(PointerPressedEvent, (_, e) => e.Handled = true, RoutingStrategies.Bubble);
        btn.Click += (_, _) => ComponentExpander.Show(this, title, buildContent());

        // 防双父级
        var original = Card.Child;
        Card.Child = null;
        var host = new Grid();
        if (original is not null)
        {
            host.Children.Add(original);
        }
        host.Children.Add(btn);
        Card.Child = host;
    }
}
