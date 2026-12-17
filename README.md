<p align="center"><img src="docs/screenshots/01-multi-chart.png" width="900" alt="VD Replay"></p>

# VD Replay

**Free market replay for manual backtesting of futures and CFDs on Windows. Source available, non-commercial.**
Load your tick data, pick a date, press play and trade the market bar by bar (or tick by tick) as if it were live — with order-flow tools, volume profiles, a simulated broker and a trade journal. No account, no subscription, no telemetry.

> Status: stable (December 2026). Built with C# / .NET 10 / WPF. Windows 10 and 11.

## Highlights

- **Replay engine** — tick-accurate replay from 1× to 300×, step by tick or by candle, jump to any date/time, rewind (everything, including your trades, rolls back with the clock). Nothing after the replay time is ever visible — no look-ahead.
- **Charts** — any interval in minutes / hours / days, ETH or RTH sessions, several charts in free-floating windows and saved workspaces, synced crosshair, blind mode (dates hidden) and random start.
- **Order flow** — footprint (bid × ask, delta, volume, imbalances, stacked imbalances, POC / value area), Delta and Cumulative Delta panes, Big trades, Time statistics and Time histogram, order-book heatmap and DOM surface (with recorded level-2 data).
- **Volume analysis** — left / right / step / custom volume profiles, TPO (market profile), VWAP and custom VWAP, price levels (day open, previous day high/low and more), time separators.
- **Drawing tools** — dozens of tools (lines, Fibonacci, position / price targets, shapes, text, brush …) with magnet, on the price chart and in indicator panes.
- **Trading simulator** — market / limit / stop orders, SL / TP brackets, break-even, partial exits, commission and slippage, a risk-based trade panel, and an optional **prop-firm mode** (daily loss, trailing drawdown, consistency, profit target).
- **Journal & statistics** — automatic screenshots at entry and exit, notes per trade and per session, a dashboard with per-session statistics, export of every trade to `trades.json`.
- **Extensible** — write your own indicators in C# inside the app (live compile), and an optional **MCP server** so an AI assistant can read the chart and your trades, draw on the chart, fetch data and write indicators.
- **Looks the way you want** — dark, light and high-contrast themes, a theme editor for every color, per-indicator colors and visibility by interval.

See **[FEATURES.md](FEATURES.md)** for the full list and **[screenshots](#screenshots)** below.

## Getting data

> The format documents in `docs/` are currently in Polish.

VD Replay does not ship market data. You bring your own:

| Source | How |
|---|---|
| **Dukascopy (CFDs: indices, metals, FX)** | Built in: *Get data → Dukascopy*, choose the instrument and the date range. Downloads quotes; volume = tick count (no real traded volume, so footprint / delta are off for these). |
| **Futures tick data (CME etc.)** | *Get data → Import* your files in the format described in **[docs/DATA-FORMAT.md](docs/DATA-FORMAT.md)** (one Parquet file of ticks per UTC day plus an instrument JSON). |
| **Level-2 / order book (optional)** | Daily Parquet snapshots, format in **[docs/DEPTH-FORMAT.md](docs/DEPTH-FORMAT.md)**. Enables the heatmap and the DOM surface. |

Please respect the terms of use of the data provider you download from.

## Build and run

Requirements: Windows 10/11 x64 and the **.NET 10 SDK**.

```powershell
git clone https://github.com/Padrew0rglqhub/vd-replay.git
cd vd-replay
dotnet build VdReplay.slnx -c Release
.\src\VdReplay.App\bin\Release\net10.0-windows\VdReplay.App.exe
```

Run the tests with `dotnet test tests/VdReplay.Core.Tests`.

Your data, sessions and settings are stored in `%APPDATA%\VdReplay`. Start with `--data <folder>` to use another folder (handy for a portable copy).

## Custom indicators and AI

- **Indicators** — *Indicators → Custom → New*. The API is described in **[docs/INDICATOR-API.md](docs/INDICATOR-API.md)**. Code is compiled in the app and runs in a restricted sandbox (no file system, network, reflection or native code).
- **MCP server (optional, off by default)** — gives an AI client of your choice access to the chart, indicators, your trades and notes, drawing and data import (*Settings → AI & MCP*).
- **AI journal (optional, off by default)** — ask a model about a finished trade. Works with your own API key (Anthropic, OpenAI-compatible, local models via Ollama / LM Studio) or a local CLI. Nothing is sent anywhere unless you turn it on.

## Screenshots

| | |
|---|---|
| ![Footprint](docs/screenshots/02-footprint.png) | ![Volume profiles](docs/screenshots/03-volume-profiles.png) |
| ![Big trades](docs/screenshots/04-big-trades.png) | ![Time statistics](docs/screenshots/05-time-statistics.png) |
| ![TPO](docs/screenshots/06-tpo.png) | ![Trading simulator](docs/screenshots/07-trading-sim.png) |
| ![Indicator settings](docs/screenshots/08-indicator-settings.png) | ![Theme editor](docs/screenshots/09-theme-editor.png) |

## Updates

On startup the app makes one background request to the GitHub Releases page of this repository to see whether a newer version exists, and shows a small dismissible banner with a link if so. Nothing else is sent. To turn it off: *Settings → General → Check for updates on startup*. Release history: [CHANGELOG.md](CHANGELOG.md).

## License

[PolyForm Noncommercial 1.0.0](LICENSE) — free to use, study, modify and share for any **noncommercial** purpose (personal use, learning, research, hobby trading). Selling the app or a modified version, or using it in a commercial product or service, is not allowed. Icons: [Tabler Icons](https://tabler.io/icons) (MIT).

## Disclaimer

VD Replay is a backtesting and training tool. It does not connect to any broker and places no real orders. Nothing in it is financial advice; results in replay do not guarantee results in live trading. Not affiliated with any trading platform or data vendor mentioned here.
