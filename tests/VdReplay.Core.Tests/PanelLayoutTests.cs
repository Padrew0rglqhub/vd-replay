using System.Text.Json;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

public class PanelLayoutTests
{
    private static void Near(double expected, double actual, double eps = 1e-9) => Assert.InRange(actual, expected - eps, expected + eps);
    private static void Near(PRect e, PRect a, double eps = 1e-9) { Near(e.X, a.X, eps); Near(e.Y, a.Y, eps); Near(e.W, a.W, eps); Near(e.H, a.H, eps); }

    private static ChartLayoutState Legacy(string layout, double a, double b, params (string Sym, int Slot, bool Detached)[] charts)
    {
        var st = new ChartLayoutState { Layout = layout, SplitA = a, SplitB = b };
        foreach (var (sym, slot, det) in charts) st.Charts.Add(new ChartSpec { Symbol = sym, Slot = slot, Detached = det, Left = det ? 2000 : null, Top = det ? 100 : null, Width = det ? 900 : null, Height = det ? 600 : null });
        return st;
    }

    // ───────────────────────── migracja ─────────────────────────
    [Fact]
    public void Migration_FourSlots_BecomeQuarterRectsWithSplits()
    {
        var st = Legacy("4", 0.6, 0.4, ("NQ", 0, false), ("ES", 1, false), ("MGC", 2, false), ("NQ", 3, false));
        st.Normalize();
        Assert.Equal(4, st.Windows!.Count);
        PRect R(int i) => PanelLayout.TopOf(st.Windows, st.Charts[i].Id)!.Rect;
        Near(new PRect(0, 0, 0.6, 0.4), R(0));
        Near(new PRect(0.6, 0, 0.4, 0.4), R(1));
        Near(new PRect(0, 0.4, 0.6, 0.6), R(2));
        Near(new PRect(0.6, 0.4, 0.4, 0.6), R(3));
    }

    [Fact]
    public void Migration_ThreeSlots_BigLeftAndTwoRight()
    {
        var st = Legacy("3", 0.5, 0.5, ("NQ", 1, false), ("ES", 0, false), ("MGC", 2, false));
        st.Normalize();
        Near(new PRect(0, 0, 0.5, 1), PanelLayout.TopOf(st.Windows!, st.Charts[1].Id)!.Rect);
        Near(new PRect(0.5, 0, 0.5, 0.5), PanelLayout.TopOf(st.Windows!, st.Charts[0].Id)!.Rect);
        Near(new PRect(0.5, 0.5, 0.5, 0.5), PanelLayout.TopOf(st.Windows!, st.Charts[2].Id)!.Rect);
    }

    [Fact]
    public void Migration_DetachedChart_KeepsItsWindowGeometry()
    {
        var st = Legacy("2v", 0.3, 0.5, ("NQ", 0, false), ("ES", 1, false), ("MGC", -1, true));
        st.Normalize();
        var det = PanelLayout.TopOf(st.Windows!, st.Charts[2].Id)!;
        Assert.True(det.Detached);
        Assert.Equal(2000, det.WinLeft); Assert.Equal(900, det.WinWidth);
        Near(new PRect(0, 0, 1, 0.3), PanelLayout.TopOf(st.Windows!, st.Charts[0].Id)!.Rect);
    }

    [Fact]
    public void Migration_GivesUniqueIds_AndKeepsChartSettings()
    {
        var st = Legacy("2h", 0.5, 0.5, ("NQ", 0, false), ("ES", 1, false));
        st.Charts[1].Kind = ChartSpec.KindTpo;
        st.Charts[0].VaToolbar = true;
        st.Normalize();
        Assert.Equal(2, st.Charts.Select(c => c.Id).Distinct().Count());
        Assert.All(st.Charts, c => Assert.True(c.Id > 0));
        Assert.True(st.Charts[0].VaToolbar);
        Assert.True(st.Charts[1].IsTpo);
        Assert.NotNull(st.Charts[1].Tpo);
    }

