using System.Text.Json;
using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.Core.Tests;

public class DrawingTests
{
    private static DrawingToolDef Tool(string id) => DrawingTools.Find(id)!;
    private static readonly string Blue = ProfileColor.Format(97, 164, 245);

    // ───────────────────────── rejestr ─────────────────────────
    [Fact]
    public void Registry_has_unique_ids_menu_groups_and_wave1_tools()
    {
        Assert.Equal(DrawingTools.All.Count, DrawingTools.All.Select(t => t.Id).Distinct().Count());
        foreach (var id in new[] { DrawingTools.HLine, DrawingTools.VLine, DrawingTools.Line, DrawingTools.Rect, DrawingTools.Circle, DrawingTools.FibRetracement,
                     DrawingTools.Ruler, DrawingTools.PriceTargets, DrawingTools.UpArrow, DrawingTools.DownArrow, DrawingTools.Text })
            Assert.True(Tool(id).Implemented, id);
        Assert.Equal(7, DrawingTools.All.Select(t => t.Category).Distinct().Count());
        Assert.Equal(["Horizontal line", "Vertical line", "Cross line", "Line"], DrawingTools.All.Where(t => t.Category == DrawCategory.Trend).Take(4).Select(t => t.Name));
        Assert.All(DrawingTools.DefaultFavorites, f => Assert.True(Tool(f).Implemented));
        Assert.True(Tool(DrawingTools.Ruler).Temporary);
        Assert.Equal(DrawSelectMode.Y, Tool(DrawingTools.HLine).Select);
        Assert.Equal(DrawSelectMode.X, Tool(DrawingTools.VLine).Select);
    }

    // ───────────────────────── maszyna stanów ─────────────────────────
    [Fact]
    public void Creator_click_click_places_point_on_each_down()
    {
        var c = new DrawingCreator();
        c.Start(Tool(DrawingTools.Line));
        Assert.False(c.Down(new Px(10, 10), new DrawPoint(100, 1)));
        Assert.False(c.Up(new Px(10, 10), new DrawPoint(100, 1)));   // bez ruchu: puszczenie nic nie stawia
        Assert.Single(c.Placed);
        c.Move(new DrawPoint(400, 2));
        Assert.Equal([new DrawPoint(100, 1), new DrawPoint(400, 2)], c.Preview());   // gumowa nitka
        Assert.True(c.Down(new Px(80, 40), new DrawPoint(400, 2)));
        Assert.True(c.Finished);
        Assert.Equal(2, c.Placed.Count);
    }

    [Fact]
    public void Creator_press_drag_release_finishes_on_up()
    {
        var c = new DrawingCreator();
        c.Start(Tool(DrawingTools.Rect));
        Assert.False(c.Down(new Px(10, 10), new DrawPoint(100, 1)));
        Assert.True(c.Up(new Px(60, 50), new DrawPoint(500, 3)));   // przesunięcie > 2 px = drugi punkt przy puszczeniu
        Assert.Equal(new DrawPoint(500, 3), c.Placed[1]);
    }

    [Fact]
    public void Creator_small_jitter_is_not_a_drag_and_single_point_tools_finish_on_up()
    {
        var c = new DrawingCreator();
        c.Start(Tool(DrawingTools.Line));
        c.Down(new Px(10, 10), new DrawPoint(100, 1));
        Assert.False(c.Up(new Px(11, 11), new DrawPoint(100, 1)));   // 2 px = jeszcze klik
        Assert.Single(c.Placed);

        c.Start(Tool(DrawingTools.HLine));
        Assert.False(c.Down(new Px(10, 10), new DrawPoint(100, 5)));   // jednopunktowe: wciśnięcie tylko zapamiętuje
        Assert.Empty(c.Placed);
        Assert.True(c.Up(new Px(10, 10), new DrawPoint(100, 5)));
    }

    [Fact]
    public void Creator_cancel_and_restart()
    {
        var c = new DrawingCreator();
        c.Start(Tool(DrawingTools.FibRetracement));
        c.Down(new Px(1, 1), new DrawPoint(1, 1));
        c.Cancel();
        Assert.False(c.Active);
        Assert.Null(c.Preview());
        c.Start(Tool(DrawingTools.FibRetracement));
        Assert.Empty(c.Placed);
        Assert.False(c.Up(new Px(50, 50), new DrawPoint(9, 9)));   // puszczenie bez wciśnięcia (po skończeniu poprzedniego obiektu) nic nie stawia
        Assert.Empty(c.Placed);
    }

    // ───────────────────────── geometria ─────────────────────────
    [Fact]
    public void Snap45_rounds_angle_and_keeps_length()
    {
        var a = new Px(0, 0);
        var s = DrawingGeometry.Snap45(a, new Px(100, 10));
        Assert.Equal(100.5, s.X, 0); Assert.Equal(0, s.Y, 6);
        var d = DrawingGeometry.Snap45(a, new Px(100, 90));
        Assert.Equal(d.X, d.Y, 6);
        Assert.Equal(new Px(100, 90).Length, d.Length, 6);
        var v = DrawingGeometry.Snap45(a, new Px(-5, -80));
        Assert.Equal(0, v.X, 6); Assert.True(v.Y < 0);
    }

    [Fact]
    public void DistToSegment_and_rays()
    {
        Assert.Equal(5, DrawingGeometry.DistToSegment(new Px(5, 5), new Px(0, 0), new Px(10, 0)), 6);
        Assert.Equal(5, DrawingGeometry.DistToSegment(new Px(15, 0) + new Px(0, 0), new Px(0, 0), new Px(10, 0)), 6);   // za końcem = do końca
        var (ra, rb) = DrawingGeometry.Extend(new Px(10, 10), new Px(20, 20), leftRay: false, rightRay: true, 0, 100);
        Assert.Equal(new Px(10, 10), ra); Assert.Equal(100, rb.X, 6); Assert.Equal(100, rb.Y, 6);
        var (la, _) = DrawingGeometry.Extend(new Px(10, 10), new Px(20, 20), true, false, 0, 100);
        Assert.Equal(0, la.X, 6); Assert.Equal(0, la.Y, 6);
    }

    [Fact]
    public void Magnet_candidate_is_the_nearest_ohlc_of_the_candle()
    {
        var k = new Candle { Open = 100, High = 110, Low = 90, Close = 104 };
        Assert.Equal(110, DrawingGeometry.MagnetPrice(k, 500));      // kandydat: najbliższe O/H/L/C (próg w px sprawdza MagnetReaches)
        Assert.Equal(90, DrawingGeometry.MagnetPrice(k, -3));
        Assert.Equal(104, DrawingGeometry.MagnetPrice(k, 103.9));
        Assert.Equal(100, DrawingGeometry.MagnetPrice(k, 101));
        Assert.Equal(100, DrawingGeometry.MagnetPrice(k, 102));     // remis Open/Close → Open
    }

