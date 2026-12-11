# VD Replay — custom indicator API (C#)

A custom indicator is one `.cs` file in `<data>/indicators`. It is compiled inside VD Replay (Roslyn) and
recompiled by itself whenever the file changes on disk. The API follows wzorzec (`TradingPlatform.BusinessLayer.Indicator`),
so a simple wzorzec indicator usually moves over with small changes.

## Shape

```csharp
public class MyIndicator : Indicator            // one public Indicator class per file
{
    [InputParameter("Period", 0, 1, 999)]       // name, sort index, min, max (+ increment, decimals, variants)
    public int Period = 14;                     // int, double, bool, string or enum

    public MyIndicator()
    {
        Name = "My indicator";
        Description = "Shown in the indicator list";
        SeparateWindow = false;                 // true = own pane under the chart
        AddLineSeries("Value", Color.Blue, 1, LineStyle.Solid);
        AddLineLevel(0, "Zero", Color.Gray);    // fixed horizontal level
    }

    protected override void OnInit() { }        // once, before the first candle
    protected override void OnUpdate(UpdateArgs args)   // every candle, oldest first; args.Reason = HistoricalBar / NewBar / NewTick
    {
        SetValue(Sma(Period));                  // line 0, this candle
    }
}
```

`System`, `System.Linq`, `System.Collections.Generic` and `VdReplay.Indicators` are imported automatically.
`using TradingPlatform.BusinessLayer;` and `using System.Drawing;` from wzorzec code are ignored.

## Data — offset 0 = the candle being calculated, 1 = the one before, …

| Member | |
|---|---|
| `Open(o)` `High(o)` `Low(o)` `Close(o)` `Volume(o)` | candle prices and volume |
| `Median(o)` `Typical(o)` `Weighted(o)` `GetPrice(PriceType, o)` | derived prices |
| `Time(o)` | candle start, `DateTime` UTC |
| `Delta(o)` `BuyVolume(o)` `SellVolume(o)` | aggressor volume from ticks; `NaN` where the candle has no tick data |
| `Count` | candles available now (the current one included) |
| `Symbol` `TickSize` | market |

The indicator never sees the future: candles end at the replay time (the last one is still forming and is
recalculated with `NewTick`), a negative offset gives `NaN`, and writing into the future is ignored.

## Lines

- `AddLineSeries(name, color, width, style)` — styles: `Solid`, `Dash`, `Dot`, `DashDot`, `Histogramm`/`Columns` (bars from 0), `Points`, `StepLine`.
- `SetValue(value, lineIndex = 0, offset = 0)`, `GetValue(offset = 0, lineIndex = 0)`; `double.NaN` = no value (gap).
- Colors: `Color.Blue`, `Red`, `Green`, `Orange`, `Yellow`, `Aqua`, `Teal`, `Pink`, `Purple`, `Violet`, `Brown`, `White`, `Gray`… (app palette) or `Color.FromArgb(r, g, b)`.
  Line colors can be changed later in ⚙ of the legend.

## Helpers

`Sma(period, price = Close, offset = 0)`, `Ema(period, price, offset)`, `Atr(period, offset)`, `TrueRange(offset)`,
`Highest(period, price = High, offset)`, `Lowest(period, price = Low, offset)` — all return `NaN` until there are enough candles.
`PriceType` also has `Delta`, `BuyVolume`, `SellVolume`, e.g. `Sma(10, PriceType.Delta)`.

Indicator inside an indicator:
```csharp
Indicator ema;
protected override void OnInit() { ema = Core.Indicators.BuiltIn.EMA(20); AddIndicator(ema); }
protected override void OnUpdate(UpdateArgs args) { SetValue(Close() - ema.GetValue()); }
```
Built-in: `SMA(period, price)`, `EMA(period, price)`, `MA(period, price, MaMode)`, `ATR(period)`, `Highest(period, price)`, `Lowest(period, price)`.

## Errors and limits

- Compile errors are listed in the editor with their line; click one to jump there.
- An exception in your code switches the indicator off and shows the message in the chart legend (with the line). Save a fix — it comes back by itself.
- One call (constructor, `OnInit`, one `OnUpdate`) may take at most 500 ms; an endless loop is stopped and the indicator switched off.
- Not allowed: files (`System.IO`), network (`System.Net`), processes and diagnostics, reflection, threads, `DllImport`/native code, `unsafe`,
  `Environment`, and VD Replay internals. **This is a simple check, not a sandbox** — an indicator is a program. Load only code from people you trust.

## Differences from wzorzec

Missing: `OnPaintChart` (custom drawing), `HistoricalData`/other symbols and timeframes, `Symbol` objects, labels (`AddLabel`), markers, bar colouring,
`LineSeries.TimeShift`, `UpdateType` (always every tick of the forming candle), `Digits`, `OnClear`/`OnSettingsUpdated`, most built-ins (only those above),
named colors outside the list above (e.g. `Color.Black`). Tick-level fields (`Bid`, `Ask`, `Ticks`, `OpenInterest`) are not available.

## Examples

**1. Moving average on the price** — see the "Empty" template (`Sma(Period)`, `SeparateWindow = false`).

**2. Range of the candle in ticks, own pane**
```csharp
public class RangeTicks : Indicator
{
    public RangeTicks() { Name = "Range (ticks)"; AddLineSeries("Range", Color.Teal, 1, LineStyle.Columns); }
    protected override void OnUpdate(UpdateArgs args) => SetValue((High() - Low()) / TickSize);
}
```

**3. Cumulative delta of the session (resets at 18:00 New York = 23:00 UTC in winter)**
```csharp
public class SessionCvd : Indicator
{
    public SessionCvd() { Name = "Session CVD"; AddLineSeries("CVD", Color.Orange, 2); AddLineLevel(0); }
    protected override void OnUpdate(UpdateArgs args)
    {
        bool reset = Count == 1 || (Time().Hour == 23 && Time(1).Hour != 23);
        double prev = reset ? 0 : GetValue(1);
        double d = Delta();
        SetValue(double.IsNaN(prev) ? d : prev + (double.IsNaN(d) ? 0 : d));
    }
}
```
