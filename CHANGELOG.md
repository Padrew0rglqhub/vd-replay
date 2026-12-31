# Changelog

All notable changes to VD Replay are listed here, newest first.

## 1.2.0 - 2026-12-31

Three new order-flow tools. All of them work in a replay with trades up to the cursor only, so nothing from the future leaks in.

### Order bubbles (volume-analysis toolbar, next to Big trades)
- Every large single order is drawn as a bubble at its average price: a run of same-side trades a few milliseconds apart counts as one order. Bubble size follows the contracts.
- Absorption: if price does not move at least 4 ticks in the aggressor's direction within 10 seconds, the order is drawn as a ring with a cross (passive liquidity soaked it up).
- Level lines and labels for the largest bubbles on screen, a white ring on the newest ones, Glossy / Flat / Ring styles.
- Defaults: 200 contracts minimum, 4 hours of history. Works on time and volume/tick charts.

### Profile levels (Indicators)
- Volume profiles of the previous and current day and week, a composite of the last N days, and the cash, overnight and one custom session.
- Each profile gives POC, VAH/VAL, a shaded value area and only the strongest HVNs and LVNs, plus naked POCs from earlier days.
- Optional histograms inside each session and a composite docked to the right edge with a shape badge (P / b / D).
- One label per price: close levels merge ("pd VAH · w POC"), levels near the price light up. Looks good with zero configuration.

### Flow map (Indicators)
- A strip at the right edge with the delta-over-volume profile of the Globex or the cash session: VAH / POC / VAL and delta outlier groups (T = trapped), with dots on the candles that built them.
- Levels: previous day and week O/H/L/C and value, this week's value, overnight high/low and value, Asia / London / NY initial balances and opening ranges, session opens, session VWAPs, and your own plan levels.
- Zones scored with stars (profile structure, value edges, extremes, order-flow groups, holds), tagged S / R / IN.
- Tape marks (exhaustion, delta flip, CVD divergence, absorption) when a closed 1-minute bar tests a starred zone and closes back out, with an optional sound.
- Strength meter for the last closed bars, strong-flip diamonds (09:30-12:00 ET) with a paper result on click, and a plan coach (Wait / Go / Hold / Off plan / Done on 5-minute closes) that reads your replay trades and never places an order.
- New York time with daylight saving is handled automatically. Time charts only; point-based defaults are tuned for NQ / MNQ.

## 1.1.0 - 2026-12-17