    [Fact]
    public void Rectangle_has_four_round_corners_and_four_square_edge_handles()
    {
        var h = DrawingGeometry.Handles(DrawingTools.Rect, [new Px(10, 20), new Px(110, 220)]);
        Assert.Equal(8, h.Count);
        Assert.Equal(4, h.Count(x => x.Shape == DrawingGeometry.HandleShape.Round));
        Assert.Equal(4, h.Count(x => x.Shape == DrawingGeometry.HandleShape.Square));
        Assert.Equal([new Px(10, 20), new Px(110, 220), new Px(10, 220), new Px(110, 20), new Px(60, 20), new Px(60, 220), new Px(10, 120), new Px(110, 120)], h.Select(x => x.At));
        List<DrawPoint> o = [new(1000, 50), new(4000, 40)];
        var np = new DrawPoint(9999, 77);
        // krawędzie: górna (cena punktu 0), dolna (cena punktu 1), lewa (czas punktu 0), prawa (czas punktu 1) — reszta bez zmian
        Assert.Equal([new(1000, 77), new(4000, 40)], DrawingGeometry.MoveHandle(DrawingTools.Rect, o, h[4], np));
        Assert.Equal([new(1000, 50), new(4000, 77)], DrawingGeometry.MoveHandle(DrawingTools.Rect, o, h[5], np));
        Assert.Equal([new(9999, 50), new(4000, 40)], DrawingGeometry.MoveHandle(DrawingTools.Rect, o, h[6], np));
        Assert.Equal([new(1000, 50), new(9999, 40)], DrawingGeometry.MoveHandle(DrawingTools.Rect, o, h[7], np));
        // narożniki „krzyżowe”: czas jednego punktu + cena drugiego
        Assert.Equal([new(9999, 50), new(4000, 77)], DrawingGeometry.MoveHandle(DrawingTools.Rect, o, h[2], np));
        Assert.Equal([new(1000, 77), new(9999, 40)], DrawingGeometry.MoveHandle(DrawingTools.Rect, o, h[3], np));
        Assert.Equal([new(9999, 77), new(4000, 40)], DrawingGeometry.MoveHandle(DrawingTools.Rect, o, h[0], np));
    }

    [Fact]
    public void Line_middle_moves_the_whole_and_price_targets_share_the_right_edge()
    {
        var l = DrawingGeometry.Handles(DrawingTools.Line, [new Px(0, 0), new Px(100, 50)]);
        Assert.Equal(3, l.Count); Assert.True(l[2].Whole); Assert.Equal(new Px(50, 25), l[2].At);
        Assert.Equal(2, DrawingGeometry.Handles(DrawingTools.FibRetracement, [new Px(0, 0), new Px(100, 50)]).Count);
        var t = DrawingGeometry.Handles(DrawingTools.PriceTargets, [new Px(10, 100), new Px(90, 140), new Px(90, 40)]);
        Assert.Equal(4, t.Count); Assert.Equal(new Px(90, 100), t[3].At); Assert.Equal(DrawingGeometry.HandleShape.Square, t[3].Shape);
        List<DrawPoint> o = [new(100, 20), new(700, 18), new(700, 24)];
        Assert.Equal([new(100, 20), new(900, 18), new(900, 24)], DrawingGeometry.MoveHandle(DrawingTools.PriceTargets, o, t[3], new DrawPoint(900, 99)));   // prawa krawędź: tylko czas
        Assert.Equal([new(100, 20), new(800, 17), new(800, 24)], DrawingGeometry.MoveHandle(DrawingTools.PriceTargets, o, t[1], new DrawPoint(800, 17)));   // stop ciągnie też czas celu
        Assert.Equal(9, DrawingGeometry.HitHandle);
    }

    [Fact]
    public void New_rectangle_has_the_middle_line_on()
    {
        Assert.True(DrawingTools.FactoryStyle(DrawingTools.Rect).MiddleLine);
        Assert.True(new DrawingPrefs().StyleFor(DrawingTools.Rect).MiddleLine);
    }

    [Fact]
    public void Fib_levels_follow_the_spec_and_reverse()
    {
        // P0 = 100 (pierwszy klik), P1 = 200 (drugi): 0% przy P1, 100% przy P0
        Assert.Equal(200, DrawingGeometry.FibPrice(100, 200, 0, false), 9);
        Assert.Equal(100, DrawingGeometry.FibPrice(100, 200, 100, false), 9);
        Assert.Equal(138.2, DrawingGeometry.FibPrice(100, 200, 61.8, false), 9);
        Assert.Equal(38.2, DrawingGeometry.FibPrice(100, 200, 161.8, false), 9);
        Assert.Equal(161.8, DrawingGeometry.FibPrice(100, 200, 61.8, true), 9);
        Assert.Equal(11, DrawingTools.DefaultFibLevels().Count);
    }

    private static Candle[] Bars(params long[] times) => times.Select((t, i) => new Candle { Time = t, Open = 10 + i, High = 12 + i, Low = 9 + i, Close = 11 + i, Volume = 100 * (i + 1) }).ToArray();

    [Fact]
    public void TimeAxis_maps_time_to_fractional_index_and_back_across_gaps()
    {
        var c = Bars(0, 300, 600, 3600, 3900);   // 5m, luka 600+300 → 3600
        var ax = new TimeAxis(c, c.Length, 300);
        Assert.Equal(1.5, ax.Index(450), 9);
        Assert.Equal(450, ax.Time(1.5));
        Assert.Equal(3, ax.Index(2000), 9);          // czas w luce = początek następnej świecy
        Assert.Equal(4 + 3, ax.Index(3900 + 900), 9);   // za ostatnią: ekstrapolacja
        Assert.Equal(3900 + 900, ax.Time(7));
        Assert.Equal(-2, ax.Index(-600), 9);
        Assert.Equal(-600, ax.Time(-2));
        // ten sam punkt (środek świecy 5m) na wykresie 1m trafia w środek świecy 1m o tej samej minucie
        var m1 = Enumerable.Range(0, 10).Select(i => new Candle { Time = i * 60, Open = 1, High = 1, Low = 1, Close = 1, Volume = 1 }).ToArray();
        Assert.Equal(2.5, new TimeAxis(m1, 10, 60).Index(150), 9);
    }

    [Fact]
    public void Ruler_measures_price_ticks_percent_bars_time_and_volume()
    {
        var c = Bars(0, 300, 600, 900);
        var st = DrawingGeometry.Measure(c, 4, 1, 3, 100, 112.5, 0.25, 300, 900);
        Assert.Equal(12.5, st.DeltaPrice, 9);
        Assert.Equal(50, st.Ticks);
        Assert.Equal(12.5, st.Percent, 9);
        Assert.Equal(2, st.Bars);
        Assert.Equal(600, st.Seconds);
        Assert.Equal(200 + 300 + 400, st.Volume);
    }

