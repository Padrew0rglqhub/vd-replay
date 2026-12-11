using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.Core.Trading;
using VdReplay.Core.Trading.Prop;
using UniformGrid = System.Windows.Controls.Primitives.UniformGrid;

namespace VdReplay.App.Views;

/// <summary>
/// Trade panel = nasz BRAIN Trade Panel na symulatorze: konto SIM (saldo, equity, dzienny P/L), ryzyko $ / % z kafelkami (ołówek), LONG / SHORT
/// (propozycja na aktywnym wykresie), podział celów suwakami, TRADE, 25/50/75%, SL→BE, szybkie wejścia (ilość ręczna, ASK/BID/MKT, Flatten,
/// Reverse, Cancel) i lista zleceń (edycja przeciąganiem linii na wykresie, krzyżyk = anuluj).
/// </summary>
internal sealed class TradePanelView : ScrollViewer
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);
    private readonly TradingHub _hub;
    private readonly TextBlock _account = T("", 12.5, "TextBrush", true), _balance = T("", 13, "TextBrush", true), _equity = T("", 13, "TextBrush", true), _day = T("", 13, "TextBrush", true);
    private readonly TextBlock _sizing = T("", 12, "TextSoftBrush"), _msg = T("", 12, "MutedBrush"), _pos = T("", 12, "TextSoftBrush");
    private readonly ComboBox _contract = new() { Width = 84, Height = 26, Focusable = false };
    private readonly StackPanel _tiles = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _risk = new() { Width = 70, Height = 26, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Button _usd = Chip("$"), _pct = Chip("%");
    private readonly StackPanel _targets = new();
    private readonly StackPanel _orders = new();
    private readonly TextBox _qty = new() { Width = 46, Height = 26, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Border _accEdit = new() { Visibility = Visibility.Collapsed }, _tileEdit = new() { Visibility = Visibility.Collapsed };
    private readonly TextBox _startBal = new() { Width = 90, Height = 26 }, _comm = new() { Width = 60, Height = 26 }, _tileText = new() { Height = 26, MinWidth = 160 };
    // pasek statusu propa (pod wierszem konta): status, do max loss + podłoga, dzienny limit, cel, dni, consistency
    private readonly Border _propBar = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 8, 0, 0) };
    private readonly Border _propPill = new() { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _propPillText = new() { FontSize = 11, FontWeight = FontWeights.Bold };
    private readonly TextBlock _propMl = T("", 12.5, "TextBrush", true), _propDaily = T("", 12.5, "TextBrush", true), _propTarget = T("", 12.5, "TextBrush", true),
        _propDays = T("", 12.5, "TextBrush", true), _propCons = T("", 12.5, "TextBrush", true), _propFloor = T("", 12.5, "TextBrush", true);
    private readonly Border _propChip = new() { CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Prop mode: challenge rules on this SIM account" };
    private int _ordersVer = -1, _targetsKey = -1;
    private string _contractUnder = "";
    private bool _updating;

    public TradePanelView(TradingHub hub, TradePanelViewModel? owner = null)
    {
        _hub = hub;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        var root = new StackPanel { Margin = new Thickness(10, 8, 10, 10) };
        Content = root;

        // konto
        var sim = new Border { Background = Res<Brush>("PocBrush"), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "SIM", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Res<Brush>("OnAccentBrush") }, ToolTip = "Simulated account - no broker, no real orders" };
        _contract.SelectionChanged += (_, _) => { if (!_updating && _contract.SelectedItem is string c) _hub.SetContract(_hub.ActiveUnderlying, c); };
        var gear = Ghost("IconGear", "Account: start balance and commission", () => { _accEdit.Visibility = _accEdit.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; FillAccountEdit(); });
        var accRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(gear, Dock.Right); accRow.Children.Add(gear);
        DockPanel.SetDock(_contract, Dock.Right); _contract.Margin = new Thickness(0, 0, 4, 0); accRow.Children.Add(_contract);
        _propChip.Background = Res<Brush>("WarnBrush");
        _propChip.Child = new TextBlock { Text = "PROP", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Res<Brush>("OnAccentBrush") };
        _propChip.MouseLeftButtonUp += (_, _) => OpenProp();
        accRow.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { sim, _propChip, _account } });
        root.Children.Add(accRow);
        _accEdit.Child = new WrapPanel
        {
            Margin = new Thickness(0, 6, 0, 0),
            Children = { Lbl("Start $"), _startBal, Lbl("Commission / contract / side $"), _comm, Btn("Apply", ApplyAccount), Btn("Prop mode…", OpenProp) },
        };
        root.Children.Add(_accEdit);
        root.Children.Add(BuildPropBar());
        var stats = new UniformGrid3();
        stats.Add("BALANCE", _balance); stats.Add("EQUITY", _equity); stats.Add("DAY P/L", _day);
        stats.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(stats);

        // ryzyko
        root.Children.Add(Section("RISK"));
        _usd.Click += (_, _) => SetPercent(false); _pct.Click += (_, _) => SetPercent(true);
        _risk.LostFocus += (_, _) => ApplyRisk();
        _risk.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) ApplyRisk(); };
        var riskRow = new WrapPanel();
        riskRow.Children.Add(_usd); riskRow.Children.Add(_pct); riskRow.Children.Add(_tiles); riskRow.Children.Add(_risk);
        riskRow.Children.Add(Ghost("IconEdit", "Edit the tiles", () => { _tileEdit.Visibility = _tileEdit.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; _tileText.Text = string.Join(", ", _hub.Settings.CurrentTiles.Select(v => v.ToString(Inv))); }));
        root.Children.Add(riskRow);
        _tileEdit.Child = new WrapPanel { Margin = new Thickness(0, 4, 0, 0), Children = { _tileText, Btn("Save tiles", ApplyTiles) } };
        root.Children.Add(_tileEdit);
        _sizing.Margin = new Thickness(0, 6, 0, 0);
        root.Children.Add(_sizing);

        // propozycja
        var lr = new UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
        lr.Children.Add(Big("LONG", "AccentBrush", () => _hub.StartProposal(1)));
        lr.Children.Add(Big("SHORT", "DangerBrush", () => _hub.StartProposal(-1)));
        root.Children.Add(lr);
        root.Children.Add(_targets);
        var trade = new Button { Style = Res<Style>("PrimaryButton"), Content = "TRADE", Height = 32, Margin = new Thickness(0, 6, 0, 0), Focusable = false, ToolTip = "Send the proposal: entry now, SL/TP active once filled" };
        trade.Click += (_, _) => _hub.Order("Send the trade proposal" + (_hub.Proposal.Spec is { } ps ? " on " + ps.Symbol : ""), d => d.Trade(_hub.Proposal));
        root.Children.Add(trade);

        // pozycja
        root.Children.Add(Section("POSITION"));
        root.Children.Add(_pos);
        var part = new UniformGrid { Columns = 4, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var share in new[] { 0.25, 0.5, 0.75 })
            part.Children.Add(Btn((share * 100).ToString("0", Inv) + "%", () => _hub.Run(d => d.ClosePart(_hub.ActiveContract, share))));
        part.Children.Add(Btn("SL → BE", () => _hub.Run(d => d.BreakEven(_hub.ActiveContract))));
        root.Children.Add(part);

        // szybkie wejścia
        root.Children.Add(Section("QUICK"));
        _qty.LostFocus += (_, _) => ApplyQty();
        var qtyRow = new StackPanel { Orientation = Orientation.Horizontal };
        qtyRow.Children.Add(Lbl("Qty"));
        qtyRow.Children.Add(Btn("−", () => { _hub.Settings.QuickQuantity = Math.Max(1, _hub.Settings.QuickQuantity - 1); _hub.TouchSettings(); }, 30));
        qtyRow.Children.Add(_qty);
        qtyRow.Children.Add(Btn("+", () => { _hub.Settings.QuickQuantity = Math.Min(99, _hub.Settings.QuickQuantity + 1); _hub.TouchSettings(); }, 30));
        root.Children.Add(qtyRow);
        var quick = new UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 0) };
        quick.Children.Add(Btn("Buy ASK", () => Quick(1, QuickPrice.Ask), ink: "AccentBrush"));
        quick.Children.Add(Btn("Sell BID", () => Quick(-1, QuickPrice.Bid), ink: "DangerBrush"));
        quick.Children.Add(Btn("Buy MKT", () => Quick(1, QuickPrice.Market), ink: "AccentBrush"));
        quick.Children.Add(Btn("Sell MKT", () => Quick(-1, QuickPrice.Market), ink: "DangerBrush"));
        root.Children.Add(quick);
        var acts = new UniformGrid { Columns = 3, Margin = new Thickness(0, 4, 0, 0) };
        acts.Children.Add(Btn("Flatten", () => _hub.Run(d => d.Flatten(_hub.ActiveContract))));
        acts.Children.Add(Btn("Reverse", () => _hub.Run(d => d.Reverse(_hub.ActiveContract))));
        acts.Children.Add(Btn("Break even", () => _hub.Run(d => d.BreakEven(_hub.ActiveContract))));
        acts.Children.Add(Btn("Cancel orders", () => _hub.Run(d => d.Cancel(_hub.ActiveContract))));
        acts.Children.Add(Btn("Cancel limits", () => _hub.Run(d => d.Cancel(_hub.ActiveContract, OrderType.Limit))));
        acts.Children.Add(Btn("Cancel stops", () => _hub.Run(d => d.Cancel(_hub.ActiveContract, OrderType.Stop))));
        root.Children.Add(acts);

        // zlecenia
        root.Children.Add(Section("ORDERS"));
        root.Children.Add(_orders);
        _msg.Margin = new Thickness(0, 8, 0, 0); _msg.TextWrapping = TextWrapping.Wrap;
        root.Children.Add(_msg);

        // widok żyje tyle co panel (przenoszony między oknami) — subskrypcja do zamknięcia panelu, nie do Loaded/Unloaded
        _hub.Updated += Refresh;
        if (owner is not null) owner.Closed += () => _hub.Updated -= Refresh;
        Refresh();
    }

    private void Quick(int side, QuickPrice how)
    {
        ApplyQty();
        _hub.Order(TradingHub.Describe(side, _hub.Settings.QuickQuantity, _hub.ActiveContract, how == QuickPrice.Market ? "at market" : "at " + how.ToString().ToLowerInvariant()),
            d => d.QuickEntry(_hub.ActiveContract, side, how, _hub.Settings.QuickQuantity));
    }

    /// <summary>Odświeżenie (po klatce replaya, akcji, zmianie propozycji): liczby zawsze, listy tylko po zmianie.</summary>
    internal void Refresh()
    {
        _updating = true;
        try
        {
            var under = _hub.ActiveUnderlying; var contract = _hub.ActiveContract;
            if (under != _contractUnder || _contract.Items.Count == 0)
            {
                _contractUnder = under;
                _contract.Items.Clear();
                foreach (var c in Contracts.ForUnderlying(under)) _contract.Items.Add(c.Symbol);
            }
            if (!Equals(_contract.SelectedItem, contract)) _contract.SelectedItem = contract;
            var b = _hub.Broker;
            _account.Text = b is null ? "No session - open one to trade" : "Replay · " + under;
            _balance.Text = b is null ? "—" : Money(b.Balance);
            _equity.Text = b is null ? "—" : Money(b.Equity);
            var day = b is null ? 0 : SimStats.DayPnl(b.History, b.Clock) + b.Unrealized;
            _day.Text = b is null ? "—" : (day >= 0 ? "+" : "") + Money(day);
            _day.Foreground = Res<Brush>(day < 0 ? "DangerBrush" : day > 0 ? "AccentBrush" : "TextBrush");

            var s = _hub.Settings;
            _usd.Style = Res<Style>(s.Percent ? "ChipButton" : "PrimaryButton"); _pct.Style = Res<Style>(s.Percent ? "PrimaryButton" : "ChipButton");
            if (!_risk.IsKeyboardFocusWithin) _risk.Text = s.Risk.ToString(Inv);
            if (!_qty.IsKeyboardFocusWithin) _qty.Text = s.QuickQuantity.ToString(Inv);
            var tilesKey = string.Join(",", s.CurrentTiles) + s.Percent;
            if ((string?)_tiles.Tag != tilesKey)
            {
                _tiles.Tag = tilesKey; _tiles.Children.Clear();
                foreach (var v in s.CurrentTiles)
                {
                    var val = v;
                    _tiles.Children.Add(Btn(s.Percent ? v.ToString(Inv) + "%" : "$" + v.ToString(Inv), () => { _hub.Settings.Risk = val; _hub.TouchSettings(); }, 50));
                }
            }
            var risk = _hub.Desk?.RiskAmount ?? Sizing.RiskAmount(s.Percent, s.Risk, 0);
            var p = _hub.Proposal;
            var view = p.Describe(risk, s.MaxContracts);
            _sizing.Text = view is null
                ? $"Risk {Money(risk)} · pick LONG / SHORT"
                : $"{view.Contracts} {p.Spec!.Symbol} · risk {Money(view.Risk)} · target {Money(view.Target)} · R:R {view.Rr.ToString("0.0", Inv)} · {(p.Anchored ? "MKT" : "LMT")}";
            var tk = p.Active ? p.Targets.Count * 10 + (p.ManualSplit ? 1 : 0) : 0;
            if (tk != _targetsKey) { _targetsKey = tk; BuildTargets(); }
            else if (p.Active) UpdateTargets(view);

            if (b is null) _pos.Text = "—";
            else
            {
                var (q, avg) = b.Position(contract);
                var pnl = b.Trades.Where(t => t.Symbol == contract).Sum(b.TradePnl);
                _pos.Text = q == 0 ? $"{contract}: flat" : $"{contract}: {(q > 0 ? "LONG" : "SHORT")} {Math.Abs(q)} @ {avg.ToString("0.00", Inv)} · {(pnl >= 0 ? "+" : "")}{Money(pnl)}";
            }
            var ver = (b?.Version ?? -1) * 31 + contract.GetHashCode();
            if (ver != _ordersVer) { _ordersVer = ver; BuildOrders(); }
            RefreshProp();
            _msg.Text = _hub.Message;
            _msg.Foreground = Res<Brush>(_hub.MessageIsError ? "DangerBrush" : "MutedBrush");
        }
        finally { _updating = false; }
    }

    private void BuildTargets()
    {
        _targets.Children.Clear();
        var p = _hub.Proposal;
        if (!p.Active) return;
        var w = p.Weights();
        for (var i = 0; i < p.Targets.Count; i++)
        {
            var idx = i;
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var name = T("", 12, "AccentBrush", true); name.Width = 112; name.Tag = "name";
            var pct = T(w[i].ToString("0", Inv) + "%", 12, "TextSoftBrush"); pct.Width = 40; pct.TextAlignment = TextAlignment.Right; pct.Tag = "pct";
            var del = Ghost("IconClose", "Remove this target", () => p.RemoveTarget(idx));
            del.IsEnabled = p.Targets.Count > 1;
            DockPanel.SetDock(name, Dock.Left); DockPanel.SetDock(del, Dock.Right); DockPanel.SetDock(pct, Dock.Right);
            var sl = new Slider { Minimum = 1, Maximum = 100, Value = w[i], VerticalAlignment = VerticalAlignment.Center, Focusable = false, IsEnabled = p.Targets.Count > 1, ToolTip = "Share of the position at this target" };
            sl.ValueChanged += (_, e) => { if (!_updating) p.SetWeight(idx, e.NewValue); };
            row.Children.Add(name); row.Children.Add(del); row.Children.Add(pct); row.Children.Add(sl);
            _targets.Children.Add(row);
        }
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var add = Btn("+ TP", () => p.AddTarget(), 56); add.IsEnabled = p.Targets.Count < TradeProposal.MaxTargets;
        bar.Children.Add(add);
        bar.Children.Add(Btn("Even split", () => p.ResetSplit(), 84));
        var clear = Btn("Proposal", () => p.Clear(), 90);
        clear.Content = VdReplay.App.Theme.Icon.WithText("IconClose", "Proposal", 12);
        bar.Children.Add(clear);
        _targets.Children.Add(bar);
        UpdateTargets(p.Describe(_hub.Desk?.RiskAmount ?? 0, _hub.Settings.MaxContracts));
    }

    private void UpdateTargets(ProposalView? v)
    {
        var p = _hub.Proposal;
        var w = p.Weights();
        for (var i = 0; i < Math.Min(p.Targets.Count, _targets.Children.Count); i++)
        {
            if (_targets.Children[i] is not DockPanel row) continue;
            foreach (var c in row.Children)
            {
                if (c is TextBlock { Tag: "name" } n) n.Text = $"TP{i + 1} {Sizing.FormatPrice(p.Spec!, p.Targets[i])}" + (v is { Contracts: > 0 } ? $" · {v.TargetQty[i]}" : "");
                else if (c is TextBlock { Tag: "pct" } t) t.Text = w[i].ToString("0", Inv) + "%";
                else if (c is Slider s && Math.Abs(s.Value - w[i]) > 0.5 && !s.IsMouseCaptureWithin) s.Value = w[i];
            }
        }
    }

    private void BuildOrders()
    {
        _orders.Children.Clear();
        var rows = _hub.Desk?.OrderRows(_hub.ActiveContract) ?? [];
        if (rows.Count == 0) { _orders.Children.Add(T("No working orders", 12, "MutedBrush")); return; }
        foreach (var r in rows)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            var del = Ghost("IconClose", r.Kind is "LMT" or "STP" ? "Cancel the order" : "Remove this " + r.Kind, () => _hub.RemoveLevel(r.LevelId));
            DockPanel.SetDock(del, Dock.Right); row.Children.Add(del);
            var amt = T(r.Amount, 12, r.Kind == "SL" ? "DangerBrush" : r.Kind == "TP" ? "AccentBrush" : "TextSoftBrush"); amt.Margin = new Thickness(0, 0, 6, 0);
            DockPanel.SetDock(amt, Dock.Right); row.Children.Add(amt);
            row.Children.Add(T(r.Text, 12, r.Kind == "SL" ? "DangerBrush" : r.Kind == "TP" ? "AccentBrush" : r.Side == 1 ? "AccentBrush" : "DangerBrush"));
            row.ToolTip = "Drag the line on the chart to move it";
            _orders.Children.Add(row);
        }
    }

    private void OpenProp() { if (_hub.HasSession) PropModeWindow.Open(Window.GetWindow(this), _hub); }

    private Border BuildPropBar()
    {
        var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 4) };
        _propPill.Child = _propPillText;
        var gear = Ghost("IconGear", "Prop mode: rules and templates", OpenProp);
        gear.Width = 22; gear.Height = 22;
        DockPanel.SetDock(gear, Dock.Right); head.Children.Add(gear);
        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _propPill, new TextBlock { Text = "CHALLENGE", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) } } });
        var g1 = new UniformGrid3(); g1.Add("TO MAX LOSS", _propMl); g1.Add("DAILY LEFT", _propDaily); g1.Add("TARGET", _propTarget);
        var g2 = new UniformGrid3 { Margin = new Thickness(0, 4, 0, 0) }; g2.Add("FLOOR", _propFloor); g2.Add("DAYS", _propDays); g2.Add("BEST DAY", _propCons);
        _propBar.Child = new StackPanel { Children = { head, g1, g2 } };
        _propBar.Background = Res<Brush>("InsetBrush");
        return _propBar;
    }

    /// <summary>Pasek propa: liczby z <see cref="PropStatus"/>; kolory tylko z palety (ostrzeżenie &lt; 25% bufora = WarnBrush).</summary>
    private void RefreshProp()
    {
        var st = _hub.PropStatus;
        _propBar.Visibility = _propChip.Visibility = st is null ? Visibility.Collapsed : Visibility.Visible;
        if (st is null) return;
        var (pill, edge) = st.Phase switch
        {
            PropPhase.Failed => ("DangerBrush", "DangerBrush"),
            PropPhase.Locked => ("WarnBrush", "WarnBrush"),
            PropPhase.Passed => ("AccentBrush", st.Warn ? "WarnBrush" : "AccentBrush"),
            _ => ("ControlBrush", st.Warn ? "WarnBrush" : "LineStrongBrush"),
        };
        _propPill.Background = Res<Brush>(pill);
        _propPillText.Text = st.StatusText.ToUpperInvariant();
        _propPillText.Foreground = Res<Brush>(pill == "ControlBrush" ? "TextBrush" : "OnAccentBrush");
        _propBar.BorderBrush = Res<Brush>(edge);
        static bool Low(double? left, double? limit) => left is { } a && limit is { } l && l > 0 && a < l * PropStatus.WarnShare;
        static string Money(double v) => (v < 0 ? "-" : "") + Math.Abs(v).ToString("#,0", Inv).Replace(',', ' ') + " $";   // bez centów: pasek jest wąski
        _propMl.Text = st.ToMaxLoss is { } ml ? Money(ml) : "no limit";
        _propMl.Foreground = Res<Brush>(st.Phase == PropPhase.Failed ? "DangerBrush" : Low(st.ToMaxLoss, st.MaxLoss) ? "WarnBrush" : st.ToMaxLoss is null ? "MutedBrush" : "TextBrush");
        _propFloor.Text = st.Floor is { } f ? Money(f) : "—";
        _propFloor.Foreground = Res<Brush>(st.Floor is null ? "MutedBrush" : "TextSoftBrush");
        _propDaily.Text = st.DailyLeft is { } dl ? Money(dl) : "no limit";
        _propDaily.Foreground = Res<Brush>(st.Phase == PropPhase.Locked ? "WarnBrush" : Low(st.DailyLeft, st.DailyLimit) ? "WarnBrush" : st.DailyLeft is null ? "MutedBrush" : "TextBrush");
        _propTarget.Text = st.Target is { } tg ? $"{Money(st.Profit)} / {Money(tg)}" : (st.Profit >= 0 ? "+" : "") + Money(st.Profit);
        _propTarget.Foreground = Res<Brush>(st.Target is { } t2 && st.Profit >= t2 ? "AccentBrush" : st.Profit < 0 ? "DangerBrush" : "TextBrush");
        _propDays.Text = st.MinDays is { } md ? $"{st.Days} / {md}" : st.Days.ToString(Inv);
        _propDays.Foreground = Res<Brush>(st.MinDays is { } m2 && st.Days >= m2 ? "AccentBrush" : "TextBrush");
        _propCons.Text = (st.BestDayPercent is { } bp ? bp.ToString("0", Inv) + "%" : "—") + (st.ConsistencyLimit is { } cl ? $" / ≤{cl.ToString("0.#", Inv)}%" : "");
        _propCons.Foreground = Res<Brush>(st.ConsistencyLimit is null ? "TextSoftBrush" : st.ConsistencyOk ? "AccentBrush" : "WarnBrush");
        _propBar.ToolTip = $"Status: {st.StatusText}. Max loss: distance from equity to the floor. Daily left: loss still allowed today (open position included). " +
                           "Best day: the best trading day as % of the total profit (consistency rule).";
    }

    private void SetPercent(bool pct)
    {
        var s = _hub.Settings;
        if (s.Percent == pct) return;
        s.Percent = pct; s.Risk = s.CurrentTiles.Length > 2 ? s.CurrentTiles[2] : s.CurrentTiles.FirstOrDefault();
        _hub.TouchSettings();
    }

    private void ApplyRisk()
    {
        if (double.TryParse(_risk.Text.Replace(',', '.'), NumberStyles.Float, Inv, out var v) && v > 0 && Math.Abs(v - _hub.Settings.Risk) > 1e-9) { _hub.Settings.Risk = v; _hub.TouchSettings(); }
    }

    private void ApplyQty()
    {
        if (int.TryParse(_qty.Text, NumberStyles.Integer, Inv, out var q) && q > 0 && q != _hub.Settings.QuickQuantity) { _hub.Settings.QuickQuantity = Math.Min(q, 99); _hub.TouchSettings(); }
    }

    private void ApplyTiles()
    {
        var vals = _tileText.Text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(x => double.TryParse(x.Replace("$", "").Replace("%", ""), NumberStyles.Float, Inv, out var v) ? v : -1).Where(v => v > 0).Take(8).ToArray();
        if (vals.Length == 0) return;
        if (_hub.Settings.Percent) _hub.Settings.TilesPercent = vals; else _hub.Settings.Tiles = vals;
        _tileEdit.Visibility = Visibility.Collapsed;
        _hub.TouchSettings();
    }

    private void FillAccountEdit()
    {
        _startBal.Text = (_hub.Broker?.StartBalance ?? _hub.Account.StartBalance).ToString("0", Inv);
        _comm.Text = _hub.Account.Commission.ToString(Inv);
    }

    private void ApplyAccount()
    {
        if (!double.TryParse(_startBal.Text.Replace(" ", ""), NumberStyles.Float, Inv, out var bal) || bal <= 0) return;
        if (!double.TryParse(_comm.Text.Replace(',', '.'), NumberStyles.Float, Inv, out var c) || c < 0) return;
        if (_hub.SetAccount(bal, c)) _accEdit.Visibility = Visibility.Collapsed;
    }

    internal static string Money(double v) => (v < 0 ? "-" : "") + Math.Abs(v).ToString("#,0.00", Inv).Replace(',', ' ') + " $";

    private static TextBlock T(string s, double size, string brush, bool bold = false) =>
        new() { Text = s, FontSize = size, Foreground = Res<Brush>(brush), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    private static TextBlock Lbl(string s) { var t = T(s, 11.5, "MutedBrush"); t.Margin = new Thickness(0, 0, 6, 0); return t; }

    private static TextBlock Section(string s) => new() { Text = s, Style = Res<Style>("SectionLabel"), Margin = new Thickness(0, 12, 0, 4) };

    private static Button Chip(string s) => new() { Content = s, Style = Res<Style>("ChipButton"), Height = 26, MinWidth = 28, Margin = new Thickness(0, 0, 4, 0), Focusable = false };

    private static Button Btn(string s, Action a, double width = double.NaN, string? ink = null)
    {
        var b = new Button { Content = new TextBlock { Text = s, FontSize = 12, Foreground = ink is null ? Res<Brush>("TextBrush") : Res<Brush>(ink), FontWeight = ink is null ? FontWeights.Normal : FontWeights.SemiBold }, Height = 26, Width = width, Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(0, 0, 4, 4), Focusable = false };
        b.Click += (_, _) => a();
        return b;
    }

    /// <summary>Mały przycisk-ikona (klucz z Icons.xaml); kolor ikony = Foreground przycisku (stany z motywu).</summary>
    private static Button Ghost(string icon, string tip, Action a)
    {
        var b = new Button { Style = Res<Style>("GhostButton"), Content = VdReplay.App.Theme.Icon.Of(icon, 15), Width = 26, Height = 26, Focusable = false, ToolTip = tip };
        b.Click += (_, _) => a();
        return b;
    }

    private static Button Big(string s, string brush, Action a)
    {
        var b = new Button { Height = 34, Margin = new Thickness(0, 0, 4, 0), Focusable = false, Content = new TextBlock { Text = s, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Res<Brush>(brush) } };
        b.Click += (_, _) => a();
        return b;
    }

    /// <summary>Trzy kolumny „podpis nad liczbą”.</summary>
    private sealed class UniformGrid3 : UniformGrid
    {
        public UniformGrid3() { Columns = 3; }
        public void Add(string caption, TextBlock value)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = caption, FontSize = 10.5, Foreground = Res<Brush>("MutedBrush") });
            sp.Children.Add(value);
            Children.Add(sp);
        }
    }
}

