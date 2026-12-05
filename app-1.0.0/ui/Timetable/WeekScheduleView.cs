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

// 周课表视图
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using FluentAvalonia.UI.Controls;
using Glimpseon.Core;

namespace Glimpseon.UI;

/// <summary>科目选项</summary>
public sealed record SubjectOption(string Id, string Name, string Short);

/// <summary>周课表宿主</summary>
public interface IWeekScheduleHost
{
    bool IsReadOnly { get; }
    WeekPlanView View { get; }
    IReadOnlyList<SubjectOption> Subjects { get; }
    void SelectCell(int dayIndex, string periodId);
    void CommitCell(int dayIndex, string periodId, string subjectId);
    void EditPlan(int dayIndex);
}

/// <summary>周课表视图</summary>
public sealed class WeekScheduleView : UserControl
{
    private sealed class CellVisual
    {
        public required int DayIndex { get; init; }
        public required string PeriodId { get; init; }
        public required Border Cell { get; init; }
        public required TextBlock Name { get; init; }
        public required Border Badge { get; init; }
        public required TextBlock BadgeText { get; init; }
    }

    private readonly IWeekScheduleHost _host;
    private readonly Grid _header = new();
    private readonly StackPanel _rowsHost = new();
    private readonly List<CellVisual> _cells = [];
    private int _selectedDay = -1;
    private string _selectedPeriodId = "";

    private static IBrush LineBrush => new SolidColorBrush(Colors.Gray, 0.13);
    private static IBrush HoverBg => new SolidColorBrush(Colors.Gray, 0.06);
    private static Color Accent => Common.ParseAccentColor(Config.ThemeColor.Value);
    private static IBrush AccentBrush => new SolidColorBrush(Accent);
    private static IBrush SelectedBg => new SolidColorBrush(Accent, 0.16);
    private static IBrush CurrentBg => new SolidColorBrush(Accent, 0.09);
    private static IBrush TodayBg => new SolidColorBrush(Accent, 0.04);
    private static IBrush TodayHeaderBg => new SolidColorBrush(Accent, 0.07);
    private static IBrush CurrentHeaderBg => new SolidColorBrush(Accent, 0.08);

    public WeekScheduleView(IWeekScheduleHost host)
    {
        _host = host;
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var scroll = new ScrollViewer
        {
            Content = _rowsHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(_header, 0);
        Grid.SetRow(scroll, 1);
        root.Children.Add(_header);
        root.Children.Add(scroll);
        Content = root;
        Refresh();
    }

    private static string Tr(string key, params (string Name, object? Value)[] args) => AppUtils.Tr(key, args);

    public void Refresh()
    {
        _header.Children.Clear();
        _header.ColumnDefinitions = new ColumnDefinitions("96,*,*,*,*,*,*,*");
        _header.Children.Add(HeaderCell(CellText(Tr("timetable.time_range"), true), 0, header: true));
        for (var i = 0; i < 7; i++)
        {
            _header.Children.Add(BuildDayHeader(i));
        }

        _rowsHost.Children.Clear();
        _cells.Clear();
        var view = _host.View;
        var periods = view.Periods.Where(p => !p.IsBreak).ToList();
        var now = AppUtils.PreciseNow();
        var nowMin = now.Hour * 60 + now.Minute;
        var today = DateOnly.FromDateTime(now);
        var todayVisible = view.Days.Any(d => d.Date == today);
        var row = 0;
        foreach (var period in periods)
        {
            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("96,*,*,*,*,*,*,*"),
                MinHeight = 50,
            };
            var isNow = todayVisible &&
                        nowMin >= TimetableResolver.ToMinutes(period.Start) &&
                        nowMin < TimetableResolver.ToMinutes(period.End);
            var head = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Spacing = 1,
            };
            head.Children.Add(new TextBlock
            {
                Text = Tr("schedule.period_n", ("n", row + 1)),
                FontSize = ScheduleTypography.Caption,
                FontWeight = FontWeight.SemiBold,
                TextAlignment = TextAlignment.Left,
                Foreground = isNow ? AccentBrush : null,
            });
            head.Children.Add(new TextBlock
            {
                Text = $"{period.Start}~{period.End}",
                FontSize = ScheduleTypography.Meta,
                Opacity = isNow ? 0.85 : 0.55,
                TextAlignment = TextAlignment.Left,
            });
            rowGrid.Children.Add(HeaderCell(head, 0, header: false, now: isNow));
            for (var day = 0; day < 7; day++)
            {
                var cell = BuildCell(day, period, row);
                Grid.SetColumn(cell, day + 1);
                rowGrid.Children.Add(cell);
            }
            _rowsHost.Children.Add(rowGrid);
            row++;
        }