    [Fact]
    public void Price_targets_long_short_quantity_and_rr()
    {
        // NQ: tick 0,25 = $5; stop 20 ticków, cel 40
        var l = DrawingGeometry.Targets(100, 95, 110, 0.25, 5, RiskUnit.Money, 250);
        Assert.True(l.Long); Assert.Equal(20, l.StopTicks); Assert.Equal(40, l.TargetTicks); Assert.Equal(2, l.RiskReward, 9);
        Assert.Equal(2, l.Qty);                // 250 / (20 × 5) = 2,5 → 2
        Assert.Equal(200, l.RiskMoney, 9); Assert.Equal(400, l.RewardMoney, 9);
        var s = DrawingGeometry.Targets(100, 102, 97, 0.25, 5, RiskUnit.Contracts, 3);
        Assert.False(s.Long); Assert.Equal(3, s.Qty); Assert.Equal(8 * 5 * 3, s.RiskMoney, 9);
        Assert.Equal(1, DrawingGeometry.Targets(100, 50, 200, 0.25, 5, RiskUnit.Money, 10).Qty);   // za małe ryzyko: najmniej 1 kontrakt
        Assert.Equal(110, DrawingGeometry.DefaultTarget(100, 95, 2, 0.25), 9);
        Assert.Equal(90, DrawingGeometry.DefaultTarget(100, 105, 2, 0.25), 9);
        Assert.Equal(0.5, Instrument.Nq.TickValue, 9); Assert.Equal(12.5, Instrument.Es.TickValue, 9); Assert.Equal(1, Instrument.Mgc.TickValue, 9);
    }

    // ───────────────────────── zapis ─────────────────────────
    [Fact]
    public void Layout_with_drawings_round_trips_and_shares_per_symbol()
    {
        var st = ChartLayoutState.Single("MNQ", "5m", "ETH");
        st.Charts.Add(ChartSpec.Of("MNQ", "1m", "ETH", 1));
        st.Layout = "2h";
        st.Drawings = new DrawingSet();
        var fib = new DrawingObject { Id = 3, Tool = DrawingTools.FibRetracement, Points = [new(1000, 21000), new(4000, 21100.25)], Style = DrawingTools.FactoryStyle(DrawingTools.FibRetracement) };
        fib.Style.Levels![4].Color = Blue;
        fib.Style.Reverse = true;
        st.Drawings.For("MNQ").Add(fib);
        st.Drawings.For("MNQ").Add(new DrawingObject { Id = 4, Tool = DrawingTools.HLine, Points = [new(1000, 21050)], Style = new DrawingStyle { Color = ProfileColor.Format(245, 167, 66), Width = 2, Line = LineKind.Dash }, Locked = true });
        st.Drawings.For("ES").Add(new DrawingObject { Id = 5, Tool = DrawingTools.PriceTargets, Points = [new(1, 5000), new(9, 4990), new(9, 5020)], Style = DrawingTools.FactoryStyle(DrawingTools.PriceTargets) });
        var json = JsonSerializer.Serialize(st);
        var back = JsonSerializer.Deserialize<ChartLayoutState>(json)!;
        back.Normalize();
        var nq = back.Drawings!.For("MNQ");
        Assert.Equal(2, nq.Count);
        Assert.Equal(fib.Points, nq[0].Points);
        Assert.True(nq[0].Style.Reverse);
        Assert.Equal(Blue, nq[0].Style.Levels![4].Color);
        Assert.True(nq[1].Locked); Assert.Equal(LineKind.Dash, nq[1].Style.Line);
        Assert.Equal(3, back.Drawings.For("ES")[0].Points.Count);
        Assert.Equal(6, back.Drawings.NextId());
        var clone = back.Clone();
        clone.Drawings!.For("MNQ")[0].Points[0] = new DrawPoint(0, 0);
        Assert.NotEqual(clone.Drawings.For("MNQ")[0].Points[0], back.Drawings.For("MNQ")[0].Points[0]);   // głęboka kopia
    }

    [Fact]
    public void Old_layout_without_drawings_loads_and_bad_entries_are_dropped()
    {
        var old = JsonSerializer.Deserialize<ChartLayoutState>("{\"Layout\":\"1\",\"Charts\":[{\"Symbol\":\"NQ\",\"Interval\":\"5m\",\"Mode\":\"ETH\"}]}")!;
        old.Normalize();
        Assert.Null(old.Drawings);
        Assert.False(old.Charts[0].DrawingsHidden);

        var bad = new DrawingSet();
        bad.For("MNQ").AddRange([
            new DrawingObject { Id = 1, Tool = "nonexistent", Points = [new(1, 1)] },
            new DrawingObject { Id = 2, Tool = DrawingTools.Line, Points = [new(1, 1)] },                    // za mało punktów
            new DrawingObject { Id = 3, Tool = DrawingTools.Ruler, Points = [new(1, 1), new(2, 2)] },        // tymczasowy: nie zapisujemy
            new DrawingObject { Id = 7, Tool = DrawingTools.Line, Points = [new(1, 1), new(2, double.NaN)] },
            new DrawingObject { Id = 9, Tool = DrawingTools.Line, Points = [new(1, 1), new(2, 2)], Style = new DrawingStyle { Width = 99, Color = "zzz" } },
            new DrawingObject { Id = 9, Tool = DrawingTools.Text, Points = [new(1, 1)] },                    // zdublowane Id dostaje nowe
        ]);
        bad.Normalize();
        var l = bad.For("MNQ");
        Assert.Equal(2, l.Count);
        Assert.Equal(6, l[0].Style.Width);
        Assert.Null(l[0].Style.Color);
        Assert.NotEqual(l[0].Id, l[1].Id);
    }

    [Fact]
    public void Layout_from_file_with_null_style_clones_before_normalize()
    {
        // ApplyState klonuje stan przed Normalize: obiekt z "Style": null (ręcznie edytowany plik) nie może wywrócić startu
        const string json = "{\"Layout\":\"1\",\"Charts\":[{\"Symbol\":\"NQ\"}],\"Drawings\":{\"BySymbol\":{\"NQ\":[{\"Id\":1,\"Tool\":\"fibretr\",\"Points\":[{\"T\":60,\"P\":1},{\"T\":120,\"P\":2}],\"Style\":null},{\"Id\":2,\"Tool\":\"hline\",\"Points\":null},null],\"ES\":null}}}";
        var st = JsonSerializer.Deserialize<ChartLayoutState>(json)!;
        var c = st.Clone();
        c.Normalize();
        var nq = c.Drawings!.For("MNQ");
        Assert.Single(nq);
        Assert.Equal(DrawingTools.DefaultFibLevels().Count, nq[0].Style.Levels!.Count);
    }

    [Fact]
    public void Prefs_defaults_favorites_and_set_as_default()
    {
        var p = new DrawingPrefs();
        Assert.True(p.Magnet); Assert.False(p.StayInDrawingMode);
        Assert.Equal(DrawingTools.DefaultFavorites, p.Favorites);
        p.ToggleFavorite(DrawingTools.Text); p.ToggleFavorite(DrawingTools.Circle);
        Assert.Contains(DrawingTools.Text, p.Favorites); Assert.DoesNotContain(DrawingTools.Circle, p.Favorites);
        var green = ProfileColor.Format(91, 227, 122);
        var s = p.StyleFor(DrawingTools.Rect); s.Color = green; s.FillOpacity = 40;
        p.Defaults[DrawingTools.Rect] = s.Clone();
        Assert.Equal(green, p.StyleFor(DrawingTools.Rect).Color);
        Assert.NotSame(p.Defaults[DrawingTools.Rect], p.StyleFor(DrawingTools.Rect));   // nowy obiekt dostaje kopię
        var json = JsonSerializer.Serialize(new AppSettings { Drawing = p });
        var back = JsonSerializer.Deserialize<AppSettings>(json)!.Drawing!;
        back.Favorites.Add("bogus"); back.Normalize();
        Assert.DoesNotContain("bogus", back.Favorites);
        Assert.Equal(40, back.StyleFor(DrawingTools.Rect).FillOpacity);
        Assert.Null(JsonSerializer.Deserialize<AppSettings>("{}")!.Drawing);   // stary settings.json: domyślne
        var empty = new DrawingPrefs { Favorites = [] }; empty.Normalize();
        Assert.Empty(empty.Favorites);   // wszystkie zdjęte = pusto (nie wraca do domyślnych)
    }