    [Fact]
    public void Migration_OldJson_WithoutWindows_LoadsSameLayout()
    {
        const string json = "{\"Layout\":\"2h\",\"SplitA\":0.7,\"Charts\":[{\"Symbol\":\"NQ\",\"Interval\":\"1m\",\"Mode\":\"ETH\",\"Slot\":0},{\"Symbol\":\"ES\",\"Interval\":\"5m\",\"Mode\":\"ETH\",\"Slot\":1}]}";
        var st = JsonSerializer.Deserialize<ChartLayoutState>(json)!;
        st.Normalize();
        Assert.Equal(2, st.Windows!.Count);
        Near(new PRect(0, 0, 0.7, 1), PanelLayout.TopOf(st.Windows, st.Charts[0].Id)!.Rect);
        Near(new PRect(0.7, 0, 0.3, 1), PanelLayout.TopOf(st.Windows, st.Charts[1].Id)!.Rect);
    }

    // ───────────────────────── normalizacja ─────────────────────────
    [Fact]
    public void Normalize_DropsUnknownPanels_AndPlacesMissingOnes()
    {
        var st = new ChartLayoutState { Charts = [new ChartSpec { Id = 1 }, new ChartSpec { Id = 2 }], Panels = [new PanelSpec { Id = 3 }] };
        st.Windows = [PanelNode.Single(1, new PRect(0, 0, 0.5, 1)), PanelNode.Single(99, new PRect(0.5, 0, 0.5, 1))];
        st.Normalize();
        Assert.Equal(new[] { 1, 2, 3 }, st.Windows!.SelectMany(w => w.PanelIds()).OrderBy(i => i));
        Assert.False(PanelLayout.TopOf(st.Windows!, 2)!.Rect.Intersects(new PRect(0, 0, 0.5, 1)));   // brakujący panel w wolnym miejscu
    }

    [Fact]
    public void Normalize_GroupWithOneTab_BecomesPanel_AndBindWithOneChild_BecomesWindow()
    {
        var st = new ChartLayoutState { Charts = [new ChartSpec { Id = 1 }, new ChartSpec { Id = 2 }] };
        st.Windows =
        [
            new PanelNode { Kind = PanelNode.KindGroup, Rect = new PRect(0, 0, 0.5, 1), Children = [new PanelNode { Id = 1 }, new PanelNode { Id = 77 }] },
            new PanelNode { Kind = PanelNode.KindBind, Rect = new PRect(0.5, 0, 0.5, 1), Children = [new PanelNode { Id = 2, ML = 0, MT = 0, MR = 0, MB = 0 }] },
        ];
        st.Normalize();
        Assert.All(st.Windows!, w => Assert.True(w.IsPanel));
        Near(new PRect(0, 0, 0.5, 1), PanelLayout.TopOf(st.Windows!, 1)!.Rect);
        Near(new PRect(0.5, 0, 0.5, 1), PanelLayout.TopOf(st.Windows!, 2)!.Rect);
    }

    [Fact]
    public void Normalize_DuplicatePanelInTwoWindows_KeepsOne()
    {
        var st = new ChartLayoutState { Charts = [new ChartSpec { Id = 1 }] };
        st.Windows = [PanelNode.Single(1, new PRect(0, 0, 1, 1)), PanelNode.Single(1, new PRect(0, 0, 0.5, 0.5))];
        st.Normalize();
        Assert.Single(st.Windows!);
    }

    [Fact]
    public void Normalize_ClampsRectsIntoArea()
    {
        var st = new ChartLayoutState { Charts = [new ChartSpec { Id = 1 }] };
        st.Windows = [new PanelNode { Id = 1, X = 0.9, Y = -0.2, W = 0.5, H = double.NaN }];
        st.Normalize();
        var r = st.Windows![0].Rect;
        Assert.InRange(r.X, 0, 1); Assert.InRange(r.Y, 0, 1); Assert.InRange(r.Right, 0, 1 + 1e-9); Assert.InRange(r.Bottom, 0, 1 + 1e-9);
    }

    // ───────────────────────── przyciąganie ─────────────────────────
    [Fact]
    public void Snap_Move_ToAreaEdges()
    {
        var r = PanelLayout.Snap(new PRect(5, 6, 300, 200), [], 1000, 800, 8);
        Near(new PRect(0, 0, 300, 200), r);
        var r2 = PanelLayout.Snap(new PRect(695, 596, 300, 200), [], 1000, 800, 8);
        Near(new PRect(700, 600, 300, 200), r2);
    }

