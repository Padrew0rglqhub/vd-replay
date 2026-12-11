# Format danych księgi (order book / level 2) — VD Replay

Heatmapa księgi na wykresie, kolumny Bid size / Ask size w DOM i narzędzie MCP `vdr_depth` czytają ten sam format.
Jest to dokładnie format nagrywarki księgi Kacpra, więc jego pliki działają bez konwersji.

## Gdzie leżą pliki

```
<folder>/<SYMBOL>/YYYY-MM-DD.parquet          ← jeden plik = jedna doba UTC (00:00–24:00 UTC)
<folder>/<SYMBOL>/YYYY-MM-DD-przerwy.txt      ← opcjonalnie: luki w nagraniu (albo YYYY-MM-DD-gaps.txt)
```

- `<SYMBOL>` to nazwa danych instrumentu, ta sama co w folderze ticków: `MNQ` dla wykresu NQ, `ES`, `MGC`.
- Apka szuka plików w trzech miejscach, w tej kolejności (pierwszy znaleziony plik dnia wygrywa):
  1. folder wskazany w ustawieniach heatmapy („Depth data folder”), np. `<archive>/ksiega`;
  2. `<data>/depth` (folder danych apki);
  3. `<archiwum>/ksiega` (folder nagrywarki obok `tiki/`).
- Nic nie jest kopiowane ani zmieniane — apka tylko czyta.

## Kolumny pliku parquet

Jeden wiersz = jeden poziom ceny jednej strony księgi w jednej chwili.
**Migawka** = wszystkie wiersze z tym samym `ts`.

| kolumna (PL / EN) | typ | znaczenie |
|---|---|---|
| `ts` (też `time`) | timestamp (ns/µs/ms) albo int64 od epoki | czas migawki, **UTC** (timestamp bez strefy też jest traktowany jako UTC) |
| `strona` / `side` | tekst | `B` / `bid` = bid, `A` / `ask` (też `S`, `offer`) = ask |
| `cena` / `price` | float / double | cena poziomu |
| `rozmiar` / `size` | int / long | łączna liczba kontraktów na poziomie |
| `zlecen` / `orders` | int (opcjonalnie) | liczba zleceń na poziomie (brak kolumny = 0) |

- Nazwy polskie i angielskie można mieszać, wielkość liter bez znaczenia.
- Kolejność wierszy dowolna — apka grupuje je po czasie i sama układa poziomy (bidy malejąco, aski rosnąco).
- Wiersze z rozmiarem 0 są pomijane.
- Głębokość dowolna (nagrywarka daje 20 poziomów na stronę), odstęp migawek dowolny (nagrywarka ~0,25 s, konwerter MBO domyślnie 0,1 s).

## Luki

Plik `YYYY-MM-DD-przerwy.txt`: jedna luka na linię, `od -> do`, czas ISO 8601 (bez strefy = UTC), `#` = komentarz.

```
2026-08-18T18:06:21+00:00 -> 2026-08-18T18:06:37+00:00
```

Czas „do” bez ułamka sekundy obejmuje całą tę sekundę. W luce księga jest **pusta** (heatmapa nie ciągnie ostatniego stanu).
Dodatkowo stan bez nowej migawki trzyma się najwyżej **3 s** — dłuższa cisza w danych to też luka.

## Jak apka czyta (pamięć)

- Dzień wczytuje się leniwie (w tle), przy pierwszej potrzebie: przy widoku wykresu z tego dnia, DOM-ie albo zapytaniu MCP.
- W pamięci: 11 B na wiersz + 16 B na migawkę. Pełny dzień RTH MNQ (3,7 mln wierszy, 93 tys. migawek) ≈ **42 MB**.
  Trzymane są najwyżej 2 dni naraz (najdawniej użyty wypada).
- Stan na czas t = ostatnia migawka o czasie ≤ t (wyszukiwanie binarne, mikrosekundy) — działa tak samo przy skoku, cofaniu i dowolnej prędkości.

## Przykład: własne dane w Pythonie (pandas → parquet)

```python
import pandas as pd

# jedna migawka co 100 ms: kilka poziomów bid i ask
rows = [
    # ts (UTC),                         side, price,    size, orders
    ("2026-08-18 14:30:00.000", "B", 29660.00, 12, 4),
    ("2026-08-18 14:30:00.000", "B", 29659.75, 20, 7),
    ("2026-08-18 14:30:00.000", "A", 29660.25,  9, 3),
    ("2026-08-18 14:30:00.000", "A", 29660.50, 15, 5),
    ("2026-08-18 14:30:00.100", "B", 29660.00, 10, 3),
    ("2026-08-18 14:30:00.100", "A", 29660.25, 11, 4),
]
df = pd.DataFrame(rows, columns=["ts", "side", "price", "size", "orders"])
df["ts"] = pd.to_datetime(df["ts"], utc=True)          # czas MUSI być w UTC

# plik na dobę UTC, w folderze symbolu (nazwa danych: MNQ dla wykresu NQ)
for day, part in df.groupby(df["ts"].dt.strftime("%Y-%m-%d")):
    part.to_parquet(f"C:/moje-dane/depth/MNQ/{day}.parquet", index=False)
```

Potem w apce: wykres → Indicators → „Heatmap (order book)” → ⚙ → „Depth data folder” = `C:/moje-dane/depth`.

## Dla AI (MCP)

- `vdr_status` mówi przy każdym symbolu wykresu, czy są dane księgi (`depth`).
- `vdr_depth` zwraca stan księgi na czas t (domyślnie czas replaya; nigdy później) albo skrót zakresu (najlepszy bid/ask i suma top N co krok).
- Zapisu danych przez MCP nie ma — dane dodaje się plikami w formacie powyżej.

## Konwerter MBO (Databento)

```
VdReplay.App.exe --mbo2depth "<plik1.csv>;<plik2.csv>" <folder wyjściowy> [--symbol MNQ] [--step-ms 100] [--levels 20] [--skip-sec 0]
```

- Bez okna; raport w `<folder wyjściowy>/mbo2depth-report.txt`, kod wyjścia 0 = OK. CSV czytany strumieniowo (plik 150 MB nie trafia do pamięci).
- Księga składana zlecenie po zleceniu: A = dodanie, C = anulowanie (także częściowe), M = zmiana ceny/ilości (nieznane zlecenie = dodanie),
  R = wyczyszczenie; T / F / N nie zmieniają księgi (po wykonaniu zmiany przychodzą jako C/M).
- Migawka co `--step-ms` (domyślnie 100 ms) na równej siatce czasu, top `--levels` poziomów na stronę, kolumny jak u nagrywarki.
- Kilka plików = kawałki tego samego dnia, układane po czasie; przerwa między nimi trafia do `YYYY-MM-DD-gaps.txt` (heatmapa pusta), a każdy kawałek zaczyna z czystą księgą.
- Ograniczenie: plik bez migawki startowej (Databento „snapshot” = R + seria A na początku) zna tylko zlecenia złożone albo zmienione w jego czasie —
  pierwsze minuty mają niepełną księgę (najdalsze poziomy dorastają). `--skip-sec N` pomija migawki z pierwszych N sekund każdego kawałka.
- Wynik wskazuje się jako „Depth data folder” heatmapy albo kopiuje do `<data>/depth`.