    // ───────────────────────── podokna (e5d) ─────────────────────────
    [Fact]
    public void Pane_drawings_round_trip_with_their_window_and_bad_panes_are_dropped()
    {
        var st = ChartLayoutState.Single("MNQ", "5m", "ETH");
        st.Drawings = new DrawingSet();
        st.Drawings.For("MNQ").AddRange([
            new DrawingObject { Id = 1, Tool = DrawingTools.HLine, Pane = IndicatorRegistry.Cvd, Points = [new(1000, -1250)], Style = DrawingTools.FactoryStyle(DrawingTools.HLine) },
            new DrawingObject { Id = 2, Tool = DrawingTools.Rect, Pane = IndicatorRegistry.Delta, Points = [new(1000, 300), new(4000, -120)], Style = DrawingTools.FactoryStyle(DrawingTools.Rect) },
            new DrawingObject { Id = 3, Tool = DrawingTools.Line, Points = [new(1000, 21000), new(4000, 21010)] },
            new DrawingObject { Id = 4, Tool = DrawingTools.PriceTargets, Pane = IndicatorRegistry.Cvd, Points = [new(1, 5), new(9, 4), new(9, 7)] },   // Price targets w podoknie: niedozwolone
            new DrawingObject { Id = 5, Tool = DrawingTools.Line, Pane = IndicatorRegistry.Volume, Points = [new(1, 1), new(2, 2)] },                    // Volume nie jest podoknem
            new DrawingObject { Id = 6, Tool = DrawingTools.Line, Pane = "bogus", Points = [new(1, 1), new(2, 2)] },
        ]);
        var back = JsonSerializer.Deserialize<ChartLayoutState>(JsonSerializer.Serialize(st))!;
        back.Normalize();
        var nq = back.Drawings!.For("MNQ");
        Assert.Equal([1, 2, 3], nq.Select(d => d.Id));
        Assert.Equal(IndicatorRegistry.Cvd, nq[0].Pane); Assert.Equal(-1250, nq[0].Points[0].P);
        Assert.Equal(IndicatorRegistry.Delta, nq[1].Pane);
        Assert.Null(nq[2].Pane);
        Assert.Equal(IndicatorRegistry.Cvd, back.Clone().Drawings!.For("MNQ")[0].Pane);
        // stary zapis bez pola okna = główny wykres
        var old = JsonSerializer.Deserialize<DrawingSet>("{\"BySymbol\":{\"NQ\":[{\"Id\":1,\"Tool\":\"hline\",\"Points\":[{\"T\":60,\"P\":1}]}]}}")!;
        old.Normalize();
        Assert.Null(old.For("MNQ")[0].Pane);
    }

    [Fact]
    public void Tools_allowed_in_panes_and_the_hint()
    {
        Assert.False(DrawingTools.AllowedInPane(DrawingTools.PriceTargets));
        Assert.False(DrawingTools.AllowedInPane(DrawingTools.CustomProfile));
        foreach (var id in new[] { DrawingTools.HLine, DrawingTools.VLine, DrawingTools.Line, DrawingTools.Rect, DrawingTools.Circle, DrawingTools.FibRetracement, DrawingTools.Ruler, DrawingTools.Text, DrawingTools.UpArrow, DrawingTools.DownArrow })
            Assert.True(DrawingTools.AllowedInPane(id), id);
        Assert.Equal([IndicatorRegistry.Delta, IndicatorRegistry.Cvd], DrawingTools.Panes);
        Assert.StartsWith("Price targets:", DrawingTools.PaneBlockedHint("Price targets"));
    }

    [Fact]
    public void Pane_band_maps_values_and_clamps_points_to_its_window()
    {
        var b = new DrawingGeometry.PaneBand(500, 100, -2000, 2000);   // podokno 100 px od y = 500, wartości −2000..2000
        Assert.Equal(550, b.Y(0), 6);
        Assert.Equal(500, b.Y(2000), 6);
        Assert.Equal(1000, b.Value(525), 6);
        Assert.Equal(500, b.Clamp(120));        // klik nad podoknem (na wykresie ceny) → górna krawędź
        Assert.Equal(600, b.Clamp(880));        // pod podoknem → dolna
        Assert.True(b.Contains(560)); Assert.False(b.Contains(499));
        // wartość z przyciętego punktu = skraj zakresu: rysunek zostaje w swoim oknie
        Assert.Equal(2000, b.Value(b.Clamp(10)), 6);
    }

    [Fact]
    public void Magnet_is_weak_for_every_tool_within_8_px()
    {
        Assert.Equal(8, DrawingGeometry.MagnetPx);
        Assert.True(DrawingGeometry.MagnetReaches(100, 100));
        Assert.True(DrawingGeometry.MagnetReaches(100, 108));
        Assert.True(DrawingGeometry.MagnetReaches(100, 92));
        Assert.False(DrawingGeometry.MagnetReaches(100, 108.5));     // dalej niż 8 px: punkt zostaje przy kursorze (np. łuk Arc, trzeci punkt kanału)
        Assert.False(DrawingGeometry.MagnetReaches(100, 70));
    }

    [Fact]
    public void Magnet_strength_comes_from_the_slider_and_is_clamped()
    {
        Assert.True(DrawingGeometry.MagnetReaches(100, 125, 25));
        Assert.False(DrawingGeometry.MagnetReaches(100, 126, 25));
        Assert.False(DrawingGeometry.MagnetReaches(100, 100, 0));      // 0 = tylko tick, nigdy nie przyciąga
        var p = new DrawingPrefs();
        Assert.Equal(8, p.MagnetStrength);
        p.MagnetStrength = 99; p.Normalize(); Assert.Equal(30, p.MagnetStrength);
        p.MagnetStrength = -4; p.Normalize(); Assert.Equal(0, p.MagnetStrength);
    }

    [Fact]
    public void Magnet_value_works_for_indicator_candles()
    {
        // świeca CVD: O −500, H 800, L −900, C 650
        Assert.Equal(650, DrawingGeometry.MagnetValue(-500, 800, -900, 650, 640));
        Assert.Equal(800, DrawingGeometry.MagnetValue(-500, 800, -900, 650, 5000));
        Assert.Equal(-900, DrawingGeometry.MagnetValue(-500, 800, -900, 650, -5000));
        // Delta: otwarcie 0 (słupek od zera), max, min, delta
        Assert.Equal(0, DrawingGeometry.MagnetValue(0, 300, -40, 120, 10));
        // remis = kolejność O, H, L, C (jak magnes ceny)
        Assert.Equal(-1, DrawingGeometry.MagnetValue(-1, 1, -1, 1, 0));
        var c = new Candle { Open = 10, High = 12, Low = 9, Close = 11 };
        Assert.Equal(DrawingGeometry.MagnetValue(10, 12, 9, 11, 11.6), DrawingGeometry.MagnetPrice(in c, 11.6));
    }

