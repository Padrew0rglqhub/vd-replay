# Format danych rynku — VD Replay

Ten opis jest dla ludzi z własnymi danymi i dla AI, które dodaje dane przez MCP.
Apka czyta **ticki** (plik parquet na dobę UTC) i z nich sama buduje świece, footprint, profil, deltę i replay.
Księga zleceń (heatmapa, L2) ma osobny opis: [DEPTH-FORMAT.md](DEPTH-FORMAT.md).

Chcesz tylko zobaczyć footprint i deltę na prawdziwych danych? **Get data → Load demo data (BTCUSDT, 1 week)** pobiera tydzień transakcji BTC/USDT
z publicznego archiwum (strona agresora z pola `is_buyer_maker`: `true` = agresor sprzedaje → `S`), 1 kontrakt = 0,001 BTC, rodzaj `trades`.

Najprościej: **Get data → Dukascopy** (darmowe dane CFD/FX/spot) albo **Get data → Import file** (Twój CSV/parquet).
Ręcznie: pliki jak niżej + JSON instrumentu.

## Gdzie leżą pliki

```
<data>/instruments/<NAZWA>.json            ← definicja instrumentu (jeden plik = jeden instrument)
<data>/tiki/<NAZWA>/YYYY-MM-DD.parquet     ← ticki jednej doby UTC (00:00–24:00 UTC)
<data>/cache/<NAZWA>.m1 (+ stan)           ← cache świec M1 — buduje go apka, nie ruszaj
```

- `<data>` to folder danych apki: domyślnie `%APPDATA%/VdReplay`, albo argument `--data <folder>`.
- Folder ticków można przenieść gdzie indziej polem `dataDir` w JSON (ścieżka pełna albo względna do `<data>`).
- Nazwa pliku dnia musi mieć dokładnie postać `YYYY-MM-DD.parquet`. Pliki zaczynające się od `_` są pomijane.
- Wbudowane instrumenty NQ / ES / MGC czytają archiwum CME autora (`<archiwum>/tiki/MNQ|ES|MGC`, domyślnie `C:/vdreplay-test-data`,
  tylko jeśli ten folder istnieje — inaczej `<data>`). Do nich się nie importuje; własne dane zawsze pod własną nazwą.

## Plik ticków dnia (parquet)

Jeden wiersz = jeden tick (transakcja albo zmiana kwotowania). Dokładnie to czyta `Data/ParquetReaders.ReadTicks`:

| kolumna | typ parquet | wymagana | znaczenie |
|---|---|---|---|
| `czas` | timestamp (µs; ns/ms też działa), **UTC** | tak | czas ticka; timestamp bez strefy też jest traktowany jako UTC |
| `cena` | double | tak | cena transakcji; przy kwotowaniach **bid** (patrz niżej) |
| `wolumen` | int64 | tak | wolumen ticka; przy kwotowaniach `1` (wolumen = liczba ticków) |
| `agresor` | string (może być słownik / null) | nie | `K` = kupno po ask, `S` = sprzedaż po bid, inne / brak = nieznany |
| `bid`, `ask` | double | nie | kwotowania (zapisuje je import i Dukascopy); apka na razie ich nie czyta |

- Nazwy kolumn są **polskie i dokładne** (`czas`, `cena`, `wolumen`, `agresor`) — inne kolumny są ignorowane.
- Wiersze powinny być posortowane po czasie (apka posortuje nieposortowany plik stabilnie, ale import odrzuca nieposortowane źródło).
- Plik na **dobę UTC**: tick z 23:59:59 UTC idzie do pliku tego dnia, z 00:00:00 UTC — do następnego.
  Dzień handlowy (od 18:00 Nowego Jorku), sesje RTH/ETH i przerwy weekendowe apka liczy sama z czasu ticków.
- Plik dnia może być dopisywany / podmieniany: apka przebudowuje cache tego dnia, gdy zmieni się rozmiar pliku.

### Trades a quotes — co działa

| | `trades` (CME, z agresorem) | `quotes` (bid/ask, np. Dukascopy, CFD, FX) |
|---|---|---|
| świece, wolumen, profil, VA, TPO, VWAP, replay, SIM, prop-sim | tak | tak (wolumen = liczba ticków) |
| footprint, delta, CVD, power trades | tak | **wyłączone** z napisem „No trade data · quotes feed” |
| heatmapa / DOM | z danymi księgi | z danymi księgi (DEPTH-FORMAT.md) |

Decyzja: przy kwotowaniach nie zgadujemy kupna/sprzedaży regułą ticka — delta z takiej reguły wyglądałaby jak prawdziwa, a nią nie jest.
Uczciwiej pokazać, że tych danych nie ma.

## Jak apka buduje cache M1

1. Lista plików `YYYY-MM-DD.parquet` w folderze instrumentu (rosnąco po nazwie).
2. Każdy nowy albo zmieniony (inny rozmiar) dzień jest czytany w całości, ticki układane po czasie,
   a z nich powstają minuty: open/high/low/close, wolumen (suma `wolumen`), kupno/sprzedaż (wolumen z agresorem `K`/`S`) i ekstrema delty.