    [Fact]
    public void Snap_Move_ToNeighbourEdge_KeepsSize()
    {
        var other = new PRect(0, 0, 400, 500);
        var r = PanelLayout.Snap(new PRect(406, 100, 300, 200), [other], 1000, 800, 8);
        Near(new PRect(400, 100, 300, 200), r);
    }

    [Fact]
    public void Snap_FarAway_NoChange()
    {
        var r = PanelLayout.Snap(new PRect(420, 120, 300, 200), [new PRect(0, 0, 400, 100)], 1000, 800, 8);
        Near(new PRect(420, 120, 300, 200), r);
    }

    [Fact]
    public void Snap_IgnoresWindowsNotAlongside()
    {
        // okno daleko w pionie: jego krawędź X=400 nie przyciąga
        var r = PanelLayout.Snap(new PRect(405, 600, 200, 100), [new PRect(0, 0, 400, 100)], 1000, 800, 8);
        Near(405, r.X);
    }

    [Fact]
    public void Snap_Resize_MovesOnlyGrabbedEdge()
    {
        var r = PanelLayout.Snap(new PRect(100, 100, 295, 200), [new PRect(400, 0, 300, 500)], 1000, 800, 8, SnapEdges.Right);
        Near(new PRect(100, 100, 300, 200), r);
    }

    // ───────────────────────── wolne miejsce / kaskada ─────────────────────────
    [Fact]
    public void FreeSpot_EmptyArea_IsWholeArea()
    {
        Near(new PRect(0, 0, 1, 1), PanelLayout.FreeSpot([], 0.2, 0.2)!.Value);
    }

    [Fact]
    public void FreeSpot_FindsRightHalf()
    {
        var r = PanelLayout.FreeSpot([new PRect(0, 0, 0.5, 1)], 0.2, 0.2)!.Value;
        Near(new PRect(0.5, 0, 0.5, 1), r);
    }

    [Fact]
    public void FreeSpot_FullArea_IsNull_AndPlaceCascades()
    {
        var windows = new List<PanelNode> { new() { Id = 1, Rect = new PRect(0, 0, 0.5, 1), Z = 1 }, new() { Id = 2, Rect = new PRect(0.5, 0, 0.5, 1), Z = 2 } };
        Assert.Null(PanelLayout.FreeSpot(windows.Select(w => w.Rect), 0.2, 0.2));
        var n = PanelLayout.Place(windows, 3, 0.2, 0.2, 0.02, 0.03, 0.4, 0.4);
        Assert.Equal(3, n.Z);
        Near(0.52, n.X);
        Near(0.03, n.Y);
    }

    // ───────────────────────── Bind ─────────────────────────
    private static List<PanelNode> Grid4() =>
    [
        new() { Id = 1, Rect = new PRect(0, 0, 0.5, 0.5), Z = 1 },
        new() { Id = 2, Rect = new PRect(0.5, 0, 0.5, 0.5), Z = 2 },
        new() { Id = 3, Rect = new PRect(0, 0.5, 0.5, 0.5), Z = 3 },
        new() { Id = 4, Rect = new PRect(0.5, 0.5, 0.5, 0.5), Z = 4 },
    ];

    [Fact]
    public void Bind_KeepsGeometry_AsPercentMargins()
    {
        var w = Grid4();
        var bind = PanelLayout.CreateBind(w, [w[0], w[1]])!;
        Assert.Equal(3, w.Count);
        Near(new PRect(0, 0, 1, 0.5), bind.Rect);
        var c1 = bind.Children!.Single(c => c.Id == 1); var c2 = bind.Children!.Single(c => c.Id == 2);
        Near(0, c1.ML); Near(50, c1.MR); Near(0, c1.MT); Near(0, c1.MB);
        Near(50, c2.ML); Near(0, c2.MR);
        Near(new PRect(0.5, 0, 0.5, 0.5), PanelLayout.ChildRect(bind.Rect, c2));
    }