    // ───────────────────────── fala 2, część A ─────────────────────────
    private static readonly string[] WaveA =
    [
        DrawingTools.CrossLine, DrawingTools.AngledLine, DrawingTools.PriceChannel, DrawingTools.Regression, DrawingTools.Pitchfork, DrawingTools.LineArrow, DrawingTools.Elliott,
        DrawingTools.Triangle, DrawingTools.Ellipse, DrawingTools.Polygon, DrawingTools.Arc,
        DrawingTools.Flag, DrawingTools.PriceMarker, DrawingTools.FixedText, DrawingTools.Note, DrawingTools.Comment, DrawingTools.Brush, DrawingTools.Marker,
        DrawingTools.ThreeDrives, DrawingTools.TrianglePattern,
    ];

    [Fact]
    public void Wave2a_tools_are_implemented_with_point_counts_from_the_spec()
    {
        Assert.All(WaveA, id => Assert.True(Tool(id).Implemented, id));

        Assert.Equal((1, 1), (Tool(DrawingTools.CrossLine).Min, Tool(DrawingTools.CrossLine).Clicks));
        Assert.Equal(3, Tool(DrawingTools.PriceChannel).Clicks);
        Assert.Equal(3, Tool(DrawingTools.Pitchfork).Clicks);
        Assert.Equal((2, 6), (Tool(DrawingTools.Elliott).Min, Tool(DrawingTools.Elliott).Clicks));
        Assert.Equal(3, Tool(DrawingTools.Polygon).Min); Assert.True(Tool(DrawingTools.Polygon).Variable);
        Assert.Equal((2, 200), (Tool(DrawingTools.Brush).Min, Tool(DrawingTools.Brush).Clicks));
        Assert.True(Tool(DrawingTools.Brush).ByMove && Tool(DrawingTools.Marker).ByMove);
        Assert.Equal(3, DrawingTools.FactoryStyle(DrawingTools.Brush).Width);
        Assert.Equal(20, DrawingTools.FactoryStyle(DrawingTools.Marker).Width);
        Assert.True(Tool(DrawingTools.FixedText).Fixed);
        Assert.Equal(7, Tool(DrawingTools.ThreeDrives).Clicks); Assert.Equal(4, Tool(DrawingTools.TrianglePattern).Clicks);
        Assert.True(Tool(DrawingTools.LineArrow).Rotation45);
        Assert.False(DrawingTools.AllowedInPane(DrawingTools.Regression));   // regresja zamknięć ceny — tylko wykres ceny
        Assert.True(DrawingTools.AllowedInPane(DrawingTools.Brush));
    }

    // ───────────────────────── fala 2, część B ─────────────────────────
    private static readonly string[] WaveB =
    [
        DrawingTools.FibExpansion, DrawingTools.FibExtension, DrawingTools.FibArc, DrawingTools.FibEllipse, DrawingTools.FibSpiral, DrawingTools.FibFans, DrawingTools.FibPhi,
        DrawingTools.FibTimeExpansion, DrawingTools.FibTimeExtension, DrawingTools.FibTimeZone,
        DrawingTools.GannLine, DrawingTools.GannFan, DrawingTools.GannGrid, DrawingTools.GannBox,
        DrawingTools.HeadShoulders, DrawingTools.Abc, DrawingTools.Gartley,
    ];

    [Fact]
    public void Wave2b_tools_are_implemented_and_poc_lines_are_gone()
    {
        Assert.All(WaveB, id => Assert.True(Tool(id).Implemented, id));
        Assert.Null(DrawingTools.Find("pocline"));
        Assert.Null(DrawingTools.Find("weekpocline"));
        Assert.Equal([DrawingTools.CustomProfile], DrawingTools.All.Where(t => t.Category == DrawCategory.VolumeAnalysis).Select(t => t.Id));
        // punkty z 3b.1.9
        var clicks = new Dictionary<string, int>
        {
            [DrawingTools.FibExpansion] = 2, [DrawingTools.FibExtension] = 3, [DrawingTools.FibArc] = 2, [DrawingTools.FibEllipse] = 2, [DrawingTools.FibSpiral] = 2,
            [DrawingTools.FibFans] = 2, [DrawingTools.FibPhi] = 3, [DrawingTools.FibTimeExpansion] = 2, [DrawingTools.FibTimeExtension] = 3, [DrawingTools.FibTimeZone] = 1,
            [DrawingTools.GannLine] = 1, [DrawingTools.GannFan] = 2, [DrawingTools.GannGrid] = 2, [DrawingTools.GannBox] = 2,
            [DrawingTools.HeadShoulders] = 7, [DrawingTools.Abc] = 4, [DrawingTools.Gartley] = 5,
        };
        foreach (var (id, n) in clicks) { Assert.Equal(n, Tool(id).Clicks); Assert.False(Tool(id).Variable, id); Assert.True(DrawingTools.AllowedInPane(id), id); }
        // domyślne poziomy
        Assert.Equal(11, DrawingTools.DefaultLevels(DrawingTools.FibExpansion)!.Count);
        Assert.Equal([38.2, 50, 61.8], DrawingTools.DefaultLevels(DrawingTools.FibArc)!.Select(l => l.Value));
        Assert.Equal([61.8, 100, 161.8], DrawingTools.DefaultLevels(DrawingTools.FibEllipse)!.Select(l => l.Value));
        Assert.Equal([0, 0.61, 1, 1.61, 2.61, 4.23, 6.85], DrawingTools.DefaultLevels(DrawingTools.FibPhi)!.Select(l => l.Value));
        Assert.Equal([61.8, 100, 161.8, 261.8, 423.6, 685.4], DrawingTools.DefaultLevels(DrawingTools.FibTimeExtension)!.Select(l => l.Value));
        Assert.Equal(9, DrawingTools.DefaultLevels(DrawingTools.GannFan)!.Count);
        Assert.Equal(7, DrawingTools.DefaultLevels2(DrawingTools.GannBox)!.Count);
        Assert.Null(DrawingTools.DefaultLevels(DrawingTools.FibSpiral));
        Assert.True(Tool(DrawingTools.GannBox).Fill && Tool(DrawingTools.HeadShoulders).Fill && Tool(DrawingTools.Gartley).Fill);
    }