3. Minuty trafiają do `<data>/cache/<NAZWA>.m1` (dopisywanie na końcu; przy dniu wstawionym wcześniej — pełne scalenie). Stan budowy obok.
4. Wyższe interwały, sesje i replay liczone są z M1 i z ticków dnia (czytanych leniwie, najwyżej kilka dni w pamięci).

## JSON instrumentu

`<data>/instruments/XAUUSD.json`:

```json
{
  "name": "XAUUSD",
  "description": "Gold spot (Dukascopy)",
  "dataDir": "tiki/XAUUSD",
  "tickSize": 0.01,
  "pointValue": 100,
  "currency": "USD",
  "rthOpen": "08:20",
  "rthClose": "13:30",
  "sessionTimeZone": "America/New_York",
  "allDay": false,
  "commission": 0,
  "dataKind": "quotes",
  "source": "dukascopy:XAUUSD"
}
```

| pole | znaczenie |
|---|---|
| `name` | nazwa w apce i w folderach: 1–16 znaków, litery, cyfry, `.` `_` `-`; nie może być NQ, MNQ, ES, MES, MGC, GC |
| `description` | opis (opcjonalnie) |
| `dataDir` | folder plików dnia; brak = `tiki/<name>` w `<data>` |
| `tickSize` | krok ceny (> 0) |
| `pointValue` | pieniądze za ruch ceny o 1,0 na 1 kontrakt / lot (SIM liczy P/L i ryzyko z tego); wartość ticka = `tickSize × pointValue` |
| `currency` | waluta `pointValue` (opis; konto SIM liczy w tej samej jednostce) |
| `rthOpen`, `rthClose`, `sessionTimeZone` | sesja RTH „HH:mm” w danej strefie (IANA albo Windows). Zegar sesji apki chodzi w czasie Nowego Jorku: inna strefa jest przeliczana przesunięciem ze stycznia, więc w tygodniach, gdy USA i Europa zmieniają czas w różne dni, sesja jest przesunięta o godzinę |
| `allDay` | `true` = sesja całodobowa (RTH = cała doba; FX, krypto) |
| `commission` | prowizja za kontrakt i stronę, gdy konto SIM ma prowizję 0 |
| `dataKind` | `trades` albo `quotes` (brak = `trades`) |
| `source` | skąd dane (informacyjnie) |

Zły plik JSON nie blokuje apki: jest pomijany, a błąd widać w oknie Get data (i w logu).

## Import pliku (Get data → Import file, MCP `vdr_data_import`)

- CSV (separator `,` `;` albo tabulator, kropka dziesiętna, pierwszy wiersz = nagłówek) albo parquet.
- Kolumny rozpoznawane po nazwie (wielkość liter bez znaczenia):
  - czas: `czas`, `time`, `timestamp`, `ts`, `datetime`, `date_time`, `ts_event`, `gmt time`, `utc` — albo osobne `date` + `time`;
  - cena: `cena`, `price`, `last`, `last_price`, `trade_price` — albo `bid` + `ask` (wtedy cena = bid, opcja `mid`);
  - wolumen: `wolumen`, `volume`, `size`, `qty`, `quantity`, `vol` (brak = 1 na tick);
  - agresor: `agresor`, `aggressor`, `side`, `aggressor_side`: `K` / `B` / `buy` / `1` = kupno, `S` / `A` / `sell` / `-1` = sprzedaż.
- Czas: liczba = epoka (s / ms / µs / ns rozpoznane po wielkości), tekst ISO (`2026-08-18 14:30:00.123`, `…T…Z`, `+02:00`),
  `2026.08.18 14:30:00.123`, `20260818 14:30:00`. Bez strefy = UTC albo strefa wybrana przy imporcie.
- Walidacja odrzuca cały plik (nic nie zapisuje) przy: złym czasie, czasie poza 1990…dziś, wierszach nieposortowanych po czasie,
  cenie ≤ 0, ujemnym wolumenie, braku kolumny czasu/ceny. Komunikat podaje numer wiersza.
- Raport: liczba ticków, dni, zakres (UTC), ostrzeżenia (brak wolumenu, brak agresora, bid > ask, ticki w sobotę = podejrzana strefa, podmienione dni).
- Brak agresora → nowy instrument dostaje `dataKind: quotes`. Tick size 0 → podpowiedź z najmniejszego kroku cen.
- Plik źródłowy nie jest zmieniany ani kasowany.

## Dukascopy (Get data → Dukascopy, MCP `vdr_dukascopy_fetch`)

- Feed: `https://datafeed.dukascopy.com/datafeed/{SYM}/{YYYY}/{MM-1}/{DD}/{HH}h_ticks.bi5` — **miesiąc liczony od 0**, godzina UTC.
- Plik `.bi5` = LZMA („alone”: 5 B właściwości, 8 B długości) → rekordy po 20 B big-endian:
  `uint32` ms od początku godziny, `uint32` ask, `uint32` bid, `float32` wolumen ask, `float32` wolumen bid. Pusta godzina (weekend) = plik 0 B.
