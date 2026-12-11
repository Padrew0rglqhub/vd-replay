using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;

namespace VdReplay.App.Views;

/// <summary>
/// Menu pod prawym przyciskiem na wykresie: Replay to this date; Buy / Sell z ceną kliknięcia (limit / stop wg położenia
/// względem bieżącej ceny, konto SIM); Reset chart view, Move to last candle; Copy price; Hide marks on bars, Hide all drawings, Remove indicators;
/// Settings… W podoknie wskaźnika (Delta / CVD / własny) bez pozycji z ceną (zlecenia, kopiowanie ceny, znaczniki trade'ów).
/// </summary>
public partial class ChartCardView
{
    /// <summary>Ostatnio zbudowane pozycje menu (zrzuty, NoPopups).</summary>
    internal List<object>? LastChartMenu { get; private set; }
    private ContextMenu? _chartMenu;
    private bool _menuWired;

    private void WireChartMenu()
    {
        if (_menuWired) return;
        Chart.MenuRequested += OpenChartMenu;
        _menuWired = true;
    }

    private void OpenChartMenu(ChartMenuHit hit)
    {
        if (_vm is null || _vm.IsTpo) return;
        var items = ChartMenuItems(hit);
        LastChartMenu = items;
        if (NoPopups) return;
        if (_chartMenu is { IsOpen: true }) _chartMenu.IsOpen = false;
        _chartMenu = new ContextMenu { PlacementTarget = Chart, Placement = PlacementMode.RelativePoint, HorizontalOffset = hit.At.X, VerticalOffset = hit.At.Y };
        foreach (var o in items) _chartMenu.Items.Add(o);
        _chartMenu.IsOpen = true;
    }

    /// <summary>Pozycje menu dla miejsca <paramref name="hit"/> (też do zrzutów).</summary>
    internal List<object> ChartMenuItems(ChartMenuHit hit)
    {
        var items = new List<object>();
        if (_vm is not { Owner: { } ws } vm) return items;
        var hub = ws.Trading;
        var inPrice = hit.Price is not null;
        void Sep() { if (items.Count > 0 && items[^1] is not Separator) items.Add(new Separator()); }

        // 1. Replay to this date — koniec klikniętej świecy (wstecz: cofanie z dziennikiem SIM / propa; do przodu: skok)
        string? why = !hub.HasSession || ws.ReplayTo is null ? "Open a replay session first"
            : !hit.InData ? "No candle here"
            : hit.Newest || hit.NextSec is null ? "This is the latest candle" : null;
        var date = why is null && !BlindDates.On ? " · " + MarketTime.ToDisplay(hit.CandleSec).ToString("ddd dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "";
        var targetUs = (hit.NextSec ?? hit.CandleSec) * 1_000_000L - 1;
        items.Add(Item("IconJump", "Replay to this date" + date, () => _ = ws.ReplayTo!(targetUs), why is null, why ?? "The replay goes to the end of this candle; going back rewinds trades and prop state"));

        // 2. zlecenia z ceną kliknięcia (tylko pole cen)
        if (inPrice)
        {
            Sep();
            var price = hit.Price!.Value;
            var contract = hub.ContractFor(vm.Instrument.UiName);
            var spec = Contracts.Get(contract);
            var qty = Math.Max(1, hub.Settings.QuickQuantity);
            var px = Sizing.FormatPrice(spec, price);
            var mark = hub.Mark(vm.Instrument.UiName);
            var tip = hub.HasSession ? mark is null ? "No price yet - start the replay" : null : "Open a replay session first";
            foreach (var side in new[] { 1, -1 })
            {
                var kind = mark is { } m ? " " + (TradeDesk.KindAt(side, price, m) == OrderType.Limit ? "limit" : "stop") : "";
                var text = TradingHub.Describe(side, qty, contract, "@ " + px + kind);
                var s = side;
                items.Add(Item(side > 0 ? "IconBuy" : "IconSell", text, () => hub.Order(text, d => d.PlaceAt(contract, s, price, qty)), tip is null,
                    tip ?? "Order on the simulated account (quantity from the Trade panel)", side > 0 ? "AccentBrush" : "DangerBrush"));
            }
        }

        // 3. widok
        Sep();
        items.Add(Item("IconZoomReset", "Reset chart view", Chart.ResetView, tip: "Autoscale and the default zoom"));
        items.Add(Item("IconToLastBar", "Move to last candle", vm.ScrollToLast, tip: "End"));

        // 4. cena do schowka (Paste: rysunków nie da się jeszcze kopiować — pozycji brak)
        if (inPrice)
        {
            Sep();
            var p = Sizing.FormatPrice(Contracts.Get(hub.ContractFor(vm.Instrument.UiName)), hit.Price!.Value);
            items.Add(Item("IconCopy", "Copy price " + p, () => AiSettingsView.Clipboard(p)));
        }

        // 5. znaczniki, rysunki, wskaźniki
        Sep();
        if (inPrice)
            items.Add(Item(ws.HideTradeMarks ? "IconEye" : "IconEyeOff", ws.HideTradeMarks ? "Show marks on bars" : "Hide marks on bars", () => ws.HideTradeMarks = !ws.HideTradeMarks,
                tip: "Entry and exit arrows of trades on all charts"));
        items.Add(Item(vm.DrawingsHidden ? "IconEye" : "IconEyeOff", vm.DrawingsHidden ? "Show all drawings" : "Hide all drawings", () => vm.SetDrawingsHidden(!vm.DrawingsHidden)));
        if (hit.Pane is { } pane && IndicatorRegistry.Find(pane) is { } pdef)
            items.Add(Item("IconTrash", "Remove " + pdef.Name, () => vm.RemoveIndicator(pdef.Id)));
        else
        {
            var added = IndicatorRegistry.Added(vm.Indicators).Select(d => d.Id).ToList();
            if (added.Count > 0)
                items.Add(Item("IconTrash", added.Count == 1 ? "Remove 1 indicator" : $"Remove {added.Count} indicators", () =>
                {
                    void All() { foreach (var id in added) vm.RemoveIndicator(id); }
                    if (added.Count > 1 && ws.Confirm is { } ask) ask("Remove indicators", $"Remove all {added.Count} indicators from this chart?", "Remove", All);
                    else All();
                }));
        }

        // 6. ustawienia tego wykresu
        Sep();
        items.Add(Item("IconGear", "Settings…", () => ChartSettingsWindow.Open(vm, Window.GetWindow(this)), tip: "Settings of this chart"));
        return items;
    }

    private static MenuItem Item(string icon, string text, Action click, bool enabled = true, string? tip = null, string? iconBrush = null)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = new Theme.Icon { Data = (Geometry)Application.Current.FindResource(icon), Width = 16, Height = 16, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        if (iconBrush is not null && enabled) ic.Foreground = (Brush)Application.Current.FindResource(iconBrush);
        sp.Children.Add(ic);
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var mi = new MenuItem { Header = sp, IsEnabled = enabled, ToolTip = tip, MinWidth = 240 };
        if (!enabled) mi.Opacity = 0.5;
        ToolTipService.SetShowOnDisabled(mi, true);
        mi.Click += (_, _) => click();
        return mi;
    }
}