    [Fact]
    public void Wave2b_geometry_fibonacci_gann_patterns()
    {
        // expansion: P0 100, P1 120 → 0% = 120, 100% = 140, 61.8% = 132.36; Reverse: od P0 w dół
        Assert.Equal(120, DrawingGeometry.FibExpansionPrice(100, 120, 0, false), 9);
        Assert.Equal(140, DrawingGeometry.FibExpansionPrice(100, 120, 100, false), 9);
        Assert.Equal(132.36, DrawingGeometry.FibExpansionPrice(100, 120, 61.8, false), 9);
        Assert.Equal(80, DrawingGeometry.FibExpansionPrice(100, 120, 100, true), 9);
        // extension = (P0 + k·P1)/(1+k) + (P2−P1), k = (L+1)/(−L) — dla L ≠ 0 to samo co P2 + L·(P1−P0)
        foreach (var lv in new[] { 23.6, 61.8, 100, 161.8, 261.8 })
        {
            var L = lv / 100; var k = (L + 1) / -L;
            var qt = (100 + k * 120) / (1 + k) + (110 - 120);
            Assert.Equal(qt, DrawingGeometry.FibExtensionPrice(100, 120, 110, lv, false), 6);
        }
        Assert.Equal(110, DrawingGeometry.FibExtensionPrice(100, 120, 110, 0, false), 9);   // 0% = P2
        Assert.Equal(90, DrawingGeometry.FibExtensionPrice(100, 120, 110, 100, true), 9);
        // czas: expansion od P1, extension od P2
        Assert.Equal(20 + 10 * 1.618, DrawingGeometry.FibTime(10, 20, 20, 161.8), 9);
        Assert.Equal(50 + 10, DrawingGeometry.FibTime(10, 20, 50, 100), 9);
        Assert.Equal([0, 1, 2, 3, 5, 8, 13, 21], DrawingGeometry.FibNumbers(25));
        // spirala: promień ×1,618 co ćwierć obrotu, przechodzi przez P1
        var sp = DrawingGeometry.Spiral(new Px(0, 0), new Px(100, 0), false, 1000);
        Assert.Contains(sp, q => Math.Abs(q.X - 100) < 1e-3 && Math.Abs(q.Y) < 1e-3);
        Assert.Contains(sp, q => Math.Abs(q.X) < 1e-3 && Math.Abs(q.Y - 161.8) < 1e-3);   // ćwierć obrotu zgodnie z ruchem wskazówek na ekranie (Y w dół): z prawej w dół, promień ×1,618
        Assert.True(sp[^1].Length > 1000 && sp[0].Length < 1);
        var ccw = DrawingGeometry.Spiral(new Px(0, 0), new Px(100, 0), true, 1000);
        Assert.Contains(ccw, q => Math.Abs(q.X) < 1e-3 && Math.Abs(q.Y + 161.8) < 1e-3);
        // promień do brzegu
        Assert.Equal(new Px(100, 50), DrawingGeometry.RayToBox(new Px(0, 50), new Px(1, 0), 0, 100, 0, 100));
        Assert.Equal(new Px(50, 0), DrawingGeometry.RayToBox(new Px(0, 50), new Px(1, -1), 0, 100, 0, 100));
        // Gann fan: 1/1 przez P1, 2/1 dwa razy stromiej, Mirrored odbija w pionie
        Assert.Equal(new Px(10, -10), DrawingGeometry.GannDir(new Px(0, 0), new Px(10, -10), 1, false));
        Assert.Equal(new Px(10, -20), DrawingGeometry.GannDir(new Px(0, 0), new Px(10, -10), 2, false));
        Assert.Equal(new Px(10, 5), DrawingGeometry.GannDir(new Px(0, 0), new Px(10, -10), 0.5, true));
        Assert.Equal("8/1", DrawingGeometry.GannLabel(8)); Assert.Equal("1/1", DrawingGeometry.GannLabel(1));
        Assert.Equal("1/3", DrawingGeometry.GannLabel(1 / 3.0)); Assert.Equal("1/8", DrawingGeometry.GannLabel(0.125));
        // Gann grid: linie o nachyleniu ±k, co dx, od P0 w prawo; przez P0 przechodzą obie
        var g = DrawingGeometry.GannGrid(new Px(100, 100), new Px(150, 50), 400, 0, 300);
        Assert.NotEmpty(g);
        Assert.All(g, x => { Assert.Equal(100, x.A.X); Assert.Equal(400, x.B.X); Assert.Equal(1, Math.Abs((x.B.Y - x.A.Y) / (x.B.X - x.A.X)), 9); });
        Assert.Equal(2, g.Count(x => Math.Abs(x.A.Y - 100) < 1e-9));
        Assert.Empty(DrawingGeometry.GannGrid(new Px(100, 100), new Px(101, 50), 400, 0, 300));   // za mały krok
        // stosunek ruchów (ABC, Gartley)
        Assert.Equal(0.5, DrawingGeometry.Ratio(100, 120, 110), 9);
        Assert.Equal(0, DrawingGeometry.Ratio(100, 100, 110));
        // Gann box: uchwyty jak prostokąt (4 narożniki + 4 krawędzie)
        var h = DrawingGeometry.Handles(DrawingTools.GannBox, [new(0, 0), new(100, 50)]);
        Assert.Equal(8, h.Count);
        Assert.Equal(4, h.Count(x => x.Shape == DrawingGeometry.HandleShape.Round));
    }

    [Fact]
    public void Wave2b_drawings_round_trip_with_levels_and_poc_lines_are_dropped()
    {
        var set = new DrawingSet();
        var box = new DrawingObject { Id = 1, Tool = DrawingTools.GannBox, Points = [new(1, 1), new(9, 5)], Style = DrawingTools.FactoryStyle(DrawingTools.GannBox) };
        box.Style.Levels2![2].On = false;
        var fan = new DrawingObject { Id = 2, Tool = DrawingTools.GannFan, Points = [new(1, 1), new(5, 3)], Style = DrawingTools.FactoryStyle(DrawingTools.GannFan) };
        fan.Style.Mirrored = true;
        var arc = new DrawingObject { Id = 3, Tool = DrawingTools.FibArc, Pane = IndicatorRegistry.Cvd, Points = [new(1, 1), new(5, 3)], Style = DrawingTools.FactoryStyle(DrawingTools.FibArc) };
        arc.Style.FullArc = true;
        var hs = new DrawingObject { Id = 4, Tool = DrawingTools.HeadShoulders, Points = [.. Enumerable.Range(0, 7).Select(i => new DrawPoint(i * 60, i % 2))], Style = DrawingTools.FactoryStyle(DrawingTools.HeadShoulders) };
        var ext = new DrawingObject { Id = 5, Tool = DrawingTools.FibExtension, Points = [new(1, 1), new(2, 3), new(3, 2)], Style = new DrawingStyle() };   // styl z pliku bez poziomów
        set.For("MNQ").AddRange([box, fan, arc, hs, ext]);
        set.For("MNQ").AddRange([
            new DrawingObject { Id = 10, Tool = "pocline", Points = [new(1, 1)] },                                         // usunięte narzędzie
            new DrawingObject { Id = 11, Tool = DrawingTools.Gartley, Points = [new(1, 1), new(2, 2), new(3, 1), new(4, 2)] }, // Gartley ma 5
        ]);
        var json = JsonSerializer.Serialize(new ChartLayoutState { Layout = "1", Charts = [ChartSpec.Of("MNQ", "5m", "ETH", 0)], Drawings = set });
        var back = JsonSerializer.Deserialize<ChartLayoutState>(json)!;
        back.Normalize();
        var l = back.Drawings!.For("MNQ");
        Assert.Equal([1, 2, 3, 4, 5], l.Select(d => d.Id));
        Assert.False(l[0].Style.Levels2![2].On); Assert.Equal(7, l[0].Style.Levels!.Count);
        Assert.True(l[1].Style.Mirrored);
        Assert.True(l[2].Style.FullArc); Assert.Equal(IndicatorRegistry.Cvd, l[2].Pane);
        Assert.Equal(7, l[3].Points.Count);
        Assert.Equal(11, l[4].Style.Levels!.Count);   // brakujące poziomy = domyślne narzędzia
        // ulubione i „Set as default” z usuniętym narzędziem znikają
        var prefs = new DrawingPrefs { Favorites = ["pocline", DrawingTools.GannFan], Defaults = new() { ["weekpocline"] = new DrawingStyle() } };
        prefs.Normalize();
        Assert.Equal([DrawingTools.GannFan], prefs.Favorites);
        Assert.Empty(prefs.Defaults);
        Assert.Equal(9, prefs.StyleFor(DrawingTools.GannFan).Levels!.Count);
    }