- Volume and tick charts (1000V, 500T...): Left/Right/Step profiles and custom profiles, VWAPs (with deviation bands) and custom VWAPs, Time statistics and Time histogram now work like on time charts. Everything is built from the candles loaded in the chart (the axis is the candle index; periods such as Today or 1 hour are taken from the trade time of each candle), so a period reaches only as far back as the history you have loaded by scrolling left. Only the tape (bar select) stays off.
- First-run tour, in two parts. Part 1 on the dashboard: New session, Platform settings, your trader profile and statistics, the session list, and where to add your own data (the app opens Platform settings > Data). Part 2 on a real chart: after part 1 the app loads the BTC demo week (downloading it if needed, started in the background as soon as the tour begins), opens a demo session with a trade panel and walks through the trade panel, drawing tools, menus, chart header buttons, replay controls and trade history. Works on wide and narrow screens. Run it again from Help > Show tour.
- Adding a custom interval: the "+" window now has buttons for Minutes / Hours / Days / Volume / Ticks and a number field, instead of typing codes like 100T.
- Import: the instrument name always comes from the imported files (file name or folder name for day files), never from the chart that happens to be open.
- Built-in instruments: MNQ, ES and MGC are listed only when your archive has data for them, so a fresh install starts without empty charts. Names like MNQ, NQ, MES, ES, MGC and GC are no longer reserved; importing data with these names fills in ready CME settings (tick size, point value, regular trading hours in New York time), which you can still change.
- Demo data with buy/sell side: Get data > "Load demo data (BTCUSDT, 1 week)" (also a button in the tour) downloads the last full Monday-Sunday of real BTC/USDT trades from the public Binance data archive, one day at a time with retries, a progress bar and Stop, and converts it to trade ticks with the aggressor side, so footprint, delta and CVD work. About 75 MB and a minute; nothing is downloaded until you click. 1 lot = 0.001 BTC.
- Trade panel: clicking the active LONG/SHORT again cancels the proposal.
- Trade panel: R:R updates live while dragging entry, stop loss and take profit.
- Delta/CVD panes keep autoscale when scrolling horizontally.
- Left/Right profile: new "Current session" period.
- Big trades: zones now use a fixed time window like professional platforms; far fewer stacked zones.
- Big trades: named presets (e.g. "MNQ ETH", "MGC") replace the numbered instances as the thing you pick. A preset is assigned to an instrument and/or a session part, and loads by itself when a chart opens or its instrument changes; a default preset is used when nothing fits. ETH/RTH here is the time of day of the trades (RTH = the instrument's regular hours, ETH = everything outside them), not the chart mode: one chart uses two presets at once, e.g. big trades from 300 in ETH and from 500 in RTH, each zone judged by the settings of the part where it starts. The quick window shows both active presets and lets you pick each part by hand. Your current setup becomes the default preset on first start.
- The built-in Nasdaq instrument is now labelled MNQ, matching its micro-contract data; saved layouts with NQ still open.
- Candle countdown: the price axis label shows the time left to the close of the current candle (mm:ss, hh:mm:ss for hour and day candles), driven by the replay time. Toggle in Chart settings > Overlays (on by default).
- Replay clock widget: optional small clock on the chart showing the replay date and time in the chart time zone. Chart settings > Overlays: on/off (off by default), corner, 24 h / 12 h, font size.
- Jump menu: your own jump targets (name, time of day, time zone). Each jumps to the next occurrence of that time (Mon-Fri in its zone, summer time included). Starts with London open, New York open and Silver Bullet AM; change them in Jump > Edit targets...
- Custom time separators: vertical lines at a time of day in any time zone (with summer time), on chosen weekdays, with name label, color, style and width. Chart settings > Time separators > Custom separators. Shown on minute and hour charts.
- Volume and tick candles: add a custom interval such as 1000V (a candle closes after 1000 contracts) or 500T (after 500 trades), next to 90m / 2h / 2D. A trade that crosses the volume limit is split, so every closed volume candle holds exactly N contracts; no candle crosses the 18:00 NY trading-day boundary. The time axis labels come from the opening time of each candle, the price axis shows how many contracts or trades are left ("312 left"), and the layout saves and restores the interval. The order book heatmap, the tape and TPO are not available on these charts yet (greyed out with a note); the rest works as on time candles. Full history: scrolling left loads older trading days on demand (no day limit, down to the start of the tick archive), rewinding, seeking and switching the interval rebuild only the current day, and holding the left arrow to rewind is smooth. Finished days are cached (in memory and on disk, per instrument, day, RTH/ETH and interval), so reopening a chart is fast. Without a replay session the chart shows the latest tick day and loads older ones the same way.
- Volume and tick candles: order flow. Footprint (including the cluster view), the Delta and Cumulative delta panes and Big trades now work on V/T charts, in a replay session and outside it. Every candle keeps its own bid/ask volume per price level, collected in the same single pass over the ticks that builds the candles; a trade split at the volume limit counts in both candles on the same side. In a replay the forming candle grows trade by trade in the footprint and the delta, and stepping back gives exactly what building from scratch gives. Big trades zones are placed on the candle in which they happened. The tape and the order book heatmap stay off on V/T charts for now. Cached V/T days are rebuilt once (they now carry the order flow; about 3.4 MB per large day on disk).

## 1.0.1 - 2026-12-12

- New README screenshots.
- TPO: dragging the price scale zooms (hold Ctrl to zoom in steps).
- Volume Analysis toolbar is visible by default.
- License changed to PolyForm Noncommercial 1.0.0. Versions published earlier remain under MIT for those who downloaded them.

## 1.0.0 - 2026-12-11

- First public release.
