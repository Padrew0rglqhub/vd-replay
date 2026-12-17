# Volume and tick charts: audit

Interval units `V` (a candle closes after N contracts) and `T` (after N trades). Stage A = core + basic chart. Stage B = features marked "later".
Legend: OK = works as is, CHANGED = adapted in stage A, OFF = safely disabled in stage A (stage B), N/A = makes no sense on a chart without fixed time per candle.

## Rules chosen

- Volume candles: a trade that crosses the limit is split. The missing part closes the candle, the excess opens the next one (several full candles if it is huge). Every closed V candle holds exactly N contracts, except the last one of a trading day.
- Tick candles: one trade = one tick; the candle closes with the N-th trade. Candle volume = sum of its trades.
- No candle crosses the trading-day boundary (18:00 NY, like day candles; in RTH mode the NY calendar day and only trades inside RTH). The last candle of a day is shorter, the first trade of a new day opens a new candle.
- A closed candle is complete at once; the next candle appears with the next trade (no empty candles).
- Open time = time of the first trade, close time = time of the last trade (microseconds, kept beside the candle array). `Candle.Time` = open time in seconds; several candles can share a second (times never decrease).
- History (stage B1): V/T candles are built per trading day (days are independent because no candle crosses 18:00 NY; in RTH mode a day is the NY calendar day, trades inside RTH only). A V/T chart starts with the current day up to the cursor plus at least 400 candles (or up to 8 days) of earlier days; scrolling left loads one older day at a time, with no day limit, down to the first tick file. Time candles are unchanged (all M1 history in memory from the start).
- Day cache: finished days are kept per (instrument, trading day, RTH/ETH, interval) in memory (LRU, 400 000 candles or 3 000 000 price levels, whichever comes first) and on disk in `<cache>/vt/<SYM>/<mode>_<interval>/<date>.vtc` (format version 2, source stamp = size and write time of the tick files, disk limit 400 MB, trimmed oldest first once per start). A day is cached only when its tick files are complete (a later tick day exists); the last archive day is always rebuilt. A changed tick file or a changed `TickCandleDayCache.FormatVersion` invalidates the entry. Bump `FormatVersion` whenever `TickCandleBuilder` changes its result.
- Without a replay session: the chart shows the latest tick day of the instrument and loads older days when scrolling left, exactly like in a session (same builder, same cache). With no tick files for the instrument it shows a note.

## Audit

Candle building
- `CandleBuilder`, `Aggregator`, `CandleLocator` (fixed buckets from M1): N/A for V/T. Not used; they refuse V/T. New `TickCandleBuilder` (incremental, one trade = O(1)); `ReplayEngine` feeds it tick by tick. The buffer keeps the days it holds (day table), takes older days on the front (`Prepend`) and keeps checkpoints every 8192 trades, so going back restores the nearest checkpoint and re-feeds only the trades between it and the cursor (no rebuild of the day).
- Replay (step tick, step candle, play, jump forward): CHANGED. Jump forward feeds every tick in between; step candle stops at the first trade of the next candle.
- Rewind, step back, seek back: CHANGED, older days stay in the buffer, only the current day is restored to the cursor from a checkpoint. Session reopen and interval change: the current day is rebuilt, earlier days come from the day cache. Hold-to-rewind (arrow key repeat): OK (measured below 1 ms per frame).
- Time candles: OK, untouched code path.

Time axis and grid
- Horizontal axis = candle index: OK (already index based).
- Axis labels from candle open time: CHANGED (seconds are added when labels are less than a minute apart; crosshair label shows seconds).
- Grid lines: OK (index based).
- Built-in day/week/month/session separators: OK (from candle open times).
- Custom time separators: CHANGED (line on the first candle opened at or after that moment).
- RTH/ETH sessions: CHANGED (builder handles both modes).
- Candle countdown: CHANGED, shows contracts or trades left ("312 left").
- Replay clock widget: OK (replay time).

Order flow and volume analysis
- Volume bars: OK. Time histogram and Time statistics: OK (stage C, see below).
- Footprint and footprint cluster view: OK (stage B2). The cells come from the order flow the builder keeps per candle (see below); the same settings as on time candles (step, imbalances, POC, value area, stacked imbalances, History). Footprint settings show a short note about split trades.
- Delta, CVD: OK (stage B2). Panes use the order flow of the candles (no M1 needed); CVD resets by the chosen rule using the candle open time (a candle that spans the reset moment belongs to the session it opened in; the oldest loaded day starts from zero until older days are loaded). Heatmap: OFF (later; needs the order book by time).
- Left/Right/Step profiles, custom profiles, VWAPs, custom VWAPs, History marks: OK (stage C). Tape (bar select): OFF (later); on V/T the TAPE button is the only Volume Analysis tool greyed with a tooltip.
- Big trades: OK (stage B2). The zones come from the trades in time (algorithm untouched: 5 s window, basis, ETH/RTH presets); each zone is mapped to the candle by binary search over the candle open times (`TickCandleBuilder.IndexAt`; a moment between two candles belongs to the earlier one). The visible time window is from the open of the first visible candle to the open of the one after the last. The 12 h zoom limit is the same as on time candles.
- TPO panel: N/A (own panel built from a time interval; not affected, V/T cannot be selected there).
- Price levels (previous high/low etc.): CHANGED (line starts at the first candle of the period).
- News markers: CHANGED (past events at the first candle after the event; upcoming events are not drawn).