    [Fact]
    public void Bind_LessThanTwo_DoesNothing()
    {
        var w = Grid4();
        Assert.Null(PanelLayout.CreateBind(w, [w[0]]));
        Assert.Equal(4, w.Count);
    }

    [Fact]
    public void Unbind_AfterMove_RestoresChildrenAtCurrentPlace()
    {
        var w = Grid4();
        var bind = PanelLayout.CreateBind(w, [w[2], w[3]])!;
        bind.Rect = bind.Rect.Offset(0, -0.25);   // Bind przesunięty jako całość
        var kids = PanelLayout.Unbind(w, bind);
        Assert.Equal(4, w.Count);
        Near(new PRect(0, 0.25, 0.5, 0.5), kids.Single(k => k.Id == 3).Rect);
        Near(new PRect(0.5, 0.25, 0.5, 0.5), kids.Single(k => k.Id == 4).Rect);
        Assert.All(kids, k => { Assert.Equal(0, k.ML); Assert.Equal(0, k.MR); });
    }

    [Fact]
    public void Bind_Resize_ScalesChildren()
    {
        var w = Grid4();
        var bind = PanelLayout.CreateBind(w, [w[0], w[1]])!;
        bind.Rect = new PRect(0, 0, 0.5, 0.5);
        var kids = PanelLayout.Unbind(w, bind);
        Near(new PRect(0, 0, 0.25, 0.5), kids.Single(k => k.Id == 1).Rect);
        Near(new PRect(0.25, 0, 0.25, 0.5), kids.Single(k => k.Id == 2).Rect);
    }

    [Fact]
    public void Bind_IncludingBind_Flattens()
    {
        var w = Grid4();
        var b1 = PanelLayout.CreateBind(w, [w[0], w[1]])!;
        var b2 = PanelLayout.CreateBind(w, [b1, w.Single(x => x.Id == 3)])!;
        Assert.Equal(3, b2.Children!.Count);
        Assert.All(b2.Children!, c => Assert.True(c.IsPanel));
        Near(new PRect(0.5, 0, 0.5, 0.5), PanelLayout.ChildRect(b2.Rect, b2.Children!.Single(c => c.Id == 2)));
    }

    [Fact]
    public void BindSplitter_MovesTouchingEdges()
    {
        var w = Grid4();
        var bind = PanelLayout.CreateBind(w, [w[0], w[1]])!;
        var at = PanelLayout.MoveBindEdge(bind, vertical: true, pos: 50, to: 70);
        Near(70, at);
        Near(30, bind.Children!.Single(c => c.Id == 1).MR);
        Near(70, bind.Children!.Single(c => c.Id == 2).ML);
        Near(95, PanelLayout.MoveBindEdge(bind, true, 70, 120));   // przycięte do minimum 5 %
    }

    [Fact]
    public void Remove_FromBind_LastChildBecomesWindowInPlace()
    {
        var w = Grid4();
        PanelLayout.CreateBind(w, [w[0], w[1]]);
        Assert.True(PanelLayout.Remove(w, 1));
        var n = PanelLayout.TopOf(w, 2)!;
        Assert.True(n.IsPanel);
        Near(new PRect(0.5, 0, 0.5, 0.5), n.Rect);
    }

    // ───────────────────────── Group ─────────────────────────
    [Fact]
    public void Group_DropOnHeader_MakesTabsInTargetPlace()
    {
        var w = Grid4();
        var g = PanelLayout.Group(w, w[1], w[3])!;
        Assert.Equal(3, w.Count);
        Assert.True(g.IsGroup);
        Assert.Equal(new[] { 2, 4 }, g.PanelIds());
        Assert.Equal(1, g.Tab);
        Near(new PRect(0.5, 0, 0.5, 0.5), g.Rect);
    }

    [Fact]
    public void Group_IntoExistingGroup_AppendsTab()
    {
        var w = Grid4();
        var g = PanelLayout.Group(w, w[0], w[1])!;
        PanelLayout.Group(w, g, w.Single(x => x.Id == 3));
        Assert.Equal(new[] { 1, 2, 3 }, g.PanelIds());
        Assert.Equal(2, g.Tab);
    }

