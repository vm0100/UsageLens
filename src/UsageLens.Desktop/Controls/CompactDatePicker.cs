using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace UsageLens.Desktop.Controls;

/// <summary>
/// 紧凑胶囊日期选择器：与 m3-seg-sm 完全同轨同高同圆角，周日为每周第一天，极简零多余留白。
/// </summary>
public sealed class CompactDatePicker : UserControl
{
    public static readonly StyledProperty<DateTime?> SelectedDateProperty =
        AvaloniaProperty.Register<CompactDatePicker, DateTime?>(
            nameof(SelectedDate),
            defaultBindingMode: BindingMode.TwoWay);

    private static readonly IBrush TrackBg = new SolidColorBrush(Color.Parse("#0D0F172A"));
    private static readonly IBrush ThumbHoverBg = new SolidColorBrush(Color.Parse("#0B0F172A"));
    private static readonly IBrush ThumbActiveBg = new SolidColorBrush(Color.Parse("#FFFFFFFF"));
    private static readonly IBrush InkPrimary = new SolidColorBrush(Color.Parse("#1F1F1F"));
    private static readonly IBrush InkSecondary = new SolidColorBrush(Color.Parse("#5F6368"));
    private static readonly IBrush InkMuted = new SolidColorBrush(Color.Parse("#B4BCC8"));
    private static readonly IBrush AccentBlue = new SolidColorBrush(Color.Parse("#1A73E8"));
    private static readonly IBrush CardBg = new SolidColorBrush(Color.Parse("#FCFFFFFF"));
    private static readonly IBrush CardBorder = new SolidColorBrush(Color.Parse("#D8E0EC"));
    private static readonly IBrush DividerBrush = new SolidColorBrush(Color.Parse("#14000000"));
    private static readonly IBrush CellHoverBg = new SolidColorBrush(Color.Parse("#100F172A"));
    private static readonly IBrush TodayBorderBrush = new SolidColorBrush(Color.Parse("#901A73E8"));

    private static readonly FontFamily MonoFont = new("SF Mono, Menlo, Monaco, Consolas, PingFang SC");
    private static readonly string[] WeekLabels = ["日", "一", "二", "三", "四", "五", "六"];

    private static readonly BoxShadows ActiveThumbShadow = new(new BoxShadow
    {
        OffsetX = 0,
        OffsetY = 1,
        Blur = 2,
        Spread = 0,
        Color = Color.Parse("#18000000")
    });

    private readonly Border _triggerTrack;
    private readonly Border _triggerThumb;
    private readonly Avalonia.Controls.Shapes.Path _calIcon;
    private readonly TextBlock _triggerLabel;
    private readonly Border _clearChip;
    private readonly Popup _popup;
    private readonly TextBlock _monthTitle;
    private readonly Border[] _dayCells = new Border[42];
    private readonly TextBlock[] _dayCellTexts = new TextBlock[42];

    private DateTime _displayMonth;
    private bool _triggerHovered;

    public CompactDatePicker()
    {
        _displayMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

        _popup = new Popup
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            VerticalOffset = 3,
            IsLightDismissEnabled = true
        };