Indicators and drawings
- User indicators (C#): OK on open/high/low/close/volume; buy/sell flow is empty on V/T (later).
- Drawings anchored in time: CHANGED, time <-> index is interpolated per candle (`TimeAxis` per-candle mode); approximate for points between two candles.
- Position boxes, orders, trades on chart: OK (by time to candle).

Sync and navigation
- Crosshair shared between charts: CHANGED (a V/T chart contains a moment until the next candle opens; others get the candle open time).
- Jump targets, scroll to last: OK (cursor based).

Persistence, MCP, AI
- Layout and session files: OK/CHANGED. The interval is stored as its label (`1000V`, `500T`); old files are unchanged; unknown intervals still fall back to 5m.
- Interval parsing: CHANGED (`V`/`T` units, 1 to 1 000 000; custom interval field and its hint accept them; `T` and `V` never convert to hours).
- MCP bars, footprint, indicator values: OFF for V/T with a clear message (bars default to 5m when the active chart is V/T and no interval is given).
- AI assistant context: OK (candles with their times; no "forming" mark on V/T).

## Order flow of V/T candles (stage B2)

- One pass: `TickCandleBuilder.Add(time, price, volume, aggressor)` feeds, next to the candle, a dense per-candle accumulator (`TickFlowAccumulator`: one slot per price tick, no dictionary, no sorting). A closed candle becomes an immutable `FootprintBar` (levels sorted by price, buy/sell per level, trade counts, biggest single trade, running-delta extremes); `BarAt(i)` returns it, for the forming candle a preview that is rebuilt only after a new trade.
- Split trades: a trade crossing the volume limit is cut; every part keeps the aggressor side of the trade and counts as one trade in the candle it lands in (so a split trade is counted in two candles; candle volume equals the sum of its level volumes). T candles: one trade = one tick, candle trades = N. A trade without aggressor adds to volume and trade counts only.
- Checkpoints (every 8192 trades) also hold the forming candle's order flow, so stepping back from a checkpoint gives exactly what a fresh build gives (tested for both V and T). Older days prepended from the cache keep their bars.
- Cache: `FormatVersion` 2; the order flow is stored after the candle arrays in a compact form (varints, price as a difference to the previous level). Old version 1 files are ignored and rebuilt. Memory is limited by price levels as well as by candles because a footprint day weighs far more than a plain day.
- Delta/CVD: `DeltaSeries.ComputeTick`; footprint: `FootprintFeed.Get(..., vt)` (step > 1 re-bins on demand); the chart takes the builder of its replay session or of its preview engine.
- Not done on V/T: tape/bar select, order book heatmap, MCP (profiles, VWAP, time statistics and histogram: stage C below).

## Volume analysis tools on V/T (stage C)

- Source of data: the order flow of the candles (`FootprintFeed.RangeTick(builder, i0, i1)` merges the `FootprintBar`s of candles i0..i1 into one price-level bar; a trade split at the volume limit counts in both candles with its part of the volume, trade counts therefore include it twice). Time statistics and the histogram read the same candle bars as the footprint (`FootprintFeed.Get(..., vt)`), cumulative delta in the statistics comes from `DeltaSeries.ComputeTick`.
- Periods stay time based, as on time charts: Left/Right periods (15 minutes, Today, Current week, Current session, ...), Step profile periods and sessions, VWAP periods, custom objects and History are computed from the trade time (candle open time, whole seconds, trading day 18:00 NY) and mapped to candles by binary search; a candle belongs to a period when it opened inside it. Reference = open of the last candle (+1 s). In a replay this is never later than the cursor. Visible range = exactly the visible candles.
- VWAP: `VaVwap.Compute` is index based and needed no change (candle volume as weight, price by Price type, restart at the period start from the candle time, Rolling = last N candles).
- Custom profile / Custom VWAP objects keep their edges as time in seconds (settings format unchanged). On V/T several candles can open in the same second, so an edge snaps to whole seconds and candles opened in the edge second are inside; the default right edge of a new custom VWAP is 30 candles after the anchor.
- Limit: a profile or VWAP covers only the candles loaded in the chart (the day of the cursor plus history loaded by scrolling left), not the whole tick archive. Example: "Current week" on a freshly opened V/T chart is the loaded part of the week.
- Cache: closed ranges are kept by (open time of the first candle, number of candles) and extended incrementally when a candle closes (adds one candle instead of re-merging the range); the forming candle is added per frame and the result is reused until a new trade arrives.
- Still off: tape (bar select, T&S), heatmap, MCP.

## Left for stage B

Tape, heatmap, MCP bars/footprint, (done in B2: footprint/cluster view, Delta/CVD, Big trades; done in B1: on-demand history, per-day cache, fast rewind and hold-to-rewind, V/T outside a replay session).

## Measurements (stage B1)

MNQ ticks from the archive, ETH, Release build, one of the largest days (2025-04-07, about 0.5 M trades), tick files cold unless noted.
- Reading the two tick files of that trading day: 0.65 to 0.9 s (parquet, the dominant cost). Building 1000V or 500T from ticks already in memory: 30 to 35 ms warm, about 225 ms on the first call after start (JIT); 3 529 candles (1000V), 4 657 (500T).
- First open of a V/T chart (replay, cursor 2025-04-08 15:00Z): 1.6 to 1.8 s with cold ticks and cold cache; before B1 the same open took 2.6 s (1000V) and 4.1 s (500T). With the history days on disk the open is about 1.5 s (it is dominated by reading the tick files of the cursor day, which is never cached).
- Loading the next older day when scrolling left: 0.3 to 0.6 s on a cold cache (one tick file per day), 0.2 to 0.5 ms from the disk or memory cache.
- Step back one candle: 0.1 ms (was 70 to 80 ms); one hold-to-rewind frame (0.5 s of market time): 0.1 ms (was about 30 ms in the first B1 version without checkpoints). Interval switch back to the same interval at the same spot: about 30 ms (earlier days from memory).
- Time candles: code path untouched (the V/T engine branch is skipped for time intervals).

## Measurements (stage B2)

Same machine and day as above, Release. The day 2025-04-07 ETH holds 2.33 M trades in the trading-day window (the "0.5 M" above counted only one file).
- Building one day from ticks in memory: 1000V without order flow 35 ms, with order flow 80 ms (median 85 ms); 500T without 30 ms (best run, the median was disturbed by the garbage collector), with 80 ms (median 89 ms). The first version with a dictionary per candle took 185 ms; the dense accumulator halved it.
- That day has 3 529 candles of 1000V with 405 789 price levels (115 per candle) and 4 657 candles of 500T with 459 313 levels (99 per candle). In memory: about 13 MB (1000V) and 15 MB (500T) per day, against well under 1 MB without order flow. The cache keeps at most 3 M levels (about 100 MB).
- On disk: 3.4 MB (1000V) and 3.9 MB (500T) for this day (12.7 and 14.5 MB with raw structs, before the compact form); reading it back 46 to 51 ms (was 0.2 to 0.5 ms without order flow). Typical days are several times smaller.
- Drawing (preview, `--set vt`, bench render, median of 6 frames after warm-up): zoomed out to 160 candles with footprint + Delta + CVD + Big trades 1.4 to 3.4 ms on 1000V and 500T against 1.4 ms on 1m; at 35 candles 1.0 to 1.2 ms on all three. Stepping back in a replay: 0.17 ms median (1000V), unchanged.
- Scripted: `--set vt` adds `VtFlow-*.png` (footprint+delta+CVD close up, zoomed out, mid zoom, Big trades, cluster view; 1m reference), `TickFlowTests` (order flow equals the sum of trades incl. split trades, delta/CVD, rewind from checkpoints, cache format 2, zone to candle mapping) and `VtRealDataTests.Measure_Order_Flow_Build_Memory_And_Disk`.
Scripted check: `--set vt` in the snapshot mode (preview and session, both intervals) and `VtRealDataTests` (skipped without the archive).

## Measurements (stage C)

Same machine and day (MNQ 2025-04-07 ETH), Release. Whole-day profile of 3 529 candles (1000V) / 4 657 candles (500T), 7 615 price levels: first merge 23 to 33 ms (one day of candles, then cached), one more closed candle 2 to 4 ms (incremental), repeated frame without a new trade 0.00 ms; a frame with a new trade in a replay adds one merge of the cached range with the forming candle (about 2 ms for a whole-day range). Drawing (preview, `--set vt`, `VtVa-*.png`, median of 6 frames): profiles (visible range + Today + Step + custom profile) 120 candles 3.8 ms on 1000V, 7.7 ms on 500T, 3.9 ms on 1m; VWAPs (day, rolling 30, custom) 160 candles 2.2 / 1.9 / 2.3 ms; Time statistics (5 rows incl. CVD) + Time histogram 60 candles 1.6 / 2.2 / 1.9 ms. Scripted: `TickRangeTests` (range = sum of all trades incl. split ones and delta extremes across candles, incremental equals fresh, forming candle, VWAP restart at the trading day), `VtRealDataTests.Measure_Range_Profile_Of_A_Whole_Day`, snapshots `VtVa-{1000V,500T,1m}-{profiles,vwap,stats-histogram}.png`.