    [Fact]
    public void Ungroup_TabOut_LeavesPanel()
    {
        var w = Grid4();
        var g = PanelLayout.Group(w, w[0], w[1])!;
        var n = PanelLayout.Ungroup(w, 2, new PRect(0.6, 0.1, 0.3, 0.3))!;
        Near(new PRect(0.6, 0.1, 0.3, 0.3), n.Rect);
        var back = PanelLayout.TopOf(w, 1)!;
        Assert.True(back.IsPanel);
        Near(new PRect(0, 0, 0.5, 0.5), back.Rect);
        Assert.Equal(4, w.Count);
        _ = g;
    }

    [Fact]
    public void Group_InsideBind_KeepsMargins()
    {
        var w = Grid4();
        var bind = PanelLayout.CreateBind(w, [w[0], w[1]])!;
        var target = bind.Children!.Single(c => c.Id == 2);
        var g = PanelLayout.Group(w, target, w.Single(x => x.Id == 4))!;
        Assert.Contains(g, bind.Children!);
        Near(50, g.ML);
        Assert.Equal(new[] { 2, 4 }, g.PanelIds());
    }

    [Fact]
    public void Group_BindAsSource_Refused()
    {
        var w = Grid4();
        var bind = PanelLayout.CreateBind(w, [w[0], w[1]])!;
        Assert.Null(PanelLayout.Group(w, w.Single(x => x.Id == 3), bind));
    }

    // ───────────────────────── z-order ─────────────────────────
    [Fact]
    public void BringToFront_MakesHighestZ()
    {
        var w = Grid4();
        PanelLayout.BringToFront(w, w[0]);
        Assert.Equal(4, w[0].Z);
        Assert.Equal(new[] { 1, 2, 3, 4 }, w.Select(x => x.Z).OrderBy(z => z));
    }

    // ───────────────────────── zapis i odczyt ─────────────────────────
    [Fact]
    public void Json_RoundTrip_KeepsBindGroupAndDetached()
    {
        var st = new ChartLayoutState
        {
            Charts = [new ChartSpec { Id = 1, Symbol = "NQ" }, new ChartSpec { Id = 2, Symbol = "ES" }, new ChartSpec { Id = 3, Symbol = "MGC" }, new ChartSpec { Id = 4, Kind = ChartSpec.KindTpo }],
            Panels = [new PanelSpec { Id = 5, Kind = PanelSpec.KindWatchlist, Symbols = ["NQ", "ES"] }, new PanelSpec { Id = 6, Kind = PanelSpec.KindTimeSales }],
        };
        st.Windows =
        [
            new PanelNode { Kind = PanelNode.KindBind, Rect = new PRect(0, 0, 0.8, 0.6), Z = 1, Children = [new PanelNode { Id = 1, MR = 50 }, new PanelNode { Id = 2, ML = 50 }] },
            new PanelNode { Kind = PanelNode.KindGroup, Rect = new PRect(0.8, 0.3, 0.2, 0.7), Z = 2, Tab = 1, Children = [new PanelNode { Id = 4 }, new PanelNode { Id = 6 }] },
            new PanelNode { Id = 3, Rect = new PRect(0, 0.6, 0.8, 0.4), Z = 3, Detached = true, WinLeft = 1950, WinTop = 40, WinWidth = 900, WinHeight = 500 },
            new PanelNode { Id = 5, Rect = new PRect(0.8, 0, 0.2, 0.3), Z = 4, Maximized = true },
        ];
        st.Normalize();
        var back = JsonSerializer.Deserialize<ChartLayoutState>(JsonSerializer.Serialize(st))!;
        back.Normalize();
        Assert.Equal(4, back.Windows!.Count);
        var bind = back.Windows.Single(w => w.IsBind);
        Near(50, bind.Children!.Single(c => c.Id == 1).MR);
        var grp = back.Windows.Single(w => w.IsGroup);
        Assert.Equal(1, grp.Tab); Assert.Equal(new[] { 4, 6 }, grp.PanelIds());
        var det = PanelLayout.TopOf(back.Windows, 3)!;
        Assert.True(det.Detached); Assert.Equal(1950, det.WinLeft);
        Assert.True(PanelLayout.TopOf(back.Windows, 5)!.Maximized);
        Assert.Equal(new[] { "NQ", "ES" }, back.Panels!.Single(p => p.Id == 5).Symbols);
    }

