using System.Globalization;
using System.Windows.Input;

namespace VdReplay.App;

public enum CalendarMode { Days, Months, Years }

/// <summary>Jedna komórka kalendarza (dzień, miesiąc albo rok — zależnie od trybu). Value: DateOnly (dzień) albo int (miesiąc 1-12 / rok).</summary>
public sealed class CalendarCell(string text, object? value, bool enabled, bool selected, bool blank = false) : ObservableBase
{
    public string Text { get; } = text;
    public object? Value { get; } = value;
    public bool IsEnabled { get; } = enabled;
    public bool IsSelected { get; } = selected;
    /// <summary>Pusta komórka (dni spoza widocznego miesiąca) — zajmuje miejsce, ale nic nie pokazuje.</summary>
    public bool IsBlank { get; } = blank;
}

/// <summary>
/// Kalendarz do wyboru dnia: tryb dni (miesiąc, tydzień od poniedziałku), miesięcy (12 w roku) i lat (12 naraz).
/// Klikalne są tylko dni ze zbioru dostępnych; miesiące i lata — tylko te, w których jest jakiś dostępny dzień.
/// </summary>
public sealed class CalendarModel : ObservableBase
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private SortedSet<DateOnly> _avail = [];
    private DateOnly? _selected;
    private CalendarMode _mode = CalendarMode.Days;
    private int _year = DateTime.Today.Year, _month = DateTime.Today.Month;
    private IReadOnlyList<CalendarCell> _cells = [];

    public CalendarModel()
    {
        PrevCommand = new RelayCommand(() => Step(-1));
        NextCommand = new RelayCommand(() => Step(1));
        TitleCommand = new RelayCommand(Up);
        PickCommand = new ParamCommand(o => { if (o is CalendarCell c) Pick(c); });
        Rebuild();
    }

    /// <summary>Wybrany dzień zmieniony przez użytkownika albo przez <see cref="SetAvailable"/>.</summary>
    public event Action? SelectionChanged;

    public ICommand PrevCommand { get; }
    public ICommand NextCommand { get; }
    public ICommand TitleCommand { get; }
    public ICommand PickCommand { get; }

    public IReadOnlyList<CalendarCell> Cells { get => _cells; private set => Set(ref _cells, value); }
    public DateOnly? Selected => _selected;
    public CalendarMode Mode => _mode;
    public int ViewYear => _year;
    public int ViewMonth => _month;
    public int Columns => _mode == CalendarMode.Days ? 7 : 4;
    public bool ShowWeekdays => _mode == CalendarMode.Days;
    public string[] Weekdays { get; } = ["Mo", "Tu", "We", "Th", "Fr", "Sa", "Su"];
    public bool CanPrev { get; private set; }
    public bool CanNext { get; private set; }

    public string Title => _mode switch
    {
        CalendarMode.Days => new DateTime(_year, _month, 1).ToString("MMMM yyyy", Inv),
        CalendarMode.Months => _year.ToString(Inv),
        _ => $"{YearPageStart} - {YearPageStart + 11}",
    };

    private int YearPageStart => _year - (((_year % 12) + 12) % 12);

    /// <summary>Podmienia zbiór dostępnych dni. Wybór zostaje, jeśli nadal dostępny; inaczej <paramref name="preferred"/> (lub brak) i widok idzie do niego.</summary>
    public void SetAvailable(SortedSet<DateOnly> avail, DateOnly? preferred)
    {
        _avail = avail;
        var keep = _selected is { } s && avail.Contains(s) ? s : preferred is { } p && avail.Contains(p) ? p : (DateOnly?)null;
        var changed = keep != _selected;
        _selected = keep;
        _mode = CalendarMode.Days;
        var focus = keep ?? (avail.Count > 0 ? avail.Max : DateOnly.FromDateTime(DateTime.Today));
        _year = focus.Year; _month = focus.Month;
        Rebuild();
        if (changed) SelectionChanged?.Invoke();
    }

    public void Select(DateOnly day)
    {
        if (!_avail.Contains(day) || _selected == day) return;
        _selected = day; _year = day.Year; _month = day.Month; _mode = CalendarMode.Days;
        Rebuild();
        SelectionChanged?.Invoke();
    }

    private void Pick(CalendarCell c)
    {
        if (!c.IsEnabled || c.Value is null) return;
        switch (_mode)
        {
            case CalendarMode.Days when c.Value is DateOnly d: Select(d); break;
            case CalendarMode.Months when c.Value is int m: _month = m; _mode = CalendarMode.Days; Rebuild(); break;
            case CalendarMode.Years when c.Value is int y: _year = y; _mode = CalendarMode.Months; Rebuild(); break;
        }
    }

    private void Up()
    {
        _mode = _mode switch { CalendarMode.Days => CalendarMode.Months, CalendarMode.Months => CalendarMode.Years, _ => CalendarMode.Days };
        Rebuild();
    }

    private void Step(int dir)
    {
        if (dir < 0 ? !CanPrev : !CanNext) return;
        switch (_mode)
        {
            case CalendarMode.Days:
                var m = new DateTime(_year, _month, 1).AddMonths(dir);
                _year = m.Year; _month = m.Month; break;
            case CalendarMode.Months: _year += dir; break;
            default: _year += 12 * dir; break;
        }
        Rebuild();
    }

    private bool AnyIn(Func<DateOnly, bool> pred) => _avail.Any(pred);

    private void Rebuild()
    {
        var list = new List<CalendarCell>();
        if (_mode == CalendarMode.Days)
        {
            var first = new DateOnly(_year, _month, 1);
            var lead = ((int)first.DayOfWeek + 6) % 7;                 // poniedziałek = 0
            for (var i = 0; i < 42; i++)
            {
                var d = first.AddDays(i - lead);
                if (d.Month != _month) list.Add(new CalendarCell("", null, false, false, blank: true));
                else list.Add(new CalendarCell(d.Day.ToString(Inv), d, _avail.Contains(d), _selected == d));
            }
            var start = first; var next = first.AddMonths(1);
            CanPrev = _avail.Count > 0 && _avail.Min < start;
            CanNext = _avail.Count > 0 && _avail.Max >= next;
        }
        else if (_mode == CalendarMode.Months)
        {
            for (var m = 1; m <= 12; m++)
            {
                var mm = m;
                list.Add(new CalendarCell(new DateTime(2000, m, 1).ToString("MMM", Inv), m,
                    AnyIn(d => d.Year == _year && d.Month == mm), _selected is { } s && s.Year == _year && s.Month == m));
            }
            CanPrev = _avail.Count > 0 && _avail.Min.Year < _year;
            CanNext = _avail.Count > 0 && _avail.Max.Year > _year;
        }
        else
        {
            var p = YearPageStart;
            for (var y = p; y < p + 12; y++)
            {
                var yy = y;
                list.Add(new CalendarCell(y.ToString(Inv), y, AnyIn(d => d.Year == yy), _selected?.Year == y));
            }
            CanPrev = _avail.Count > 0 && _avail.Min.Year < p;
            CanNext = _avail.Count > 0 && _avail.Max.Year >= p + 12;
        }
        Cells = list;
        Raise(nameof(Title)); Raise(nameof(Mode)); Raise(nameof(Columns)); Raise(nameof(ShowWeekdays));
        Raise(nameof(CanPrev)); Raise(nameof(CanNext)); Raise(nameof(Selected));
    }
}