        if (periods.Count == 0)
        {
            _rowsHost.Children.Add(new TextBlock
            {
                Text = Tr("schedule.course_empty_hint"),
                FontSize = ScheduleTypography.Body,
                Opacity = 0.45,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(24, 48, 24, 24),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        if (_selectedPeriodId.Length > 0)
        {
            SetSelection(_selectedDay, _selectedPeriodId, true);
        }
    }

    private Control BuildDayHeader(int dayIndex)
    {
        var view = _host.View;
        var day = view.Days[dayIndex];
        var isToday = DateOnly.FromDateTime(AppUtils.PreciseNow()) == day.Date;
        var textBrush = ThemeSense.IsDark(this) ? Brushes.White : Brushes.Black;
        var panel = new StackPanel { Spacing = 1.5 };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        top.Children.Add(new TextBlock
        {
            Text = Tr($"timetable.{day.DayKey}"),
            FontSize = ScheduleTypography.Body,
            FontWeight = FontWeight.SemiBold,
            Foreground = isToday ? AccentBrush : textBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var dateText = new TextBlock
        {
            Text = $"{day.Date:MM/dd}",
            FontSize = ScheduleTypography.Meta,
            Opacity = isToday ? 1 : 0.5,
            Foreground = isToday ? AccentBrush : textBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(dateText, 1);
        top.Children.Add(dateText);
        panel.Children.Add(top);

        var hasLessons = day.HasPlan && HasVisibleLessons(day);
        var caption = day.IsWholeDay
            ? day.WholeDayName
            : day.HasPlan
                ? day.PlanName
                : Tr("schedule.no_plan");
        var desc = new TextBlock
        {
            Text = caption,
            FontSize = ScheduleTypography.Caption,
            FontWeight = hasLessons ? FontWeight.SemiBold : FontWeight.Normal,
            Opacity = hasLessons ? 0.9 : 0.4,
            Foreground = textBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(desc, day.HasPlan ? $"{day.PlanName} · {ShortRule(day.PlanLabel)}" : caption);
        var captionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        captionRow.Children.Add(desc);
        // 已排课显示设置
        if (!_host.IsReadOnly && day.HasPlan)
        {
            var action = new Button
            {
                Content = FAIcons.IconCenter(FASymbol.Settings, 11),
                FontSize = ScheduleTypography.Micro,
                Padding = new Thickness(4, 0, 4, 0),
                MinWidth = 0,
                MinHeight = 0,
                Height = 20,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(action, Tr("schedule.plan_settings"));
            action.Click += (_, e) =>
            {
                _host.EditPlan(dayIndex);
                e.Handled = true;
            };
            Grid.SetColumn(action, 1);
            captionRow.Children.Add(action);
        }
        panel.Children.Add(captionRow);

        var rule = day.IsWholeDay
            ? Tr($"schedule.day_mode_{day.WholeDayKind}")
            : hasLessons
                ? ShortRule(day.PlanLabel)
                : day.HasPlan
                    ? Tr("schedule.week_mode_none")
                    : "";
        if (rule.Length > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = rule,
                FontSize = ScheduleTypography.Micro,
                Opacity = 0.5,
                Foreground = textBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        return HeaderCell(panel, dayIndex + 1, header: true, today: isToday);
    }

    private static bool HasVisibleLessons(DayPlanView day) =>
        day.Cells.Any(cell => !cell.IsBreak && (cell.SubjectName.Length > 0 || cell.Badge.Length > 0));

    /// <summary>轮换标签</summary>
    private static string ShortRule(string label)
    {
        var sep = label.LastIndexOf(" · ", StringComparison.Ordinal);
        return sep >= 0 ? label[(sep + 3)..] : label;
    }

    private Control BuildCell(int dayIndex, TimetablePeriod period, int row)
    {
        var day = _host.View.Days[dayIndex];
        var cell = day.CellOf(period.Id);
        var name = cell?.SubjectName ?? "";
        var hasName = name.Length > 0;
        var textBrush = ThemeSense.IsDark(this) ? Brushes.White : Brushes.Black;
        var nameText = new TextBlock
        {
            Text = hasName ? name : "—",
            FontSize = ScheduleTypography.Body,
            TextAlignment = TextAlignment.Left,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Opacity = hasName ? 1 : 0.2,
            Foreground = cell?.IsCurrent == true ? AccentBrush : textBrush,
            FontWeight = cell?.IsCurrent == true ? FontWeight.SemiBold : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var contentGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        contentGrid.Children.Add(nameText);
        var badge = new Border
        {
            IsVisible = cell is { Badge.Length: > 0 },
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(5, 1, 5, 1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            Background = new SolidColorBrush(Colors.Gray, 0.16),
        };
        var badgeText = new TextBlock
        {
            Text = BadgeLabel(cell?.Badge ?? ""),
            FontSize = ScheduleTypography.Micro,
            TextAlignment = TextAlignment.Center,
        };
        badge.Child = badgeText;
        ApplyBadgeStyle(badge, badgeText, cell?.Badge ?? "");
        Grid.SetColumn(badge, 1);
        contentGrid.Children.Add(badge);
        if (cell is { Enabled: false })
        {
            nameText.TextDecorations = TextDecorations.Strikethrough;
            nameText.Opacity = 0.5;
        }

        var border = new Border
        {
            BorderBrush = LineBrush,
            BorderThickness = new Thickness(0, 0, 1, 1),
            Background = CellBackground(dayIndex, period.Id),
            Padding = new Thickness(10, 6, 8, 6),
            MinHeight = 50,
            Child = contentGrid,
        };
        border.PointerEntered += (_, _) =>
        {
            if (_selectedDay != dayIndex || _selectedPeriodId != period.Id)
            {
                border.Background = HoverBg;
            }
        };
        border.PointerExited += (_, _) =>
        {
            if (_selectedDay != dayIndex || _selectedPeriodId != period.Id)
            {
                border.Background = CellBackground(dayIndex, period.Id);
            }
        };
        border.PointerPressed += (_, e) =>
        {
            _host.SelectCell(dayIndex, period.Id);
            e.Handled = true;
        };
        border.DoubleTapped += (_, e) =>
        {
            if (_host.IsReadOnly || day.IsWholeDay)
            {
                return;
            }
            ShowSubjectPicker(border, dayIndex, period.Id);
            e.Handled = true;
        };
        _cells.Add(new CellVisual
        {
            DayIndex = dayIndex,
            PeriodId = period.Id,
            Cell = border,
            Name = nameText,
            Badge = badge,
            BadgeText = badgeText,
        });
        return border;
    }

    private IBrush CellBackground(int dayIndex, string periodId)
    {
        var view = _host.View;
        var day = view.Days[dayIndex];
        var cell = day.CellOf(periodId);
        if (cell?.IsCurrent == true)
        {
            return CurrentBg;
        }
        return day.Date == DateOnly.FromDateTime(AppUtils.PreciseNow()) ? TodayBg : Brushes.Transparent;
    }

    private static string BadgeLabel(string kind) => kind switch
    {
        ScheduleMark.Patch => Tr("schedule.src_patch"),
        ScheduleMark.Check => Tr("schedule.src_check"),
        ScheduleMark.Exam => Tr("schedule.src_exam"),
        ScheduleMark.Holiday => Tr("schedule.src_holiday"),
        _ => "",
    };

    private void ApplyBadgeStyle(Border badge, TextBlock text, string kind)
    {
        var color = kind switch
        {
            ScheduleMark.Patch => Color.FromRgb(0x37, 0x8A, 0xDD),
            ScheduleMark.Check => Color.FromRgb(0xE2, 0x4B, 0x4A),
            ScheduleMark.Exam => Color.FromRgb(0xEF, 0x9F, 0x27),
            ScheduleMark.Holiday => Color.FromRgb(0x63, 0x99, 0x22),
            _ => Colors.Gray,
        };
        badge.Background = new SolidColorBrush(color, 0.18);
        text.Foreground = new SolidColorBrush(color);
    }

    public void SelectCell(int dayIndex, string periodId)
    {
        if (_selectedPeriodId.Length > 0)
        {
            SetSelection(_selectedDay, _selectedPeriodId, false);
        }
        _selectedDay = dayIndex;
        _selectedPeriodId = periodId;
        SetSelection(dayIndex, periodId, true);
    }

    private void SetSelection(int dayIndex, string periodId, bool selected)
    {
        var textBrush = ThemeSense.IsDark(this) ? Brushes.White : Brushes.Black;
        foreach (var visual in _cells)
        {
            var isTarget = visual.DayIndex == dayIndex && visual.PeriodId == periodId;
            if (!isTarget)
            {
                continue;
            }
            visual.Cell.Background = selected ? SelectedBg : CellBackground(dayIndex, periodId);
            var cell = _host.View.Days[dayIndex].CellOf(periodId);
            visual.Name.Foreground = cell?.IsCurrent == true ? AccentBrush : textBrush;
            visual.Name.FontWeight = selected || cell?.IsCurrent == true ? FontWeight.SemiBold : FontWeight.Normal;
        }
    }

    public void Sync()
    {
        var view = _host.View;
        var textBrush = ThemeSense.IsDark(this) ? Brushes.White : Brushes.Black;
        foreach (var visual in _cells)
        {
            var day = view.Days[visual.DayIndex];
            var cell = day.CellOf(visual.PeriodId);
            var name = cell?.SubjectName ?? "";
            var hasName = name.Length > 0;
            var text = hasName ? name : "—";
            if (visual.Name.Text != text)
            {
                visual.Name.Text = text;
            }
            visual.Name.Opacity = hasName ? 1 : 0.2;
            visual.Name.Foreground = cell?.IsCurrent == true ? AccentBrush : textBrush;
            var selected = _selectedDay == visual.DayIndex && _selectedPeriodId == visual.PeriodId;
            visual.Name.FontWeight = selected || cell?.IsCurrent == true ? FontWeight.SemiBold : FontWeight.Normal;
            visual.Name.TextDecorations = cell is { Enabled: false } ? TextDecorations.Strikethrough : null;
            if (cell is { Enabled: false })
            {
                visual.Name.Opacity = 0.5;
            }
            var kind = cell?.Badge ?? "";
            visual.Badge.IsVisible = kind.Length > 0;
            visual.BadgeText.Text = BadgeLabel(kind);
            ApplyBadgeStyle(visual.Badge, visual.BadgeText, kind);
            visual.Cell.Background = selected ? SelectedBg : CellBackground(visual.DayIndex, visual.PeriodId);
        }
    }

    private void ShowSubjectPicker(Control anchor, int dayIndex, string periodId)
    {
        var flyout = new Flyout();
        var list = CreateSubjectList(_host.Subjects);
        list.MaxWidth = 300;
        list.MaxHeight = 320;
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is SubjectOption subject)
            {
                flyout.Hide();
                _host.CommitCell(dayIndex, periodId, subject.Id);
            }
        };
        var clear = new Button
        {
            Content = Tr("schedule.cell_clear"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        clear.Click += (_, _) =>
        {
            flyout.Hide();
            _host.CommitCell(dayIndex, periodId, "");
        };
        var host = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new ScrollViewer
                {
                    Content = list,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                },
                clear,
            },
        };
        flyout.Content = new Border
        {
            Padding = new Thickness(6),
            Child = host,
        };
        flyout.ShowAt(anchor);
    }

    /// <summary>科目网格</summary>
    public static ListBox CreateSubjectList(IReadOnlyList<SubjectOption> subjects)
    {
        var list = new ListBox
        {
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left,
            ItemsSource = subjects,
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }),
            ItemTemplate = new FuncDataTemplate<SubjectOption>((subject, _) =>
            {
                var text = new TextBlock
                {
                    Text = InitialOf(subject),
                    FontSize = 16,
                    Margin = new Thickness(2, 0, 0, 0),
                    IsHitTestVisible = false,
                };
                ToolTip.SetTip(text, subject.Name);
                return new Border
                {
                    Background = Brushes.Transparent,
                    Padding = new Thickness(8),
                    Child = text,
                };
            }, true),
        };
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(ListBoxItem.MinWidthProperty, 0d),
                new Setter(ListBoxItem.PaddingProperty, new Thickness(0)),
            },
        });
        return list;
    }

    private static string InitialOf(SubjectOption subject) =>
        subject.Short.Length > 0
            ? subject.Short[..1]
            : subject.Name.Length > 0 ? subject.Name[..1] : "?";

    private Border HeaderCell(Control content, int column, bool header, bool today = false, bool now = false)
    {
        var border = new Border
        {
            BorderBrush = LineBrush,
            BorderThickness = new Thickness(0, 0, 1, 1),
            Background = today ? TodayHeaderBg : now ? CurrentHeaderBg : Brushes.Transparent,
            Padding = header ? new Thickness(10, 8, 8, 8) : new Thickness(10, 5, 10, 5),
            MinHeight = header ? 68 : 50,
            Child = content,
        };
        if (column > 0)
        {
            Grid.SetColumn(border, column);
        }
        return border;
    }

    private static TextBlock CellText(string text, bool header) => new()
    {
        Text = text,
        FontSize = ScheduleTypography.Caption,
        FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
        Opacity = header ? 0.65 : 1,
        TextAlignment = TextAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
    };
}