    // ───────────────────────── workspace ↔ sesja ─────────────────────────
    [Fact]
    public void ForSession_TakesWindowsFromWorkspace_SymbolsAndDrawingsFromSession()
    {
        var ws = Legacy("2h", 0.5, 0.5, ("NQ", 0, false), ("ES", 1, false)); ws.Normalize();
        var ses = ws.Clone();
        ses.Charts[0].Symbol = "MGC"; ses.Charts[0].Interval = "15m";
        ses.Windows = [PanelNode.Single(ses.Charts[0].Id, new PRect(0, 0, 1, 1))];
        ses.Drawings = new VdReplay.Core.Drawing.DrawingSet();
        var st = PanelLayout.ForSession(ws, ses);
        Assert.Equal(2, st.Windows!.Count);
        Assert.Equal("MGC", st.Charts[0].Symbol); Assert.Equal("15m", st.Charts[0].Interval);
        Assert.Equal("ES", st.Charts[1].Symbol);
        Assert.Same(ses.Drawings.GetType(), st.Drawings!.GetType());
    }

    [Fact]
    public void Workspaces_Normalize_AddsMain_AndDropsDuplicates()
    {
        var fb = ChartLayoutState.Single("NQ", "5m", "ETH");
        var empty = new List<WorkspaceEntry>();
        Assert.Equal("Main", PanelLayout.NormalizeWorkspaces(empty, null, fb));
        Assert.Single(empty);
        var list = new List<WorkspaceEntry> { new() { Name = "A" }, new() { Name = "a" }, new() { Name = " B " } };
        Assert.Equal("B", PanelLayout.NormalizeWorkspaces(list, "b", fb));
        Assert.Equal(new[] { "A", "B" }, list.Select(w => w.Name));
        Assert.False(PanelLayout.NameFree(list, "a"));
        Assert.True(PanelLayout.NameFree(list, "C"));
    }

    [Fact]
    public void LinkedEdge_TpoLeft_TwoChartsRight_RightEdgePullsBothCharts()
    {
        var tpo = new PRect(0, 0, 400, 800);
        var others = new List<PRect> { new(400, 0, 600, 400), new(400, 400, 600, 400) };
        var (same, opp) = PanelLayout.LinkedEdge(tpo, others, SnapEdges.Right, 8);
        Assert.Empty(same);
        Assert.Equal([0, 1], opp);
        Assert.Equal(new PRect(500, 0, 500, 400), PanelLayout.WithEdge(others[0], SnapEdges.Left, 500));
    }

    [Fact]
    public void LinkedEdge_TopChartLeftEdge_AlsoMovesBottomChart()
    {
        var top = new PRect(400, 0, 600, 400);
        var others = new List<PRect> { new(0, 0, 400, 800), new(400, 400, 600, 400) };
        var (same, opp) = PanelLayout.LinkedEdge(top, others, SnapEdges.Left, 8);
        Assert.Equal([0], opp);
        Assert.Equal([1], same);
    }

    [Fact]
    public void LinkedEdge_HorizontalSplit_OnlyChartsOnRight()
    {
        var top = new PRect(400, 0, 600, 400);
        var others = new List<PRect> { new(0, 0, 400, 800), new(400, 400, 600, 400) };
        var (same, opp) = PanelLayout.LinkedEdge(top, others, SnapEdges.Bottom, 8);
        Assert.Empty(same);
        Assert.Equal([1], opp);
    }

    [Fact]
    public void LinkedEdge_FarWindow_NotLinked()
    {
        var a = new PRect(0, 0, 400, 400);
        var others = new List<PRect> { new(450, 0, 400, 400), new(400, 500, 400, 300) };
        var (same, opp) = PanelLayout.LinkedEdge(a, others, SnapEdges.Right, 8);
        Assert.Empty(same); Assert.Empty(opp);
    }
}
