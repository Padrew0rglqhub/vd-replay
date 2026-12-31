# VD Replay — features

A full list of what the app does. For build instructions and data sources see the [README](README.md).

## Replay

- Tick-by-tick replay built from raw ticks; candles, footprint, profiles and delta are computed from the same ticks.
- Speeds from 1× to 300×, play / pause, step one tick or one candle, *Jump* to any date and time.
- **Rewind**: move the clock back and everything follows — charts, indicators, orders, positions and statistics.
- **No look-ahead**: nothing after the replay time is ever drawn or returned (also through the MCP server).
- One clock for all charts and symbols; a floating replay bar you can place anywhere.
- **Blind mode** hides dates everywhere on screen; **random start** picks an unknown day for you.
- Sessions: create, open and delete replay sessions, each with its own trades, notes and layout; session presets.

## Charts and workspace

- Any interval in minutes, hours or days (presets and custom, e.g. 90m, 2h, 3D); ETH or RTH sessions.
- Several charts, each with its own symbol, interval and tools, in free-floating windows with snapping and Windows Snap Layouts; charts can be detached to other monitors.
- Workspaces: a built-in *Default*, your own named workspaces, switch in one click.
- Synced crosshair between charts, time zone of your choice, price scale and pane scale dragging, auto scale.
- Candle style per chart: body, borders and wick, each with its own up / down color.
- Time separators (year, month, week, day, hour, sessions such as Asia / London / New York) and price levels (day open, day high / low / middle, previous day, week and month levels) with labels.
- Context menu: replay to this date, buy / sell at price, hide trade marks.

## Order flow and volume analysis

- **Footprint** (cluster): bid × ask, volume, delta, trades; imbalances (diagonal, three thresholds), stacked imbalances, POC and value area per candle; smooth switch to plain candles when zoomed out.
- **Delta** and **Cumulative delta** panes; CVD reset by trading day, RTH open or never, optional moving average.
- **Big trades** (aggressive volume clusters): size threshold, time window, side, filters by delta and size, circle / square / triangle / area markers, tooltips and sound alerts.
- **Profile levels** (indicator, add it from Indicators): previous / current day and week, last-N-days composite and cash / overnight / custom session profiles with POC, value area, strongest HVN / LVN and naked POCs; histograms in the session or docked right, merged labels with distance from price; replay-safe (nothing after T).
- **Flow map** (indicator, add it from Indicators): fixed strip at the right edge with the Globex or cash-session delta/volume profile (VAH / POC / VAL, delta outlier groups with trapped marks and the candles that built them), level lines and merged tags (previous day / week, overnight, initial balances, opening ranges, opens, session VWAPs, plan levels) and star-scored zones (support / resistance / in); New York time with DST, replay-safe (nothing after T), time charts. Also: tape marks at starred zones (EXH / FLIP / DIV / ABS on a closed bar that reaches the zone and closes back out, far-edge rule for wide and single-print zones, sound on a new mark during playback), strength meter, strong-flip diamonds with a paper result on click, and a plan coach (Wait / Go / Hold / Off plan / Done on 5-minute closes for the replay's trading day; reads your replay trades, never places or changes orders).
- **Order bubbles** (single large orders): bubbles at the order's VWAP price sized by contracts, absorption detection (ring with a cross), level lines for the largest, newest highlighted in a replay, three styles.
- **Volume profiles**: left and right session profiles, step profiles (by period), custom profile and custom range; POC, value area, labels.
- **TPO** (market profile): letters or boxes, split / merge, POC, value area, initial balance, single prints, statistics table, delta and volume per profile.
- **VWAP** and custom VWAP.
- **Time statistics** table under the candles (trades, volume, buy / sell volume and %, delta, delta %, min / max delta, cumulative delta, average size, largest trade …) with color intensity per row; drag its edge to make rows and text bigger.
- **Time histogram** of volume or delta.
- **Order-book heatmap** and **DOM surface** panel, DOM with bid / ask size (needs recorded level-2 data).
- Time & Sales tape panel.

## Indicators

- Built-in: Volume, Delta, Cumulative delta, Heatmap, Profile levels, Flow map (both described under Order flow and volume analysis).
- Settings window per indicator: **Inputs** (parameters and colors) and **Visibility** (show only on chosen minute / hour / day intervals); reset or save as default; cancel restores everything.
- **Custom indicators in C#**: write, compile and run inside the app, inputs and line colors in the settings window, price-chart or own pane.

## Drawing

- Lines, rays, trend angle, channels, Fibonacci retracement / extension / time tools, pitchfork, shapes, text, notes, brush and marker, price range / date range, long / short position tools and more.
- Magnet with adjustable strength, handles on every shape, drawings on the price chart and in indicator panes, floating drawing toolbar.

## Trading simulator

- Market, limit and stop orders, SL / TP brackets (several targets), break-even, partial close, reverse, flatten.
- Trade panel with risk in money or percent, position sizing from the stop distance, confirmations (optional).
- Commission and slippage per contract.
- **Prop-firm mode**: account size, profit target, maximum loss (static, intraday trailing or end-of-day trailing), daily loss limit, consistency rule, minimum trading days, maximum contracts, trading hours; your own saved templates.
- Trade history bar, trade marks on the chart.

## Journal and statistics

- Automatic screenshots at every entry and exit (all chart windows), manual screenshots.
- Notes per trade and per session.
- Dashboard: statistics per session and across sessions.
- Every trade exported to `trades.json` in the session folder (for your own analysis).

## Data

- Built-in **Dukascopy** download (indices, metals, FX as CFD quotes); update and remove instruments.
- Import of your own tick files (Parquet / CSV), single files or whole folders; formats in `docs/`.
- Optional level-2 (order book) data for the heatmap and the DOM surface.

## AI (optional, off by default)

- **MCP server**: chart bars, footprint, profiles, levels, indicators, trades, notes, screenshots, drawing on the chart, data import and custom indicators — for any MCP-capable AI client.
- **AI journal**: discuss a finished trade with a model of your choice (your own API key: Anthropic or any OpenAI-compatible endpoint, local models via Ollama / LM Studio, or a local CLI).

## Look and feel

- Dark, light and high-contrast themes; theme editor for every color with live preview; import / export themes.
- Color picker with palette, recent colors, custom color and opacity.
- Settings window with search; keyboard shortcuts.