        // 与 m3-seg-sm 完全同构：外层 #0D0F172A 圆角 8 Padding 2 + 内层圆角 6 Padding 7,2.5 MinHeight 21
        _calIcon = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M2.5,2.5 H11.5 A1,1 0 0 1 12.5,3.5 V11.5 A1,1 0 0 1 11.5,12.5 H2.5 A1,1 0 0 1 1.5,11.5 V3.5 A1,1 0 0 1 2.5,2.5 Z M1.5,5.5 H12.5 M4.5,1 V3 M9.5,1 V3"),
            Stroke = InkSecondary,
            StrokeThickness = 1.15,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Width = 10,
            Height = 10,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center
        };

        _triggerLabel = new TextBlock
        {
            Text = "按日",
            FontSize = 11,
            FontWeight = FontWeight.Medium,
            Foreground = InkSecondary,
            VerticalAlignment = VerticalAlignment.Center
        };

        _clearChip = new Border
        {
            Width = 13,
            Height = 13,
            CornerRadius = new CornerRadius(3.5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M2,2 L7,7 M7,2 L2,7"),
                Stroke = InkSecondary,
                StrokeThickness = 1.2,
                StrokeLineCap = PenLineCap.Round,
                Width = 6.5,
                Height = 6.5,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        _clearChip.PointerEntered += (_, _) => _clearChip.Background = CellHoverBg;
        _clearChip.PointerExited += (_, _) => _clearChip.Background = Brushes.Transparent;
        _clearChip.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            SelectedDate = null;
            _popup.IsOpen = false;
        };

        _triggerThumb = new Border
        {
            MinHeight = 21,
            Padding = new Thickness(7, 2.5),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _calIcon, _triggerLabel, _clearChip }
            }
        };

        _triggerTrack = new Border
        {
            Padding = new Thickness(2),
            CornerRadius = new CornerRadius(8),
            Background = TrackBg,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = _triggerThumb
        };
        _triggerTrack.PointerEntered += (_, _) =>
        {
            _triggerHovered = true;
            UpdateTriggerVisual();
        };
        _triggerTrack.PointerExited += (_, _) =>
        {
            _triggerHovered = false;
            UpdateTriggerVisual();
        };
        _triggerTrack.PointerPressed += (_, e) =>
        {
            var anchor = SelectedDate ?? DateTime.Today;
            _displayMonth = new DateTime(anchor.Year, anchor.Month, 1);
            RebuildCalendarGrid();
            _popup.IsOpen = !_popup.IsOpen;
            e.Handled = true;
        };

        // 紧凑弹窗内容
        _monthTitle = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"),
            Margin = new Thickness(0, 0, 0, 3)
        };
        var prevYear = CreateNavIconChip("M6.5,1.5 L3,5 L6.5,8.5 M10,1.5 L6.5,5 L10,8.5", () => ShiftMonth(-12));
        var prevMonth = CreateNavIconChip("M7.5,1.5 L4,5 L7.5,8.5", () => ShiftMonth(-1));
        var nextMonth = CreateNavIconChip("M4.5,1.5 L8,5 L4.5,8.5", () => ShiftMonth(1));
        var nextYear = CreateNavIconChip("M2,1.5 L5.5,5 L2,8.5 M5.5,1.5 L9,5 L5.5,8.5", () => ShiftMonth(12));
        Grid.SetColumn(prevYear, 0);
        Grid.SetColumn(prevMonth, 1);
        Grid.SetColumn(_monthTitle, 2);
        Grid.SetColumn(nextMonth, 3);
        Grid.SetColumn(nextYear, 4);
        headerGrid.Children.Add(prevYear);
        headerGrid.Children.Add(prevMonth);
        headerGrid.Children.Add(_monthTitle);
        headerGrid.Children.Add(nextMonth);
        headerGrid.Children.Add(nextYear);

        // 星期头（周日为第一天）
        var weekGrid = new UniformGrid { Columns = 7, Rows = 1, Margin = new Thickness(0, 1, 0, 1) };
        foreach (var label in WeekLabels)
        {
            weekGrid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 10.5,
                FontWeight = FontWeight.Medium,
                Foreground = InkSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Height = 17
            });
        }

        // 6×7 日期网格（紧凑无多余空白）
        var daysGrid = new UniformGrid { Columns = 7, Rows = 6 };
        for (var i = 0; i < 42; i++)
        {
            var idx = i;
            var txt = new TextBlock
            {
                FontFamily = MonoFont,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var cell = new Border
            {
                Width = 26,
                Height = 22,
                Margin = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                BorderBrush = Brushes.Transparent,
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = txt
            };
            cell.PointerEntered += (_, _) => OnCellHover(idx, true);
            cell.PointerExited += (_, _) => OnCellHover(idx, false);
            cell.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                OnCellClicked(idx);
            };

            _dayCellTexts[i] = txt;
            _dayCells[i] = cell;
            daysGrid.Children.Add(cell);
        }

        var popupCard = new Border
        {
            Width = 212,
            Margin = new Thickness(6),
            Padding = new Thickness(7, 6, 7, 7),
            CornerRadius = new CornerRadius(11),
            Background = CardBg,
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 6,
                Blur = 18,
                Spread = 0,
                Color = Color.Parse("#260F172A")
            }),
            Child = new StackPanel
            {
                Spacing = 1,
                Children =
                {
                    headerGrid,
                    new Border { Height = 1, Background = DividerBrush, Margin = new Thickness(-7, 0, -7, 1) },
                    weekGrid,
                    daysGrid
                }
            }
        };

        _popup.PlacementTarget = _triggerTrack;
        _popup.Child = popupCard;

        var root = new Panel();
        root.Children.Add(_triggerTrack);
        root.Children.Add(_popup);
        Content = root;

        UpdateTriggerVisual();
        RebuildCalendarGrid();
    }

    public DateTime? SelectedDate
    {
        get => GetValue(SelectedDateProperty);
        set => SetValue(SelectedDateProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SelectedDateProperty)
        {
            UpdateTriggerVisual();
            if (_popup.IsOpen)
            {
                RebuildCalendarGrid();
            }
        }
    }

    private void ShiftMonth(int deltaMonths)
    {
        _displayMonth = _displayMonth.AddMonths(deltaMonths);
        RebuildCalendarGrid();
    }

    private void RebuildCalendarGrid()
    {
        _monthTitle.Text = $"{_displayMonth.Year}年{_displayMonth.Month}月";

        var firstOfMonth = new DateTime(_displayMonth.Year, _displayMonth.Month, 1);
        var startOffset = (int)firstOfMonth.DayOfWeek; // Sunday = 0
        var gridStart = firstOfMonth.AddDays(-startOffset);

        var today = DateTime.Today;
        var selected = SelectedDate?.Date;

        for (var i = 0; i < 42; i++)
        {
            var day = gridStart.AddDays(i);
            _dayCells[i].Tag = day;
            _dayCellTexts[i].Text = day.Day.ToString(CultureInfo.InvariantCulture);
            ApplyCellVisual(i, day, today, selected, hovered: false);
        }
    }

    private void OnCellHover(int idx, bool hovered)
    {
        if (_dayCells[idx].Tag is DateTime day)
        {
            ApplyCellVisual(idx, day, DateTime.Today, SelectedDate?.Date, hovered);
        }
    }

    private void OnCellClicked(int idx)
    {
        if (_dayCells[idx].Tag is DateTime day)
        {
            SelectedDate = day;
            _popup.IsOpen = false;
        }
    }

    private void ApplyCellVisual(int idx, DateTime day, DateTime today, DateTime? selected, bool hovered)
    {
        var border = _dayCells[idx];
        var txt = _dayCellTexts[idx];
        var inMonth = day.Month == _displayMonth.Month && day.Year == _displayMonth.Year;
        var isSelected = selected.HasValue && day == selected.Value;
        var isToday = day == today;

        if (isSelected)
        {
            border.Background = AccentBlue;
            border.BorderBrush = AccentBlue;
            txt.Foreground = Brushes.White;
            txt.FontWeight = FontWeight.SemiBold;
        }
        else
        {
            border.Background = hovered ? CellHoverBg : Brushes.Transparent;
            border.BorderBrush = isToday ? TodayBorderBrush : Brushes.Transparent;
            txt.Foreground = isToday ? AccentBlue : (inMonth ? InkPrimary : InkMuted);
            txt.FontWeight = isToday ? FontWeight.SemiBold : FontWeight.Normal;
        }
    }

    private void UpdateTriggerVisual()
    {
        if (SelectedDate.HasValue)
        {
            var d = SelectedDate.Value;
            _triggerLabel.Text = d.Year == DateTime.Today.Year
                ? d.ToString("MM-dd", CultureInfo.InvariantCulture)
                : d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            _triggerLabel.FontFamily = MonoFont;
            _triggerLabel.FontWeight = FontWeight.SemiBold;
            _triggerLabel.Foreground = AccentBlue;
            _calIcon.Stroke = AccentBlue;
            _clearChip.IsVisible = true;
            _triggerThumb.Background = ThumbActiveBg;
            _triggerThumb.BoxShadow = ActiveThumbShadow;
        }
        else
        {
            _triggerLabel.Text = "按日";
            _triggerLabel.FontFamily = FontFamily.Default;
            _triggerLabel.FontWeight = FontWeight.Medium;
            _triggerLabel.Foreground = _triggerHovered ? InkPrimary : InkSecondary;
            _calIcon.Stroke = _triggerHovered ? InkPrimary : InkSecondary;
            _clearChip.IsVisible = false;
            _triggerThumb.Background = _triggerHovered ? ThumbHoverBg : Brushes.Transparent;
            _triggerThumb.BoxShadow = default;
        }
    }

    private static Border CreateNavIconChip(string pathData, Action onClick)
    {
        var chip = new Border
        {
            Width = 22,
            Height = 20,
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Stroke = InkSecondary,
                StrokeThickness = 1.25,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Width = 10,
                Height = 8,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        chip.PointerEntered += (_, _) => chip.Background = CellHoverBg;
        chip.PointerExited += (_, _) => chip.Background = Brushes.Transparent;
        chip.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };
        return chip;
    }
}