- Cena = liczba × mnożnik symbolu: `0.001` dla złota, srebra, ropy i indeksów, `0.00001` dla par FX, `0.001` dla par z JPY, `0.1` dla BTC.
  Każdy pobrany dzień przechodzi kontrolę zakresu ceny symbolu — zła skala zatrzymuje pobieranie i nic nie zapisuje.
- Lista w apce (nazwa w apce ← nazwa w feedzie): NAS100 ← USATECHIDXUSD, US500 ← USA500IDXUSD, US30 ← USA30IDXUSD, GER40 ← DEUIDXEUR,
  XAUUSD, XAGUSD, WTI ← LIGHTCMDUSD, BRENT ← BRENTCMDUSD, EURUSD, GBPUSD, USDJPY, USDCHF, AUDUSD, USDCAD, BTCUSD.
- Zapis do formatu apki: plik na dobę UTC, `cena` = **bid**, `wolumen` = 1 na tick (wolumen = liczba zmian kwotowania; wolumeny z feedu są
  płynnością kwotowania, nie obrotem), `agresor` pusty, dodatkowo `bid` i `ask`. JSON instrumentu zakładany sam (`dataKind: quotes`, sesje jak w tabeli w kodzie: indeksy USA 09:30–16:00 NY,
  DAX 09:00–17:30 Frankfurt, złoto 08:20–13:30 NY, ropa 09:00–14:30 NY, FX i BTC całodobowo).
- Grzecznie dla serwera: najwyżej 3 zapytania naraz, ponawianie przy 503/429/5xx i zerwanym połączeniu co 1, 2, 4, 8, 16 s, User-Agent `VdReplay/1.0`, żadnych danych usera.
  Serwer często odpowiada 503 — to normalne, pobieranie czeka i ponawia.
- Pobieranie startuje **tylko** po kliknięciu „Download” (albo przez MCP z włączonym zapisem). Gotowe dni i dni bez ticków (lista `_dukascopy-empty-days.txt`) nie są pobierane drugi raz,
  dzisiejszy (niepełny) dzień jest pomijany. „Stop” zostawia gotowe dni — ponowne „Download” wznawia.

## Przykład: CSV z tickami → parquet apki + JSON (Python)

```python
import json, pathlib
import pandas as pd

DATA = pathlib.Path.home() / "AppData/Roaming/VdReplay"      # <data> apki
NAME = "XAUUSD"

# CSV: time (UTC), bid, ask — np. eksport z platformy
df = pd.read_csv("C:/moje-dane/xauusd_ticks.csv")
df["czas"] = pd.to_datetime(df["time"], utc=True)              # czas MUSI być UTC
df = df.sort_values("czas", kind="stable")
out = pd.DataFrame({
    "czas": df["czas"].dt.as_unit("us"),
    "cena": df["bid"].astype("float64"),                        # kwotowania: cena = bid
    "wolumen": 1,                                               # wolumen = liczba ticków
    "agresor": pd.Series([None] * len(df), dtype="string"),    # brak agresora (quotes)
})
folder = DATA / "tiki" / NAME
folder.mkdir(parents=True, exist_ok=True)
for day, part in out.groupby(out["czas"].dt.strftime("%Y-%m-%d")):   # plik na dobę UTC
    part.to_parquet(folder / f"{day}.parquet", index=False)

(DATA / "instruments").mkdir(exist_ok=True)
(DATA / "instruments" / f"{NAME}.json").write_text(json.dumps({
    "name": NAME, "tickSize": 0.01, "pointValue": 100, "currency": "USD",
    "rthOpen": "08:20", "rthClose": "13:30", "sessionTimeZone": "America/New_York",
    "dataKind": "quotes", "source": "own csv",
}, indent=2))
```

Dane z transakcjami (CME itp.): `cena` = cena transakcji, `wolumen` = kontrakty, `agresor` = `"K"` / `"S"`, `"dataKind": "trades"`.
Po zapisaniu plików: restart apki albo Get data (lista odświeża się przy otwarciu), potem wybór instrumentu w Watchlist / New session.

## Dla AI (MCP)

- `vdr_data_format` (odczyt, zawsze): skrót tego opisu, listy nazw kolumn importu i symboli Dukascopy; `full=true` = cały ten plik.
- `vdr_status` → `instruments`: każdy instrument z rodzajem danych (`trades`/`quotes`), tickiem, wartością punktu i dniami plików; `download` = stan pobierania.
- Za przełącznikiem **„Allow AI to write notes, drawings and data”** (⚙ AI, domyślnie wyłączony):
  - `vdr_instrument_add` — JSON instrumentu z walidacją (wbudowanych nie da się nadpisać; istniejący tylko z `replace=true`);
  - `vdr_data_import` — wskazany plik CSV/parquet z dysku (pełna ścieżka) → walidacja → pliki dnia; `check_only=true` tylko sprawdza; raport: dni, zakres, ticki, ostrzeżenia, błędy;
  - `vdr_dukascopy_fetch` — symbol + zakres dni (najwyżej 31), pobieranie w tle; postęp w `vdr_status`.
- `vdr_footprint` dla instrumentu `quotes` zwraca błąd „no footprint” zamiast pustych komórek.