    [Fact]
    public void Polygon_and_elliott_finish_on_right_click_after_the_minimum()
    {
        var c = new DrawingCreator();
        c.Start(Tool(DrawingTools.Polygon));
        c.Down(new Px(0, 0), new DrawPoint(1, 1)); c.Up(new Px(0, 0), new DrawPoint(1, 1));
        c.Down(new Px(50, 0), new DrawPoint(2, 1)); c.Up(new Px(50, 0), new DrawPoint(2, 1));
        Assert.False(c.FinishShort());                    // 2 < 3
        c.Move(new DrawPoint(3, 5));
        Assert.Equal(3, c.Preview()!.Count);               // zmienna liczba: postawione + kursor (nie 64 kopie kursora)
        c.Down(new Px(50, 50), new DrawPoint(3, 2)); c.Up(new Px(50, 50), new DrawPoint(3, 2));
        Assert.False(c.Finished);
        Assert.True(c.FinishShort());
        Assert.True(c.Finished);
        Assert.Equal(3, c.Placed.Count);

        c.Start(Tool(DrawingTools.Elliott));
        c.Down(new Px(0, 0), new DrawPoint(1, 1));
        Assert.False(c.FinishShort());
        c.Down(new Px(20, 0), new DrawPoint(2, 1));
        Assert.True(c.FinishShort());
        // narzędzie o stałej liczbie punktów: PPM nie kończy (anuluje wołający)
        c.Start(Tool(DrawingTools.Triangle));
        c.Down(new Px(0, 0), new DrawPoint(1, 1)); c.Down(new Px(9, 0), new DrawPoint(2, 1));
        Assert.False(c.FinishShort());
        Assert.Equal(3, c.Preview()!.Count);
    }

    [Fact]
    public void Brush_adds_points_while_the_button_is_held_and_finishes_on_release()
    {
        var c = new DrawingCreator();
        c.Start(Tool(DrawingTools.Brush));
        Assert.Null(c.Preview());
        c.Down(new Px(100, 100), new DrawPoint(1, 10));
        Assert.True(c.Pressed);
        Assert.False(c.Drag(new Px(103, 101), new DrawPoint(2, 10)));   // < krok: bez punktu
        Assert.Single(c.Placed);
        c.Drag(new Px(100 + DrawingCreator.BrushStep + 1, 100), new DrawPoint(3, 11));
        c.Drag(new Px(120, 112), new DrawPoint(4, 12));
        Assert.Equal(3, c.Placed.Count);
        Assert.Equal(4, c.Preview()!.Count);                              // w trakcie: punkty + kursor
        Assert.True(c.Up(new Px(130, 112), new DrawPoint(5, 12)));        // puszczenie kończy, z punktem końcowym
        Assert.Equal(4, c.Placed.Count);
        Assert.True(c.Finished);

        // sam klik bez ruchu: nic nie powstaje, narzędzie czeka dalej
        c.Start(Tool(DrawingTools.Marker));
        c.Down(new Px(10, 10), new DrawPoint(1, 1));
        Assert.False(c.Up(new Px(10, 10), new DrawPoint(1, 1)));
        Assert.Empty(c.Placed);
        Assert.True(c.Active);
        Assert.False(c.FinishShort());                                    // PPM nie dotyczy pędzla

        // limit 200 punktów kończy rysunek w trakcie
        c.Start(Tool(DrawingTools.Brush));
        c.Down(new Px(0, 0), new DrawPoint(0, 0));
        var done = false;
        for (var i = 1; i < 400 && !done; i++) done = c.Drag(new Px(i * 10, 0), new DrawPoint(i, 0));
        Assert.True(done);
        Assert.Equal(DrawingTools.MaxBrush, c.Placed.Count);
    }

    [Fact]
    public void Wave2_geometry_parallel_regression_arc_ellipse_angle()
    {
        // Price channel: równoległa przez trzeci punkt
        var (c1, c2) = DrawingGeometry.Parallel(new Px(0, 100), new Px(100, 50), new Px(50, 125));
        Assert.Equal(new Px(0, 150), c1); Assert.Equal(new Px(100, 100), c2);
        var (v1, v2) = DrawingGeometry.Parallel(new Px(10, 0), new Px(10, 100), new Px(40, 30));   // pionowy odcinek: przesunięcie w poziomie
        Assert.Equal(new Px(40, 0), v1); Assert.Equal(new Px(40, 100), v2);

        // regresja: punkty na prostej → σ = 0; znany zestaw
        var f = DrawingGeometry.Regression([10, 12, 14, 16]);
        Assert.Equal(10, f.Intercept, 9); Assert.Equal(2, f.Slope, 9); Assert.Equal(0, f.Sigma, 9);
        var g = DrawingGeometry.Regression([1, 3, 2, 4]);   // y = 1.3 + 0.8x, reszty −0.3, 0.9, −0.9, 0.3
        Assert.Equal(1.3, g.Intercept, 9); Assert.Equal(0.8, g.Slope, 9); Assert.Equal(Math.Sqrt((0.09 + 0.81 + 0.81 + 0.09) / 4), g.Sigma, 9);
        Assert.Equal(5, DrawingGeometry.Regression([5]).At(3));

        // łuk przez trzy punkty okręgu (środek 0,0, r 10): z (10,0) przez (0,10) do (−10,0) = pół okręgu zgodnie z ruchem wskazówek na ekranie (Y w dół)
        var a = DrawingGeometry.ArcThrough(new Px(10, 0), new Px(0, 10), new Px(-10, 0))!.Value;
        Assert.Equal(0, a.Center.X, 6); Assert.Equal(0, a.Center.Y, 6); Assert.Equal(10, a.R, 6);
        Assert.Equal(Math.PI, a.Sweep, 6);
        var b = DrawingGeometry.ArcThrough(new Px(10, 0), new Px(0, -10), new Px(-10, 0))!.Value;   // przez górę: w drugą stronę
        Assert.Equal(-Math.PI, b.Sweep, 6);
        Assert.Null(DrawingGeometry.ArcThrough(new Px(0, 0), new Px(5, 5), new Px(10, 10)));       // współliniowe

        // elipsa: oś a–b, trzeci punkt na osi małej → półoś = odległość od osi; punkt na elipsie poza osią leży na niej
        var e = DrawingGeometry.EllipseThrough(new Px(0, 0), new Px(100, 0), new Px(50, 30));
        Assert.Equal(new Px(50, 0), e.Center); Assert.Equal(50, e.Rx, 9); Assert.Equal(30, e.Ry, 9); Assert.Equal(0, e.AngleDeg, 9);
        var e2 = DrawingGeometry.EllipseThrough(new Px(0, 0), new Px(100, 0), new Px(50 + 30, 0.8 * 20));   // (u=30,v=16) na elipsie 50×20
        Assert.Equal(20, e2.Ry, 6);
        Assert.Equal(90, DrawingGeometry.EllipseThrough(new Px(0, 0), new Px(0, 100), new Px(10, 50)).AngleDeg, 9);

        // kąt na ekranie: w górę = dodatni
        Assert.Equal(45, DrawingGeometry.AngleDeg(new Px(0, 100), new Px(50, 50)), 9);
        Assert.Equal(-90, DrawingGeometry.AngleDeg(new Px(0, 0), new Px(0, 10)), 9);

        // pitchfork: mediana przez środek b–c, promień do krawędzi
        var (m, dir) = DrawingGeometry.PitchforkMedian(new Px(0, 50), new Px(100, 0), new Px(100, 100));
        Assert.Equal(new Px(100, 50), m); Assert.Equal(new Px(100, 0), dir);
        Assert.Equal(new Px(400, 50), DrawingGeometry.RayTo(new Px(100, 50), dir, 400));
        Assert.Null(DrawingGeometry.RayTo(new Px(100, 50), dir, 0));

        Assert.Equal("C", DrawingGeometry.WaveLabel(WaveLabels.Letters, 2));
        Assert.Equal("(iv)", DrawingGeometry.WaveLabel(WaveLabels.RomanBrackets, 3));
        Assert.Equal("5", DrawingGeometry.WaveLabel(WaveLabels.Numbers, 4));
    }

