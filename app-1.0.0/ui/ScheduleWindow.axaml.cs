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

// 课程表窗口
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using Glimpseon.Core;
using Glimpseon.Core.Services;

namespace Glimpseon.UI;

public partial class ScheduleWindow : GlimpseonWindow, IWeekScheduleHost
{
    private static readonly string[] PeriodTypes = ["上课", "课间", "活动"];
    private static readonly string[] Parities = ["单周", "双周"];

    // 周视图列宽 行头 + 七日
    private const string WeekCols = "96,*,*,*,*,*,*,*";

    /// <summary>所在周周一</summary>
    private static DateOnly MondayOf(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    /// <summary>时段命令组</summary>
    private (Control Icon, string Label, Action OnClick)[] PeriodCommands() =>
    [
        (FAIcons.IconCenter(FASymbol.Add, 13), Tr("timetable.btn_class"), () => AddPeriod("上课")),
        (FAIcons.GlyphCenter(AppIcons.Clock, 13), Tr("timetable.btn_break"), () => AddPeriod("课间")),
        (FAIcons.IconCenter(FASymbol.Play, 13), Tr("timetable.btn_activity"), () => AddPeriod("活动")),
        (FAIcons.IconCenter(FASymbol.Delete, 13), Tr("timetable.btn_delete_row"), OnDeleteSelectedRow),
    ];

    /// <summary>计时器重启 防重复订阅</summary>
    private static void PulseTimer(ref DispatcherTimer? timer, TimeSpan interval, EventHandler onTick)
    {
        timer ??= new DispatcherTimer { Interval = interval };
        timer.Tick -= onTick;
        timer.Tick += onTick;
        timer.Stop();
        timer.Start();
    }

    // 落盘防抖 250ms
    private DispatcherTimer? _dutySaveDebounce;
    private DispatcherTimer? _subjectSaveDebounce;
    private DispatcherTimer? _rosterSaveDebounce;

    private void QueueDutySave() => PulseTimer(ref _dutySaveDebounce, TimeSpan.FromMilliseconds(250), (_, _) => _duty.Save());
    private void QueueSubjectSave() => PulseTimer(ref _subjectSaveDebounce, TimeSpan.FromMilliseconds(250), (_, _) => _subject.Save());
    private void QueueRosterSave() => PulseTimer(ref _rosterSaveDebounce, TimeSpan.FromMilliseconds(250), (_, _) => _roster.Save());

    // 历史与备份
    private readonly ScheduleHistory _history = new(40);
    private bool _historySuppress;
    private bool _historyCommitPosted;
    private bool _windowClosed;
    private string _historyMaster = "";
    private Button? _undoButton;
    private Button? _redoButton;

    private readonly Dictionary<string, Control> _pages = new();
    private FAFrame? _navFrame;
    private string _currentTag = "course";
    private bool _blockSync;

    private static string Tr(string key, params (string Name, object? Value)[] args) => AppUtils.Tr(key, args);

    // 主题笔刷
    private static IBrush LineBrush => new SolidColorBrush(Colors.Gray, 0.12);
    private static IBrush RowHoverBg => new SolidColorBrush(Colors.Gray, 0.05);
    private static IBrush AccentBrush => new SolidColorBrush(Common.ParseAccentColor(Config.ThemeColor.Value));
    private static IBrush SelCellBg
    {
        get
        {
            var c = Common.ParseAccentColor(Config.ThemeColor.Value);
            return new SolidColorBrush(Color.FromArgb(56, c.R, c.G, c.B));
        }
    }
    private static IBrush SelRowBg
    {
        get
        {
            var c = Common.ParseAccentColor(Config.ThemeColor.Value);
            return new SolidColorBrush(Color.FromArgb(22, c.R, c.G, c.B));
        }
    }

    // 语义色 exam/holiday/patch/check
    private static readonly IBrush ExamBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x9F, 0x27));
    private static readonly IBrush HolidayBrush = new SolidColorBrush(Color.FromRgb(0x63, 0x99, 0x22));
    private static readonly IBrush PatchBrush = new SolidColorBrush(Color.FromRgb(0x37, 0x8A, 0xDD));
    private static readonly IBrush CheckBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0x4B, 0x4A));

    // 活动总档案与分档案
    private ScheduleProfile _master = new();
    private TimetableDoc _timetable = new();
    private CourseDoc _course = new();
    private DutyDoc _duty = new();
    private SubjectDoc _subject = new();

    // 课表页
    private WeekScheduleView? _weekView;
    private WeekPlanView? _weekPlan;
    private DateOnly _courseViewMonday;
    private int _courseSelRow = -1;
    private int _courseSelCol = -1;
    private TextBlock _courseInfo = null!;
    private StackPanel _courseNormalPanel = null!;
    private CheckBox _courseAutoAdvance = null!;
    private bool _autoAdvance = true;
    private ListBox _subjectList = null!;
    private bool _subjectListSyncing;
    private Button? _courseClearButton;
    private Border _courseEditorCard = null!;
    private Control _courseEditorEmpty = null!;
    private StackPanel _courseEditorHost = null!;
    private StackPanel _linkagePanel = null!;
    private TextBlock _linkagePathLabel = null!;
    private ListBox _linkageTable = null!;
    private TextBlock? _courseCaption;
    private Control? _courseCommandBar;
    private TextBlock? _courseWeekLabel;
    private TextBlock? _courseWeekRange;
    private Button? _courseTodayButton;
    private readonly LinkageBridge _ciBridge = new();
    private readonly ClassWidgetsBridge _cwBridge = new();
    private LinkageBridgeBase? _activeBridge;
    private bool _linkageMode;
    private DispatcherTimer? _linkageTimer;

    // 时间表页
    private StackPanel _timeRowsHost = null!;
    private readonly List<Border> _timeBlocks = [];
    private readonly List<TextBlock> _timeBlockTexts = [];
    private StackPanel? _typeRadios;
    private TextBox _titleBox = null!;
    private ComboBox _timeDefaultSubjectCombo = null!;
    private CheckBox _timeHideDefaultCheck = null!;
    private CheckBox _cellEnabledCheck = null!;
    private DispatcherTimer? _titleDebounce;
    private Canvas? _timeCanvas;
    private ScrollViewer? _timeScroll;
    private DispatcherTimer? _zoomTimer;
    private int _timeSelRow = -1;
    private TimePicker _startPicker = null!;
    private TimePicker _endPicker = null!;
    private NumericUpDown _classDurSpin = null!;
    private NumericUpDown _breakDurSpin = null!;
    private StackPanel _timeEditHost = null!;
    private Control _timeEmpty = null!;
    private TextBlock? _timeCaption;
    private Control? _timeCommandBar;
    private Border? _timeEditorCard;
    private Border? _durCard;
    private TextBlock _timeMsg = null!;
    private int _dragIdx = -1;
    private double _dragY0;
    private int _dragOrigB;
    private int _blockDragIdx = -1;
    private double _blockDragY0;
    private int _blockDragStart;
    private int _blockDragEnd;
    private bool _blockDragActive;
    private DispatcherTimer? _timeMsgTimer;
    // 时间轴 min→px 1.8 留白62
    private double _timeScale = 1.8;
    private const double TimeScaleMax = 3.0;
    private const double TimeScaleMin = 0.6;
    private const double TimelineLeft = 62;
    private const int DayMinutes = 24 * 60;
    // 顶部留白 防刻度裁切
    private const double TimelinePadTop = 8;
    // 胶囊尺寸 随 scale 联动
    private double _dotSize = 36;
    private double _dotH = 4;
    // 缩放锚点 视口中心分钟
    private double _zoomAnchorMin;
    // 胶囊 宽度变更重排
    private readonly List<Border> _timeDots = [];
    // 首渲染滚动锚定
    private bool _autoScrollPending = true;

    // 调课页
    // 整日类型索引 对应 day_mode_* 标签序
    private const int DayModeNormal = 0;
    private const int DayModePlan = 1;
    private const int DayModeExam = 2;
    private const int DayModeHoliday = 3;
    private DateOnly _adjustMonday;
    private DateOnly _adjustSelDate;
    private int _adjustSelPeriod = -1;
    private (DateOnly Date, int Period, string Subject)? _adjustSwap;
    private (DateOnly Date, int Period)? _adjustEditorKey;
    private readonly Dictionary<(DateOnly Date, int Period), Border> _adjustCells = [];
    private StackPanel _adjustGridHost = null!;
    private TextBlock _adjustWeekLabel = null!;
    private TextBlock _adjustCellLabel = null!;
    private TextBlock _adjustSourceLabel = null!;
    private TextBlock _adjustMsg = null!;
    private DispatcherTimer? _adjustMsgTimer;
    private Border _adjustSwapBanner = null!;
    private TextBox _adjustSubjectBox = null!;
    private TextBox _adjustRoomBox = null!;
    private TextBox? _adjustDayNameBox;
    private ComboBox? _adjustPlanCombo;
    private ComboBox _adjustDayModeCombo = null!;
    private StackPanel _dayModeHost = null!;
    private StackPanel _dayOps = null!;
    private TextBlock _adjustSummary = null!;
    private Control _adjustEmpty = null!;
    private StackPanel _adjustEditHost = null!;
    private Button _adjustSwapBtn = null!;
    private Button _adjustSaveCellBtn = null!;
    private FAMenuFlyoutItem _adjustSetDefaultBtn = null!;

    // 值周表页
    private StackPanel _dutyRowsHost = null!;
    private Control _dutyTableEmpty = null!;
    private readonly List<Border> _dutyCells = [];
    private readonly List<ComboBox> _dutyParityCombos = [];
    private readonly List<ComboBox> _dutyWeekdayCombos = [];
    private readonly List<TextBox> _dutyGroupEditors = [];
    private readonly List<TextBox> _dutyNameEditors = [];
    private readonly List<TextBox> _dutyRoleEditors = [];
    private int _dutySelRow = -1;
    private int _dutySelCol = -1;
    private StackPanel _dutyEditHost = null!;
    private Control _dutyEmpty = null!;
    private ComboBox _dutyParityCombo = null!;
    private ComboBox _dutyWeekdayCombo = null!;
    private TextBox _dutyGroupEdit = null!;
    private TextBox _dutyNameEdit = null!;
    private TextBox _dutyRoleEdit = null!;
    private TextBlock? _dutyCaption;
    private Control? _dutyCommandBar;
    private Border? _dutyEditorCard;

    // 花名册页
    private RosterDoc _roster = new();
    private StackPanel _rosterRowsHost = null!;
    private Control _rosterTableEmpty = null!;
    private readonly List<Border> _rosterCells = [];
    private int _rosterSelRow = -1;
    private int _rosterSelCol = -1;
    private StackPanel _rosterEditHost = null!;
    private Control _rosterEmpty = null!;
    private TextBox _rosterNoEdit = null!;
    private TextBox _rosterNameEdit = null!;
    private TextBox _rosterSearch = null!;
    private TextBlock _rosterResult = null!;
    private TextBlock _rosterCount = null!;
    private TextBlock? _rosterCaption;
    private Control? _rosterCommandBar;
    private Border? _rosterEditorCard;
    private int _rosterFlashRow = -1;
    private bool _drawing;
    private DispatcherTimer? _drawTimer;

    // 学科页
    private StackPanel _subjectRowsHost = null!;
    private Control _subjectTableEmpty = null!;
    private readonly List<Border> _subjectCells = [];
    private readonly List<TextBox> _subjectNameEditors = [];
    private readonly List<TextBox> _subjectShortEditors = [];
    private readonly List<TextBox> _subjectTeacherEditors = [];
    private readonly List<CheckBox> _subjectOutdoorChecks = [];
    private int _subjectSelRow = -1;
    private int _subjectSelCol = -1;
    private StackPanel _subjectEditHost = null!;
    private Control _subjectEmpty = null!;
    private TextBox _subjectNameEdit = null!;
    private TextBox _subjectShortEdit = null!;
    private TextBox _subjectTeacherEdit = null!;
    private CheckBox _subjectOutdoorCheck = null!;
    private ComboBox _subjectColorCombo = null!;

    /// <summary>科目预设色板 0=自动</summary>
    private static readonly List<(string Label, string Hex)> SubjectColors =
    [
        ("自动", ""),
        ("红 #E24B4A", "#E24B4A"),
        ("橙 #EF9F27", "#EF9F27"),
        ("黄 #BA7517", "#BA7517"),
        ("绿 #639922", "#639922"),
        ("青 #1D9E75", "#1D9E75"),
        ("蓝 #378ADD", "#378ADD"),
        ("紫 #7F77DD", "#7F77DD"),
        ("粉 #D4537E", "#D4537E"),
        ("灰 #888780", "#888780"),
    ];
    private TextBlock? _subjectCaption;
    private TextBlock? _adjustCaption;
    private Control? _subjectCommandBar;
    private Border? _subjectEditorCard;

    // 跟随外部时内存副本
    private List<ScheduleRow>? _followRows;
    private TimetableDoc _followTimetable = new();
    private CourseDoc _followCourse = new();

    private TextBlock? _profileToolbarName;
    private Button? _profileButton;
    private ListBox? _profileList;
    private bool _profileListSyncing;
    private readonly Dictionary<string, (TextBlock Label, Button Button)> _subButtons = [];

    /// <summary>当前页面分档案名</summary>
    private string SubProfileName(string type) => type switch
    {
        "course" => _master.Course,
        "timetable" => _master.Timetable,
        "duty" => _master.Duty,
        "roster" => _master.Roster,
        _ => _master.Subject,
    };

    /// <summary>分档案按钮</summary>
    private Button MakeSubProfileButton(string type)
    {
        var label = new TextBlock
        {
            Text = SubButtonLabel(type),
            FontSize = ScheduleTypography.Body,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 150,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(FAIcons.IconCenter(FASymbol.Folder, 13));
        if (type == "course")
        {
            content.Children.Add(new TextBlock
            {
                Text = Tr("schedule.default_course_short"),
                FontSize = ScheduleTypography.Meta,
                Opacity = 0.55,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        content.Children.Add(label);
        content.Children.Add(FAIcons.IconCenter(FASymbol.ChevronDown, 9));
        var btn = new Button
        {
            Content = content,
            MinHeight = 32,
            Padding = new Thickness(10, 0, 10, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Flyout = BuildSubProfileMenu(type),
        };
        if (type == "course")
        {
            ToolTip.SetTip(btn, Tr("schedule.default_course_hint"));
        }
        _subButtons[type] = (label, btn);
        return btn;
    }

    private MenuFlyout BuildSubProfileMenu(string type)
    {
        var menu = new MenuFlyout();
        var current = SubProfileName(type);
        if (type == "course")
        {
            // 空课表收进更多
            var all = ScheduleStore.ListSubs(type);
            var visible = VisibleCourseNames(all, current);
            foreach (var name in visible)
            {
                var pick = name;
                var item = new MenuItem
                {
                    Header = name,
                    FontSize = ScheduleTypography.Body,
                    Icon = name == current ? FAIcons.Icon(FASymbol.Checkmark, 13) : null,
                };
                item.Click += (_, _) => BindSub(_master.Name, type, pick);
                menu.Items.Add(item);
            }
            var hidden = all.Where(name => !visible.Contains(name)).ToList();
            if (hidden.Count > 0)
            {
                var more = new MenuItem
                {
                    Header = Tr("schedule.more_courses"),
                    Icon = FAIcons.Icon(FASymbol.More, 13),
                    FontSize = ScheduleTypography.Body,
                };
                foreach (var name in hidden)
                {
                    var pick = name;
                    var item = new MenuItem { Header = name, FontSize = ScheduleTypography.Body };
                    item.Click += (_, _) => BindSub(_master.Name, type, pick);
                    more.Items.Add(item);
                }
                menu.Items.Add(more);
            }
            menu.Items.Add(new Separator());
            var manage = new MenuItem
            {
                Header = Tr("schedule.manage_courses"),
                Icon = FAIcons.Icon(FASymbol.Settings, 13),
                FontSize = ScheduleTypography.Body,
            };
            var add = new MenuItem { Header = Tr("schedule.sub_new"), Icon = FAIcons.Icon(FASymbol.Add, 13), FontSize = ScheduleTypography.Body };
            add.Click += (_, _) => CreateSubFor(_master.Name, type);
            manage.Items.Add(add);
            var rename = new MenuItem { Header = Tr("schedule.profile_rename"), Icon = FAIcons.Icon(FASymbol.Edit, 13), FontSize = ScheduleTypography.Body, IsEnabled = current.Length > 0 };
            rename.Click += (_, _) => RenameSub(type, current);
            manage.Items.Add(rename);
            var copy = new MenuItem { Header = Tr("schedule.profile_copy"), Icon = FAIcons.Icon(FASymbol.Copy, 13), FontSize = ScheduleTypography.Body, IsEnabled = current.Length > 0 };
            copy.Click += (_, _) =>
            {
                ScheduleStore.CopySub(type, current);
                AfterSubChanged();
            };
            manage.Items.Add(copy);
            var delete = new MenuItem
            {
                Header = Tr("schedule.profile_delete"),
                Icon = FAIcons.Icon(FASymbol.Delete, 13),
                FontSize = ScheduleTypography.Body,
                IsEnabled = current.Length > 0 && all.Count > 1,
            };
            delete.Click += (_, _) => DeleteSub(type, current);
            manage.Items.Add(delete);
            manage.Items.Add(new Separator());
            var import = new MenuItem { Header = Tr("schedule.sub_import"), Icon = FAIcons.Icon(FASymbol.Import, 13), FontSize = ScheduleTypography.Body };
            import.Click += (_, _) => ImportSubTo(_master.Name, type);
            manage.Items.Add(import);
            menu.Items.Add(manage);
            return menu;
        }
        foreach (var name in ScheduleStore.ListSubs(type))
        {
            var pick = name;
            var item = new MenuItem
            {
                Header = name,
                FontSize = ScheduleTypography.Body,
                Icon = name == current ? FAIcons.Icon(FASymbol.Checkmark, 13) : null,
            };
            item.Click += (_, _) => BindSub(_master.Name, type, pick);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var addSub = new MenuItem { Header = Tr("schedule.sub_new"), Icon = FAIcons.Icon(FASymbol.Add, 13), FontSize = ScheduleTypography.Body };
        addSub.Click += (_, _) => CreateSubFor(_master.Name, type);
        menu.Items.Add(addSub);
        var renameSub = new MenuItem { Header = Tr("schedule.profile_rename"), Icon = FAIcons.Icon(FASymbol.Edit, 13), FontSize = ScheduleTypography.Body, IsEnabled = current.Length > 0 };
        renameSub.Click += (_, _) => RenameSub(type, current);
        menu.Items.Add(renameSub);
        var copySub = new MenuItem { Header = Tr("schedule.profile_copy"), Icon = FAIcons.Icon(FASymbol.Copy, 13), FontSize = ScheduleTypography.Body, IsEnabled = current.Length > 0 };
        copySub.Click += (_, _) =>
        {
            ScheduleStore.CopySub(type, current);
            AfterSubChanged();
        };
        menu.Items.Add(copySub);
        var deleteSub = new MenuItem
        {
            Header = Tr("schedule.profile_delete"),
            Icon = FAIcons.Icon(FASymbol.Delete, 13),
            FontSize = ScheduleTypography.Body,
            IsEnabled = current.Length > 0 && ScheduleStore.ListSubs(type).Count > 1,
        };
        deleteSub.Click += (_, _) => DeleteSub(type, current);
        menu.Items.Add(deleteSub);
        menu.Items.Add(new Separator());
        var importSub = new MenuItem { Header = Tr("schedule.sub_import"), Icon = FAIcons.Icon(FASymbol.Import, 13), FontSize = ScheduleTypography.Body };
        importSub.Click += (_, _) => ImportSubTo(_master.Name, type);
        menu.Items.Add(importSub);
        return menu;
    }

    /// <summary>可见课表</summary>
    private List<string> VisibleCourseNames(IReadOnlyList<string> all, string current)
    {
        var referenced = new HashSet<string>(
            _master.Courses.Select(c => c["course"]?.GetValue<string>() ?? ""));
        var list = new List<string>();
        foreach (var name in all)
        {
            if (name == current || referenced.Contains(name) || CourseHasContent(CourseDoc.LoadOrDefault(name)))
            {
                list.Add(name);
            }
        }
        return list;
    }

    private static bool CourseHasContent(CourseDoc doc)
    {
        foreach (var (_, row) in doc.Courses)
        {
            foreach (var (_, value) in row)
            {
                if ((value?.GetValue<string>() ?? "").Length > 0)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private void RefreshSubProfileButtons()
    {
        foreach (var (type, (label, button)) in _subButtons)
        {
            label.Text = SubButtonLabel(type);
            button.Flyout = BuildSubProfileMenu(type);
        }
    }

    /// <summary>分档案按钮文案</summary>
    private string SubButtonLabel(string type)
    {
        var name = SubProfileName(type);
        if (type == "course" && name.Length > 0 &&
            !CourseHasContent(CourseDoc.LoadOrDefault(name)))
        {
            return $"{name}（{Tr("schedule.empty_course_short")}）";
        }
        return name;
    }

    /// <summary>档案工具栏</summary>
    private void BuildProfileToolbar()
    {
        var openBtn = MakeTextToolButton(FAIcons.IconCenter(FASymbol.Document, 13), _master.Name, () => { });
        _profileToolbarName = ((StackPanel)openBtn.Content!).Children.OfType<TextBlock>().FirstOrDefault();
        ToolTip.SetTip(openBtn, Tr("schedule.profile_manage"));
        openBtn.Flyout = BuildProfileFlyout();
        _profileButton = openBtn;
        ProfileToolbar.Children.Add(openBtn);

        var undoBtn = MakeTextToolButton(FAIcons.IconCenter(FASymbol.Undo, 13), Tr("schedule.undo"), OnUndo);
        _undoButton = undoBtn;
        ToolTip.SetTip(undoBtn, Tr("schedule.undo"));
        ProfileToolbar.Children.Add(undoBtn);

        var redoBtn = MakeTextToolButton(FAIcons.IconCenter(FASymbol.Redo, 13), Tr("schedule.redo"), OnRedo);
        _redoButton = redoBtn;
        ToolTip.SetTip(redoBtn, Tr("schedule.redo"));
        ProfileToolbar.Children.Add(redoBtn);

        var saveBtn = MakeTextToolButton(FAIcons.GlyphCenter(AppIcons.Save, 13), Tr("schedule.profile_save"), SaveAllDocs);
        ToolTip.SetTip(saveBtn, Tr("schedule.profile_save_tip"));
        ProfileToolbar.Children.Add(saveBtn);

        var ioBtn = MakeTextToolButton(FAIcons.IconCenter(FASymbol.Download, 13), Tr("schedule.profile_io"), () => { });
        ioBtn.Flyout = BuildProfileIoMenu();
        ProfileToolbar.Children.Add(ioBtn);
        UpdateHistoryButtons();
    }

    // 导入导出与备份
    private MenuFlyout BuildProfileIoMenu()
    {
        var menu = new MenuFlyout();
        var import = new MenuItem { Header = Tr("schedule.profile_import"), Icon = FAIcons.Icon(FASymbol.Import, 14) };
        import.Click += (_, _) => OnImportMaster();
        menu.Items.Add(import);
        var export = new MenuItem { Header = Tr("schedule.profile_export"), Icon = FAIcons.Icon(FASymbol.Save, 14) };
        export.Click += (_, _) => ExportMaster(_master.Name);
        menu.Items.Add(export);
        menu.Items.Add(new Separator());

        var backupNow = new MenuItem { Header = Tr("schedule.backup_now"), Icon = FAIcons.Icon(FASymbol.Save, 14) };
        backupNow.Click += (_, _) => OnBackupNow();
        menu.Items.Add(backupNow);
        var restore = new MenuItem { Header = Tr("schedule.backup_restore"), Icon = FAIcons.Icon(FASymbol.Refresh, 14) };
        menu.Opening += (_, _) => FillRestoreBackupMenu(restore);
        menu.Items.Add(restore);
        var backupDir = new MenuItem { Header = Tr("schedule.open_backup_dir"), Icon = FAIcons.Icon(FASymbol.Folder, 14) };
        backupDir.Click += (_, _) => OnOpenBackupFolder();
        menu.Items.Add(backupDir);
        menu.Items.Add(new Separator());

        var folder = new MenuItem { Header = Tr("schedule.open_folder"), Icon = FAIcons.Icon(FASymbol.Folder, 14) };
        folder.Click += (_, _) => OnOpenFolder();
        menu.Items.Add(folder);
        return menu;
    }

    private void FillRestoreBackupMenu(MenuItem root)
    {
        root.Items.Clear();
        var backups = ScheduleBackupService.ListBackups();
        if (backups.Count == 0)
        {
            root.Items.Add(new MenuItem
            {
                Header = Tr("schedule.backup_none"),
                IsEnabled = false,
                FontSize = ScheduleTypography.Body,
            });
            return;
        }
        foreach (var info in backups.Take(10))
        {
            var header = $"{info.CreatedAt:MM-dd HH:mm} · {info.Master} · {BackupReasonLabel(info.Reason)}";
            var item = new MenuItem { Header = header, FontSize = ScheduleTypography.Body };
            item.Click += (_, _) => RestoreFromBackup(info);
            root.Items.Add(item);
        }
    }

    private static string BackupReasonLabel(string reason) => reason switch
    {
        ScheduleBackupService.ReasonAuto => Tr("schedule.backup_reason_auto"),
        ScheduleBackupService.ReasonManual => Tr("schedule.backup_reason_manual"),
        _ => reason,
    };

    private void OnBackupNow()
    {
        try
        {
            SaveAllDocs();
            var path = ScheduleBackupService.CreateBackup(_master, ScheduleBackupService.ReasonManual);
            Notify(Tr("schedule.backup_done", ("name", Path.GetFileName(path))));
            Log.Info($"[课表窗口] 手动备份完成: {path}");
        }
        catch (Exception e)
        {
            Log.Error($"[课表窗口] 手动备份失败: {e.Message}");
            Notify($"{Tr("schedule.backup_failed")}: {e.Message}", FAInfoBarSeverity.Error);
        }
    }

    private async void RestoreFromBackup(ScheduleBackupInfo info)
    {
        if (OwnerWindow is null)
        {
            return;
        }
        try
        {
            if (!await Common.Confirm(OwnerWindow, Tr("schedule.backup_restore_title"),
                    Tr("schedule.backup_restore_ask",
                        ("name", info.Master),
                        ("time", info.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss")))))
            {
                return;
            }
            var restored = ScheduleBackupService.RestoreBackup(info.Path);
            RefreshProfileList();
            Notify(Tr("schedule.backup_restored", ("name", restored.Name)));
            Log.Info($"[课表窗口] 已从备份恢复: {info.Path} -> {restored.Name}");
        }
        catch (Exception e)
        {
            Log.Error($"[课表窗口] 恢复备份失败: {e.Message}");
            Notify($"{Tr("schedule.backup_restore_failed")}: {e.Message}", FAInfoBarSeverity.Error);
        }
    }

    private void OnOpenBackupFolder()
    {
        Directory.CreateDirectory(ScheduleBackupService.BackupDir);
        Process.Start(new ProcessStartInfo { FileName = ScheduleBackupService.BackupDir, UseShellExecute = true });
    }

    // 历史基线

    private void SyncHistoryBaseline()
    {
        if (_master.Name == _historyMaster)
        {
            return;
        }
        _history.Reset(ScheduleSnapshots.Capture(_master.Name));
        _historyMaster = _master.Name;
        UpdateHistoryButtons();
    }

    private void OnProfileWritten(string path)
    {
        if (_historySuppress)
        {
            return;
        }
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnProfileWritten(path));
            return;
        }
        var root = Paths.DataProfile.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        var backupRoot = ScheduleBackupService.BackupDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (path.StartsWith(backupRoot, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        if (_historyCommitPosted)
        {
            return;
        }
        _historyCommitPosted = true;
        // 单次操作落盘批次 一步快照
        Dispatcher.UIThread.Post(() =>
        {
            _historyCommitPosted = false;
            if (!_windowClosed)
            {
                CommitHistoryFromDisk();
            }
        }, DispatcherPriority.Normal);
    }

    private void CommitHistoryFromDisk()
    {
        if (_historySuppress || _master.Name.Length == 0)
        {
            return;
        }
        try
        {
            var snapshot = ScheduleSnapshots.Capture(_master.Name);
            if (_historyMaster != _master.Name)
            {
                _history.Reset(snapshot);
                _historyMaster = _master.Name;
                UpdateHistoryButtons();
                return;
            }
            if (!_history.Commit(snapshot))
            {
                return;
            }
            UpdateHistoryButtons();
            TryAutoBackup();
        }
        catch (Exception e)
        {
            Log.Warning($"[课表窗口] 历史记录失败: {e.Message}");
        }
    }

    private void TryAutoBackup()
    {
        try
        {
            var masterPath = ScheduleStore.MasterPath(_master.Name);
            if (!File.Exists(masterPath))
            {
                return;
            }
            var master = ScheduleProfile.Load(masterPath);
            var previous = _historySuppress;
            _historySuppress = true;
            try
            {
                var path = ScheduleBackupService.AutoBackupIfDue(master);
                if (path is not null)
                {
                    Log.Info($"[课表窗口] 自动备份完成: {path}");
                }
            }
            finally
            {
                _historySuppress = previous;
            }
        }
        catch (Exception e)
        {
            Log.Warning($"[课表窗口] 自动备份失败: {e.Message}");
        }
    }

    private void UpdateHistoryButtons()
    {
        if (_undoButton is not null)
        {
            _undoButton.IsEnabled = _history.CanUndo;
        }
        if (_redoButton is not null)
        {
            _redoButton.IsEnabled = _history.CanRedo;
        }
    }

    private void OnUndo()
    {
        CommitHistoryFromDisk();
        var snapshot = _history.Undo();
        if (snapshot is null)
        {
            UpdateHistoryButtons();
            return;
        }
        RestoreHistorySnapshot(snapshot, "schedule.undo");
    }

    private void OnRedo()
    {
        var snapshot = _history.Redo();
        if (snapshot is null)
        {
            UpdateHistoryButtons();
            return;
        }
        RestoreHistorySnapshot(snapshot, "schedule.redo");
    }

    private void RestoreHistorySnapshot(ScheduleSnapshot snapshot, string labelKey)
    {
        var previous = _historySuppress;
        _historySuppress = true;
        try
        {
            ScheduleSnapshots.Restore(snapshot);
            LoadActive();
        }
        catch (Exception e)
        {
            Log.Error($"[课表窗口] {Tr(labelKey)}失败: {e.Message}");
            Notify($"{Tr(labelKey)}: {e.Message}", FAInfoBarSeverity.Error);
        }
        finally
        {
            _historySuppress = previous;
        }
        RefreshAllPages();
        RefreshProfileList();
        RefreshSubProfileButtons();
        UpdateHistoryButtons();
        Log.Info($"[课表窗口] {Tr(labelKey)} 档案={_master.Name} 剩余撤销={_history.UndoCount} 重做={_history.RedoCount}");
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _windowClosed = true;
        ScheduleStore.Written -= OnProfileWritten;
        CommitHistoryFromDisk();
        TryAutoBackup();
    }

    private Flyout BuildProfileFlyout()
    {
        var host = new StackPanel { Spacing = 8, Width = 296 };
        host.Children.Add(new TextBlock
        {
            Text = Tr("schedule.profile_manage"),
            FontSize = ScheduleTypography.Body,
            FontWeight = FontWeight.SemiBold,
        });
        host.Children.Add(MakeFieldLabel(Tr("timetable.profile_source")));
        var sourceCombo = MakeSourceCombo();
        host.Children.Add(sourceCombo);
        var followItem = Config.ProfileSource.Value is "classisland" or "classwidgets"
            ? FollowItemOf(_master.Name)
            : null;
        if (followItem is not null)
        {
            var follow = followItem;
            var toggle = new ToggleSwitch
            {
                IsChecked = follow.Value,
                OnContent = Tr("schedule.follow_mode_follow"),
                OffContent = Tr("schedule.follow_mode_edit"),
            };
            ToolTip.SetTip(toggle, Tr("schedule.follow_mode"));
            toggle.IsCheckedChanged += (_, _) =>
            {
                var wantFollow = toggle.IsChecked == true;
                if (follow.Value == wantFollow)
                {
                    return;
                }
                follow.Value = wantFollow;
                if (!wantFollow)
                {
                    PersistFollowSnapshot();
                }
                AfterSubChanged();
                ApplySourceMode(Config.ProfileSource.Value);
            };
            host.Children.Add(MakeField(Tr("schedule.follow_mode"), toggle));
        }
        host.Children.Add(new Separator { Margin = new Thickness(0, 2, 0, 0) });
        _profileList = new ListBox
        {
            MaxHeight = 280,
            ItemTemplate = new FuncDataTemplate<string>(
                (name, _) => name is null ? new Control() : BuildProfileRow(name),
                true),
        };
        _profileList.SelectionChanged += OnProfileListSelectionChanged;
        host.Children.Add(_profileList);
        var ops = new WrapPanel { Orientation = Orientation.Horizontal };
        var addBtn = MakeSmallButton(Tr("schedule.profile_add"), () =>
        {
            OnAddMaster();
            RefreshProfileList();
        });
        addBtn.IsVisible = Config.ProfileSource.Value == "Glimpseon";
        addBtn.Margin = new Thickness(0, 0, 6, 6);
        var folderBtn = MakeSmallButton(Tr("schedule.open_folder"), OnOpenFolder);
        folderBtn.Margin = new Thickness(0, 0, 6, 6);
        ops.Children.Add(addBtn);
        ops.Children.Add(folderBtn);
        host.Children.Add(ops);
        RefreshProfileList();
        return new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = new Border { Padding = new Thickness(14, 12, 14, 10), Child = host },
        };
    }

    private Control BuildProfileRow(string name)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            MinHeight = 34,
        };
        var label = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = ScheduleTypography.Body,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (name == ActiveMasterItem().Value)
        {
            var accent = Common.ParseAccentColor(Config.ThemeColor.Value);
            label.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(38, accent.R, accent.G, accent.B)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 1, 6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = Tr("schedule.profile_in_use"),
                    FontSize = 10,
                    Foreground = AccentBrush,
                },
            });
        }
        row.Children.Add(label);
        var more = new Button
        {
            Content = FAIcons.Icon(FASymbol.More, 14),
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        var menu = new MenuFlyout();
        var rename = new MenuItem { Header = Tr("schedule.profile_rename"), Icon = FAIcons.Icon(FASymbol.Edit, 13) };
        rename.Click += (_, _) => RenameMaster(name);
        var copy = new MenuItem { Header = Tr("schedule.profile_copy"), Icon = FAIcons.Icon(FASymbol.Copy, 13) };
        copy.Click += (_, _) =>
        {
            ScheduleStore.CopyMaster(name);
            RefreshProfileList();
        };
        var export = new MenuItem { Header = Tr("schedule.profile_export"), Icon = FAIcons.Icon(FASymbol.Save, 13) };
        export.Click += (_, _) => ExportMaster(name);
        var delete = new MenuItem { Header = Tr("schedule.profile_delete"), Icon = FAIcons.Icon(FASymbol.Delete, 13) };
        delete.Click += (_, _) => DeleteMaster(name);
        menu.Items.Add(rename);
        menu.Items.Add(copy);
        menu.Items.Add(export);
        menu.Items.Add(new Separator());
        menu.Items.Add(delete);
        more.Flyout = menu;
        Grid.SetColumn(more, 1);
        row.Children.Add(more);
        return row;
    }

    private void OnProfileListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_profileListSyncing || _profileList?.SelectedItem is not string name || name.Length == 0)
        {
            return;
        }
        if (name == ActiveMasterItem().Value)
        {
            return;
        }
        UseMaster(name);
    }

    private void RefreshProfileList()
    {
        if (_profileToolbarName is not null)
        {
            _profileToolbarName.Text = _master.Name;
        }
        if (_profileList is null)
        {
            return;
        }
        _profileListSyncing = true;
        var names = VisibleMasters();
        _profileList.ItemsSource = names;
        _profileList.SelectedItem = names.FirstOrDefault(n => n == ActiveMasterItem().Value);
        _profileListSyncing = false;
    }

    /// <summary>保存全部档案</summary>
    private void SaveAllDocs()
    {
        var migrated = ScheduleRules.MigrateLegacyPlanRules(_master);
        if (migrated > 0)
        {
            Log.Info($"[课表窗口] 迁移旧轮换表规则: {migrated} 张课表");
            _course = CourseDoc.LoadOrDefault(_master.Course);
            _master = ScheduleStore.LoadMaster(_master.Name);
        }
        _master.Save();
        if (!_linkageMode)
        {
            _timetable.Save();
            _course.Save();
        }
        _duty.Save();
        _subject.Save();
        _roster.Save();
        Log.Info("[课表窗口] 已保存全部档案");
    }

    /// <summary>课表来源选择</summary>
    private ComboBox MakeSourceCombo()
    {
        var combo = new ComboBox { MinWidth = 150, HorizontalAlignment = HorizontalAlignment.Stretch };
        combo.Items.Add("Glimpseon");
        combo.Items.Add("ClassIsland");
        combo.Items.Add("ClassWidgets");
        // 提供者显示名 重名补 id
        var pluginProviders = PluginService.ScheduleProviders.ToList();
        var duplicatedNames = pluginProviders
            .GroupBy(x => x.Value.Name)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var p in pluginProviders)
        {
            var label = duplicatedNames.Contains(p.Value.Name)
                ? $"{p.Value.Name} ({p.Value.PluginId})"
                : p.Value.Name;
            combo.Items.Add(label);
        }
        var buildSource = Config.ProfileSource.Value ?? "";
        if (buildSource.StartsWith("plugin:", StringComparison.Ordinal))
        {
            var key = buildSource["plugin:".Length..];
            var pIdx = pluginProviders.FindIndex(x => x.Key == key || x.Value.PluginId == key);
            combo.SelectedIndex = pIdx >= 0 ? 3 + pIdx : 0;
        }
        else
        {
            combo.SelectedIndex = buildSource switch
            {
                "classisland" => 1,
                "classwidgets" => 2,
                _ => 0,
            };
        }
        combo.SelectionChanged += (_, _) =>
        {
            if (_blockSync)
            {
                return;
            }
            string source;
            var sel = combo.SelectedIndex;
            if (sel >= 3 && sel - 3 < pluginProviders.Count)
            {
                source = "plugin:" + pluginProviders[sel - 3].Key;
            }
            else
            {
                source = sel switch
                {
                    1 => "classisland",
                    2 => "classwidgets",
                    _ => "Glimpseon",
                };
            }
            Log.Info($"[课表窗口] 切换档案来源: {source}");
            Config.ProfileSource.Value = source;
            SwitchSource(source);
        };
        ToolTip.SetTip(combo, Tr("timetable.profile_source"));
        return combo;
    }

    private Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window;

    /// <summary>弹出消息条</summary>
    private void Notify(string message, FAInfoBarSeverity severity = FAInfoBarSeverity.Success)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            var bar = new FAInfoBar
            {
                Severity = severity,
                Title = Tr("common.info"),
                Message = message,
                IsOpen = true,
                IsClosable = true,
            };
            bar.Closed += (_, _) => ToastHost.Children.Remove(bar);
            ToastHost.Children.Add(bar);
            var delay = severity is FAInfoBarSeverity.Warning or FAInfoBarSeverity.Error ? 6000 : 3000;
            _ = Task.Delay(delay).ContinueWith(_ =>
                Dispatcher.UIThread.Post(() => bar.IsOpen = false), TaskScheduler.Default);
        });
    }

    public ScheduleWindow()
    {
        InitializeComponent();
        Title = Tr("schedule.title");
        TitleLabel.Text = Tr("schedule.title");

        // 标题栏待重启徽标
        Common.InitRestartBadge(RestartBadge, this);

        try
        {
            var iconPath = Paths.GetResourcePath(Constants.AppIcon);
            if (File.Exists(iconPath))
            {
                WindowIcon.Source = new Avalonia.Media.Imaging.Bitmap(iconPath);
            }
        }
        catch (Exception e)
        {
            Log.Debug($"[课表窗口] 图标缺失留空: {e.Message}");
        }
        VersionText.Text = Paths.Version;

        SetNavLabels();
        ScheduleStore.Written += OnProfileWritten;
        Closed += OnWindowClosed;
        LoadActive();
        AddHandler(InputElement.PointerMovedEvent, OnBlockMoved, RoutingStrategies.Tunnel, true);
        AddHandler(InputElement.PointerReleasedEvent, OnBlockReleased, RoutingStrategies.Tunnel, true);
        BuildPages();
        BuildProfileToolbar();
        UpdateCaptions();
        _navFrame = new FAFrame { IsNavigationStackEnabled = false, NavigationPageFactory = PassThroughNavigationPageFactory.Instance };
        Nav.Content = _navFrame;
        if (_pages.TryGetValue("course", out var firstPage))
        {
            _navFrame.Content = firstPage;
        }
        Nav.SelectedItem = NavCourse;

        _linkageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _linkageTimer.Tick += (_, _) => RefreshLinkageTable();

        var currentSource = Config.ProfileSource.Value;
        if (currentSource != "Glimpseon")
        {
            ApplySourceMode(currentSource);
        }
        Activated += (_, _) => SyncWeekCalibration();
        Log.Debug($"[课表窗口] 就绪 档案={_master.Name} 时段={_timetable.PeriodCount()} 学科={_subject.Rows.Count}");
    }

    private void SetNavLabels()
    {
        NavCourse.Content = Tr("schedule.tab_course");
        NavTime.Content = Tr("schedule.tab_time");
        NavAdjust.Content = Tr("schedule.tab_adjust");
        NavDuty.Content = Tr("schedule.tab_duty");
        NavRoster.Content = Tr("schedule.tab_roster");
        NavSubject.Content = Tr("schedule.tab_subject");
    }

    private void OnNavSelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs e)
    {
        if (e.SelectedItem is FANavigationViewItem item && item.Tag is string tag && _navFrame is { IsLoaded: true } && _pages.TryGetValue(tag, out var page))
        {
            _currentTag = tag;
            if (ReferenceEquals(_navFrame.Content, page))
            {
                return;
            }
            _navFrame.NavigateFromObject(page, new FAFrameNavigationOptions());
        }
    }

    // 活动档案装载

    /// <summary>活动总档案配置项</summary>
    private static ConfigItem<string> ActiveMasterItem() => Config.ProfileSource.Value switch
    {
        "classisland" => Config.ScheduleProfileCi,
        "classwidgets" => Config.ScheduleProfileCw,
        _ => Config.ScheduleProfile,
    };

    /// <summary>CI/CW 跟随外部标志</summary>
    private static bool SourceFollowMode() => Config.ProfileSource.Value switch
    {
        "classisland" => Config.ScheduleProfileCiFollow.Value,
        "classwidgets" => Config.ScheduleProfileCwFollow.Value,
        _ => false,
    };

    /// <summary>来源跟随项 无则null</summary>
    private static ConfigItem<bool>? FollowItemOf(string masterName)
    {
        if (Config.ScheduleProfileCi.Value == masterName)
        {
            return Config.ScheduleProfileCiFollow;
        }
        if (Config.ScheduleProfileCw.Value == masterName)
        {
            return Config.ScheduleProfileCwFollow;
        }
        return null;
    }

    private void LoadActive()
    {
        ScheduleStore.EnsureDefaults();
        var item = ActiveMasterItem();
        _master = ScheduleStore.LoadMaster(item.Value);
        var repaired = _master.RepairBindings();
        ScheduleStore.EnsureMigrated(_master);
        if (repaired)
        {
            _master.Save();
        }
        _timetable = TimetableDoc.LoadOrDefault(_master.Timetable);
        _course = CourseDoc.LoadOrDefault(_master.Course);
        _duty = DutyDoc.LoadOrDefault(_master.Duty);
        _subject = SubjectDoc.LoadOrDefault(_master.Subject);
        _roster = RosterDoc.LoadOrDefault(_master.Roster);
        _courseViewMonday = TimetableResolver.MondayOf(DateOnly.FromDateTime(AppUtils.PreciseNow()));
        Log.Info($"[课表窗口] 切到总档案: {_master.Name} 来源={Config.ProfileSource.Value} 课表={_master.Course} 时间表={_master.Timetable} 值周表={_master.Duty} 学科={_master.Subject} 花名册={_master.Roster}");
        SyncHistoryBaseline();
    }

    /// <summary>同步开学日期</summary>
    private void SyncWeekCalibration()
    {
        if (_master.Name.Length == 0)
        {
            return;
        }
        var fresh = ScheduleStore.LoadMaster(_master.Name);
        if (fresh.WeekStart == _master.WeekStart &&
            fresh.WeekOffsets.SequenceEqual(_master.WeekOffsets))
        {
            return;
        }
        _master.WeekStart = fresh.WeekStart;
        _master.WeekOffsets = fresh.WeekOffsets;
        RefreshCourseTable();
        UpdateCaptions();
        Log.Info($"[课表窗口] 同步开学日期: {_master.WeekStart}");
    }

    // 页面构建

    private void BuildPages()
    {
        _pages.Clear();
        _pages["course"] = BuildCoursePage();
        _pages["time"] = BuildTimePage();
        _pages["adjust"] = BuildAdjustPage();
        _pages["duty"] = BuildDutyPage();
        _pages["roster"] = BuildRosterPage();
        _pages["subject"] = BuildSubjectPage();
    }

    /// <summary>页标题</summary>
    private static TextBlock PageTitle(string text) => new()
    {
        Text = text,
        FontSize = ScheduleTypography.PageTitle,
        FontWeight = FontWeight.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static Border MakeCard(Control content, Thickness? padding = null)
    {
        var card = MakeCardFrame(content);
        card.Padding = padding ?? new Thickness(10, 8, 10, 8);
        card.Margin = new Thickness(0, 0, 0, 8);
        return card;
    }

    /// <summary>禁null背景 保命中测试</summary>
    private static Border MakeCell(Control content, int row, int col, bool header = false, Action? onClick = null)
    {
        var border = new Border
        {
            BorderBrush = LineBrush,
            BorderThickness = new Thickness(0, 0, 1, 1),
            Background = Brushes.Transparent,
            Padding = new Thickness(10, 5, 10, 5),
            MinHeight = 36,
            Child = content,
            Tag = (row, col),
        };
        if (col > 0)
        {
            Grid.SetColumn(border, col);
        }
        if (onClick is not null)
        {
            // handledEventsToo 穿透子控件
            border.AddHandler(InputElement.PointerPressedEvent, (_, _) => onClick(), RoutingStrategies.Bubble, true);
        }
        return border;
    }

    private static TextBlock CellText(string text, bool header = false) => new()
    {
        Text = text,
        FontSize = ScheduleTypography.Body,
        FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
        Opacity = header ? 0.8 : 1,
        TextAlignment = TextAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private static TextBox CellEdit(string text, string? watermark = null) => new()
    {
        Text = text,
        FontSize = ScheduleTypography.Body,
        MinHeight = 28,
        Padding = new Thickness(6, 2, 6, 2),
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        PlaceholderText = watermark,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    /// <summary>行容器 hover 命中选中</summary>
    private static Border MakeRowHost(Grid rowGrid, Action? onClick = null)
    {
        var border = new Border { Child = rowGrid, Background = Brushes.Transparent };
        border.PointerEntered += (_, _) => border.Background = RowHoverBg;
        border.PointerExited += (_, _) => border.Background = Brushes.Transparent;
        if (onClick is not null)
        {
            border.AddHandler(InputElement.PointerPressedEvent, (_, _) => onClick(), RoutingStrategies.Bubble, true);
        }
        return border;
    }

    /// <summary>选中高亮 首列行头</summary>
    private static void PaintCells(List<Border> cells, int selRow, int selCol)
    {
        foreach (var b in cells)
        {
            var (r, c) = ((int, int))b.Tag!;
            b.Background = r == selRow
                ? (c == selCol ? SelCellBg : SelRowBg)
                : Brushes.Transparent;
            b.BorderBrush = LineBrush;
            b.BorderThickness = new Thickness(0, 0, 1, 1);
        }
    }

    private static Button MakeToolButton(FASymbol symbol, string tip, Action action)
    {
        var btn = new Button
        {
            Content = FAIcons.Icon(symbol, 15),
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(btn, tip);
        btn.Click += (_, _) => action();
        return btn;
    }

    private static Button MakeToolButton(string glyph, string tip, Action action)
    {
        var btn = new Button
        {
            Content = FAIcons.Glyph(glyph, 15),
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(btn, tip);
        btn.Click += (_, _) => action();
        return btn;
    }

    private static Button MakeSmallButton(string text, Action? action)
    {
        var btn = new Button
        {
            Content = text,
            FontSize = ScheduleTypography.Body,
            MinHeight = 32,
            Padding = new Thickness(10, 0, 10, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        if (action is not null)
        {
            btn.Click += (_, _) => action();
        }
        return btn;
    }

    /// <summary>全页刷新</summary>
    private void RefreshAllPages()
    {
        RefreshCourseTable();
        RefreshTimeTable();
        RefreshDutyTable();
        RefreshRosterTable();
        RefreshSubjectTable();
        RebuildSubjectList();
        if (_adjustGridHost is not null)
        {
            RefreshAdjustGrid();
        }
        UpdateCaptions();
    }

    // 页面布局

    /// <summary>文本工具钮 透明底</summary>
    private static Button MakeTextToolButton(Control? icon, string label, Action onClick)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        if (icon is not null)
        {
            content.Children.Add(icon);
        }
        content.Children.Add(new TextBlock { Text = label, FontSize = ScheduleTypography.Body, VerticalAlignment = VerticalAlignment.Center });
        var btn = new Button
        {
            Content = content,
            MinHeight = 32,
            Padding = new Thickness(10, 0, 10, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        btn.Classes.Add("ghost");
        btn.Click += (_, _) => onClick();
        return btn;
    }

    /// <summary>图标工具钮 透明底</summary>
    private static Button MakeIconToolButton(FASymbol symbol, string tip, Action onClick)
    {
        var btn = new Button
        {
            Content = FAIcons.IconCenter(symbol, 14),
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        btn.Classes.Add("ghost");
        ToolTip.SetTip(btn, tip);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    /// <summary>下拉菜单 图标 + 文本</summary>
    private static MenuFlyout MakeMenu(params (Control Icon, string Label, Action OnClick)[] items)
    {
        var menu = new MenuFlyout();
        foreach (var (icon, label, onClick) in items)
        {
            var item = new MenuItem { Header = label, Icon = icon };
            item.Click += (_, _) => onClick();
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>工具行 左命令右更多</summary>
    private static Grid MakeToolRow(
        (Control Icon, string Label, Action OnClick)[] primary,
        Control? trailing = null,
        MenuFlyout? more = null,
        Control? first = null)
    {
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (first is not null)
        {
            left.Children.Add(first);
        }
        foreach (var (icon, label, onClick) in primary)
        {
            left.Children.Add(MakeTextToolButton(icon, label, onClick));
        }
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        row.Children.Add(left);
        if (trailing is not null)
        {
            trailing.VerticalAlignment = VerticalAlignment.Center;
            trailing.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(trailing, 2);
            row.Children.Add(trailing);
        }
        if (more is not null)
        {
            // 右对齐展开 防越界
            more.Placement = PlacementMode.BottomEdgeAlignedRight;
            var moreBtn = new Button
            {
                Content = FAIcons.Icon(FASymbol.More, 15),
                Width = 32,
                Height = 32,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Flyout = more,
            };
            ToolTip.SetTip(moreBtn, Tr("schedule.sub_more"));
            Grid.SetColumn(moreBtn, 3);
            row.Children.Add(moreBtn);
        }
        return row;
    }

    /// <summary>空态叠层</summary>
    private static StackPanel MakeEmptyState(string text, FASymbol symbol)
    {
        var icon = FAIcons.Icon(symbol, 28);
        icon.Opacity = 0.18;
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        return new StackPanel
        {
            Spacing = 12,
            // 不拦截滚动
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24, 0, 24, 24),
            IsHitTestVisible = false,
            Children =
            {
                icon,
                new TextBlock
                {
                    Text = text,
                    FontSize = ScheduleTypography.Body,
                    Opacity = 0.45,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    MaxWidth = 240,
                },
            },
        };
    }

    /// <summary>表格区 表+底栏</summary>
    private static Grid MakeTableArea(Control table, Control? footer = null)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        grid.Children.Add(table);
        if (footer is not null)
        {
            Grid.SetRow(footer, 1);
            grid.Children.Add(footer);
        }
        return grid;
    }

    /// <summary>表格 + 空态叠层</summary>
    private static Grid MakeTableStack(Control table, Control empty) => new() { Children = { table, empty } };

    /// <summary>整页骨架</summary>
    private static Grid MakePage(string title, Control? subtitle, Control? commands, string rightTitle, Control left, Control? right = null)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(PageTitle(title));
        if (subtitle is not null)
        {
            subtitle.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(subtitle);
        }
        Grid.SetColumnSpan(head, 3);
        var root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,16,300"),
            RowDefinitions = new RowDefinitions("Auto,Auto,*"),
            Margin = new Thickness(20, 12, 20, 14),
            Children = { head },
        };
        if (commands is not null)
        {
            // 光学对齐
            commands.Margin = new Thickness(-8, 4, 0, 8);
            Grid.SetRow(commands, 1);
            root.Children.Add(commands);
        }
        var rightHead = new TextBlock
        {
            Text = rightTitle,
            FontSize = ScheduleTypography.SectionTitle,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 6),
        };
        Grid.SetRow(rightHead, 1);
        Grid.SetColumn(rightHead, 2);
        root.Children.Add(rightHead);
        // 分栏竖线 仅贯正文
        var rule = new Border
        {
            Width = 1,
            Background = new SolidColorBrush(Colors.Gray, 0.13),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        Grid.SetColumn(rule, 1);
        Grid.SetRow(rule, 2);
        root.Children.Add(rule);
        Grid.SetRow(left, 2);
        root.Children.Add(left);
        if (right is not null)
        {
            Grid.SetRow(right, 2);
            Grid.SetColumn(right, 2);
            root.Children.Add(right);
        }
        return root;
    }

    /// <summary>卡片外框 统一透明 不做分块背景</summary>
    private static Border MakeCardFrame(Control content) => new()
    {
        CornerRadius = new CornerRadius(0),
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Child = content,
    };

    /// <summary>滚动表格 无外框 仅网格线</summary>
    private static Border MakeScrollableTable(Grid header, StackPanel rowsHost)
    {
        var scroll = new ScrollViewer
        {
            Content = rowsHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(header);
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);
        return new Border
        {
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Child = grid,
        };
    }

    /// <summary>副标题 配置名</summary>
    private static TextBlock MakeCaption(string text = "") => new()
    {
        Text = text,
        FontSize = ScheduleTypography.Caption,
        Opacity = 0.55,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>操作卡 空态/表单</summary>
    private (Border Card, Control Empty, StackPanel Host, StackPanel Inner) MakeEditorCard()
    {
        var emptyIcon = FAIcons.Icon(FASymbol.Edit, 26);
        emptyIcon.Opacity = 0.16;
        emptyIcon.HorizontalAlignment = HorizontalAlignment.Center;
        var empty = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 16, 0),
            Children =
            {
                emptyIcon,
                new TextBlock
                {
                    Text = Tr("schedule.editor_empty"),
                    FontSize = ScheduleTypography.Body,
                    Opacity = 0.5,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 230,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            },
        };
        // 叠层垂直居中
        var emptyLayer = new Grid { Children = { empty } };
        var host = new StackPanel { Spacing = 14, IsVisible = false };
        var scroll = new ScrollViewer
        {
            Content = host,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(2, 4, 2, 12),
        };
        var card = new Border { Child = new Grid { Children = { scroll, emptyLayer } } };
        return (card, emptyLayer, host, host);
    }

    private static void ShowEditor(Control empty, StackPanel host, bool hasSelection)
    {
        empty.IsVisible = !hasSelection;
        host.IsVisible = hasSelection;
    }

    /// <summary>字段小标题</summary>
    private static TextBlock MakeFieldLabel(string text) => new()
    {
        Text = text,
        FontSize = ScheduleTypography.Caption,
        FontWeight = FontWeight.SemiBold,
        Opacity = 0.55,
    };

    /// <summary>Field 式表单行</summary>
    private static StackPanel MakeField(string label, Control control, string? suffix = null)
    {
        var contentRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        contentRow.Children.Add(control);
        if (!string.IsNullOrEmpty(suffix))
        {
            var suffixText = new TextBlock
            {
                Text = suffix,
                FontSize = ScheduleTypography.Caption,
                Opacity = 0.6,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            };
            Grid.SetColumn(suffixText, 1);
            contentRow.Children.Add(suffixText);
        }
        return new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = label, FontSize = ScheduleTypography.Caption, Opacity = 0.6 },
                contentRow,
            },
        };
    }

    // 课表页

    private Control BuildCoursePage()
    {
        // 左: 周课表
        _weekView = new WeekScheduleView(this);
        _courseViewMonday = TimetableResolver.MondayOf(DateOnly.FromDateTime(AppUtils.PreciseNow()));
        var table = _weekView;

        _courseCaption = MakeCaption();
        var courseTrailing = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        courseTrailing.Children.Add(MakeSubProfileButton("course"));
        courseTrailing.Children.Add(MakeToolButton(FASymbol.Settings,
            Tr("schedule.default_course_settings"), OnEditDefaultCourse));
        var newPlanButton = MakeTextToolButton(
            FAIcons.IconCenter(FASymbol.Calendar, 13), Tr("schedule.plan_new"), OnNewPlanForSelectedDay);
        ToolTip.SetTip(newPlanButton, Tr("schedule.plan_new_hint"));
        var cmdRow = MakeToolRow([], courseTrailing,
            MakeMenu(
                (FAIcons.IconCenter(FASymbol.Delete, 13), Tr("schedule.plan_delete"), () => OnDeletePlanForSelectedDay()),
                (FAIcons.GlyphCenter(AppIcons.Save, 13), Tr("schedule.course_export_png"), OnExportPng),
                (FAIcons.IconCenter(FASymbol.Download, 13), Tr("schedule.course_ai_import"), OnAiImport)),
            newPlanButton);
        _courseCommandBar = cmdRow;
        var left = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        left.Children.Add(BuildCourseWeekBar());
        var tableArea = MakeTableArea(table);
        Grid.SetRow(tableArea, 1);
        left.Children.Add(tableArea);

        // 右: 单元格
        var (editorCard, editorEmpty, editorHost, editorInner) = MakeEditorCard();
        _courseEditorCard = editorCard;
        _courseEditorEmpty = editorEmpty;
        _courseEditorHost = editorHost;
        _courseNormalPanel = new StackPanel { Spacing = 10 };
        editorHost.Children.Add(_courseNormalPanel);
        _courseInfo = new TextBlock
        {
            FontSize = ScheduleTypography.Body,
            FontWeight = FontWeight.Normal,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.85,
        };
        _courseNormalPanel.Children.Add(_courseInfo);
        var cellOps = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _cellEnabledCheck = new CheckBox
        {
            Content = Tr("timetable.cell_enabled"),
            FontSize = ScheduleTypography.Body,
            MinHeight = 0,
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _cellEnabledCheck.IsCheckedChanged += (_, _) => OnCellEnabledChanged();
        cellOps.Children.Add(_cellEnabledCheck);
        _courseClearButton = new Button
        {
            Content = Tr("schedule.cell_clear"),
            FontSize = ScheduleTypography.Body,
            MinHeight = 32,
            Padding = new Thickness(10, 0, 10, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };
        _courseClearButton.Click += (_, _) => OnClearCell();
        cellOps.Children.Add(_courseClearButton);
        _courseNormalPanel.Children.Add(cellOps);
        _courseNormalPanel.Children.Add(new Separator { Margin = new Thickness(0, 2, 0, 0) });
        _courseNormalPanel.Children.Add(MakeFieldLabel(Tr("schedule.quick_subjects")));
        _subjectList = WeekScheduleView.CreateSubjectList(Subjects);
        _subjectList.MaxHeight = 440;
        _subjectList.SelectionChanged += (_, _) => OnSubjectListSelectionChanged();
        _courseNormalPanel.Children.Add(new ScrollViewer
        {
            Content = _subjectList,
            MaxHeight = 440,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        ShowEditor(editorEmpty, editorHost, true);

        // 联动只读面板
        _linkagePanel = new StackPanel { Spacing = 8, IsVisible = false };
        _linkagePathLabel = new TextBlock { FontSize = ScheduleTypography.Caption, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
        var linkageBtnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        linkageBtnRow.Children.Add(MakeSmallButton(Tr("timetable.btn_auto_detect"), OnAutoDetect));
        linkageBtnRow.Children.Add(MakeSmallButton(Tr("timetable.btn_select_dir"), OnSelectDataDir));
        _linkagePanel.Children.Add(_linkagePathLabel);
        _linkagePanel.Children.Add(linkageBtnRow);
        _linkagePanel.Children.Add(new TextBlock
        {
            Text = Tr("timetable.linkage_readonly"),
            FontSize = ScheduleTypography.Caption,
            Opacity = 0.5,
            TextWrapping = TextWrapping.Wrap,
        });
        _linkageTable = new ListBox { MaxHeight = 460 };
        _linkagePanel.Children.Add(_linkageTable);
        editorInner.Children.Add(_linkagePanel);

        // 自动跳格
        _courseAutoAdvance = new CheckBox
        {
            Content = Tr("schedule.auto_advance"),
            FontSize = ScheduleTypography.Body,
            IsChecked = true,
            MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 2, 0),
            Opacity = 0.75,
        };
        _courseAutoAdvance.IsCheckedChanged += (_, _) => _autoAdvance = _courseAutoAdvance.IsChecked == true;
        var rightWrap = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        rightWrap.Children.Add(editorCard);
        Grid.SetRow(_courseAutoAdvance, 1);
        rightWrap.Children.Add(_courseAutoAdvance);

        var root = MakePage(Tr("schedule.tab_course"), _courseCaption, cmdRow, Tr("schedule.course_editor_title"), left, rightWrap);
        RefreshCourseTable();
        return root;
    }

    /// <summary>周导航</summary>
    private Control BuildCourseWeekBar()
    {
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, 0, 0, 8),
            VerticalAlignment = VerticalAlignment.Center,
        };
        bar.Children.Add(MakeToolButton(FASymbol.Back, Tr("schedule.week_prev"), () => ShiftCourseWeek(-1)));
        _courseTodayButton = MakeSmallButton(Tr("schedule.week_today"), GoCurrentWeek);
        bar.Children.Add(_courseTodayButton);
        bar.Children.Add(MakeToolButton(FASymbol.Forward, Tr("schedule.week_next"), () => ShiftCourseWeek(1)));
        _courseWeekLabel = new TextBlock
        {
            FontSize = ScheduleTypography.SectionTitle,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        ToolTip.SetTip(_courseWeekLabel, Tr("schedule.week_start_settings_hint"));
        bar.Children.Add(_courseWeekLabel);
        _courseWeekRange = new TextBlock
        {
            FontSize = ScheduleTypography.Caption,
            Opacity = 0.55,
            VerticalAlignment = VerticalAlignment.Center,
        };
        bar.Children.Add(_courseWeekRange);
        return bar;
    }


    private static string ParityText(string? parity) => parity switch
    {
        "odd" => Tr("schedule.week_mode_single"),
        "even" => Tr("schedule.week_mode_double"),
        _ => parity ?? "",
    };

    private void ShiftCourseWeek(int delta)
    {
        _courseViewMonday = _courseViewMonday.AddDays(delta * 7);
        RefreshCourseTable();
    }

    private void GoCurrentWeek()
    {
        _courseViewMonday = TimetableResolver.MondayOf(DateOnly.FromDateTime(AppUtils.PreciseNow()));
        RefreshCourseTable();
    }

    private void UpdateCourseWeekBar()
    {
        if (_weekPlan is null)
        {
            return;
        }
        var monday = _weekPlan.Monday;
        if (_courseWeekLabel is not null)
        {
            var parity = ParityText(_weekPlan.Parity);
            _courseWeekLabel.Text = (_weekPlan.WeekNumber is { } n
                ? Tr("schedule.rotation_week_chip", ("n", n))
                : Tr("schedule.week_no_start")) +
                (parity.Length > 0 ? $" · {parity}" : "");
        }
        if (_courseWeekRange is not null)
        {
            _courseWeekRange.Text = $"{monday:MM-dd} ~ {monday.AddDays(6):MM-dd}";
        }
        if (_courseTodayButton is not null)
        {
            var isCurrent = monday == TimetableResolver.MondayOf(DateOnly.FromDateTime(AppUtils.PreciseNow()));
            _courseTodayButton.IsEnabled = !isCurrent;
        }
    }


    private static string[] PlanDayLabels() =>
    [
        Tr("schedule.plan_every_day"),
        Tr("schedule.plan_day_mon"),
        Tr("schedule.plan_day_tue"),
        Tr("schedule.plan_day_wed"),
        Tr("schedule.plan_day_thu"),
        Tr("schedule.plan_day_fri"),
        Tr("schedule.plan_day_sat"),
        Tr("schedule.plan_day_sun"),
    ];

    /// <summary>星期选项值</summary>
    private static int[] PlanDayValues() => [1, 2, 3, 4, 5, 6, 0];

    /// <summary>非课间/活动行索引</summary>
    private List<int> NonBreakIndices() => _timetable.ClassPeriods().Select(p => p.Index).ToList();

    // 导出 PNG / AI 导入

    /// <summary>离屏 RenderTargetBitmap</summary>
    private async void OnExportPng()
    {
        if (_linkageMode)
        {
            return;
        }
        try
        {
            var grid = BuildPngWeekGrid();
            grid.Measure(new Size(1400, 1800));
            grid.Arrange(new Rect(default, grid.DesiredSize));
            var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(grid.DesiredSize.Width)), Math.Max(1, (int)Math.Ceiling(grid.DesiredSize.Height)));
            using var bmp = new RenderTargetBitmap(size, new Vector(96, 96));
            bmp.Render(grid);
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = $"课表-{AppUtils.PreciseNow():yyyyMMdd}.png",
                FileTypeChoices = [new FilePickerFileType(Tr("schedule.png_type")) { Patterns = ["*.png"] }],
            });
            if (file is null)
            {
                return;
            }
            await using var stream = await file.OpenWriteAsync();
            bmp.Save(stream, new PngBitmapEncoderOptions());
            Notify(Tr("schedule.png_done"));
            Log.Info("[课表窗口] 已导出课表 PNG");
        }
        catch (Exception e)
        {
            Notify(Tr("schedule.png_failed", ("msg", e.Message)), FAInfoBarSeverity.Error);
            Log.Warning($"[课表窗口] 导出 PNG 失败: {e.Message}");
        }
    }

    /// <summary>白底周视图 离屏用</summary>
    private Grid BuildPngWeekGrid()
    {
        var week = TimetableScheduleProvider.GetWeekSchedule();
        var nb = NonBreakIndices();
        var grid = new Grid { Background = Brushes.White };
        for (var r = 0; r <= nb.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }
        var cols = new ColumnDefinitions("110,140,140,140,140,140,140,140");
        grid.ColumnDefinitions = cols;
        var headCell = (string text, int c) =>
        {
            var b = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)),
                BorderThickness = new Thickness(0.5),
                Padding = new Thickness(4, 6, 4, 6),
                Background = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)),
                Child = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Brushes.Black, TextAlignment = TextAlignment.Center },
            };
            Grid.SetColumn(b, c);
            return b;
        };
        grid.Children.Add(headCell(Tr("timetable.period"), 0));
        for (var d = 0; d < 7; d++)
        {
            grid.Children.Add(headCell(Tr($"timetable.{TimetableScheduleProvider.DisplayDayOrder[d]}"), d + 1));
        }
        for (var r = 0; r < nb.Count; r++)
        {
            var periodIdx = nb[r];
            var p = _timetable.Periods[periodIdx];
            var rowHead = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)),
                BorderThickness = new Thickness(0.5),
                Padding = new Thickness(4, 6, 4, 6),
                Background = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)),
                Child = new TextBlock { Text = $"{Tr("schedule.period_n", ("n", r + 1))}\n{PeriodField(p, "start")}", FontSize = 11, Foreground = Brushes.Black, TextAlignment = TextAlignment.Center },
            };
            Grid.SetRow(rowHead, r + 1);
            grid.Children.Add(rowHead);
            for (var d = 0; d < 7; d++)
            {
                var dayKey = TimetableScheduleProvider.DisplayDayOrder[d];
                var rows = week.GetValueOrDefault(dayKey) ?? [];
                var subjects = rows.Where(x => !x.IsBreak).ToList();
                var subject = r < subjects.Count ? subjects[r].Subject : "";
                var cell = new Border
                {
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)),
                    BorderThickness = new Thickness(0.5),
                    Padding = new Thickness(4, 6, 4, 6),
                    Child = new TextBlock { Text = subject, FontSize = 13, Foreground = Brushes.Black, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                };
                Grid.SetRow(cell, r + 1);
                Grid.SetColumn(cell, d + 1);
                grid.Children.Add(cell);
            }
        }
        return grid;
    }

    /// <summary>剪贴板→LLM JSON→填格</summary>
    private async void OnAiImport()
    {
        if (_linkageMode)
        {
            return;
        }
        if (!AiService.Ready)
        {
            Notify(Tr("schedule.ai_no_config"), FAInfoBarSeverity.Warning);
            return;
        }
        try
        {
            var top = TopLevel.GetTopLevel(this);
            var text = "";
            if (top?.Clipboard is { } clip && await clip.TryGetDataAsync() is { } data)
            {
                using (data)
                {
                    text = await data.TryGetTextAsync() ?? "";
                }
            }
            if (text.Trim().Length == 0)
            {
                Notify(Tr("schedule.ai_clip_empty"), FAInfoBarSeverity.Warning);
                return;
            }
            if (!await Common.Confirm(this, Tr("schedule.ai_confirm_title"), Tr("schedule.ai_confirm_desc")))
            {
                return;
            }
            Notify(Tr("schedule.ai_parsing"), FAInfoBarSeverity.Informational);
            const string system = "你是课程表解析器。把用户提供的课表文本解析为 JSON 对象。键为 monday/tuesday/wednesday/thursday/friday/saturday/sunday 中出现的星期; 值为字符串数组, 顺序对应该天逐节科目名 (空节用 \"\")。只输出 JSON 本体, 不要解释或代码块标记。";
            const int maxChars = 6000;
            var result = await AiService.ChatAsync(text.Length > maxChars ? text[..maxChars] : text, system);
            if (!result.Ok)
            {
                Notify(Tr("schedule.ai_failed", ("msg", result.Error)), FAInfoBarSeverity.Error);
                return;
            }
            var content = result.Content.Trim();
            if (content.StartsWith("```"))
            {
                content = content.Trim('`').Trim();
                if (content.StartsWith("json"))
                {
                    content = content[4..];
                }
            }
            var start = content.IndexOf('{');
            var end = content.LastIndexOf('}');
            if (start < 0 || end <= start || JsonNode.Parse(content[start..(end + 1)]) is not JsonObject obj)
            {
                Notify(Tr("schedule.ai_bad_json"), FAInfoBarSeverity.Error);
                return;
            }
            var periods = _timetable.ClassPeriods();
            var target = CourseDoc.LoadOrDefault(_master.Course);
            if (target.Timetable.Length == 0)
            {
                target.Timetable = _master.Timetable;
            }
            var filled = 0;
            foreach (var (dayKey, node) in obj)
            {
                if (node is not JsonArray arr || !TimetableResolver.DayOrder.Contains(dayKey))
                {
                    continue;
                }
                for (var i = 0; i < arr.Count && i < periods.Count; i++)
                {
                    var subject = arr[i]?.ToString()?.Trim() ?? "";
                    target.SetCell(periods[i].Id, dayKey, _subject.ResolveId(subject));
                    if (subject.Length > 0)
                    {
                        filled++;
                    }
                }
            }
            target.Save();
            _course = target;
            RefreshCourseTable();
            Notify(Tr("schedule.ai_done", ("n", filled)));
            Log.Info($"[课表窗口] AI 导入: {filled} 格");
        }
        catch (Exception e)
        {
            Notify(Tr("schedule.ai_exception", ("msg", e.Message)), FAInfoBarSeverity.Error);
            Log.Warning($"[课表窗口] AI 导入失败: {e.Message}");
        }
    }

    private static string PeriodField(JsonObject p, string key) =>
        p[key]?.GetValue<string>() ?? "";

    // 计划管理

    public bool IsReadOnly => _linkageMode;

    public WeekPlanView View => _weekPlan ??= BuildWeekPlan();

    private WeekPlanView BuildWeekPlan()
    {
        var date = _courseViewMonday == default
            ? DateOnly.FromDateTime(AppUtils.PreciseNow())
            : _courseViewMonday;
        if (_linkageMode && _course.Name.Length > 0)
        {
            var temp = new ScheduleProfile
            {
                Name = _master.Name,
                Course = _course.Name,
                Timetable = _timetable.Name,
                Subject = _master.Subject,
                WeekStart = _master.WeekStart,
                WeekOffsets = new List<int>(_master.WeekOffsets),
            };
            temp.Plans.Add(_course.Name);
            return TimetableResolver.BuildWeek(
                temp,
                date,
                _subject,
                _timetable,
                name => name == _course.Name ? _course : null);
        }
        return TimetableResolver.BuildWeek(_master, date, _subject, _timetable);
    }

    public IReadOnlyList<SubjectOption> Subjects => _subject.Rows
        .Select(r => new SubjectOption(
            r["id"]?.GetValue<string>() ?? "",
            r["name"]?.GetValue<string>() ?? "",
            r["short"]?.GetValue<string>() ?? ""))
        .Where(x => x.Name.Length > 0)
        .ToList();

    public void SelectCell(int dayIndex, string periodId)
    {
        var periods = _timetable.ClassPeriods();
        var row = periods.FindIndex(p => p.Id == periodId);
        if (row < 0)
        {
            return;
        }
        _courseSelRow = row;
        _courseSelCol = dayIndex + 1;
        UpdateCourseInfo();
    }

    public void CommitCell(int dayIndex, string periodId, string subjectId)
    {
        if (_linkageMode || dayIndex < 0 || dayIndex >= 7)
        {
            return;
        }
        var view = View;
        var day = view.Days[dayIndex];
        if (!day.HasPlan || day.PlanName.Length == 0)
        {
            Notify(Tr("schedule.plan_need_first"), FAInfoBarSeverity.Warning);
            return;
        }
        var plan = CourseDoc.LoadOrDefault(day.PlanName);
        plan.SetCell(periodId, day.DayKey, subjectId.Length > 0 ? _subject.ResolveId(subjectId) : "");
        plan.Save();
        if (plan.Name == _master.Course)
        {
            _course = plan;
        }
        SyncCourseTable();
    }

    public void EditPlan(int dayIndex)
    {
        _ = OpenPlanDialog(dayIndex, false);
    }

    private void NewPlan(int dayIndex)
    {
        _ = OpenPlanDialog(dayIndex, true);
    }

    private void OnNewPlanForSelectedDay() => NewPlan(SelectedDayIndex());

    // 默认课表设置
    private void OnEditDefaultCourse() => _ = OpenPlanDialog(SelectedDayIndex(), false, editDefault: true);

    private int SelectedDayIndex()
    {
        if (_courseSelCol is >= 1 and <= 7)
        {
            return _courseSelCol - 1;
        }
        return ((int)AppUtils.PreciseNow().DayOfWeek + 6) % 7;
    }

    private async void OnDeletePlanForSelectedDay()
    {
        var dayIndex = SelectedDayIndex();
        var day = View.Days[dayIndex];
        if (!day.HasPlan || day.PlanName.Length == 0)
        {
            Notify(Tr("schedule.plan_none"), FAInfoBarSeverity.Warning);
            return;
        }
        if (day.PlanName == _master.Course || _master.AllPlanNames().Count <= 1)
        {
            Notify(Tr("schedule.plan_delete_default"), FAInfoBarSeverity.Warning);
            return;
        }
        if (OwnerWindow is null ||
            !await Common.Confirm(OwnerWindow, Tr("timetable.confirm_delete_title"),
                Tr("schedule.plan_delete_ask", ("name", day.PlanName))))
        {
            return;
        }
        _master.RemovePlan(day.PlanName);
        if (_master.Course.Length == 0)
        {
            _master.RepairBindings();
        }
        _master.Save();
        _course = CourseDoc.LoadOrDefault(_master.Course);
        RefreshCourseTable();
        UpdateCaptions();
        Notify(Tr("schedule.plan_deleted", ("name", day.PlanName)));
        Log.Info($"[课表窗口] 删除计划: {day.PlanName}");
    }

    private async Task OpenPlanDialog(int dayIndex, bool create, bool editDefault = false)
    {
        if (_linkageMode)
        {
            return;
        }
        var view = View;
        var day = view.Days[dayIndex];
        // 按查看日预览
        var previewDate = day.Date;
        var plan = create ? null : (day.HasPlan && !editDefault ? CourseDoc.LoadOrDefault(day.PlanName) : null);
        // 回退默认课表
        if (!create && plan is null && _course.Name.Length > 0)
        {
            plan = _course;
        }
        if (!create && plan is null)
        {
            Notify(Tr("schedule.plan_none"), FAInfoBarSeverity.Warning);
            return;
        }
        var nameBox = new TextBox
        {
            Text = plan?.Name ?? Tr("schedule.plan_new_name", ("day", Tr($"timetable.{day.DayKey}"))),
            FontSize = ScheduleTypography.Body,
        };
        var timetableCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = ScheduleTypography.Body };
        var timetables = ScheduleStore.ListSubs("timetable");
        if (timetables.Count == 0)
        {
            timetables.Add(_master.Timetable);
        }
        foreach (var item in timetables)
        {
            timetableCombo.Items.Add(item);
        }
        var selectedTimetable = plan?.Timetable is { Length: > 0 } t ? t : _master.Timetable;
        timetableCombo.SelectedIndex = Math.Max(0, timetables.IndexOf(selectedTimetable));

        // 周次选项
        var frequencyTotals = new List<int> { 0, 2, 2 };
        var frequencyDivs = new List<int> { 0, 1, 2 };
        var frequencyItems = new List<string>
        {
            Tr("schedule.plan_freq_weekly"),
            Tr("schedule.plan_freq_odd"),
            Tr("schedule.plan_freq_even"),
        };
        int FrequencyIndex(int total, int div) =>
            total == 2 && div is 1 or 2 ? div : 0;

        var frequencyCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = ScheduleTypography.Body,
            ItemsSource = frequencyItems,
        };
        var initialTotal = plan is { WeekTotal: >= 2 } ? plan.WeekTotal : 0;
        var initialDiv = plan is { WeekTotal: >= 2, WeekDiv: >= 1 } ? plan.WeekDiv : 0;
        // 旧轮换表回显
        if (plan is not null && initialDiv == 0)
        {
            var legacy = _master.Courses.FirstOrDefault(c =>
                (c["course"]?.GetValue<string>() ?? "") == plan.Name &&
                (c["weekTotal"]?.GetValue<int>() ?? 0) >= 2 &&
                (c["weekDiv"]?.GetValue<int>() ?? 0) >= 1);
            if (legacy is not null)
            {
                initialTotal = legacy["weekTotal"]!.GetValue<int>();
                initialDiv = legacy["weekDiv"]!.GetValue<int>();
            }
        }
        frequencyCombo.SelectedIndex = FrequencyIndex(initialTotal, initialDiv);

        var weekdayList = new ListBox
        {
            ItemsSource = PlanDayLabels(),
            Theme = this.FindResource("ChipListBoxTheme") as ControlTheme,
            ItemTemplate = new FuncDataTemplate<string>((text, _) => new TextBlock
            {
                Text = text,
                HorizontalAlignment = HorizontalAlignment.Center,
            }, true),
        };
        var dayValues = PlanDayValues();
        var defaultWeekday = create ? (int)day.Date.DayOfWeek : (plan?.Weekday ?? -1);
        var defaultDayIndex = defaultWeekday < 0 ? 0 : Array.IndexOf(dayValues, defaultWeekday) + 1;
        weekdayList.SelectedIndex = Math.Clamp(defaultDayIndex, 0, dayValues.Length);

        var ruleHintText = new TextBlock
        {
            FontSize = ScheduleTypography.Caption,
            Opacity = 0.62,
            TextWrapping = TextWrapping.Wrap,
        };
        var parityHelp = new TextBlock
        {
            Text = Tr("schedule.plan_parity_hint"),
            FontSize = ScheduleTypography.Caption,
            Opacity = 0.5,
            TextWrapping = TextWrapping.Wrap,
        };
        var ruleCallout = new Border
        {
            Background = this.FindResource("ControlFillColorDefaultBrush") as IBrush ?? Brushes.Transparent,
            BorderBrush = this.FindResource("ControlStrokeColorDefaultBrush") as IBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8, 10, 8),
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { ruleHintText, parityHelp },
            },
        };

        FAContentDialog? dialog = null;
        void UpdateRuleState()
        {
            var index = Math.Clamp(frequencyCombo.SelectedIndex, 0, frequencyTotals.Count - 1);
            var total = frequencyTotals[index];
            var div = frequencyDivs[index];
            var needsWeekRule = total > 0;
            // 只读校准结果
            var start = ScheduleRules.ParseWeekStart(_master.WeekStart);
            parityHelp.IsVisible = needsWeekRule;
            if (!needsWeekRule)
            {
                ruleHintText.Text = start is null
                    ? Tr("schedule.plan_week_weekly")
                    : Tr("schedule.plan_week_weekly_now", ("week", ScheduleRules.ElapsedWeeks(
                        previewDate, start.Value) + 1));
                ruleHintText.FontWeight = FontWeight.Normal;
                ruleHintText.Opacity = 0.62;
            }
            else if (start is null)
            {
                // 不阻止保存
                ruleHintText.Text = Tr("schedule.plan_need_week_start");
                ruleHintText.FontWeight = FontWeight.SemiBold;
                ruleHintText.Opacity = 0.85;
            }
            else
            {
                var startText = start.Value.ToString("yyyy-MM-dd");
                var week = ScheduleRules.ElapsedWeeks(previewDate, start.Value) + 1;
                var pos = ScheduleRules.RotationPosition(previewDate, startText, total, _master.WeekOffsets);
                if (total == 2)
                {
                    var parity = pos == 1 ? Tr("schedule.week_mode_single") : Tr("schedule.week_mode_double");
                    ruleHintText.Text = Tr(pos == div ? "schedule.plan_week_parity_on" : "schedule.plan_week_parity_off",
                        ("week", week), ("parity", parity));
                }
                else
                {
                    ruleHintText.Text = Tr(pos == div ? "schedule.plan_week_cycle_on" : "schedule.plan_week_cycle_off",
                        ("week", week), ("n", total), ("pos", pos));
                }
                ruleHintText.FontWeight = FontWeight.Normal;
                ruleHintText.Opacity = 0.7;
            }
        }
        frequencyCombo.SelectionChanged += (_, _) => UpdateRuleState();

        var copyCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = ScheduleTypography.Body };
        var courseNames = VisibleCourseNames(ScheduleStore.ListSubs("course"), _master.Course);
        copyCombo.Items.Add(Tr("schedule.plan_copy_none"));
        foreach (var item in courseNames)
        {
            copyCombo.Items.Add(item);
        }
        copyCombo.SelectedIndex = 0;
        var copyField = MakeField(Tr("schedule.plan_copy_from"), copyCombo);
        copyField.IsVisible = create;

        var ruleBox = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock
                {
                    Text = Tr("schedule.plan_rule"),
                    FontSize = ScheduleTypography.Body,
                    FontWeight = FontWeight.SemiBold,
                    Opacity = 0.85,
                },
                new TextBlock
                {
                    Text = Tr("schedule.plan_rule_hint"),
                    FontSize = ScheduleTypography.Caption,
                    Opacity = 0.5,
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock
                {
                    Text = Tr("schedule.plan_legacy_cycle", ("n", initialTotal), ("k", initialDiv)),
                    FontSize = ScheduleTypography.Caption,
                    Opacity = 0.8,
                    TextWrapping = TextWrapping.Wrap,
                    IsVisible = initialTotal >= 3,
                },
                MakeField(Tr("schedule.plan_use_freq"), frequencyCombo),
                new TextBlock
                {
                    Text = Tr("schedule.plan_when_today"),
                    FontSize = ScheduleTypography.Caption,
                    Opacity = 0.7,
                },
                weekdayList,
                ruleCallout,
            },
        };
        var body = new StackPanel
        {
            Spacing = 12,
            Width = 420,
            Children =
            {
                MakeField(Tr("schedule.plan_name"), nameBox),
                MakeField(Tr("schedule.plan_timetable"), timetableCombo),
                ruleBox,
                copyField,
            },
        };
        dialog = new FAContentDialog
        {
            Title = create
                ? Tr("schedule.plan_create_title")
                : editDefault
                    ? Tr("schedule.default_course_settings")
                    : Tr("schedule.plan_edit_title"),
            Content = new ScrollViewer { MaxHeight = 560, Content = body },
            PrimaryButtonText = create ? Tr("schedule.plan_create") : Tr("schedule.plan_save"),
            CloseButtonText = Tr("common.cancel"),
            DefaultButton = FAContentDialogButton.Primary,
        };
        UpdateRuleState();
        if (OwnerWindow is null)
        {
            return;
        }
        var result = await dialog.ShowAsync(OwnerWindow);
        if (result != FAContentDialogResult.Primary)
        {
            return;
        }
        var frequencyIndex = Math.Clamp(frequencyCombo.SelectedIndex, 0, frequencyTotals.Count - 1);
        var weekTotal = frequencyTotals[frequencyIndex];
        var weekDiv = frequencyDivs[frequencyIndex];
        var weekday = weekdayList.SelectedIndex <= 0 ? -1 : dayValues[weekdayList.SelectedIndex - 1];
        var timetable = timetableCombo.SelectedItem as string ?? _master.Timetable;
        ScheduleRules.MigrateLegacyPlanRules(_master);
        if (create)
        {
            var name = ScheduleStore.SanitizeName(nameBox.Text ?? "");
            if (name.Length == 0)
            {
                name = ScheduleStore.NextSubName("course");
            }
            if (File.Exists(ScheduleStore.SubPath("course", name)))
            {
                Notify(Tr("schedule.name_exists"), FAInfoBarSeverity.Warning);
                return;
            }
            var doc = new CourseDoc
            {
                Name = name,
                Timetable = timetable,
                Rule = new JsonObject
                {
                    ["weekday"] = weekday,
                    ["weekDiv"] = weekDiv,
                    ["weekTotal"] = weekTotal,
                },
            };
            if (copyCombo.SelectedIndex > 0 && copyCombo.SelectedIndex - 1 < courseNames.Count)
            {
                var source = CourseDoc.LoadOrDefault(courseNames[copyCombo.SelectedIndex - 1]);
                var sourceTimetable = TimetableDoc.LoadOrDefault(
                    source.Timetable.Length > 0 ? source.Timetable : _master.Timetable);
                var targetTimetable = TimetableDoc.LoadOrDefault(timetable);
                var sourcePeriods = sourceTimetable.ClassPeriods();
                var targetPeriods = targetTimetable.ClassPeriods();
                var idMap = new Dictionary<string, string>();
                for (var i = 0; i < Math.Min(sourcePeriods.Count, targetPeriods.Count); i++)
                {
                    idMap[sourcePeriods[i].Id] = targetPeriods[i].Id;
                }
                foreach (var (sourceId, targetId) in idMap)
                {
                    if (source.Courses.TryGetValue(sourceId, out var row))
                    {
                        doc.Courses[targetId] = (JsonObject)row.DeepClone();
                    }
                }
                foreach (var disabled in source.Disabled)
                {
                    var parts = disabled.Split('|');
                    if (parts.Length == 2 && idMap.TryGetValue(parts[0], out var mapped))
                    {
                        doc.Disabled.Add($"{mapped}|{parts[1]}");
                    }
                }
            }
            doc.Save();
            _master.AddPlan(name);
            _master.Save();
            Notify(Tr("schedule.plan_created", ("name", name)));
            Log.Info($"[课表窗口] 创建计划: {name} 星期={weekday} 周次={weekDiv}/{weekTotal}");
        }
        else if (plan is not null)
        {
            var newName = ScheduleStore.SanitizeName(nameBox.Text ?? "");
            if (newName.Length == 0)
            {
                newName = plan.Name;
            }
            if (newName != plan.Name)
            {
                if (File.Exists(ScheduleStore.SubPath("course", newName)))
                {
                    Notify(Tr("schedule.name_exists"), FAInfoBarSeverity.Warning);
                    return;
                }
                ScheduleStore.RenameSub("course", plan.Name, newName);
                _master = ScheduleStore.LoadMaster(_master.Name);
                plan = CourseDoc.LoadOrDefault(newName);
                _course = CourseDoc.LoadOrDefault(_master.Course);
            }
            plan.Timetable = timetable;
            plan.Rule = new JsonObject
            {
                ["weekday"] = weekday,
                ["weekDiv"] = weekDiv,
                ["weekTotal"] = weekTotal,
            };
            plan.Save();
            if (plan.Name == _master.Course)
            {
                _course = plan;
            }
            Notify(Tr("schedule.plan_saved_done"));
            Log.Info($"[课表窗口] 更新计划: {plan.Name} 星期={weekday} 周次={weekDiv}/{weekTotal}");
        }
        RefreshCourseTable();
        UpdateCaptions();
    }


    /// <summary>刷新周课表</summary>
    private void RefreshCourseTable()
    {
        _weekPlan = BuildWeekPlan();
        _weekView?.Refresh();
        UpdateCourseWeekBar();
        if (_courseSelRow >= _timetable.ClassPeriods().Count)
        {
            _courseSelRow = -1;
            _courseSelCol = -1;
        }
        UpdateCourseInfo();
    }

    /// <summary>差分同步周课表</summary>
    private void SyncCourseTable()
    {
        _weekPlan = BuildWeekPlan();
        _weekView?.Sync();
        UpdateCourseInfo();
    }

    private void SelectCourseCell(int row, int col)
    {
        var periods = _timetable.ClassPeriods();
        if (row < 0 || row >= periods.Count)
        {
            return;
        }
        _courseSelRow = row;
        _courseSelCol = col;
        if (col is >= 1 and <= 7)
        {
            _weekView?.SelectCell(col - 1, periods[row].Id);
        }
        UpdateCourseInfo();
    }

    private void UpdateCourseInfo()
    {
        var periods = _timetable.ClassPeriods();
        var hasSel = _courseSelRow >= 0 && _courseSelRow < periods.Count;
        _courseEditorEmpty.IsVisible = false;
        _courseEditorHost.IsVisible = true;
        if (!hasSel)
        {
            _courseInfo.Text = Tr("schedule.select_cell_hint");
            SetCellOps(false, false, null);
            SyncSubjectListSelection(null);
            return;
        }
        var period = periods[_courseSelRow];
        var range = $"{TimetableDoc.PeriodStart(period.Period)}~{TimetableDoc.PeriodEnd(period.Period)}";
        if (_courseSelCol <= 0)
        {
            _courseInfo.Text = $"{Tr("schedule.period_n", ("n", _courseSelRow + 1))} · {range}";
            SetCellOps(false, false, null);
            SyncSubjectListSelection(null);
            return;
        }
        var view = View;
        var day = view.Days[Math.Clamp(_courseSelCol - 1, 0, 6)];
        var cell = day.CellOf(period.Id);
        _courseInfo.Text =
            $"{Tr("schedule.period_n", ("n", _courseSelRow + 1))} · {range} · {Tr($"timetable.{day.DayKey}")}" +
            (day.HasPlan ? $" · {day.PlanName}" : "");
        var editable = !_linkageMode && day.HasPlan && !day.IsWholeDay;
        SetCellOps(day.HasPlan && !day.IsWholeDay, editable && cell is { SubjectId.Length: > 0 }, cell);
        SyncSubjectListSelection(cell?.SubjectId);
        if (_subjectList is not null)
        {
            _subjectList.IsEnabled = editable;
        }
    }

    /// <summary>格操作状态</summary>
    private void SetCellOps(bool showEnabled, bool showClear, TimetableCell? cell)
    {
        if (_cellEnabledCheck is not null)
        {
            _cellEnabledCheck.IsVisible = showEnabled;
            _blockSync = true;
            _cellEnabledCheck.IsChecked = cell?.Enabled != false;
            _blockSync = false;
        }
        if (_courseClearButton is not null)
        {
            _courseClearButton.IsVisible = showClear;
            _courseClearButton.IsEnabled = !_linkageMode;
        }
    }

    /// <summary>同步科目选中</summary>
    private void SyncSubjectListSelection(string? subjectId)
    {
        if (_subjectList is null)
        {
            return;
        }
        _subjectListSyncing = true;
        try
        {
            _subjectList.SelectedItem = subjectId is { Length: > 0 }
                ? Subjects.FirstOrDefault(x => x.Id == subjectId)
                : null;
        }
        finally
        {
            _subjectListSyncing = false;
        }
    }

    private void OnClearCell()
    {
        if (_linkageMode || _courseSelRow < 0 || _courseSelCol <= 0)
        {
            return;
        }
        var periods = _timetable.ClassPeriods();
        if (_courseSelRow >= periods.Count)
        {
            return;
        }
        var day = View.Days[Math.Clamp(_courseSelCol - 1, 0, 6)];
        if (!day.HasPlan || day.IsWholeDay)
        {
            return;
        }
        CommitCell(_courseSelCol - 1, periods[_courseSelRow].Id, "");
        UpdateCourseInfo();
    }

    private void OnCellEnabledChanged()
    {
        if (_blockSync || _linkageMode || _courseSelRow < 0 || _courseSelCol <= 0)
        {
            return;
        }
        var periods = _timetable.ClassPeriods();
        if (_courseSelRow >= periods.Count)
        {
            return;
        }
        var day = View.Days[Math.Clamp(_courseSelCol - 1, 0, 6)];
        if (!day.HasPlan || day.IsWholeDay)
        {
            return;
        }
        var plan = CourseDoc.LoadOrDefault(day.PlanName);
        plan.SetDisabled(periods[_courseSelRow].Id, day.DayKey, _cellEnabledCheck.IsChecked != true);
        plan.Save();
        if (plan.Name == _master.Course)
        {
            _course = plan;
        }
        SyncCourseTable();
    }

    private void RebuildSubjectList()
    {
        if (_subjectList is null)
        {
            return;
        }
        var rows = _subject.Rows;
        if (rows.Count == 0)
        {
            _subject.Rows = ScheduleStore.DefaultSubjectRows();
        }
        _subjectListSyncing = true;
        _subjectList.ItemsSource = Subjects;
        _subjectList.SelectedItem = null;
        _subjectListSyncing = false;
        SyncSubjectListSelection(CurrentCourseCellSubjectId());
    }

    private string? CurrentCourseCellSubjectId()
    {
        var periods = _timetable.ClassPeriods();
        if (_courseSelRow < 0 || _courseSelRow >= periods.Count || _courseSelCol <= 0)
        {
            return null;
        }
        var day = View.Days[Math.Clamp(_courseSelCol - 1, 0, 6)];
        return day.CellOf(periods[_courseSelRow].Id)?.SubjectId;
    }

    private void OnSubjectListSelectionChanged()
    {
        if (_subjectListSyncing || _linkageMode || _courseSelCol <= 0 || _courseSelRow < 0)
        {
            return;
        }
        if (_subjectList.SelectedItem is not SubjectOption subject)
        {
            return;
        }
        var periods = _timetable.ClassPeriods();
        if (_courseSelRow >= periods.Count)
        {
            return;
        }
        CommitCell(_courseSelCol - 1, periods[_courseSelRow].Id, subject.Id);
        if (!_autoAdvance)
        {
            UpdateCourseInfo();
            return;
        }
        var nextRow = _courseSelRow + 1;
        var nextCol = _courseSelCol;
        if (nextRow >= periods.Count)
        {
            nextRow = 0;
            nextCol++;
            if (nextCol > 7)
            {
                UpdateCourseInfo();
                return;
            }
        }
        SelectCourseCell(nextRow, nextCol);
    }

    // 时间表页

    private Control BuildTimePage()
    {
        // 左: 时间轴
        _timeRowsHost = new StackPanel();
        _timeScroll = new ScrollViewer
        {
            Content = _timeRowsHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 6, 0, 6),
        };
        // 表框叠层 滚动+缩放条
        var tableStack = new Grid();
        tableStack.Children.Add(_timeScroll);

        var commandBar = MakeToolRow(PeriodCommands(), MakeSubProfileButton("timetable"));
        _timeCommandBar = commandBar;

        _timeCaption = MakeCaption();
        // 缩放防抖 140ms
        _zoomTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _zoomTimer.Tick += (_, _) =>
        {
            _zoomTimer?.Stop();
            RefreshTimeTable();
            // 视口中心锚定 防跳
            if (_timeScroll is { Bounds.Height: > 0 })
            {
                var target = Math.Max(0, _zoomAnchorMin * _timeScale + TimelinePadTop - _timeScroll.Bounds.Height / 2);
                var sc = _timeScroll;
                Dispatcher.UIThread.Post(() => sc.Offset = new Vector(0, target));
            }
        };
        var pctText = new TextBlock
        {
            Text = $"{_timeScale * 100:F0}%",
            FontSize = 11.5,
            MinWidth = 40,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.75,
        };
        void ApplyScale(double v)
        {
            // 取视口中心为锚
            if (_timeScroll is { Bounds.Height: > 0 })
            {
                _zoomAnchorMin = Math.Max(0, (_timeScroll.Offset.Y + _timeScroll.Bounds.Height / 2 - TimelinePadTop) / _timeScale);
            }
            _timeScale = Math.Clamp(v, TimeScaleMin, TimeScaleMax);
            pctText.Text = $"{_timeScale * 100:F0}%";
            _zoomTimer?.Stop();
            _zoomTimer?.Start();
        }
        Button MiniBtn(string label, double width, Action onClick)
        {
            var b = new Button
            {
                Content = label,
                Width = width,
                Height = 26,
                Padding = new Thickness(0),
                FontSize = ScheduleTypography.Body,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            b.Click += (_, _) => onClick();
            return b;
        }
        var zoomBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 10, 10),
        };
        zoomBar.Children.Add(MiniBtn(Tr("timetable.zoom_fit"), 44, () =>
        {
            if (_timetable.Periods.Count == 0)
            {
                return;
            }
            // 24h 压进视口
            var viewH = _timeScroll?.Bounds.Height ?? 560;
            ApplyScale(viewH / (24 * 60));
        }));
        zoomBar.Children.Add(MiniBtn("−", 26, () => ApplyScale(_timeScale - 0.1)));
        zoomBar.Children.Add(pctText);
        zoomBar.Children.Add(MiniBtn("+", 26, () => ApplyScale(_timeScale + 0.1)));
        tableStack.Children.Add(zoomBar);
        var table = new Border
        {
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            ClipToBounds = true,
            Child = tableStack,
        };

        // 右: 时段编辑
        var (editorCard, editorEmpty, editorHost, _) = MakeEditorCard();
        _timeEditorCard = editorCard;
        _timeEmpty = editorEmpty;
        _timeEditHost = editorHost;
        // 类型 单选圆环
        _typeRadios = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var t in PeriodTypes)
        {
            var rb = new RadioButton
            {
                Content = t,
                GroupName = "periodType",
                FontSize = ScheduleTypography.Body,
                MinWidth = 0,
                MinHeight = 0,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            var typeName = t;
            rb.IsCheckedChanged += (_, _) =>
            {
                if (rb.IsChecked == true)
                {
                    OnTypeSelected(typeName);
                }
            };
            _typeRadios.Children.Add(rb);
        }
        editorHost.Children.Add(MakeFieldRow(Tr("timetable.type"), _typeRadios));
        // 标题 防抖250ms 落盘
        _titleBox = new TextBox { FontSize = ScheduleTypography.Body, Height = 32 };
        _titleBox.TextChanged += (_, _) =>
        {
            if (_blockSync || _linkageMode || _timeSelRow < 0 || _timeSelRow >= _timetable.Periods.Count)
            {
                return;
            }
            var pp = _timetable.Periods[_timeSelRow];
            if (string.IsNullOrWhiteSpace(_titleBox.Text))
            {
                pp.Remove("name");
            }
            else
            {
                pp["name"] = _titleBox.Text!.Trim();
            }
            PulseTimer(ref _titleDebounce, TimeSpan.FromMilliseconds(250), OnTitleDebounceTick);
        };
        editorHost.Children.Add(MakeFieldRow(Tr("timetable.title"), _titleBox));
        // 开始 / 结束 时分选择器
        _startPicker = MakeTimePicker();
        _endPicker = MakeTimePicker();
        _startPicker.SelectedTimeChanged += (_, _) => OnPickerTimeChanged();
        _endPicker.SelectedTimeChanged += (_, _) => OnPickerTimeChanged();
        editorHost.Children.Add(MakeFieldRow(Tr("timetable.start_time"), _startPicker));
        editorHost.Children.Add(MakeFieldRow(Tr("timetable.end_time"), _endPicker));
        _timeDefaultSubjectCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = ScheduleTypography.Caption,
        };
        _timeDefaultSubjectCombo.SelectionChanged += (_, _) => OnDefaultSubjectChanged();
        editorHost.Children.Add(MakeFieldRow(Tr("timetable.default_subject"), _timeDefaultSubjectCombo));
        _timeHideDefaultCheck = new CheckBox
        {
            Content = Tr("timetable.hide_default"),
            FontSize = ScheduleTypography.Caption,
            MinHeight = 0,
        };
        _timeHideDefaultCheck.IsCheckedChanged += (_, _) => OnHideDefaultChanged();
        editorHost.Children.Add(_timeHideDefaultCheck);
        // 确认 / 移除
        var confirmBtn = MakeSmallButton(Tr("timetable.btn_apply"), OnConfirmTime);
        confirmBtn.Classes.Add("accent");
        confirmBtn.Height = 34;
        confirmBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        var removeBtn = MakeSmallButton(Tr("timetable.btn_remove"), OnDeleteSelectedRow);
        removeBtn.Height = 34;
        removeBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        var btnRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        btnRow.Children.Add(confirmBtn);
        Grid.SetColumn(removeBtn, 2);
        btnRow.Children.Add(removeBtn);
        editorHost.Children.Add(btnRow);
        var insertRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,6,*") };
        var insertClass = MakeSmallButton(Tr("timetable.insert_class"), () => InsertPeriodAfter(false));
        var insertBreak = MakeSmallButton(Tr("timetable.insert_break"), () => InsertPeriodAfter(true));
        insertRow.Children.Add(insertClass);
        Grid.SetColumn(insertBreak, 2);
        insertRow.Children.Add(insertBreak);
        editorHost.Children.Add(insertRow);
        // 拒绝提示
        _timeMsg = new TextBlock { FontSize = 12, Foreground = Brushes.OrangeRed, IsVisible = false, TextWrapping = TextWrapping.Wrap };
        editorHost.Children.Add(_timeMsg);
        ShowEditor(editorEmpty, editorHost, false);

        // 单位入标签 免后缀
        _classDurSpin = new NumericUpDown { Minimum = 1, Maximum = 120, Value = _timetable.DefaultClassDuration, HorizontalAlignment = HorizontalAlignment.Stretch };
        _classDurSpin.ValueChanged += (_, _) => OnDurationChanged();
        _breakDurSpin = new NumericUpDown { Minimum = 1, Maximum = 60, Value = _timetable.DefaultBreakDuration, HorizontalAlignment = HorizontalAlignment.Stretch };
        _breakDurSpin.ValueChanged += (_, _) => OnDurationChanged();
        var durRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        durRow.Children.Add(MakeField(Tr("timetable.default_class_duration"), _classDurSpin));
        var breakField = MakeField(Tr("timetable.default_break_duration"), _breakDurSpin);
        Grid.SetColumn(breakField, 2);
        durRow.Children.Add(breakField);
        var durCard = MakeCard(durRow, new Thickness(12, 10, 12, 10));
        durCard.Margin = new Thickness(0, 8, 0, 0);
        _durCard = durCard;
        var left = MakeTableArea(table, durCard);

        var root = MakePage(Tr("schedule.tab_time"), _timeCaption, commandBar, Tr("schedule.time_editor_title"), left, editorCard);
        RefreshTimeTable();
        return root;
    }

    /// <summary>时间轴重建</summary>
    private void RefreshTimeTable()
    {
        var readOnly = _linkageMode;
        _blockSync = true;
        _timeRowsHost.Children.Clear();
        _timeBlocks.Clear();
        _timeBlockTexts.Clear();
        _timeDots.Clear();
        var ps = _timetable.Periods;
        // 全轴 00:00-24:00
        var canvas = new Canvas { Height = DayMinutes * _timeScale + TimelinePadTop * 2, ClipToBounds = true };
        _timeCanvas = canvas;
        // 胶囊尺寸 ∝ scale
        _dotSize = Math.Clamp(24 * (_timeScale / 1.8), 18, 40);
        _dotH = Math.Clamp(3 * (_timeScale / 1.8), 2, 5);
        // 整点刻度 + 贯穿淡线
        for (var m = 0; m <= DayMinutes; m += 60)
        {
            var y = m * _timeScale;
            var hour = m / 60;
            var zone = hour switch
            {
                >= 6 and < 12 => Tr("timetable.am"),
                >= 12 and < 18 => Tr("timetable.pm"),
                >= 18 => Tr("timetable.evening"),
                _ => Tr("timetable.dawn"),
            };
            var label = new TextBlock
            {
                Text = $"{hour} {zone}",
                FontSize = 11,
                Opacity = 0.45,
            };
            Canvas.SetLeft(label, 6);
            Canvas.SetTop(label, y + TimelinePadTop - 8);
            canvas.Children.Add(label);
            var rule = new Border { Width = 3000, Height = 1, Background = new SolidColorBrush(Colors.Gray, 0.10) };
            Canvas.SetLeft(rule, 48);
            Canvas.SetTop(rule, y + TimelinePadTop);
            canvas.Children.Add(rule);
        }
        // 块分层 选中提亮
        for (var i = 0; i < ps.Count; i++)
        {
            var p = ps[i];
            var startMin = ToMin(PeriodField(p, "start"));
            var endMin = Math.Max(startMin, ToMin(PeriodField(p, "end")));
            var span = endMin - startMin;
            var type = PeriodField(p, "type");
            var isSel = i == _timeSelRow;
            var (fill, ink, inkOpacity) = PeriodPalette(type, isSel);
            var h = span * _timeScale;
            var ratio = _timeScale / 1.8;
            var fs = Math.Clamp(12.5 * ratio, 10, 22);
            // 高度不足时压缩字号 仍保留一行文字
            var compact = h < fs * 1.44 + 4;
            var show = h >= 14;
            var textFs = compact ? Math.Clamp(h / 1.8, 8.5, fs) : fs;
            var block = new Border
            {
                CornerRadius = new CornerRadius(0),
                Background = new SolidColorBrush(fill),
                ClipToBounds = true,
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            var text = new TextBlock
            {
                Text = FormatPeriod(type, PeriodField(p, "start"), PeriodField(p, "end"), span),
                FontSize = textFs,
                LineHeight = compact ? Math.Max(textFs + 2, h - 2) : fs * 1.44,
                Foreground = new SolidColorBrush(ink),
                Opacity = inkOpacity,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = compact ? new Thickness(10, 0, 8, 0) : new Thickness(12, 0, 10, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            if (show)
            {
                block.Child = text;
            }
            else
            {
                ToolTip.SetTip(block, $"{type} {PeriodField(p, "start")}-{PeriodField(p, "end")} · {span}{Tr("timetable.minutes")}");
            }
            var idx = i;
            block.AddHandler(InputElement.PointerPressedEvent, (_, e) => OnBlockPressed(idx, e), RoutingStrategies.Bubble, true);
            Canvas.SetLeft(block, TimelineLeft);
            Canvas.SetTop(block, startMin * _timeScale + TimelinePadTop);
            block.Height = h;
            block.Width = BlockWidth(canvas);
            canvas.Children.Add(block);
            _timeBlocks.Add(block);
            _timeBlockTexts.Add(text);
        }
        // 分界胶囊 可拖
        for (var i = 0; i + 1 < ps.Count; i++)
        {
            if (readOnly || TimetableDoc.IsFixed(ps[i]) || TimetableDoc.IsFixed(ps[i + 1]))
            {
                continue;
            }
            var b = ToMin(PeriodField(ps[i], "end"));
            if (b != ToMin(PeriodField(ps[i + 1], "start")))
            {
                continue;
            }
            // 胶囊骑线
            var dot = new Border
            {
                Width = _dotSize,
                Height = _dotH,
                CornerRadius = new CornerRadius(_dotH / 2),
                Background = new SolidColorBrush(Colors.White, 0.42),
                Cursor = new Cursor(StandardCursorType.SizeNorthSouth),
                Tag = i,
            };
            ToolTip.SetTip(dot, Tr("schedule.drag_hint"));
            Canvas.SetLeft(dot, TimelineLeft + BlockWidth(canvas) / 2 - _dotSize / 2);
            Canvas.SetTop(dot, b * _timeScale + TimelinePadTop - _dotH / 2);
            dot.PointerPressed += OnBoundaryPressed;
            dot.PointerMoved += OnBoundaryMoved;
            dot.PointerReleased += OnBoundaryReleased;
            canvas.Children.Add(dot);
            _timeDots.Add(dot);
        }
        _timeRowsHost.Children.Add(canvas);
        canvas.SizeChanged += (_, _) =>
        {
            var w = BlockWidth(canvas);
            foreach (var b in _timeBlocks)
            {
                b.Width = w;
            }
            var dotX = TimelineLeft + w / 2 - _dotSize / 2;
            foreach (var d in _timeDots)
            {
                Canvas.SetLeft(d, dotX);
            }
        };
        _blockSync = false;
        // 首渲染滚动锚定
        if (_autoScrollPending && ps.Count > 0 && _timeScroll is not null)
        {
            var firstMin = ToMin(PeriodField(ps[0], "start"));
            var target = Math.Max(0, (firstMin - 60) * _timeScale);
            _autoScrollPending = false;
            var scroller = _timeScroll;
            Dispatcher.UIThread.Post(() => scroller.Offset = new Vector(0, target));
        }
        if (_timeSelRow >= ps.Count)
        {
            _timeSelRow = ps.Count - 1;
        }
        SyncPickers();
    }

    /// <summary>块宽 兜底640</summary>
    private static double BlockWidth(Canvas canvas) =>
        Math.Max(80, (canvas.Bounds.Width > 0 ? canvas.Bounds.Width : 640) - TimelineLeft - 10);

    /// <summary>块配色 选中实色</summary>
    private (Color Fill, Color Ink, double InkOpacity) PeriodPalette(string type, bool selected)
    {
        // 课程蓝/课间绿/活动黄
        var baseColor = type switch
        {
            "课间" => Color.FromRgb(0x63, 0x99, 0x22),
            "活动" => Color.FromRgb(0xBA, 0x75, 0x17),
            _ => Color.FromRgb(0x37, 0x8A, 0xDD),
        };
        if (selected)
        {
            return (baseColor, Colors.White, 1);
        }
        // 暗压亮 亮混白
        return ThemeSense.IsDark(this)
            ? (Shade(baseColor, 0.45), Colors.White, 0.86)
            : (Tint(baseColor, 0.78), Shade(baseColor, 0.62), 1);
    }

    /// <summary>线性压暗</summary>
    private static Color Shade(Color c, double k) => Color.FromRgb(
        (byte)Math.Min(255, c.R * k),
        (byte)Math.Min(255, c.G * k),
        (byte)Math.Min(255, c.B * k));

    /// <summary>白混提亮</summary>
    private static Color Tint(Color c, double k) => Color.FromRgb(
        (byte)(c.R + (255 - c.R) * k),
        (byte)(c.G + (255 - c.G) * k),
        (byte)(c.B + (255 - c.B) * k));

    /// <summary>块文案</summary>
    private static string FormatPeriod(string type, string start, string end, int span) =>
        $"{type}  {start} - {end}  ({span} {Tr("timetable.minutes")})";

    // 分界拖拽 5min 量化

    private void OnBoundaryPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_linkageMode || sender is not Border handle || handle.Tag is not int idx)
        {
            return;
        }
        var ps = _timetable.Periods;
        if (idx < 0 || idx + 1 >= ps.Count)
        {
            return;
        }
        var lo = ToMin(PeriodField(ps[idx], "start")) + 5;
        var hi = ToMin(PeriodField(ps[idx + 1], "end")) - 5;
        if (lo > hi)
        {
            return;
        }
        _dragIdx = idx;
        _dragY0 = e.GetPosition(null).Y;
        _dragOrigB = ToMin(PeriodField(ps[idx], "end"));
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void OnBoundaryMoved(object? sender, PointerEventArgs e)
    {
        if (_dragIdx < 0 || _dragIdx + 1 >= _timetable.Periods.Count)
        {
            return;
        }
        var ps = _timetable.Periods;
        var lo = ToMin(PeriodField(ps[_dragIdx], "start")) + 5;
        var hi = ToMin(PeriodField(ps[_dragIdx + 1], "end")) - 5;
        var b = Math.Clamp(_dragOrigB + (int)Math.Round((e.GetPosition(null).Y - _dragY0) / _timeScale / 5) * 5, lo, hi);
        ps[_dragIdx]["end"] = MinStr(b);
        ps[_dragIdx + 1]["start"] = MinStr(b);
        // 就地改几何 保Capture
        var prevStart = ToMin(PeriodField(ps[_dragIdx], "start"));
        if (_dragIdx < _timeBlocks.Count)
        {
            _timeBlocks[_dragIdx].Height = (b - prevStart) * _timeScale;
            _timeBlockTexts[_dragIdx].Text =
                FormatPeriod(PeriodField(ps[_dragIdx], "type"), PeriodField(ps[_dragIdx], "start"), MinStr(b), b - prevStart);
        }
        if (_dragIdx + 1 < _timeBlocks.Count)
        {
            var nextEnd = ToMin(PeriodField(ps[_dragIdx + 1], "end"));
            Canvas.SetTop(_timeBlocks[_dragIdx + 1], b * _timeScale + TimelinePadTop);
            _timeBlocks[_dragIdx + 1].Height = (nextEnd - b) * _timeScale;
            _timeBlockTexts[_dragIdx + 1].Text =
                FormatPeriod(PeriodField(ps[_dragIdx + 1], "type"), MinStr(b), PeriodField(ps[_dragIdx + 1], "end"), nextEnd - b);
        }
        if (sender is Border dot)
        {
            Canvas.SetTop(dot, b * _timeScale + TimelinePadTop - _dotH / 2);
        }
    }

    private void OnBoundaryReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragIdx < 0)
        {
            return;
        }
        e.Pointer.Capture(null);
        _timetable.Save();
        Log.Info($"[课表窗口] 拖分界线: 段{_dragIdx} -> {PeriodField(_timetable.Periods[_dragIdx], "start")}~{PeriodField(_timetable.Periods[_dragIdx], "end")}");
        RefreshCourseTable();
        _dragIdx = -1;
    }

    // 时间块整体拖动

    private void OnBlockPressed(int idx, PointerPressedEventArgs e)
    {
        if (_linkageMode || idx < 0 || idx >= _timetable.Periods.Count)
        {
            return;
        }
        _timeSelRow = idx;
        if (TimetableDoc.IsFixed(_timetable.Periods[idx]))
        {
            SelectTimeRow(idx);
            return;
        }
        _blockDragIdx = idx;
        _blockDragY0 = e.GetPosition(_timeCanvas).Y;
        _blockDragStart = ToMin(PeriodField(_timetable.Periods[idx], "start"));
        _blockDragEnd = ToMin(PeriodField(_timetable.Periods[idx], "end"));
        _blockDragActive = false;
        e.Pointer.Capture(_timeBlocks[idx]);
        e.Handled = true;
    }

    private void OnBlockMoved(object? sender, PointerEventArgs e)
    {
        if (_blockDragIdx < 0 || _blockDragIdx >= _timetable.Periods.Count)
        {
            return;
        }
        var dy = e.GetPosition(_timeCanvas).Y - _blockDragY0;
        if (!_blockDragActive && Math.Abs(dy) < 4)
        {
            return;
        }
        _blockDragActive = true;
        var idx = _blockDragIdx;
        var span = _blockDragEnd - _blockDragStart;
        var delta = (int)Math.Round(dy / _timeScale / 5) * 5;
        var prev = idx > 0 ? ToMin(PeriodField(_timetable.Periods[idx - 1], "end")) : 0;
        var next = idx + 1 < _timetable.Periods.Count
            ? ToMin(PeriodField(_timetable.Periods[idx + 1], "start"))
            : DayMinutes;
        var newStart = Math.Clamp(_blockDragStart + delta, prev, Math.Max(prev, next - span));
        var newEnd = newStart + span;
        var period = _timetable.Periods[idx];
        period["start"] = MinStr(newStart);
        period["end"] = MinStr(newEnd);
        if (idx < _timeBlocks.Count)
        {
            Canvas.SetTop(_timeBlocks[idx], newStart * _timeScale + TimelinePadTop);
            _timeBlocks[idx].Height = span * _timeScale;
        }
        if (idx < _timeBlockTexts.Count)
        {
            _timeBlockTexts[idx].Text = FormatPeriod(
                PeriodField(period, "type"),
                MinStr(newStart),
                MinStr(newEnd),
                span);
        }
        e.Handled = true;
    }

    private void OnBlockReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_blockDragIdx < 0)
        {
            return;
        }
        var idx = _blockDragIdx;
        var active = _blockDragActive;
        _blockDragIdx = -1;
        _blockDragActive = false;
        e.Pointer.Capture(null);
        if (active)
        {
            _timetable.Save();
            RefreshTimeTable();
            RefreshCourseTable();
            Log.Info($"[课表窗口] 拖动时段: 段{idx} -> {PeriodField(_timetable.Periods[idx], "start")}~{PeriodField(_timetable.Periods[idx], "end")}");
        }
        else
        {
            SelectTimeRow(idx);
        }
        e.Handled = true;
    }

    /// <summary>确认保存</summary>
    private void OnConfirmTime()
    {
        if (_timeSelRow < 0 || _timeSelRow >= _timetable.Periods.Count)
        {
            return;
        }
        _timetable.Save();
        RefreshCourseTable();
        ShowTimeMsg(Tr("timetable.saved"));
    }
    /// <summary>改写当前段类型</summary>
    private void OnTypeSelected(string type)
    {
        if (_linkageMode || _timeSelRow < 0 || _timeSelRow >= _timetable.Periods.Count)
        {
            return;
        }
        _timetable.Periods[_timeSelRow]["type"] = type;
        _timetable.Save();
        Log.Info($"[课表窗口] 改类型: 行{_timeSelRow} -> {type}");
        RefreshTimeTable();
        RefreshCourseTable();
    }

    private void SelectTimeRow(int row)
    {
        if (row < 0 || row >= _timetable.Periods.Count)
        {
            return;
        }
        _timeSelRow = row;
        RefreshTimeTable();
    }

    private void SyncPickers()
    {
        var hasSel = _timeSelRow >= 0 && _timeSelRow < _timetable.Periods.Count;
        ShowEditor(_timeEmpty, _timeEditHost, hasSel);
        // 先上闸 防回填触发
        _blockSync = true;
        if (_typeRadios is not null && hasSel)
        {
            var period = _timetable.Periods[_timeSelRow];
            var cur = PeriodField(period, "type");
            for (var i = 0; i < _typeRadios.Children.Count && i < PeriodTypes.Length; i++)
            {
                if (_typeRadios.Children[i] is RadioButton rb)
                {
                    rb.IsChecked = PeriodTypes[i] == cur;
                }
            }
            _titleBox.Text = period["name"]?.GetValue<string>() ?? "";
        }
        if (hasSel)
        {
            var p = _timetable.Periods[_timeSelRow];
            _startPicker.SelectedTime = ToSpan(PeriodField(p, "start"));
            _endPicker.SelectedTime = ToSpan(PeriodField(p, "end"));
            RebuildDefaultSubjectCombo(TimetableDoc.DefaultSubjectId(p));
            _timeHideDefaultCheck.IsChecked = TimetableDoc.HideDefault(p);
        }
        else
        {
            var next = _timetable.GetNextStartTime();
            _startPicker.SelectedTime = ToSpan(next);
            _endPicker.SelectedTime = ToSpan(MinStr(ToMin(next) + _timetable.DefaultClassDuration));
            RebuildDefaultSubjectCombo("");
            _timeHideDefaultCheck.IsChecked = false;
        }
        _blockSync = false;
    }

    private void RebuildDefaultSubjectCombo(string selectedId)
    {
        if (_timeDefaultSubjectCombo is null)
        {
            return;
        }
        _timeDefaultSubjectCombo.Items.Clear();
        _timeDefaultSubjectCombo.Items.Add(new ComboBoxItem
        {
            Content = Tr("timetable.subject_none"),
            Tag = "",
        });
        var index = 0;
        var i = 1;
        foreach (var row in _subject.Rows)
        {
            var name = row["name"]?.GetValue<string>() ?? "";
            var id = row["id"]?.GetValue<string>() ?? "";
            if (name.Length == 0)
            {
                continue;
            }
            _timeDefaultSubjectCombo.Items.Add(new ComboBoxItem
            {
                Content = name,
                Tag = id,
            });
            if (id == selectedId)
            {
                index = i;
            }
            i++;
        }
        _timeDefaultSubjectCombo.SelectedIndex = index;
    }

    private void OnDefaultSubjectChanged()
    {
        if (_blockSync || _linkageMode || _timeSelRow < 0 || _timeSelRow >= _timetable.Periods.Count)
        {
            return;
        }
        var p = _timetable.Periods[_timeSelRow];
        var id = (_timeDefaultSubjectCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        if (id.Length == 0)
        {
            p.Remove("defaultSubject");
        }
        else
        {
            p["defaultSubject"] = id;
        }
        _timetable.Save();
        RefreshCourseTable();
    }

    private void OnHideDefaultChanged()
    {
        if (_blockSync || _linkageMode || _timeSelRow < 0 || _timeSelRow >= _timetable.Periods.Count)
        {
            return;
        }
        _timetable.Periods[_timeSelRow]["hideDefault"] = _timeHideDefaultCheck.IsChecked == true;
        _timetable.Save();
        RefreshCourseTable();
    }

    // 时间编辑 工具

    /// <summary>表单行 左标签右控件</summary>
    private static Grid MakeFieldRow(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("64,*"), Margin = new Thickness(0, 1, 0, 1) };
        grid.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = ScheduleTypography.Body,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    private static int ToMin(string t)
    {
        var parts = t.Split(':');
        return int.TryParse(parts[0], out var h) && int.TryParse(parts.Length > 1 ? parts[1] : "", out var m)
            ? h * 60 + m
            : 480;
    }

    /// <summary>分钟→HH:mm 保24:00</summary>
    private static string MinStr(int m) =>
        m >= DayMinutes ? "24:00" : $"{m / 60:00}:{m % 60:00}";

    /// <summary>落位校验 邻段不叠</summary>
    private bool CanPlace(int idx, string start, string end)
    {
        var s = ToMin(start);
        var e = ToMin(end);
        if (e > DayMinutes || s >= e)
        {
            return false;
        }
        var ps = _timetable.Periods;
        if (idx > 0 && ToMin(PeriodField(ps[idx - 1], "end")) > s)
        {
            return false;
        }
        if (idx + 1 < ps.Count && e > ToMin(PeriodField(ps[idx + 1], "start")))
        {
            return false;
        }
        return true;
    }

    private void ShowTimeMsg(string text)
    {
        _timeMsg.Text = text;
        _timeMsg.IsVisible = true;
        PulseTimer(ref _timeMsgTimer, TimeSpan.FromSeconds(3), OnTimeMsgTick);
    }

    private void OnTimeMsgTick(object? sender, EventArgs e)
    {
        _timeMsg.IsVisible = false;
        _timeMsgTimer?.Stop();
    }

    // 标题防抖落盘
    private void OnTitleDebounceTick(object? sender, EventArgs e)
    {
        _titleDebounce?.Stop();
        _timetable.Save();
        RefreshCourseTable();
    }

    /// <summary>TimePicker提交 校验回滚</summary>
    private void OnPickerTimeChanged()
    {
        if (_blockSync || _linkageMode || _timeSelRow < 0 || _timeSelRow >= _timetable.Periods.Count)
        {
            return;
        }
        OnTimeCommitted(FromSpan(_startPicker.SelectedTime), FromSpan(_endPicker.SelectedTime));
    }

    /// <summary>HH:mm → TimeSpan</summary>
    private static TimeSpan ToSpan(string hhmm) =>
        TimeSpan.TryParse(hhmm, out var t) ? t : new TimeSpan(8, 0, 0);

    /// <summary>TimeSpan → HH:mm</summary>
    private static string FromSpan(TimeSpan? t) =>
        t is { } v ? $"{v.Hours:00}:{v.Minutes:00}" : "08:00";

    /// <summary>TimePicker 24h 5min步进</summary>
    private static TimePicker MakeTimePicker() => new()
    {
        ClockIdentifier = "24HourClock",
        MinuteIncrement = 5,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        FontSize = 13,
    };

    /// <summary>提交起止时间 校验 + 写盘</summary>
    private void OnTimeCommitted(string start, string end)
    {
        if (!CanPlace(_timeSelRow, start, end))
        {
            ShowTimeMsg(Tr("schedule.msg_rejected"));
            SyncPickers();
            return;
        }
        var p = _timetable.Periods[_timeSelRow];
        p["start"] = start;
        p["end"] = end;
        Log.Info($"[课表窗口] 修改时间行: 行{_timeSelRow} -> {start}~{end}");
        _timetable.Save();
        // RefreshTimeTable 内含SyncPickers
        RefreshTimeTable();
        RefreshCourseTable();
    }

    /// <summary>新增时段</summary>
    private void AddPeriod(string periodType)
    {
        if (_linkageMode)
        {
            return;
        }
        var start = _timetable.GetNextStartTime();
        var startMin = ToMin(start);
        if (startMin >= DayMinutes)
        {
            ShowTimeMsg(Tr("schedule.msg_day_full"));
            return;
        }
        var dur = periodType == "课间" ? _timetable.DefaultBreakDuration : _timetable.DefaultClassDuration;
        var endMin = startMin + Math.Max(1, dur);
        if (endMin > DayMinutes)
        {
            ShowTimeMsg(Tr("schedule.msg_day_full"));
            return;
        }
        var end = MinStr(endMin);
        Log.Info($"[课表窗口] 添加时段: {periodType} {start}~{end}");
        _timetable.AddPeriod(periodType, start, end);
        _timetable.Save();
        RefreshCourseTable();
        // SelectTimeRow 内含重建
        SelectTimeRow(_timetable.Periods.Count - 1);
    }

    /// <summary>后插时段</summary>
    private void InsertPeriodAfter(bool isBreak)
    {
        if (_linkageMode)
        {
            return;
        }
        var periodType = isBreak ? "课间" : "上课";
        if (_timeSelRow < 0 || _timeSelRow >= _timetable.Periods.Count)
        {
            AddPeriod(periodType);
            return;
        }
        var selected = _timetable.Periods[_timeSelRow];
        var start = PeriodField(selected, "end");
        var dur = isBreak ? _timetable.DefaultBreakDuration : _timetable.DefaultClassDuration;
        var endMin = ToMin(start) + Math.Max(1, dur);
        if (endMin > DayMinutes)
        {
            ShowTimeMsg(Tr("schedule.msg_day_full"));
            return;
        }
        if (_timeSelRow + 1 < _timetable.Periods.Count)
        {
            var nextStart = ToMin(PeriodField(_timetable.Periods[_timeSelRow + 1], "start"));
            if (endMin > nextStart)
            {
                ShowTimeMsg(Tr("timetable.msg_no_space"));
                return;
            }
        }
        var insertAt = _timeSelRow + 1;
        _timetable.Periods.Insert(insertAt, new JsonObject
        {
            ["id"] = TimetableDoc.NewId(),
            ["type"] = periodType,
            ["start"] = start,
            ["end"] = MinStr(endMin),
        });
        foreach (var patch in _master.Patches)
        {
            var index = ScheduleRules.ReadPeriod(patch);
            if (index >= insertAt)
            {
                patch["period"] = index + 1;
            }
        }
        _master.Save();
        _timetable.Save();
        RefreshTimeTable();
        SelectTimeRow(insertAt);
        RefreshCourseTable();
    }

    private void OnDeleteSelectedRow()
    {
        if (_linkageMode || _timetable.Periods.Count == 0)
        {
            return;
        }
        // 按页取选中 防stale索引
        int periodIdx;
        if (_currentTag == "time")
        {
            if (_timeSelRow < 0)
            {
                return;
            }
            periodIdx = _timeSelRow;
        }
        else if (_currentTag == "course")
        {
            var nb = NonBreakIndices();
            if (_courseSelRow < 0 || _courseSelRow >= nb.Count)
            {
                return;
            }
            periodIdx = nb[_courseSelRow];
        }
        else
        {
            return;
        }
        if (periodIdx < 0 || periodIdx >= _timetable.Periods.Count)
        {
            return;
        }
        Log.Info($"[课表窗口] 删除时段: 索引={periodIdx}");
        var periodId = _timetable.IdAt(periodIdx);
        _timetable.RemovePeriod(periodIdx);
        foreach (var planName in _master.AllPlanNames())
        {
            var path = ScheduleStore.SubPath("course", planName);
            if (!File.Exists(path))
            {
                continue;
            }
            var plan = CourseDoc.Load(path);
            plan.RemovePeriod(periodId);
            plan.Save();
        }
        _master.Patches.RemoveAll(p =>
        {
            var id = p["periodId"]?.GetValue<string>() ?? "";
            return id.Length > 0 ? id == periodId : ScheduleRules.ReadPeriod(p) == periodIdx;
        });
        foreach (var patch in _master.Patches)
        {
            var id = patch["periodId"]?.GetValue<string>() ?? "";
            var index = id.Length > 0 ? _timetable.IndexOfId(id) : -1;
            if (index < 0)
            {
                var legacy = ScheduleRules.ReadPeriod(patch);
                index = legacy > periodIdx ? legacy - 1 : legacy;
                if (index >= 0 && index < _timetable.Periods.Count)
                {
                    patch["periodId"] = _timetable.IdAt(index);
                }
            }
            if (index >= 0)
            {
                patch["period"] = index;
            }
        }
        _master.Save();
        _course = CourseDoc.LoadOrDefault(_master.Course);
        _timeSelRow = Math.Min(periodIdx, _timetable.Periods.Count - 1);
        _courseSelRow = -1;
        _timetable.Save();
        RefreshTimeTable();
        RefreshCourseTable();
    }

    private void OnDurationChanged()
    {
        if (_blockSync || _linkageMode)
        {
            return;
        }
        _timetable.DefaultClassDuration = (int)(_classDurSpin.Value ?? 40);
        _timetable.DefaultBreakDuration = (int)(_breakDurSpin.Value ?? 10);
        _timetable.Save();
        SyncPickers();
    }

    // 调课页

    private Control BuildAdjustPage()
    {
        var today = DateOnly.FromDateTime(AppUtils.PreciseNow());
        _adjustMonday = MondayOf(today);

        _adjustCaption = MakeCaption();
        // 周导航命令区
        var navRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        navRow.Children.Add(MakeIconToolButton(FASymbol.ChevronLeft, Tr("schedule.adjust_prev"), () => { _adjustMonday = _adjustMonday.AddDays(-7); RefreshAdjustGrid(); }));
        _adjustWeekLabel = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 150,
            TextAlignment = TextAlignment.Center,
        };
        navRow.Children.Add(_adjustWeekLabel);
        navRow.Children.Add(MakeIconToolButton(FASymbol.ChevronRight, Tr("schedule.adjust_next"), () => { _adjustMonday = _adjustMonday.AddDays(7); RefreshAdjustGrid(); }));
        navRow.Children.Add(MakeTextToolButton(null, Tr("schedule.adjust_today"), () =>
        {
            _adjustMonday = MondayOf(DateOnly.FromDateTime(AppUtils.PreciseNow()));
            RefreshAdjustGrid();
        }));

        // 左: 周视图
        _adjustGridHost = new StackPanel();
        var table = new Border
        {
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(0),
            ClipToBounds = true,
            Child = new ScrollViewer
            {
                Content = _adjustGridHost,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };
        var left = MakeTableArea(table);

        // 右: 紧凑编辑卡
        var (editorCard, editorEmpty, editorHost, _) = MakeEditorCard();
        _adjustEmpty = editorEmpty;
        _adjustEditHost = editorHost;
        _adjustSwapBanner = new Border
        {
            Background = SelCellBg,
            BorderBrush = AccentBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(10, 6, 10, 6),
            IsVisible = false,
            Child = new TextBlock { Text = Tr("schedule.adjust_swap_banner"), FontSize = 12, TextWrapping = TextWrapping.Wrap },
        };
        _adjustCellLabel = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _adjustSourceLabel = new TextBlock { FontSize = 11, Opacity = 0.6, IsVisible = false, Margin = new Thickness(0, 2, 0, 0) };
        // 整日类型内联标题行
        _adjustDayModeCombo = new ComboBox
        {
            FontSize = 12,
            Height = 30,
            Width = 100,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var label in new[] { Tr("schedule.day_mode_normal"), Tr("schedule.day_mode_plan"), Tr("schedule.day_mode_exam"), Tr("schedule.day_mode_holiday") })
        {
            _adjustDayModeCombo.Items.Add(label);
        }
        _adjustDayModeCombo.SelectedIndex = DayModeNormal;
        _adjustDayModeCombo.SelectionChanged += (_, _) => RebuildDayModeForm();
        ToolTip.SetTip(_adjustDayModeCombo, Tr("schedule.day_mode"));
        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 0 };
        titleStack.Children.Add(_adjustCellLabel);
        titleStack.Children.Add(_adjustSourceLabel);
        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        titleRow.Children.Add(titleStack);
        Grid.SetColumn(_adjustDayModeCombo, 2);
        titleRow.Children.Add(_adjustDayModeCombo);
        editorHost.Children.Add(_adjustSwapBanner);
        editorHost.Children.Add(titleRow);
        _adjustSubjectBox = new TextBox { PlaceholderText = Tr("schedule.sub_course"), FontSize = 13, Height = 34 };
        _adjustSubjectBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                OnAdjustSaveCell();
            }
        };
        _adjustRoomBox = new TextBox { PlaceholderText = Tr("schedule.adjust_room"), FontSize = 13, Height = 34 };
        var cellRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        cellRow.Children.Add(_adjustSubjectBox);
        Grid.SetColumn(_adjustRoomBox, 1);
        cellRow.Children.Add(_adjustRoomBox);
        // 主操作 低频入菜单
        _adjustSaveCellBtn = MakeSmallButton(Tr("schedule.adjust_save_cell"), OnAdjustSaveCell);
        _adjustSaveCellBtn.Classes.Add("accent");
        _adjustSaveCellBtn.Height = 34;
        _adjustSaveCellBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        _adjustSwapBtn = MakeSmallButton(Tr("schedule.adjust_swap"), OnAdjustSwapMode);
        _adjustSwapBtn.Height = 34;
        _adjustSetDefaultBtn = new FAMenuFlyoutItem { Text = Tr("schedule.adjust_set_default") };
        _adjustSetDefaultBtn.Click += (_, _) => OnAdjustSetDefault();
        var clearMenuItem = new FAMenuFlyoutItem { Text = Tr("schedule.adjust_clear_patch") };
        clearMenuItem.Click += (_, _) => OnAdjustClearPatch();
        var moreMenu = new FAMenuFlyout { Items = { _adjustSetDefaultBtn, clearMenuItem } };
        var moreBtn = new Button
        {
            Content = "⋯",
            Width = 34,
            Height = 34,
            Padding = new Thickness(0),
            FontSize = 15,
        };
        moreBtn.Flyout = moreMenu;
        ToolTip.SetTip(moreBtn, Tr("schedule.sub_more"));
        var cellOps = new Grid { ColumnDefinitions = new ColumnDefinitions("*,6,Auto,6,Auto") };
        cellOps.Children.Add(_adjustSaveCellBtn);
        Grid.SetColumn(_adjustSwapBtn, 2);
        cellOps.Children.Add(_adjustSwapBtn);
        Grid.SetColumn(moreBtn, 4);
        cellOps.Children.Add(moreBtn);
        editorHost.Children.Add(cellRow);
        editorHost.Children.Add(cellOps);

        // 整日表单 非常规类型
        _dayModeHost = new StackPanel { Spacing = 8 };
        _dayOps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false };
        _dayOps.Children.Add(MakeSmallButton(Tr("schedule.day_apply"), OnApplyDayMode));
        _dayOps.Children.Add(MakeSmallButton(Tr("schedule.adjust_clear_day"), OnAdjustClearDay));
        editorHost.Children.Add(_dayModeHost);
        editorHost.Children.Add(_dayOps);

        // 提示 3s 自动消失
        _adjustMsg = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Brushes.OrangeRed,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };
        editorHost.Children.Add(_adjustMsg);

        // 摘要 空即隐藏
        _adjustSummary = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.6,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 16,
            IsVisible = false,
        };
        editorHost.Children.Add(_adjustSummary);
        ShowEditor(editorEmpty, editorHost, false);
        RebuildDayModeForm();

        var root = MakePage(Tr("schedule.tab_adjust"), _adjustCaption, navRow, Tr("schedule.adjust_editor_title"), left, editorCard);
        RefreshAdjustGrid();
        return root;
    }

    /// <summary>课表分档缓存</summary>
    private static CourseDoc LoadCourseCached(string name, Dictionary<string, CourseDoc>? cache)
    {
        if (cache is null)
        {
            return CourseDoc.LoadOrDefault(name);
        }
        if (!cache.TryGetValue(name, out var doc))
        {
            doc = CourseDoc.LoadOrDefault(name);
            cache[name] = doc;
        }
        return doc;
    }

    /// <summary>周视图重建</summary>
    private void RefreshAdjustGrid()
    {
        if (_adjustGridHost is null)
        {
            return;
        }
        _adjustGridHost.Children.Clear();
        _adjustCells.Clear();
        if (_linkageMode)
        {
            _adjustGridHost.Children.Add(MakeEmptyState(Tr("schedule.adjust_follow_readonly"), FASymbol.Folder));
            ShowEditor(_adjustEmpty, _adjustEditHost, false);
            return;
        }
        var monday = _adjustMonday;
        var weekInfo = TimetableScheduleProvider.GetWeekInfo();
        var weekNum = ScheduleRules.GetWeekNumber(monday, _master.WeekStart);
        _adjustWeekLabel.Text = $"{monday:MM-dd} ~ {monday.AddDays(6):MM-dd}" +
                                (weekNum is null ? "" : $" · {Tr("schedule.rotation_week_chip", ("n", weekNum.Value))}") +
                                (weekInfo is { Parity: { } p } && weekNum == weekInfo.Value.Week ? $" · {p}" : "");

        var nb = NonBreakIndices();
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions(WeekCols) };
        header.Children.Add(MakeCell(CellText(Tr("timetable.period"), true), 0, 0, header: true));
        var todayDate = DateOnly.FromDateTime(AppUtils.PreciseNow());
        for (var c = 0; c < 7; c++)
        {
            // 周一起列 对位
            var key = TimetableResolver.DayOrder[(c + 1) % 7];
            var date = monday.AddDays(c);
            var isToday = date == todayDate;
            var head = new StackPanel();
            var dayText = new TextBlock
            {
                Text = Tr($"timetable.{key}"),
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                TextAlignment = TextAlignment.Left,
                Opacity = isToday ? 1 : 0.8,
            };
            var dateText = new TextBlock
            {
                Text = $"{date:MM-dd}",
                FontSize = 10,
                TextAlignment = TextAlignment.Left,
                Opacity = isToday ? 0.9 : 0.5,
            };
            // null盖主题刷 仅今日设色
            if (isToday)
            {
                dayText.Foreground = AccentBrush;
                dateText.Foreground = AccentBrush;
            }
            head.Children.Add(dayText);
            head.Children.Add(dateText);
            header.Children.Add(MakeCell(head, 0, c + 1, header: true));
        }
        _adjustGridHost.Children.Add(header);

        var rowsHost = new StackPanel();
        var courseCache = new Dictionary<string, CourseDoc>();
        for (var r = 0; r < nb.Count; r++)
        {
            var periodIdx = nb[r];
            var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions(WeekCols), MinHeight = 46 };
            var pd = _timetable.Periods[periodIdx];
            var headStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            headStack.Children.Add(new TextBlock { Text = Tr("schedule.period_n", ("n", r + 1)), FontSize = 11.5, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Left });
            headStack.Children.Add(new TextBlock { Text = $"{PeriodField(pd, "start")}~{PeriodField(pd, "end")}", FontSize = 10.5, Opacity = 0.55, TextAlignment = TextAlignment.Left });
            rowGrid.Children.Add(MakeCell(headStack, r, 0));
            for (var c = 0; c < 7; c++)
            {
                var date = monday.AddDays(c);
                var key = TimetableResolver.DayOrder[(c + 1) % 7];
                var content = AdjustCellContent(date, periodIdx, key, courseCache);
                var cell = MakeCell(content.View, r, c + 1, onClick: () => SelectAdjustCell(date, periodIdx));
                _adjustCells[(date, periodIdx)] = cell;
                rowGrid.Children.Add(cell);
            }
            rowsHost.Children.Add(rowGrid);
        }
        _adjustGridHost.Children.Add(rowsHost);
        PaintAdjustSelection();
        RefreshAdjustEditor();
    }

    /// <summary>选中/源 只改背景</summary>
    private void PaintAdjustSelection()
    {
        foreach (var (key, cell) in _adjustCells)
        {
            var isSel = key.Date == _adjustSelDate && key.Period == _adjustSelPeriod;
            var isSwapSrc = _adjustSwap is { } s && s.Date == key.Date && s.Period == key.Period;
            cell.Background = isSel || isSwapSrc ? SelCellBg : Brushes.Transparent;
        }
    }

    /// <summary>格内容 覆盖出胶囊</summary>
    private (StackPanel View, string Source, string Subject, bool WholeDay) AdjustCellContent(DateOnly date, int periodIdx, string dayKey,
        Dictionary<string, CourseDoc>? cache = null)
    {
        var view = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var ov = ScheduleRules.ResolveOverride(_master, date);
        var patches = ScheduleRules.ResolvePatches(_master, date, _timetable, _subject);
        var periodId = _timetable.IdAt(periodIdx);
        var patch = patches.FirstOrDefault(pp => pp.PeriodId == periodId);
        string subject;
        string source;
        if (ov is not null && ov.Kind != "plan")
        {
            subject = ov.Name;
            source = ov.Kind == "exam" ? Tr("schedule.src_exam") : Tr("schedule.src_holiday");
            view.Children.Add(new TextBlock
            {
                Text = subject,
                FontSize = 12,
                TextAlignment = TextAlignment.Center,
                Opacity = 0.75,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            view.Children.Add(MakeBadge(source, ov.Kind == "exam" ? ExamBrush : HolidayBrush));
            return (view, source, subject, true);
        }
        var courseName = (ov is not null ? ov.CourseName : null)
                         ?? ScheduleRules.ResolvePlanName(_master, date, name => LoadCourseCached(name, cache))
                         ?? "";
        var course = LoadCourseCached(courseName, cache);
        var subjectId = patch is not null && !patch.NeedsCheck ? patch.SubjectId : course.GetCell(periodId, dayKey);
        subject = _subject.NameOf(subjectId);
        if (subject.Length > 0)
        {
            view.Children.Add(new TextBlock
            {
                Text = subject,
                FontSize = ScheduleTypography.Body,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        if (patch is not null && patch.NeedsCheck)
        {
            source = Tr("schedule.src_check");
            view.Children.Add(MakeBadge(source, CheckBrush));
        }
        else if (patch is not null)
        {
            source = Tr("schedule.src_patch");
            view.Children.Add(MakeBadge(source, PatchBrush));
        }
        else
        {
            source = Tr("schedule.src_normal");
        }
        return (view, source, subject, false);
    }

    /// <summary>角标胶囊</summary>
    private static Border MakeBadge(string text, IBrush brush)
    {
        var rgb = brush is SolidColorBrush sc ? sc.Color : Colors.Gray;
        return new Border
        {
            Background = new SolidColorBrush(rgb, 0.20),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 1, 7, 1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 10.5,
                Foreground = brush,
                TextAlignment = TextAlignment.Center,
            },
        };
    }

    private void SelectAdjustCell(DateOnly date, int periodIdx)
    {
        // 源格取消 目标格完成
        if (_adjustSwap is { } from)
        {
            if (from.Date == date && from.Period == periodIdx)
            {
                CancelAdjustSwap();
            }
            else
            {
                DoAdjustSwap(from, date, periodIdx);
                _adjustSwap = null;
                EndSwapUi();
            }
            RefreshAdjustGrid();
            return;
        }
        var changed = _adjustSelDate != date || _adjustSelPeriod != periodIdx;
        _adjustSelDate = date;
        _adjustSelPeriod = periodIdx;
        if (changed)
        {
            // 换格才回填 防吞输入
            _adjustEditorKey = null;
        }
        PaintAdjustSelection();
        RefreshAdjustEditor();
    }

    private void CancelAdjustSwap()
    {
        _adjustSwap = null;
        EndSwapUi();
        Log.Info("[课表窗口] 调换已取消");
    }

    private void EndSwapUi()
    {
        _adjustSwapBtn.Content = Tr("schedule.adjust_swap");
        _adjustSwapBanner.IsVisible = false;
    }

    /// <summary>对调=互换单节覆盖</summary>
    private void DoAdjustSwap((DateOnly Date, int Period, string Subject) from, DateOnly toDate, int toPeriod)
    {
        var toContent = AdjustCellContent(toDate, toPeriod, DayKeyOf(toDate));
        var fromSubject = from.Subject;
        var toSubject = toContent.Subject;
        WritePatch(from.Date, from.Period, toSubject, "", PeriodField(_timetable.Periods[from.Period], "start"), Tr("schedule.adjust_swap_note"));
        WritePatch(toDate, toPeriod, fromSubject, "", PeriodField(_timetable.Periods[toPeriod], "start"), Tr("schedule.adjust_swap_note"));
        Log.Info($"[课表窗口] 调课对调: {from.Date:MM-dd}第{from.Period}节 <-> {toDate:MM-dd}第{toPeriod}节");
    }

    private static string DayKeyOf(DateOnly date) => TimetableResolver.DayOrder[(int)date.DayOfWeek];

    /// <summary>删单节覆盖</summary>
    private void RemovePatchAt(DateOnly date, int periodIdx)
    {
        var periodId = _timetable.IdAt(periodIdx);
        _master.Patches.RemoveAll(p =>
            DateOnly.TryParse(p["date"]?.GetValue<string>(), out var d) && d == date &&
            ScheduleRules.ReadPeriodId(p, _timetable) == periodId);
    }

    /// <summary>写单节覆盖 去重</summary>
    private void WritePatch(DateOnly date, int periodIdx, string subject, string room, string expectStart, string note = "")
    {
        RemovePatchAt(date, periodIdx);
        var periodId = _timetable.IdAt(periodIdx);
        var subjectId = _subject.ResolveId(subject);
        _master.Patches.Add(new JsonObject
        {
            ["date"] = date.ToString("yyyy-MM-dd"),
            ["period"] = periodIdx,
            ["periodId"] = periodId,
            ["subject"] = subject,
            ["subjectId"] = subjectId,
            ["room"] = room,
            ["expectStart"] = expectStart,
            ["note"] = note,
        });
        _master.Save();
        Log.Info($"[课表窗口] 单节覆盖: {date:yyyy-MM-dd} 第{periodIdx}节 -> {subject}");
    }

    /// <summary>写整日覆盖 同日去重</summary>
    private bool WriteOverride(DateOnly date, JsonObject entry)
    {
        var before = _master.Overrides.Count;
        _master.Overrides.RemoveAll(o =>
            DateOnly.TryParse(o["start"]?.GetValue<string>(), out var s) && s <= date &&
            DateOnly.TryParse(o["end"]?.GetValue<string>(), out var e) && e >= date);
        var replaced = _master.Overrides.Count != before;
        _master.Overrides.Add(entry);
        _master.Save();
        Log.Info($"[课表窗口] 整日覆盖: {date:yyyy-MM-dd} kind={entry["kind"]}{(replaced ? " (已替换原有覆盖)" : "")}");
        return replaced;
    }

    private void RefreshAdjustEditor()
    {
        var nb = NonBreakIndices();
        var hasSel = _adjustSelPeriod >= 0 && _adjustSelDate != default && nb.Contains(_adjustSelPeriod);
        var hasSwap = _adjustSwap is not null;
        if (!hasSel && !hasSwap)
        {
            ShowEditor(_adjustEmpty, _adjustEditHost, false);
            return;
        }
        ShowEditor(_adjustEmpty, _adjustEditHost, true);
        var date = hasSwap ? _adjustSwap!.Value.Date : _adjustSelDate;
        var period = hasSwap ? _adjustSwap!.Value.Period : _adjustSelPeriod;
        var key = (date, period);
        var content = AdjustCellContent(date, period, DayKeyOf(date));
        _adjustCellLabel.Text = $"{date:MM-dd} {Tr($"timetable.{DayKeyOf(date)}")} · {Tr("schedule.period_n", ("n", nb.IndexOf(period) + 1))}";
        // 仅覆盖来源显示
        if (hasSwap)
        {
            _adjustSourceLabel.Text = string.Format(Tr("schedule.adjust_swap_pending"), _adjustSwap!.Value.Date.ToString("MM-dd"), _adjustSwap.Value.Subject);
            _adjustSourceLabel.IsVisible = true;
        }
        else
        {
            _adjustSourceLabel.Text = content.Source;
            _adjustSourceLabel.IsVisible = content.Source != Tr("schedule.src_normal");
        }
        // 换目标才回填 防吞输入
        if (_adjustEditorKey != key)
        {
            _adjustSubjectBox.Text = content.Subject;
            _adjustRoomBox.Text = "";
            _adjustEditorKey = key;
            // 整日类型随既有覆盖
            var ovKind = ScheduleRules.ResolveOverride(_master, date)?.Kind;
            _adjustDayModeCombo.SelectedIndex = ovKind switch
            {
                "plan" => DayModePlan,
                "exam" => DayModeExam,
                "holiday" => DayModeHoliday,
                _ => DayModeNormal,
            };
            RebuildDayModeForm();
        }
        var wholeDay = content.WholeDay;
        // 先全启 再按态禁
        EnableAdjustEditor();
        _adjustSaveCellBtn.IsEnabled = !wholeDay && !hasSwap;
        _adjustSwapBtn.IsEnabled = !wholeDay;
        _adjustSetDefaultBtn.IsEnabled = !wholeDay && !hasSwap;
        _adjustSubjectBox.IsEnabled = !wholeDay && !hasSwap;
        _adjustRoomBox.IsEnabled = !wholeDay && !hasSwap;
        _adjustSubjectBox.PlaceholderText = wholeDay ? Tr("schedule.hint_day_locked") : Tr("schedule.sub_course");
        var summary = BuildAdjustSummary(date);
        _adjustSummary.Text = summary;
        _adjustSummary.IsVisible = summary.Length > 0;
    }

    private void EnableAdjustEditor()
    {
        _adjustSubjectBox.IsEnabled = true;
        _adjustRoomBox.IsEnabled = true;
        _adjustSaveCellBtn.IsEnabled = true;
        _adjustSwapBtn.IsEnabled = true;
        _adjustSetDefaultBtn.IsEnabled = true;
        _adjustDayModeCombo.IsEnabled = true;
        if (_adjustDayNameBox is { } nameBox)
        {
            nameBox.IsEnabled = true;
        }
        if (_adjustPlanCombo is { } planCombo)
        {
            planCombo.IsEnabled = true;
        }
    }

    /// <summary>当日摘要</summary>
    private string BuildAdjustSummary(DateOnly date)
    {
        var lines = new List<string>();
        var ov = ScheduleRules.ResolveOverride(_master, date);
        if (ov is not null)
        {
            var kindLabel = ov.Kind switch
            {
                "plan" => Tr("schedule.day_mode_plan"),
                "exam" => Tr("schedule.day_mode_exam"),
                _ => Tr("schedule.day_mode_holiday"),
            };
            lines.Add($"{Tr("schedule.adjust_day_title")} · {kindLabel} → {(ov.Kind == "plan" ? ov.CourseName : ov.Name)}");
        }
        else
        {
            // 仅轮换命中提示
            var hit = ScheduleRules.ResolvePlanName(_master, date, name => CourseDoc.LoadOrDefault(name));
            var parity = ScheduleRules.WeekParity(_master, date);
            if (hit is not null && parity is not null)
            {
                var mark = CourseFilledCount(CourseDoc.LoadOrDefault(hit)) == 0 ? $" ({Tr("schedule.rotation_empty_mark")})" : "";
                lines.Add($"{ParityText(parity)} → {hit}{mark}");
            }
            else if (hit is null && _master.Courses.Count > 0)
            {
                lines.Add(Tr("schedule.rotation_none_week"));
            }
        }
        var patches = ScheduleRules.ResolvePatches(_master, date, _timetable, _subject);
        foreach (var pp in patches)
        {
            var r = NonBreakIndices().IndexOf(pp.Index) + 1;
            lines.Add($"{Tr("schedule.src_patch")} · {Tr("timetable.period")} {r} → {pp.SubjectName}{(pp.NeedsCheck ? $" ({Tr("schedule.src_check")})" : "")}{(pp.Note.Length > 0 ? $" [{pp.Note}]" : "")}");
        }
        return string.Join("\n", lines);
    }

    /// <summary>课表非空格数 判空表</summary>
    private static int CourseFilledCount(CourseDoc course)
    {
        var n = 0;
        foreach (var kv in course.Courses)
        {
            foreach (var pair in kv.Value)
            {
                if (pair.Value is JsonValue jv && jv.TryGetValue<string>(out var s) && s.Length > 0)
                {
                    n++;
                }
            }
        }
        return n;
    }

    private void OnAdjustSaveCell()
    {
        if (_linkageMode || _adjustSelPeriod < 0 || _adjustSelDate == default)
        {
            return;
        }
        var subject = _adjustSubjectBox.Text?.Trim() ?? "";
        var room = _adjustRoomBox.Text?.Trim() ?? "";
        if (subject.Length == 0)
        {
            return;
        }
        WritePatch(_adjustSelDate, _adjustSelPeriod, subject, room, PeriodField(_timetable.Periods[_adjustSelPeriod], "start"));
        _adjustEditorKey = null;
        RefreshAdjustGrid();
    }

    private void OnAdjustSwapMode()
    {
        if (_linkageMode)
        {
            return;
        }
        // 切换式: 再点一次取消
        if (_adjustSwap is not null)
        {
            CancelAdjustSwap();
            PaintAdjustSelection();
            RefreshAdjustEditor();
            return;
        }
        if (_adjustSelPeriod < 0 || _adjustSelDate == default)
        {
            return;
        }
        var content = AdjustCellContent(_adjustSelDate, _adjustSelPeriod, DayKeyOf(_adjustSelDate));
        _adjustSwap = (_adjustSelDate, _adjustSelPeriod, content.Subject);
        _adjustSwapBtn.Content = Tr("schedule.adjust_swap_cancel");
        _adjustSwapBanner.IsVisible = true;
        PaintAdjustSelection();
        RefreshAdjustEditor();
    }

    /// <summary>设为默认写命中课表</summary>
    private void OnAdjustSetDefault()
    {
        if (_linkageMode || _adjustSelPeriod < 0 || _adjustSelDate == default)
        {
            return;
        }
        var ov = ScheduleRules.ResolveOverride(_master, _adjustSelDate);
        if (ov is not null && ov.Kind != "plan")
        {
            ShowAdjustMsg(Tr("schedule.msg_rejected"));
            return;
        }
        var target = (ov is not null ? ov.CourseName : null)
                     ?? ScheduleRules.ResolvePlanName(_master, _adjustSelDate, name => CourseDoc.LoadOrDefault(name))
                     ?? _master.Course;
        if (target.Length == 0)
        {
            return;
        }
        var periodId = _timetable.IdAt(_adjustSelPeriod);
        var patch = ScheduleRules.ResolvePatches(_master, _adjustSelDate, _timetable, _subject)
            .FirstOrDefault(pp => pp.PeriodId == periodId);
        if (patch is null || patch.NeedsCheck)
        {
            return;
        }
        var course = CourseDoc.LoadOrDefault(target);
        course.SetCell(periodId, DayKeyOf(_adjustSelDate), patch.SubjectId);
        course.Save();
        RemovePatchAt(_adjustSelDate, _adjustSelPeriod);
        _master.Save();
        Log.Info($"[课表窗口] 设为默认: {target} {_adjustSelDate:MM-dd}第{_adjustSelPeriod}节 = {patch.SubjectName}");
        _adjustEditorKey = null;
        RefreshAdjustGrid();
    }

    private void OnAdjustClearPatch()
    {
        if (_linkageMode || _adjustSelPeriod < 0 || _adjustSelDate == default)
        {
            return;
        }
        // 考试/假期 清整日覆盖
        var ov = ScheduleRules.ResolveOverride(_master, _adjustSelDate);
        if (ov is not null && ov.Kind != "plan")
        {
            _master.Overrides.RemoveAll(o => ReferenceEquals(o, ov.Entry));
            _master.Save();
            Log.Info($"[课表窗口] 已清除整日覆盖: {_adjustSelDate:yyyy-MM-dd}");
            _adjustEditorKey = null;
            RefreshAdjustGrid();
            return;
        }
        var before = _master.Patches.Count;
        RemovePatchAt(_adjustSelDate, _adjustSelPeriod);
        if (_master.Patches.Count != before)
        {
            _master.Save();
        }
        _adjustEditorKey = null;
        RefreshAdjustGrid();
    }

    /// <summary>整日类型动态表单</summary>
    private void RebuildDayModeForm()
    {
        if (_dayModeHost is null)
        {
            return;
        }
        _dayModeHost.Children.Clear();
        _adjustPlanCombo = null;
        _adjustDayNameBox = null;
        var mode = _adjustDayModeCombo.SelectedIndex;
        // 常规不展开表单
        if (_dayOps is not null)
        {
            _dayOps.IsVisible = mode != DayModeNormal;
        }
        var ov = _adjustSelDate == default ? null : ScheduleRules.ResolveOverride(_master, _adjustSelDate);
        switch (mode)
        {
            case DayModePlan:
                var subs = ScheduleStore.ListSubs("course");
                var combo = new ComboBox { MinWidth = 0, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var s in subs)
                {
                    combo.Items.Add(s);
                }
                if (combo.Items.Count > 0)
                {
                    combo.SelectedIndex = 0;
                }
                // 已有调课覆盖时预选
                if (ov is { Kind: "plan" })
                {
                    var idx = subs.IndexOf(ov.CourseName);
                    if (idx >= 0)
                    {
                        combo.SelectedIndex = idx;
                    }
                }
                _adjustPlanCombo = combo;
                _dayModeHost.Children.Add(combo);
                break;
            case DayModeExam:
            case DayModeHoliday:
                var box = new TextBox
                {
                    PlaceholderText = mode == 2 ? Tr("schedule.day_name_exam") : Tr("schedule.day_name_holiday"),
                    FontSize = 12,
                    Height = 32,
                    Text = ov is not null && ov.Kind == (mode == 2 ? "exam" : "holiday") ? ov.Name : "",
                };
                _adjustDayNameBox = box;
                _dayModeHost.Children.Add(box);
                break;
        }
    }

    /// <summary>应用整日类型</summary>
    private void OnApplyDayMode()
    {
        if (_linkageMode || _adjustSelDate == default)
        {
            return;
        }
        switch (_adjustDayModeCombo.SelectedIndex)
        {
            case DayModePlan:
                if (_adjustPlanCombo?.SelectedItem is not string course || course.Length == 0)
                {
                    ShowAdjustMsg(Tr("schedule.msg_need_name"));
                    return;
                }
                ApplyDayOverride("plan", course);
                break;
            case DayModeExam:
                var exam = _adjustDayNameBox?.Text?.Trim();
                if (string.IsNullOrEmpty(exam))
                {
                    ShowAdjustMsg(Tr("schedule.msg_need_name"));
                    return;
                }
                ApplyDayOverride("exam", exam);
                break;
            case DayModeHoliday:
                var holiday = _adjustDayNameBox?.Text?.Trim();
                ApplyDayOverride("holiday", string.IsNullOrEmpty(holiday) ? Tr("schedule.src_holiday") : holiday);
                break;
            default:
                OnAdjustClearDay();
                return;
        }
        _adjustEditorKey = null;
        RebuildDayModeForm();
        RefreshAdjustGrid();
    }

    /// <summary>写单日覆盖</summary>
    private void ApplyDayOverride(string kind, string name)
    {
        var entry = new JsonObject
        {
            ["start"] = _adjustSelDate.ToString("yyyy-MM-dd"),
            ["end"] = _adjustSelDate.ToString("yyyy-MM-dd"),
            ["kind"] = kind,
        };
        if (kind == "plan")
        {
            entry["course"] = name;
        }
        else
        {
            entry["name"] = name;
        }
        var replaced = WriteOverride(_adjustSelDate, entry);
        if (replaced)
        {
            ShowAdjustMsg(Tr("schedule.msg_override_replaced"));
        }
    }

    private void OnAdjustClearDay()
    {
        if (_linkageMode || _adjustSelDate == default)
        {
            return;
        }
        var before = _master.Overrides.Count;
        _master.Overrides.RemoveAll(o =>
            DateOnly.TryParse(o["start"]?.GetValue<string>(), out var s) && s <= _adjustSelDate &&
            DateOnly.TryParse(o["end"]?.GetValue<string>(), out var e) && e >= _adjustSelDate);
        if (_master.Overrides.Count != before)
        {
            _master.Save();
        }
        _adjustEditorKey = null;
        RefreshAdjustGrid();
    }

    /// <summary>提示条 3s 自动收</summary>
    private void ShowAdjustMsg(string text)
    {
        _adjustMsg.Text = text;
        _adjustMsg.IsVisible = true;
        PulseTimer(ref _adjustMsgTimer, TimeSpan.FromSeconds(3), OnAdjustMsgTick);
    }

    private void OnAdjustMsgTick(object? sender, EventArgs e)
    {
        _adjustMsg.IsVisible = false;
        _adjustMsgTimer?.Stop();
    }

    // 值周表页

    private Control BuildDutyPage()
    {
        // 左: 值周表格
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("110,110,*,*,*") };
        header.Children.Add(MakeCell(CellText(Tr("schedule.col_parity"), true), 0, 0, header: true));
        header.Children.Add(MakeCell(CellText(Tr("schedule.col_weekday"), true), 0, 1, header: true));
        header.Children.Add(MakeCell(CellText(Tr("schedule.col_group"), true), 0, 2, header: true));
        header.Children.Add(MakeCell(CellText(Tr("schedule.col_name"), true), 0, 3, header: true));
        header.Children.Add(MakeCell(CellText(Tr("schedule.col_role"), true), 0, 4, header: true));
        _dutyRowsHost = new StackPanel();
        _dutyTableEmpty = MakeEmptyState(Tr("schedule.duty_empty"), FASymbol.Add);
        var table = MakeTableStack(MakeScrollableTable(header, _dutyRowsHost), _dutyTableEmpty);

        var commandBar = MakeToolRow(
            [
                (FAIcons.IconCenter(FASymbol.Add, 13), Tr("schedule.add_row"), OnDutyAddRow),
                (FAIcons.IconCenter(FASymbol.Delete, 13), Tr("schedule.delete_row"), OnDutyDeleteRow),
            ],
            MakeSubProfileButton("duty"));
        _dutyCommandBar = commandBar;

        _dutyCaption = MakeCaption();
        var left = MakeTableArea(table);

        // 右: 选中行编辑
        var (editorCard, editorEmpty, editorHost, _) = MakeEditorCard();
        _dutyEditorCard = editorCard;
        _dutyEmpty = editorEmpty;
        _dutyEditHost = editorHost;
        _dutyParityCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var p in Parities)
        {
            _dutyParityCombo.Items.Add(p);
        }
        _dutyParityCombo.SelectionChanged += (_, _) => OnDutyEditorChanged("parity");
        _dutyWeekdayCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var d in TimetableScheduleProvider.DisplayDayOrder)
        {
            _dutyWeekdayCombo.Items.Add(Tr($"timetable.{d}"));
        }
        _dutyWeekdayCombo.SelectionChanged += (_, _) => OnDutyEditorChanged("weekday");
        _dutyGroupEdit = new TextBox();
        _dutyGroupEdit.TextChanged += (_, _) => OnDutyEditorChanged("group");
        _dutyNameEdit = new TextBox();
        _dutyNameEdit.TextChanged += (_, _) => OnDutyEditorChanged("name");
        _dutyRoleEdit = new TextBox();
        _dutyRoleEdit.TextChanged += (_, _) => OnDutyEditorChanged("role");
        editorHost.Children.Add(MakeField(Tr("schedule.col_parity"), _dutyParityCombo));
        editorHost.Children.Add(MakeField(Tr("schedule.col_weekday"), _dutyWeekdayCombo));
        editorHost.Children.Add(MakeField(Tr("schedule.col_group"), _dutyGroupEdit));
        editorHost.Children.Add(MakeField(Tr("schedule.col_name"), _dutyNameEdit));
        editorHost.Children.Add(MakeField(Tr("schedule.col_role"), _dutyRoleEdit));
        ShowEditor(editorEmpty, editorHost, false);

        var root = MakePage(Tr("schedule.tab_duty"), _dutyCaption, commandBar, Tr("schedule.duty_editor_title"), left, editorCard);
        RefreshDutyTable();
        return root;
    }

    private void RefreshDutyTable()
    {
        var readOnly = _linkageMode;
        _blockSync = true;
        _dutyRowsHost.Children.Clear();
        _dutyCells.Clear();
        _dutyParityCombos.Clear();
        _dutyWeekdayCombos.Clear();
        _dutyGroupEditors.Clear();
        _dutyNameEditors.Clear();
        _dutyRoleEditors.Clear();
        _dutyTableEmpty.IsVisible = _duty.Rows.Count == 0;
        for (var i = 0; i < _duty.Rows.Count; i++)
        {
            var r = _duty.Rows[i];
            var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("110,110,*,*,*"), MinHeight = 34 };
            var row = i;

            var parityCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                FontSize = 12,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                IsEnabled = !readOnly,
            };
            foreach (var p in Parities)
            {
                parityCombo.Items.Add(p);
            }
            var parity = r["parity"]?.GetValue<string>() ?? "单周";
            parityCombo.SelectedIndex = Math.Max(0, Array.IndexOf(Parities, parity));
            parityCombo.SelectionChanged += (_, _) =>
            {
                if (_blockSync || row >= _duty.Rows.Count)
                {
                    return;
                }
                _duty.Rows[row]["parity"] = Parities[Math.Max(0, parityCombo.SelectedIndex)];
                _duty.Save();
            };
            var parityCell = MakeCell(parityCombo, row, 0, onClick: () => SelectDutyCell(row, 0));
            rowGrid.Children.Add(parityCell);
            _dutyCells.Add(parityCell);
            _dutyParityCombos.Add(parityCombo);

            var weekdayCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                FontSize = 12,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                IsEnabled = !readOnly,
            };
            foreach (var d in TimetableScheduleProvider.DisplayDayOrder)
            {
                weekdayCombo.Items.Add(Tr($"timetable.{d}"));
            }
            var weekday = r["weekday"]?.GetValue<string>() ?? "monday";
            weekdayCombo.SelectedIndex = Math.Max(0, Array.IndexOf(TimetableScheduleProvider.DisplayDayOrder, weekday));
            weekdayCombo.SelectionChanged += (_, _) =>
            {
                if (_blockSync || row >= _duty.Rows.Count)
                {
                    return;
                }
                _duty.Rows[row]["weekday"] = TimetableScheduleProvider.DisplayDayOrder[Math.Max(0, weekdayCombo.SelectedIndex)];
                _duty.Save();
            };
            var weekdayCell = MakeCell(weekdayCombo, row, 1, onClick: () => SelectDutyCell(row, 1));
            rowGrid.Children.Add(weekdayCell);
            _dutyCells.Add(weekdayCell);
            _dutyWeekdayCombos.Add(weekdayCombo);

            var groupEdit = CellEdit(r["group"]?.GetValue<string>() ?? "");
            groupEdit.IsReadOnly = readOnly;
            groupEdit.TextChanged += (_, _) =>
            {
                if (!_blockSync && row < _duty.Rows.Count)
                {
                    _duty.Rows[row]["group"] = groupEdit.Text ?? "";
                    QueueDutySave();
                }
            };
            var groupCell = MakeCell(groupEdit, row, 2, onClick: () => SelectDutyCell(row, 2));
            rowGrid.Children.Add(groupCell);
            _dutyCells.Add(groupCell);
            _dutyGroupEditors.Add(groupEdit);

            var nameEdit = CellEdit(r["name"]?.GetValue<string>() ?? "");
            nameEdit.IsReadOnly = readOnly;
            nameEdit.TextChanged += (_, _) =>
            {
                if (!_blockSync && row < _duty.Rows.Count)
                {
                    _duty.Rows[row]["name"] = nameEdit.Text ?? "";
                    QueueDutySave();
                }
            };
            var nameCell = MakeCell(nameEdit, row, 3, onClick: () => SelectDutyCell(row, 3));
            rowGrid.Children.Add(nameCell);
            _dutyCells.Add(nameCell);
            _dutyNameEditors.Add(nameEdit);

            var roleEdit = CellEdit(r["role"]?.GetValue<string>() ?? "");
            roleEdit.IsReadOnly = readOnly;
            roleEdit.TextChanged += (_, _) =>
            {
                if (!_blockSync && row < _duty.Rows.Count)
                {
                    _duty.Rows[row]["role"] = roleEdit.Text ?? "";
                    QueueDutySave();
                }
            };
            var roleCell = MakeCell(roleEdit, row, 4, onClick: () => SelectDutyCell(row, 4));
            rowGrid.Children.Add(roleCell);
            _dutyCells.Add(roleCell);
            _dutyRoleEditors.Add(roleEdit);

            var rowIdx = i;
            _dutyRowsHost.Children.Add(MakeRowHost(rowGrid,
                () => SelectDutyCell(rowIdx, _dutySelCol < 0 ? 0 : Math.Min(_dutySelCol, 4))));
        }
        _blockSync = false;
        if (_dutySelRow >= _duty.Rows.Count)
        {
            _dutySelRow = -1;
            _dutySelCol = -1;
        }
        PaintCells(_dutyCells, _dutySelRow, _dutySelCol);
        SyncDutyEditor();
    }

    private void SelectDutyCell(int row, int col)
    {
        _dutySelRow = row;
        _dutySelCol = col;
        PaintCells(_dutyCells, row, col);
        SyncDutyEditor();
    }

    /// <summary>表单回填选中行</summary>
    private void SyncDutyEditor()
    {
        var hasSel = _dutySelRow >= 0 && _dutySelRow < _duty.Rows.Count;
        ShowEditor(_dutyEmpty, _dutyEditHost, hasSel);
        if (!hasSel)
        {
            return;
        }
        var r = _duty.Rows[_dutySelRow];
        _blockSync = true;
        var parityIdx = Array.IndexOf(Parities, r["parity"]?.GetValue<string>() ?? "单周");
        _dutyParityCombo.SelectedIndex = Math.Max(0, parityIdx);
        var weekdayIdx = Array.IndexOf(TimetableScheduleProvider.DisplayDayOrder, r["weekday"]?.GetValue<string>() ?? "monday");
        _dutyWeekdayCombo.SelectedIndex = Math.Max(0, weekdayIdx);
        _dutyGroupEdit.Text = r["group"]?.GetValue<string>() ?? "";
        _dutyNameEdit.Text = r["name"]?.GetValue<string>() ?? "";
        _dutyRoleEdit.Text = r["role"]?.GetValue<string>() ?? "";
        _blockSync = false;
    }

    /// <summary>表单写回选中行</summary>
    private void OnDutyEditorChanged(string field)
    {
        if (_blockSync || _dutySelRow < 0 || _dutySelRow >= _duty.Rows.Count)
        {
            return;
        }
        var r = _duty.Rows[_dutySelRow];
        var row = _dutySelRow;
        switch (field)
        {
            case "parity":
                r["parity"] = Parities[Math.Max(0, _dutyParityCombo.SelectedIndex)];
                if (row < _dutyParityCombos.Count && _dutyParityCombos[row].SelectedIndex != _dutyParityCombo.SelectedIndex)
                {
                    _blockSync = true;
                    _dutyParityCombos[row].SelectedIndex = _dutyParityCombo.SelectedIndex;
                    _blockSync = false;
                }
                break;
            case "weekday":
                r["weekday"] = TimetableScheduleProvider.DisplayDayOrder[Math.Max(0, _dutyWeekdayCombo.SelectedIndex)];
                if (row < _dutyWeekdayCombos.Count && _dutyWeekdayCombos[row].SelectedIndex != _dutyWeekdayCombo.SelectedIndex)
                {
                    _blockSync = true;
                    _dutyWeekdayCombos[row].SelectedIndex = _dutyWeekdayCombo.SelectedIndex;
                    _blockSync = false;
                }
                break;
            case "group":
                r["group"] = _dutyGroupEdit.Text ?? "";
                SyncEditorField(row, _dutyGroupEditors, _dutyGroupEdit.Text);
                break;
            case "name":
                r["name"] = _dutyNameEdit.Text ?? "";
                SyncEditorField(row, _dutyNameEditors, _dutyNameEdit.Text);
                break;
            case "role":
                r["role"] = _dutyRoleEdit.Text ?? "";
                SyncEditorField(row, _dutyRoleEditors, _dutyRoleEdit.Text);
                break;
        }
        QueueDutySave();
    }

    private void SyncEditorField(int row, List<TextBox> editors, string? text)
    {
        if (row >= editors.Count)
        {
            return;
        }
        var editor = editors[row];
        if (editor.Text != text)
        {
            _blockSync = true;
            editor.Text = text;
            _blockSync = false;
        }
    }

    private void OnDutyAddRow()
    {
        _duty.AddRow();
        _duty.Save();
        RefreshDutyTable();
        SelectDutyCell(_duty.Rows.Count - 1, 1);
    }

    private void OnDutyDeleteRow()
    {
        if (_dutySelRow < 0 || _dutySelRow >= _duty.Rows.Count)
        {
            return;
        }
        _duty.Rows.RemoveAt(_dutySelRow);
        _duty.Save();
        _dutySelRow = Math.Min(_dutySelRow, _duty.Rows.Count - 1);
        RefreshDutyTable();
    }

    // 花名册页

    private Control BuildRosterPage()
    {
        // 左: 花名册表格
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("90,*") };
        header.Children.Add(MakeCell(CellText(Tr("schedule.col_no"), true), 0, 0, header: true));
        header.Children.Add(MakeCell(CellText(Tr("schedule.col_name"), true), 0, 1, header: true));
        _rosterRowsHost = new StackPanel();
        _rosterTableEmpty = MakeEmptyState(Tr("schedule.roster_empty"), FASymbol.Add);
        var table = MakeTableStack(MakeScrollableTable(header, _rosterRowsHost), _rosterTableEmpty);

        // 点名增删常驻 低频收菜单
        var commandBar = MakeToolRow(
            [
                (FAIcons.IconCenter(FASymbol.Shuffle, 13), Tr("schedule.roster_draw"), OnRosterDraw),
                (FAIcons.IconCenter(FASymbol.Add, 13), Tr("schedule.add_row"), OnRosterAddRow),
                (FAIcons.IconCenter(FASymbol.Delete, 13), Tr("schedule.delete_row"), OnRosterDeleteRow),
            ],
            MakeSubProfileButton("roster"),
            MakeMenu(
                (FAIcons.IconCenter(FASymbol.Import, 13), Tr("schedule.roster_import"), OnRosterImport),
                (FAIcons.IconCenter(FASymbol.ImportAll, 13), Tr("schedule.roster_export"), OnRosterExport)));
        _rosterCommandBar = commandBar;
        _rosterCaption = MakeCaption();
        var left = MakeTableArea(table);

        // 右: 选中行编辑
        var (editorCard, editorEmpty, editorHost, _) = MakeEditorCard();
        _rosterEditorCard = editorCard;
        _rosterEmpty = editorEmpty;
        _rosterEditHost = editorHost;
        _rosterNoEdit = new TextBox();
        _rosterNoEdit.TextChanged += (_, _) => OnRosterEditorChanged("no");
        _rosterNameEdit = new TextBox();
        _rosterNameEdit.TextChanged += (_, _) => OnRosterEditorChanged("name");
        editorHost.Children.Add(MakeField(Tr("schedule.col_no"), _rosterNoEdit));
        editorHost.Children.Add(MakeField(Tr("schedule.col_name"), _rosterNameEdit));
        ShowEditor(editorEmpty, editorHost, false);

        // 点名卡 结果 + 检索
        _rosterResult = new TextBlock
        {
            Text = "—",
            FontSize = 18,
            FontWeight = FontWeight.Medium,
            TextWrapping = TextWrapping.Wrap,
        };
        _rosterCount = new TextBlock { FontSize = 12, Opacity = 0.6 };
        _rosterSearch = new TextBox
        {
            PlaceholderText = Tr("schedule.roster_search"),
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _rosterSearch.TextChanged += (_, _) => RefreshRosterTable();
        var drawInner = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(16, 14, 16, 14),
            Children =
            {
                new TextBlock { Text = Tr("schedule.roster_editor_title"), FontSize = 12, Opacity = 0.65 },
                _rosterResult,
                new Separator { Margin = new Thickness(0, 4, 0, 4) },
                _rosterSearch,
                _rosterCount,
            },
        };
        var rightColumn = new Grid { RowDefinitions = new RowDefinitions("*,8,Auto") };
        Grid.SetRow(editorCard, 0);
        rightColumn.Children.Add(editorCard);
        var drawCard = MakeCardFrame(drawInner);
        Grid.SetRow(drawCard, 2);
        rightColumn.Children.Add(drawCard);

        var root = MakePage(Tr("schedule.tab_roster"), _rosterCaption, commandBar, Tr("schedule.roster_edit_title"), left, rightColumn);
        RefreshRosterTable();
        return root;
    }

    private static bool RosterMatch(string no, string name, string filter) =>
        filter.Length == 0 ||
        no.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        name.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private void RefreshRosterTable()
    {
        var readOnly = _linkageMode;
        var filter = _rosterSearch.Text?.Trim() ?? "";
        _blockSync = true;
        _rosterRowsHost.Children.Clear();
        _rosterCells.Clear();
        _rosterTableEmpty.IsVisible = _roster.Rows.Count == 0;
        for (var i = 0; i < _roster.Rows.Count; i++)
        {
            var (no, name) = _roster.Entry(i);
            if (!RosterMatch(no, name, filter))
            {
                continue;
            }
            var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("90,*"), MinHeight = 34 };
            var row = i;

            var noEdit = CellEdit(no);
            noEdit.IsReadOnly = readOnly;
            noEdit.TextChanged += (_, _) =>
            {
                if (!_blockSync && row < _roster.Rows.Count)
                {
                    _roster.Rows[row]["no"] = noEdit.Text ?? "";
                    QueueRosterSave();
                }
            };
            var noCell = MakeCell(noEdit, row, 0, onClick: () => SelectRosterCell(row, 0));
            rowGrid.Children.Add(noCell);
            _rosterCells.Add(noCell);

            var nameEdit = CellEdit(name);
            nameEdit.IsReadOnly = readOnly;
            nameEdit.TextChanged += (_, _) =>
            {
                if (!_blockSync && row < _roster.Rows.Count)
                {
                    _roster.Rows[row]["name"] = nameEdit.Text ?? "";
                    QueueRosterSave();
                }
            };
            var nameCell = MakeCell(nameEdit, row, 1, onClick: () => SelectRosterCell(row, 1));
            rowGrid.Children.Add(nameCell);
            _rosterCells.Add(nameCell);

            var rowIdx = i;
            _rosterRowsHost.Children.Add(MakeRowHost(rowGrid,
                () => SelectRosterCell(rowIdx, _rosterSelCol < 0 ? 0 : Math.Min(_rosterSelCol, 1))));
        }
        _blockSync = false;
        if (_rosterSelRow >= _roster.Rows.Count)
        {
            _rosterSelRow = -1;
            _rosterSelCol = -1;
        }
        PaintCells(_rosterCells, _rosterSelRow, _rosterSelCol);
        SyncRosterEditor();
        _rosterCount.Text = Tr("schedule.roster_count", ("n", _roster.Rows.Count));
    }

    private void SelectRosterCell(int row, int col)
    {
        _rosterSelRow = row;
        _rosterSelCol = col;
        PaintCells(_rosterCells, row, col);
        SyncRosterEditor();
    }

    /// <summary>表单回填选中行</summary>
    private void SyncRosterEditor()
    {
        var hasSel = _rosterSelRow >= 0 && _rosterSelRow < _roster.Rows.Count;
        ShowEditor(_rosterEmpty, _rosterEditHost, hasSel);
        if (!hasSel)
        {
            return;
        }
        var r = _roster.Rows[_rosterSelRow];
        _blockSync = true;
        _rosterNoEdit.Text = r["no"]?.GetValue<string>() ?? "";
        _rosterNameEdit.Text = r["name"]?.GetValue<string>() ?? "";
        _blockSync = false;
    }

    /// <summary>表单写回选中行</summary>
    private void OnRosterEditorChanged(string field)
    {
        if (_blockSync || _rosterSelRow < 0 || _rosterSelRow >= _roster.Rows.Count)
        {
            return;
        }
        var r = _roster.Rows[_rosterSelRow];
        var text = field == "no" ? _rosterNoEdit.Text : _rosterNameEdit.Text;
        r[field] = text ?? "";
        SyncRosterCell(_rosterSelRow, field == "no" ? 0 : 1, text);
        QueueRosterSave();
    }

    /// <summary>格文本回写 Tag 定位</summary>
    private void SyncRosterCell(int row, int col, string? text)
    {
        foreach (var b in _rosterCells)
        {
            if (((int, int))b.Tag! == (row, col) && b.Child is TextBox edit && edit.Text != text)
            {
                _blockSync = true;
                edit.Text = text;
                _blockSync = false;
                return;
            }
        }
    }

    private void OnRosterAddRow()
    {
        _roster.AddRow();
        _roster.Save();
        RefreshRosterTable();
        SelectRosterCell(_roster.Rows.Count - 1, 1);
    }

    private void OnRosterDeleteRow()
    {
        if (_rosterSelRow < 0 || _rosterSelRow >= _roster.Rows.Count)
        {
            return;
        }
        _roster.Rows.RemoveAt(_rosterSelRow);
        _roster.Save();
        _rosterSelRow = Math.Min(_rosterSelRow, _roster.Rows.Count - 1);
        RefreshRosterTable();
    }

    /// <summary>随机点名 减速扫动</summary>
    private void OnRosterDraw()
    {
        if (_drawing)
        {
            return;
        }
        var filter = _rosterSearch.Text?.Trim() ?? "";
        var candidates = new List<int>();
        for (var i = 0; i < _roster.Rows.Count; i++)
        {
            var (no, name) = _roster.Entry(i);
            if (name.Length > 0 && RosterMatch(no, name, filter))
            {
                candidates.Add(i);
            }
        }
        if (candidates.Count == 0)
        {
            _rosterResult.Text = Tr("schedule.roster_none");
            return;
        }
        var winner = candidates[Random.Shared.Next(candidates.Count)];
        _drawing = true;
        _rosterSelRow = -1;
        _rosterSelCol = -1;
        PaintCells(_rosterCells, -1, -1);

        _drawTimer?.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        _drawTimer = timer;
        var ticks = 0;
        var prev = -1;
        timer.Tick += (_, _) =>
        {
            ticks++;
            // 步进减速 扫动渐停
            timer.Interval = TimeSpan.FromMilliseconds(45 + ticks * 16);
            int pick;
            do
            {
                pick = candidates[Random.Shared.Next(candidates.Count)];
            } while (candidates.Count > 1 && pick == prev);
            prev = pick;
            _rosterFlashRow = pick;
            PaintCells(_rosterCells, _rosterFlashRow, -1);
            if (ticks >= 18)
            {
                timer.Stop();
                _drawing = false;
                _rosterFlashRow = -1;
                SelectRosterCell(winner, 0);
                if (_rosterCells.FirstOrDefault(b => b.Tag is (int r, int) && r == winner) is { } winnerCell)
                {
                    winnerCell.BringIntoView();
                }
                var (wno, wname) = _roster.Entry(winner);
                _rosterResult.Text = Tr("schedule.roster_result", ("no", wno.Length > 0 ? $"{wno} " : ""), ("name", wname));
                Log.Info($"[课表窗口] 随机点名: {wno} {wname}");
            }
        };
        timer.Start();
    }

    private async void OnRosterImport()
    {
        if (OwnerWindow is null)
        {
            return;
        }
        var files = await OwnerWindow.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr("schedule.roster_import"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Excel/CSV") { Patterns = ["*.xlsx", "*.csv"] }],
        });
        if (files.Count == 0)
        {
            return;
        }
        RosterImportResult result;
        try
        {
            result = RosterExcel.Import(files[0].Path.LocalPath);
        }
        catch (Exception e)
        {
            Log.Error($"[课表窗口] 花名册导入失败: {e.Message}");
            _rosterResult.Text = Tr("schedule.roster_import_failed", ("msg", e.Message));
            return;
        }
        if (result.Rows.Count == 0)
        {
            _rosterResult.Text = Tr("schedule.roster_import_empty");
            return;
        }
        var dialog = new FAContentDialog
        {
            Title = Tr("schedule.roster_import_title"),
            Content = Tr("schedule.roster_import_ask", ("n", result.Rows.Count.ToString()), ("m", result.Skipped.ToString())),
            PrimaryButtonText = Tr("schedule.roster_replace"),
            SecondaryButtonText = Tr("schedule.roster_append"),
            CloseButtonText = Tr("common.cancel"),
            DefaultButton = FAContentDialogButton.Primary,
        };
        var choice = await dialog.ShowAsync(OwnerWindow);
        if (choice == FAContentDialogResult.None)
        {
            return;
        }
        if (choice == FAContentDialogResult.Primary)
        {
            _roster.Rows.Clear();
        }
        foreach (var r in result.Rows)
        {
            _roster.Rows.Add(r);
        }
        _roster.Save();
        _rosterSelRow = -1;
        _rosterSelCol = -1;
        RefreshRosterTable();
        Log.Info($"[课表窗口] 花名册导入: {files[0].Path.LocalPath} +{result.Rows.Count} 跳过{result.Skipped}");
    }

    private async void OnRosterExport()
    {
        if (OwnerWindow is null)
        {
            return;
        }
        try
        {
            var file = await OwnerWindow.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr("schedule.roster_export"),
                SuggestedFileName = $"{_roster.Name}.xlsx",
                FileTypeChoices =
                [
                    new FilePickerFileType("XLSX") { Patterns = ["*.xlsx"] },
                    new FilePickerFileType("CSV") { Patterns = ["*.csv"] },
                ],
            });
            if (file is null)
            {
                return;
            }
            var path = file.Path.LocalPath;
            if (path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            {
                RosterExcel.ExportCsv(path, _roster.Rows);
            }
            else
            {
                RosterExcel.ExportXlsx(path, _roster.Rows);
            }
            Log.Info($"[课表窗口] 花名册导出: {_roster.Name} -> {path}");
        }
        catch (Exception e)
        {
            Log.Error($"[课表窗口] 花名册导出失败: {e.Message}");
        }
    }

    // 学科页

    private Control BuildSubjectPage()
    {
        // 左: 学科表格
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,70,220,110") };
        header.Children.Add(MakeCell(CellText(Tr("schedule.col_subject"), true), 0, 0, header: true));
        header.Children.Add(MakeCell(CellText(Tr("schedule.col_short"), true), 0, 1, header: true));
        header.Children.Add(MakeCell(CellText(Tr("schedule.col_teacher"), true), 0, 2, header: true));
        header.Children.Add(MakeCell(CellText(Tr("schedule.col_outdoor"), true), 0, 3, header: true));
        _subjectRowsHost = new StackPanel();
        _subjectTableEmpty = MakeEmptyState(Tr("schedule.subject_empty"), FASymbol.Add);
        var table = MakeTableStack(MakeScrollableTable(header, _subjectRowsHost), _subjectTableEmpty);

        var commandBar = MakeToolRow(
            [
                (FAIcons.IconCenter(FASymbol.Add, 13), Tr("schedule.add_row"), OnSubjectAddRow),
                (FAIcons.IconCenter(FASymbol.Delete, 13), Tr("schedule.delete_row"), OnSubjectDeleteRow),
            ],
            MakeSubProfileButton("subject"));
        _subjectCommandBar = commandBar;

        _subjectCaption = MakeCaption();
        var left = MakeTableArea(table);

        // 右: 选中科目编辑
        var (editorCard, editorEmpty, editorHost, _) = MakeEditorCard();
        _subjectEditorCard = editorCard;
        _subjectEmpty = editorEmpty;
        _subjectEditHost = editorHost;
        _subjectNameEdit = new TextBox();
        _subjectNameEdit.TextChanged += (_, _) => OnSubjectEditorChanged("name");
        _subjectShortEdit = new TextBox();
        _subjectShortEdit.TextChanged += (_, _) => OnSubjectEditorChanged("short");
        _subjectTeacherEdit = new TextBox();
        _subjectTeacherEdit.TextChanged += (_, _) => OnSubjectEditorChanged("teacher");
        _subjectOutdoorCheck = new CheckBox { Content = Tr("schedule.col_outdoor") };
        _subjectOutdoorCheck.IsCheckedChanged += (_, _) => OnSubjectEditorChanged("outdoor");
        _subjectColorCombo = new ComboBox { MinWidth = 140, FontSize = 12 };
        foreach (var (label, _) in SubjectColors)
        {
            _subjectColorCombo.Items.Add(label);
        }
        _subjectColorCombo.SelectionChanged += (_, _) =>
        {
            if (_blockSync || _subjectSelRow < 0 || _subjectSelRow >= _subject.Rows.Count)
            {
                return;
            }
            var pick = _subjectColorCombo.SelectedIndex;
            var r = _subject.Rows[_subjectSelRow];
            if (pick > 0 && pick < SubjectColors.Count)
            {
                r["color"] = SubjectColors[pick].Hex;
            }
            else
            {
                r.Remove("color");
            }
            _subject.Save();
        };
        var nameShortRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        nameShortRow.Children.Add(MakeField(Tr("schedule.col_subject"), _subjectNameEdit));
        var shortField = MakeField(Tr("schedule.col_short"), _subjectShortEdit);
        Grid.SetColumn(shortField, 1);
        nameShortRow.Children.Add(shortField);
        editorHost.Children.Add(nameShortRow);
        editorHost.Children.Add(MakeField(Tr("schedule.col_teacher"), _subjectTeacherEdit));
        editorHost.Children.Add(_subjectOutdoorCheck);
        editorHost.Children.Add(MakeField(Tr("schedule.col_color"), _subjectColorCombo));
        ShowEditor(editorEmpty, editorHost, false);

        var root = MakePage(Tr("schedule.tab_subject"), _subjectCaption, commandBar, Tr("schedule.subject_editor_title"), left, editorCard);
        RefreshSubjectTable();
        return root;
    }

    private void RefreshSubjectTable()
    {
        var readOnly = _linkageMode;
        _blockSync = true;
        _subjectRowsHost.Children.Clear();
        _subjectCells.Clear();
        _subjectNameEditors.Clear();
        _subjectShortEditors.Clear();
        _subjectTeacherEditors.Clear();
        _subjectOutdoorChecks.Clear();
        _subjectTableEmpty.IsVisible = _subject.Rows.Count == 0;
        for (var i = 0; i < _subject.Rows.Count; i++)
        {
            var r = _subject.Rows[i];
            var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,70,220,110"), MinHeight = 34 };
            var row = i;

            var nameEdit = CellEdit(r["name"]?.GetValue<string>() ?? "");
            nameEdit.IsReadOnly = readOnly;
            nameEdit.TextChanged += (_, _) =>
            {
                if (!_blockSync && row < _subject.Rows.Count)
                {
                    _subject.Rows[row]["name"] = nameEdit.Text ?? "";
                    QueueSubjectSave();
                    RebuildSubjectList();
                }
            };
            var nameCell = MakeCell(nameEdit, row, 0, onClick: () => SelectSubjectCell(row, 0));
            rowGrid.Children.Add(nameCell);
            _subjectCells.Add(nameCell);
            _subjectNameEditors.Add(nameEdit);

            var shortEdit = CellEdit(r["short"]?.GetValue<string>() ?? "");
            shortEdit.IsReadOnly = readOnly;
            shortEdit.TextChanged += (_, _) =>
            {
                if (!_blockSync && row < _subject.Rows.Count)
                {
                    _subject.Rows[row]["short"] = shortEdit.Text ?? "";
                    QueueSubjectSave();
                }
            };
            var shortCell = MakeCell(shortEdit, row, 1, onClick: () => SelectSubjectCell(row, 1));
            rowGrid.Children.Add(shortCell);
            _subjectCells.Add(shortCell);
            _subjectShortEditors.Add(shortEdit);

            var teacherEdit = CellEdit(r["teacher"]?.GetValue<string>() ?? "");
            teacherEdit.IsReadOnly = readOnly;
            teacherEdit.TextChanged += (_, _) =>
            {
                if (!_blockSync && row < _subject.Rows.Count)
                {
                    _subject.Rows[row]["teacher"] = teacherEdit.Text ?? "";
                    QueueSubjectSave();
                }
            };
            var teacherCell = MakeCell(teacherEdit, row, 2, onClick: () => SelectSubjectCell(row, 2));
            rowGrid.Children.Add(teacherCell);
            _subjectCells.Add(teacherCell);
            _subjectTeacherEditors.Add(teacherEdit);

            var outdoorCheck = new CheckBox
            {
                IsChecked = r["outdoor"]?.GetValue<bool>() ?? false,
                IsEnabled = !readOnly,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            outdoorCheck.IsCheckedChanged += (_, _) =>
            {
                if (!_blockSync && row < _subject.Rows.Count)
                {
                    _subject.Rows[row]["outdoor"] = outdoorCheck.IsChecked == true;
                    _subject.Save();
                }
            };
            var outdoorCell = MakeCell(outdoorCheck, row, 3, onClick: () => SelectSubjectCell(row, 3));
            rowGrid.Children.Add(outdoorCell);
            _subjectCells.Add(outdoorCell);
            _subjectOutdoorChecks.Add(outdoorCheck);

            var rowIdx = i;
            _subjectRowsHost.Children.Add(MakeRowHost(rowGrid,
                () => SelectSubjectCell(rowIdx, _subjectSelCol < 0 ? 0 : Math.Min(_subjectSelCol, 3))));
        }
        _blockSync = false;
        if (_subjectSelRow >= _subject.Rows.Count)
        {
            _subjectSelRow = -1;
            _subjectSelCol = -1;
        }
        PaintCells(_subjectCells, _subjectSelRow, _subjectSelCol);
        SyncSubjectEditor();
    }

    private void SelectSubjectCell(int row, int col)
    {
        _subjectSelRow = row;
        _subjectSelCol = col;
        PaintCells(_subjectCells, row, col);
        SyncSubjectEditor();
    }

    /// <summary>表单回填选中行</summary>
    private void SyncSubjectEditor()
    {
        var hasSel = _subjectSelRow >= 0 && _subjectSelRow < _subject.Rows.Count;
        ShowEditor(_subjectEmpty, _subjectEditHost, hasSel);
        if (!hasSel)
        {
            return;
        }
        var r = _subject.Rows[_subjectSelRow];
        _blockSync = true;
        _subjectNameEdit.Text = r["name"]?.GetValue<string>() ?? "";
        _subjectShortEdit.Text = r["short"]?.GetValue<string>() ?? "";
        _subjectTeacherEdit.Text = r["teacher"]?.GetValue<string>() ?? "";
        _subjectOutdoorCheck.IsChecked = r["outdoor"]?.GetValue<bool>() ?? false;
        var color = r["color"]?.GetValue<string>() ?? "";
        var cIdx = SubjectColors.FindIndex(c => c.Hex.Length > 0 && string.Equals(c.Hex, color, StringComparison.OrdinalIgnoreCase));
        _subjectColorCombo.SelectedIndex = color.Length == 0 ? 0 : Math.Max(0, cIdx);
        _blockSync = false;
    }

    /// <summary>表单写回选中行</summary>
    private void OnSubjectEditorChanged(string field)
    {
        if (_blockSync || _subjectSelRow < 0 || _subjectSelRow >= _subject.Rows.Count)
        {
            return;
        }
        var r = _subject.Rows[_subjectSelRow];
        var row = _subjectSelRow;
        switch (field)
        {
            case "name":
                r["name"] = _subjectNameEdit.Text ?? "";
                SyncEditorField(row, _subjectNameEditors, _subjectNameEdit.Text);
                RebuildSubjectList();
                break;
            case "short":
                r["short"] = _subjectShortEdit.Text ?? "";
                SyncEditorField(row, _subjectShortEditors, _subjectShortEdit.Text);
                break;
            case "teacher":
                r["teacher"] = _subjectTeacherEdit.Text ?? "";
                SyncEditorField(row, _subjectTeacherEditors, _subjectTeacherEdit.Text);
                break;
            case "outdoor":
                r["outdoor"] = _subjectOutdoorCheck.IsChecked == true;
                if (row < _subjectOutdoorChecks.Count && _subjectOutdoorChecks[row].IsChecked != _subjectOutdoorCheck.IsChecked)
                {
                    _blockSync = true;
                    _subjectOutdoorChecks[row].IsChecked = _subjectOutdoorCheck.IsChecked;
                    _blockSync = false;
                }
                break;
        }
        QueueSubjectSave();
    }

    private void OnSubjectAddRow()
    {
        _subject.AddRow();
        _subject.Save();
        RefreshSubjectTable();
        RebuildSubjectList();
        SelectSubjectCell(_subject.Rows.Count - 1, 0);
    }

    private void OnSubjectDeleteRow()
    {
        if (_subjectSelRow < 0 || _subjectSelRow >= _subject.Rows.Count)
        {
            return;
        }
        _subject.Rows.RemoveAt(_subjectSelRow);
        _subject.Save();
        _subjectSelRow = Math.Min(_subjectSelRow, _subject.Rows.Count - 1);
        RefreshSubjectTable();
        RebuildSubjectList();
    }

    // 档案列表

    /// <summary>按来源过滤可见总档案</summary>
    private List<string> VisibleMasters()
    {
        var all = ScheduleStore.ListMasters();
        return Config.ProfileSource.Value switch
        {
            "classisland" => all.Where(n => n == Config.ScheduleProfileCi.Value).ToList(),
            "classwidgets" => all.Where(n => n == Config.ScheduleProfileCw.Value).ToList(),
            _ => all.Where(n => n != Config.ScheduleProfileCi.Value && n != Config.ScheduleProfileCw.Value).ToList(),
        };
    }

    private void AfterSubChanged()
    {
        LoadActive();
        RefreshAllPages();
        RefreshProfileList();
        RefreshSubProfileButtons();
    }

    private void UseMaster(string name)
    {
        // 启用为活动总档案
        ActiveMasterItem().Value = name;
        LoadActive();
        RefreshAllPages();
        RefreshProfileList();
        RefreshSubProfileButtons();
        Log.Info($"[课表窗口] 已启用总档案: {name} 来源={Config.ProfileSource.Value}");
    }

    /// <summary>切换课表来源</summary>
    private void SwitchSource(string source)
    {
        LoadActive();
        RefreshAllPages();
        ApplySourceMode(source);
        if (_profileButton is not null)
        {
            _profileButton.Flyout = BuildProfileFlyout();
        }
        RefreshProfileList();
        RefreshSubProfileButtons();
    }

    private void OnAddMaster()
    {
        var name = ScheduleStore.NextMasterName();
        var master = new ScheduleProfile { Name = name };
        master.RepairBindings();
        master.Save();
        Log.Info($"[课表窗口] 已新建总档案: {name}");
        RefreshProfileList();
    }

    private void BindSub(string masterName, string type, string pick)
    {
        var master = ScheduleStore.LoadMaster(masterName);
        switch (type)
        {
            case "course":
                master.Course = pick;
                break;
            case "timetable": master.Timetable = pick; break;
            case "duty": master.Duty = pick; break;
            case "roster": master.Roster = pick; break;
            default: master.Subject = pick; break;
        }
        master.Save();
        if (masterName == ActiveMasterItem().Value)
        {
            AfterSubChanged();
        }
        Log.Info($"[课表窗口] 绑定分档案: {masterName}.{type} = {pick}");
    }

    private void CreateSubFor(string masterName, string type)
    {
        var name = ScheduleStore.NextSubName(type);
        switch (type)
        {
            case "course": new CourseDoc { Name = name }.Save(); break;
            case "timetable": new TimetableDoc { Name = name }.Save(); break;
            case "duty": new DutyDoc { Name = name }.Save(); break;
            case "roster": new RosterDoc { Name = name }.Save(); break;
            default: new SubjectDoc { Name = name }.Save(); break;
        }
        BindSub(masterName, type, name);
    }

    private async void RenameMaster(string name)
    {
        if (OwnerWindow is null)
        {
            return;
        }
        var newName = await Common.PromptTextInput(OwnerWindow, Tr("schedule.rename_master_title"), name);
        if (string.IsNullOrWhiteSpace(newName) || newName.Trim() == name)
        {
            return;
        }
        newName = ScheduleStore.SanitizeName(newName);
        if (newName.Length == 0 || ScheduleStore.ListMasters().Contains(newName))
        {
            if (OwnerWindow is not null)
            {
                await Common.Confirm(OwnerWindow, Tr("timetable.warning_title"), Tr("schedule.name_exists"));
            }
            return;
        }
        ScheduleStore.RenameMaster(name, newName);
        if (Config.ScheduleProfile.Value == name)
        {
            Config.ScheduleProfile.Value = newName;
        }
        if (Config.ScheduleProfileCi.Value == name)
        {
            Config.ScheduleProfileCi.Value = newName;
        }
        if (Config.ScheduleProfileCw.Value == name)
        {
            Config.ScheduleProfileCw.Value = newName;
        }
        LoadActive();
        RefreshProfileList();
    }

    private async void DeleteMaster(string name)
    {
        if (OwnerWindow is null)
        {
            return;
        }
        // 占用中禁删
        if (Config.ScheduleProfile.Value == name || Config.ScheduleProfileCi.Value == name || Config.ScheduleProfileCw.Value == name)
        {
            await Common.Confirm(OwnerWindow, Tr("timetable.warning_title"), Tr("schedule.master_in_use"));
            return;
        }
        var masters = ScheduleStore.ListMasters();
        if (masters.Count <= 1)
        {
            await Common.Confirm(OwnerWindow, Tr("timetable.warning_title"), Tr("schedule.delete_last_warning"));
            return;
        }
        if (!await Common.Confirm(OwnerWindow, Tr("timetable.confirm_delete_title"), Tr("schedule.confirm_delete_master", ("name", name))))
        {
            return;
        }
        ScheduleStore.DeleteMaster(name);
        if (ActiveMasterItem().Value == name)
        {
            LoadActive();
            RefreshAllPages();
        }
        RefreshProfileList();
    }

    private async void RenameSub(string type, string oldName)
    {
        if (OwnerWindow is null || oldName.Length == 0)
        {
            return;
        }
        var newName = await Common.PromptTextInput(OwnerWindow, Tr("schedule.rename_sub_title"), oldName);
        if (string.IsNullOrWhiteSpace(newName) || newName.Trim() == oldName)
        {
            return;
        }
        newName = ScheduleStore.SanitizeName(newName);
        if (newName.Length == 0 || ScheduleStore.ListSubs(type).Contains(newName))
        {
            if (OwnerWindow is not null)
            {
                await Common.Confirm(OwnerWindow, Tr("timetable.warning_title"), Tr("schedule.name_exists"));
            }
            return;
        }
        ScheduleStore.RenameSub(type, oldName, newName);
        AfterSubChanged();
    }

    private async void DeleteSub(string type, string name)
    {
        if (OwnerWindow is null || name.Length == 0)
        {
            return;
        }
        if (!await Common.Confirm(OwnerWindow, Tr("timetable.confirm_delete_title"), Tr("schedule.confirm_delete_sub", ("type", Tr($"schedule.sub_{type}")), ("name", name))))
        {
            return;
        }
        var wasCurrent = SubProfileName(type) == name;
        ScheduleStore.DeleteSub(type, name);
        if (wasCurrent)
        {
            // 删的是当前绑定 自动切到剩余第一个
            var rest = ScheduleStore.ListSubs(type);
            BindSub(_master.Name, type, rest.Count > 0 ? rest[0] : "");
            return;
        }
        AfterSubChanged();
    }

    private async void ExportMaster(string name)
    {
        if (OwnerWindow is null)
        {
            return;
        }
        try
        {
            var master = ScheduleStore.LoadMaster(name);
            var file = await OwnerWindow.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr("schedule.profile_export"),
                SuggestedFileName = $"{name}.json",
                FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
            });
            if (file is null)
            {
                return;
            }
            File.WriteAllText(file.Path.LocalPath, master.ExportBundle().ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            Log.Info($"[课表窗口] 导出总档案: {name} -> {file.Path.LocalPath}");
        }
        catch (Exception e)
        {
            Log.Error($"[课表窗口] 导出总档案失败: {e.Message}");
        }
    }

    private async void OnImportMaster()
    {
        if (OwnerWindow is null)
        {
            return;
        }
        try
        {
            var files = await OwnerWindow.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Tr("schedule.profile_import"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
            });
            if (files.Count == 0)
            {
                return;
            }
            var node = JsonNode.Parse(await File.ReadAllTextAsync(files[0].Path.LocalPath));
            if (node is not JsonObject bundle || bundle["master"] is null)
            {
                Log.Warning("[课表窗口] 总档案导入失败: 格式不正确");
                return;
            }
            ScheduleProfile.ImportBundle(bundle, ScheduleStore.NextMasterName());
            RefreshProfileList();
            Log.Info($"[课表窗口] 已导入总档案: {files[0].Path.LocalPath}");
        }
        catch (Exception e)
        {
            Log.Error($"[课表窗口] 导入总档案失败: {e.Message}");
        }
    }

    private async void ImportSubTo(string masterName, string type)
    {
        if (OwnerWindow is null)
        {
            return;
        }
        try
        {
            var files = await OwnerWindow.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Tr("schedule.sub_import"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
            });
            if (files.Count == 0)
            {
                return;
            }
            var newName = ScheduleStore.ImportSub(type, files[0].Path.LocalPath);
            BindSub(masterName, type, newName);
        }
        catch (Exception e)
        {
            Log.Error($"[课表窗口] 导入分档案失败: {e.Message}");
        }
    }

    private void OnOpenFolder()
    {
        Directory.CreateDirectory(Paths.DataProfile);
        Process.Start(new ProcessStartInfo { FileName = Paths.DataProfile, UseShellExecute = true });
    }

    // 联动模式

    private void ApplySourceMode(string source)
    {
        var follow = source != "Glimpseon" && SourceFollowMode();
        if (!follow)
        {
            _linkageMode = false;
            _activeBridge = null;
            _ciBridge.Stop();
            _cwBridge.Stop();
            _linkageTimer?.Stop();
            _courseEditorCard.IsVisible = true;
            _courseNormalPanel.IsVisible = true;
            _linkagePanel.IsVisible = false;
            _courseAutoAdvance.IsVisible = true;
        }
        else
        {
            _linkageMode = true;
            _courseEditorCard.IsVisible = true;
            _courseNormalPanel.IsVisible = false;
            _linkagePanel.IsVisible = true;
            _courseAutoAdvance.IsVisible = false;
            if (source == "classisland")
            {
                _activeBridge = _ciBridge;
                _ciBridge.SetDataPath(Config.LinkageDataPath.Value);
                _ciBridge.Start();
                _linkagePathLabel.Text = $"{Tr("timetable.profile_source")}: ClassIsland  {Config.LinkageDataPath.Value}";
            }
            else
            {
                _activeBridge = _cwBridge;
                _cwBridge.SetDataPath(Config.ClassWidgetsDataPath.Value);
                _cwBridge.Start();
                _linkagePathLabel.Text = $"{Tr("timetable.profile_source")}: ClassWidgets  {Config.ClassWidgetsDataPath.Value}";
            }
            _linkageTimer?.Start();
        }

        var interactive = !follow;
        // 可空引用 防御
        if (_courseCommandBar is { } cb) cb.IsEnabled = interactive;
        if (_timeCommandBar is { } tb) tb.IsEnabled = interactive;
        if (_dutyCommandBar is { } db) db.IsEnabled = interactive;
        if (_subjectCommandBar is { } sb) sb.IsEnabled = interactive;
        if (_rosterCommandBar is { } rb) rb.IsEnabled = interactive;
        if (_timeEditorCard is { } tec) tec.IsEnabled = interactive;
        if (_durCard is { } dc) dc.IsEnabled = interactive;
        if (_dutyEditorCard is { } dec) dec.IsEnabled = interactive;
        if (_subjectEditorCard is { } sec) sec.IsEnabled = interactive;
        if (_rosterEditorCard is { } rec) rec.IsEnabled = interactive;
        if (_adjustEditHost is not null) _adjustEditHost.IsEnabled = interactive;
        UpdateCaptions();

        if (follow)
        {
            RefreshLinkageTable();
            RefreshAdjustGrid();
        }
        else
        {
            RefreshCourseTable();
            RefreshTimeTable();
            RefreshAdjustGrid();
        }
    }

    /// <summary>页首小标题</summary>
    private void UpdateCaptions()
    {
        var followName = Tr("schedule.follow_data_name");
        if (_courseCaption is not null)
        {
            _courseCaption.Text = _linkageMode
                ? $"{Tr("schedule.course_title")} · {followName}"
                : $"{Tr("schedule.course_title")} · {_master.AllPlanNames().Count} {Tr("schedule.plan_count_unit")}";
        }
        if (_timeCaption is not null)
        {
            _timeCaption.Text = _linkageMode
                ? $"{Tr("schedule.time_title")} · {followName}"
                : $"{Tr("schedule.time_title")} · {_timetable.Name}";
        }
        if (_dutyCaption is not null)
        {
            _dutyCaption.Text = $"{Tr("schedule.duty_title")} · {_duty.Name}";
        }
        if (_subjectCaption is not null)
        {
            _subjectCaption.Text = $"{Tr("schedule.subject_title")} · {_subject.Name}";
        }
        if (_rosterCaption is not null)
        {
            _rosterCaption.Text = $"{Tr("schedule.roster_title")} · {_roster.Name}";
        }
        if (_adjustCaption is not null)
        {
            _adjustCaption.Text = $"{Tr("schedule.adjust_title")} · {_master.Name}";
        }
    }

    /// <summary>外部数据映射副本</summary>
    private void RebuildFollowDocs()
    {
        var follow = new TimetableDoc { Name = Tr("schedule.follow_data_name") };
        var course = new CourseDoc { Name = Tr("schedule.follow_data_name") };

        Dictionary<int, List<ScheduleRow>>? week = _activeBridge switch
        {
            LinkageBridge ci => ci.GetWeekSchedule(),
            ClassWidgetsBridge cw => cw.GetWeekSchedule().ToDictionary(kv => kv.Key + 1, kv => kv.Value),
            _ => null,
        };

        if (week is not null)
        {
            var monday = week.GetValueOrDefault(1) ?? [];
            var periodIds = new List<string>();
            for (var i = 0; i < monday.Count; i++)
            {
                var r = monday[i];
                var id = TimetableDoc.NewId();
                periodIds.Add(id);
                follow.Periods.Add(new JsonObject
                {
                    ["id"] = id,
                    ["type"] = r.IsBreak ? "课间" : "上课",
                    ["start"] = r.StartTime,
                    ["end"] = r.EndTime,
                });
            }
            // wd Mon=1..Sun=7
            for (var wd = 1; wd <= 7; wd++)
            {
                var rows = week.GetValueOrDefault(wd) ?? [];
                for (var i = 0; i < rows.Count && i < follow.Periods.Count; i++)
                {
                    if (!rows[i].IsBreak && rows[i].Subject.Length > 0)
                    {
                        course.SetCell(periodIds[i], TimetableResolver.DayOrder[wd % 7], _subject.ResolveId(rows[i].Subject));
                    }
                }
            }
        }
        else
        {
            var dayKey = DayKeyOf(DateOnly.FromDateTime(AppUtils.PreciseNow()));
            var rows = _followRows ?? [];
            var periodIds = new List<string>();
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var id = TimetableDoc.NewId();
                periodIds.Add(id);
                follow.Periods.Add(new JsonObject
                {
                    ["id"] = id,
                    ["type"] = r.IsBreak ? "课间" : "上课",
                    ["start"] = r.StartTime,
                    ["end"] = r.EndTime,
                });
                if (!r.IsBreak)
                {
                    course.SetCell(periodIds[i], dayKey, _subject.ResolveId(r.Subject));
                }
            }
        }
        follow.EnsureIds();
        course.Timetable = follow.Name;
        _followTimetable = follow;
        _followCourse = course;
        _timetable = follow;
        _course = course;
    }

    /// <summary>跟随转自编辑</summary>
    private void PersistFollowSnapshot()
    {
        var rows = _followRows;
        if (rows is null || rows.Count == 0)
        {
            Log.Warning("[课表窗口] 无外部配置快照 自编辑保持原档案");
            return;
        }
        RebuildFollowDocs();
        try
        {
            var timetable = TimetableDoc.LoadOrDefault(_master.Timetable);
            timetable.Periods = ClonePeriods(_followTimetable.Periods);
            timetable.Save();
            var course = CourseDoc.LoadOrDefault(_master.Course);
            course.Courses = CloneCourses(_followCourse.Courses);
            course.Timetable = _master.Timetable;
            course.Rule = CourseDoc.NewRule();
            course.Save();
            _subject.Save();
            _master.EnsurePlans();
            _master.Save();
            _course = course;
            Log.Info($"[课表窗口] 外部配置快照已固化: {_master.Name} 时段={timetable.Periods.Count}");
        }
        catch (Exception e)
        {
            Log.Error($"[课表窗口] 外部配置快照固化失败: {e.Message}");
        }
    }

    private static List<JsonObject> ClonePeriods(IEnumerable<JsonObject> periods) =>
        periods.Select(p => (JsonObject)p.DeepClone()).ToList();

    private static Dictionary<string, JsonObject> CloneCourses(Dictionary<string, JsonObject> courses) =>
        courses.ToDictionary(kv => kv.Key, kv => (JsonObject)kv.Value.DeepClone());

    private void RefreshLinkageTable()
    {
        if (!_linkageMode || _activeBridge is null)
        {
            return;
        }
        List<ScheduleRow> schedule;
        try
        {
            schedule = _activeBridge switch
            {
                LinkageBridge ci => ci.GetTodaySchedule(),
                ClassWidgetsBridge cw => cw.GetTodaySchedule(),
                _ => [],
            };
        }
        catch (Exception e)
        {
            Log.Warning($"[课表窗口] 联动获取今日课表失败: {e.Message}");
            return;
        }

        // 结构重建 内容镜像
        var structureChanged = _followRows is null || _followRows.Count != schedule.Count;
        var contentChanged = false;
        if (!structureChanged)
        {
            for (var i = 0; i < schedule.Count; i++)
            {
                if (_followRows![i].StartTime != schedule[i].StartTime ||
                    _followRows[i].EndTime != schedule[i].EndTime ||
                    _followRows[i].IsBreak != schedule[i].IsBreak)
                {
                    structureChanged = true;
                    break;
                }
                if (_followRows[i].Subject != schedule[i].Subject ||
                    _followRows[i].Teacher != schedule[i].Teacher ||
                    _followRows[i].BreakName != schedule[i].BreakName)
                {
                    contentChanged = true;
                }
            }
        }
        _followRows = schedule;
        if (structureChanged || contentChanged)
        {
            RebuildFollowDocs();
        }

        Dispatcher.UIThread.Post(() =>
        {
            _linkageTable.Items.Clear();
            foreach (var rowItem in schedule)
            {
                var subject = rowItem.IsBreak ? rowItem.BreakName : rowItem.Subject;
                var line = $"{rowItem.StartTime}~{rowItem.EndTime}  {(rowItem.IsBreak ? $"[{Tr("timetable.btn_break")}] " : "")}{subject}" +
                           (rowItem.IsCurrent ? "  ●" : "");
                _linkageTable.Items.Add(new TextBlock
                {
                    Text = line,
                    FontSize = ScheduleTypography.Caption,
                    Margin = new Thickness(4),
                    Foreground = rowItem.IsCurrent ? new SolidColorBrush(Color.Parse("#30c361")) : Brushes.Gray,
                    FontWeight = rowItem.IsCurrent ? FontWeight.SemiBold : FontWeight.Normal,
                });
            }
            // 同步主表格
            RefreshTimeTable();
            if (structureChanged)
            {
                RefreshCourseTable();
            }
            else
            {
                SyncCourseTable();
            }
        });
    }

    private void OnAutoDetect()
    {
        if (_activeBridge is null)
        {
            return;
        }
        var path = _activeBridge.AutoDetect();
        // 空串不覆盖既有路径
        if (path.Length == 0)
        {
            _linkagePathLabel.Text = Tr("timetable.auto_detect_failed");
            return;
        }
        _linkagePathLabel.Text = Tr("timetable.auto_detect_success", ("path", path));
        if (_activeBridge is LinkageBridge)
        {
            Config.LinkageDataPath.Value = path;
        }
        else
        {
            Config.ClassWidgetsDataPath.Value = path;
        }
        UpdateLinkagePathLabel();
    }

    private async void OnSelectDataDir()
    {
        if (OwnerWindow is null || _activeBridge is null)
        {
            return;
        }
        var dirs = await OwnerWindow.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Tr("timetable.select_data_dir"),
            AllowMultiple = false,
        });
        if (dirs.Count == 0)
        {
            return;
        }
        var dir = dirs[0].Path.LocalPath;
        _activeBridge.SetDataPath(dir);
        _activeBridge.Start();
        if (_activeBridge is LinkageBridge)
        {
            Config.LinkageDataPath.Value = dir;
        }
        else
        {
            Config.ClassWidgetsDataPath.Value = dir;
        }
        UpdateLinkagePathLabel();
        Log.Info($"[课表窗口] 联动数据目录已设置: {dir}");
    }

    private void UpdateLinkagePathLabel()
    {
        var path = _activeBridge is LinkageBridge
            ? Config.LinkageDataPath.Value
            : Config.ClassWidgetsDataPath.Value;
        _linkagePathLabel.Text = $"{Tr("timetable.profile_source")}: " +
                                 $"{(_activeBridge is LinkageBridge ? "ClassIsland" : "ClassWidgets")}  {path}";
    }
}