    [Fact]
    public void Wave2_handles_follow_the_old_lesson()
    {
        Px[] two = [new(0, 0), new(100, 50)];
        foreach (var t in new[] { DrawingTools.AngledLine, DrawingTools.LineArrow })
        {
            var h = DrawingGeometry.Handles(t, two);
            Assert.Equal(3, h.Count);
            Assert.True(h[2].Whole && h[2].Shape == DrawingGeometry.HandleShape.Square);   // środek = przesuń całość
        }
        var reg = DrawingGeometry.Handles(DrawingTools.Regression, two);
        Assert.All(reg, x => Assert.True(x.Shape == DrawingGeometry.HandleShape.Square && x.PPoint == -1));   // końce regresji: tylko czas
        var moved = DrawingGeometry.MoveHandle(DrawingTools.Regression, [new(1, 10), new(5, 20)], reg[1], new DrawPoint(9, 99));
        Assert.Equal(new DrawPoint(9, 20), moved[1]);
        Assert.Empty(DrawingGeometry.Handles(DrawingTools.Brush, two));
        Assert.Empty(DrawingGeometry.Handles(DrawingTools.FixedText, [new(5, 5)]));
        var tri = DrawingGeometry.Handles(DrawingTools.Triangle, [new(0, 0), new(10, 0), new(5, 9)]);
        Assert.Equal(3, tri.Count); Assert.All(tri, x => Assert.Equal(DrawingGeometry.HandleShape.Round, x.Shape));
    }

    [Fact]
    public void Wave2_drawings_round_trip_and_point_counts_are_checked()
    {
        var set = new DrawingSet();
        var poly = new DrawingObject { Id = 1, Tool = DrawingTools.Polygon, Points = [new(1, 1), new(2, 3), new(3, 1), new(4, 2), new(5, 0)], Style = DrawingTools.FactoryStyle(DrawingTools.Polygon) };
        var brush = new DrawingObject { Id = 2, Tool = DrawingTools.Marker, Pane = IndicatorRegistry.Cvd, Points = [.. Enumerable.Range(0, 50).Select(i => new DrawPoint(i * 60, i * 1.5))], Style = DrawingTools.FactoryStyle(DrawingTools.Marker) };
        var reg = new DrawingObject { Id = 3, Tool = DrawingTools.Regression, Points = [new(100, 1), new(900, 2)], Style = DrawingTools.FactoryStyle(DrawingTools.Regression) };
        reg.Style.DevUp = 2.5; reg.Style.DevDown = 1.5;
        var ell = new DrawingObject { Id = 4, Tool = DrawingTools.Elliott, Points = [new(1, 1), new(2, 2), new(3, 1)], Style = DrawingTools.FactoryStyle(DrawingTools.Elliott) };
        ell.Style.Labels = WaveLabels.Roman;
        var note = new DrawingObject { Id = 5, Tool = DrawingTools.Note, Points = [new(7, 7)], Style = DrawingTools.FactoryStyle(DrawingTools.Note) };
        note.Style.AlwaysShowText = true; note.Style.Text = "two\nlines";
        var fixedText = new DrawingObject { Id = 6, Tool = DrawingTools.FixedText, Points = [new(250_000, 0.4)], Style = DrawingTools.FactoryStyle(DrawingTools.FixedText) };
        set.For("MNQ").AddRange([poly, brush, reg, ell, note, fixedText]);
        set.For("MNQ").AddRange([
            new DrawingObject { Id = 10, Tool = DrawingTools.Polygon, Points = [new(1, 1), new(2, 2)] },                       // wielokąt < 3 punktów
            new DrawingObject { Id = 11, Tool = DrawingTools.Brush, Points = [new(1, 1)] },                                    // pędzel z 1 punktem
            new DrawingObject { Id = 12, Tool = DrawingTools.Triangle, Points = [new(1, 1), new(2, 2), new(3, 3), new(4, 4)] }, // trójkąt ma 3
            new DrawingObject { Id = 13, Tool = DrawingTools.Regression, Pane = IndicatorRegistry.Delta, Points = [new(1, 1), new(2, 2)] }, // regresja w podoknie — nie
        ]);
        var json = JsonSerializer.Serialize(new ChartLayoutState { Layout = "1", Charts = [ChartSpec.Of("MNQ", "5m", "ETH", 0)], Drawings = set });
        var back = JsonSerializer.Deserialize<ChartLayoutState>(json)!;
        back.Normalize();
        var l = back.Drawings!.For("MNQ");
        Assert.Equal([1, 2, 3, 4, 5, 6], l.Select(d => d.Id));
        Assert.Equal(5, l[0].Points.Count);
        Assert.Equal(50, l[1].Points.Count); Assert.Equal(IndicatorRegistry.Cvd, l[1].Pane); Assert.Equal(20, l[1].Style.Width);   // Marker: 20 px przeżywa (limit 40, nie 6)
        Assert.Equal((2.5, 1.5), (l[2].Style.DevUp, l[2].Style.DevDown));
        Assert.Equal(WaveLabels.Roman, l[3].Style.Labels);
        Assert.True(l[4].Style.AlwaysShowText);
        Assert.Equal(new DrawPoint(250_000, 0.4), l[5].Points[0]);
    }
}
