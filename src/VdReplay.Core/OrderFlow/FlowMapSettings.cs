using System.Text.Json.Serialization;

namespace VdReplay.Core.OrderFlow;

/// <summary>Sesja pokazana w pasku profilu: Active = NY w godzinach RTH, poza nimi Globex.</summary>
public enum FlowSession { Active, Globex, NewYork }

/// <summary>
/// Flow map: pasek profilu delta/wolumen przy prawej krawędzi (sesja Globex albo NY), grupy odchyleń delty (T = uwięzieni), poziomy (dzień/tydzień poprzedni,
/// overnight, IB / opening range, otwarcia, VWAP-y sesji, poziomy użytkownika) i strefy z gwiazdkami. Czas sesji liczony w strefie NY z DST (bez ręcznego offsetu).
/// Ustawienia mają rozsądne wartości domyślne (punkty NQ/MNQ) — bez konfiguracji wykres wygląda dobrze. Grupy ustawień mogą rosnąć (alerty taśmy, miernik siły, plan).
/// </summary>
public sealed class FlowMapSettings
{
    public bool Enabled { get; set; }

    // ── Session ──
    public FlowSession Show { get; set; } = FlowSession.Active;
    /// <summary>Otwarcie Azji i Londynu: minuty po północy czasu NY.</summary>
    public int AsiaStartMin { get; set; } = 1140;
    public int LondonStartMin { get; set; } = 180;

    // ── Profile strip ──
    public bool ShowStrip { get; set; } = true;
    public int StripWidth { get; set; } = 340;
    public int FontSize { get; set; } = 12;
    /// <summary>Wiersz liczb w tickach; 0 = automatycznie (zależnie od skali).</summary>
    public int RowTicks { get; set; }
    public int BarScale { get; set; } = 100;
    public bool ShowNumbers { get; set; } = true;

    // ── Outliers ──
    public double OutlierMult { get; set; } = 3;
    public double OutlierRowPts { get; set; } = 1;
    public int MaxOutliers { get; set; } = 3;
    public bool OutlierLines { get; set; } = true;
    public double MergePts { get; set; } = 10;
    public double MinDelta { get; set; } = 150;
    public int QuietMins { get; set; } = 15;
    public bool MarkCandles { get; set; } = true;
    public int MaxContrib { get; set; } = 2;
    public int MinSharePct { get; set; } = 20;

    // ── Levels ──
    public bool ShowLevels { get; set; } = true;
    public bool ShowOr { get; set; } = true;
    public int OrMins { get; set; } = 15;
    public bool ShowOpens { get; set; } = true;
    public bool ShowVwaps { get; set; } = true;
    public bool ShowCw { get; set; } = true;
    /// <summary>Ile ostatnich dni handlowych ma kropki VWAP.</summary>
    public int VwapDays { get; set; } = 3;
    public double LabRange { get; set; } = 400;
    public double LabMerge { get; set; } = 10;
    /// <summary>Poziomy użytkownika: „cena etykieta, cena etykieta” (etykieta opcjonalna, domyślnie PLAN).</summary>
    public string PlanLevels { get; set; } = "";

    // ── Zones ──
    public bool ShowZones { get; set; } = true;
    public int ZonesEach { get; set; } = 2;
    public int MinStars { get; set; } = 2;
    public double ZoneRange { get; set; } = 300;
    public double RowPts { get; set; } = 5;
    public double LvaPct { get; set; } = 0.35;
    public double LineHalf { get; set; } = 4;
    public double MaxZoneW { get; set; } = 120;
    public double AbsMult { get; set; } = 2.5;

    // ── Tape alerts ──
    public bool TapeAlerts { get; set; } = true;
    public int AlertStars { get; set; } = 3;
    /// <summary>Próg gwiazdek, gdy strefa jest ekstremum sesji (ONH/ONL, PDH/PDL, PWH/PWL, IB).</summary>
    public int ExtremeStars { get; set; } = 2;
    public int SigMin { get; set; } = 2;
    /// <summary>Wyczerpanie: wolumen agresora na skrajnym ticku świecy w stosunku do średniego poziomu świecy.</summary>
    public double ExhRatio { get; set; } = 0.15;
    public double FlipMult { get; set; } = 1.0;
    public double WideZone { get; set; } = 25;
    public double EdgePts { get; set; } = 6;
    public bool ShowMarks { get; set; } = true;
    /// <summary>Dźwięk przy świeżym znaczniku w trakcie odtwarzania replaya.</summary>
    public bool TapeSound { get; set; } = true;

    // ── Strength meter ──
    public bool ShowMeter { get; set; } = true;
    public int MeterBars { get; set; } = 5;
    public double MeterMult { get; set; } = 2;

    // ── Plan coach ──
    public bool ShowCoach { get; set; } = true;
    /// <summary>Data dnia handlowego (yyyy-MM-dd, data NY kursora replaya); puste = brak planu.</summary>
    public string PlanDate { get; set; } = "";
    public double PLongLo { get; set; }
    public double PLongHi { get; set; }
    public double PLongT1 { get; set; }
    public double PLongT2 { get; set; }
    public double PShortTrig { get; set; }
    public double PShortT1 { get; set; }
    public double PShortT2 { get; set; }
    /// <summary>Okno planu: minuty od północy NY.</summary>
    public int PStart { get; set; } = 570;
    public int PEnd { get; set; } = 720;
    public double PMaxRisk { get; set; } = 150;
    public double PStopPad { get; set; } = 10;
    public int PMaxTrades { get; set; } = 2;
    public double PPointValue { get; set; } = 2;

    // ── Strong flips (test) ──
    public bool ShowFlips { get; set; } = true;
    public int FlipPct { get; set; } = 85;
    public int FlipMin { get; set; } = 100;

    /// <summary>Podpis ustawień taśmy / miernika / planu / flipów (zmiana kasuje znaczniki i przelicza te części, ale nie profile).</summary>
    public int TapeSignature()
    {
        var h = new HashCode();
        h.Add(TapeAlerts); h.Add(AlertStars); h.Add(ExtremeStars); h.Add(SigMin); h.Add(ExhRatio); h.Add(FlipMult); h.Add(WideZone); h.Add(EdgePts);
        h.Add(ShowMeter); h.Add(MeterBars); h.Add(MeterMult);
        h.Add(ShowCoach); h.Add(PlanDate); h.Add(PLongLo); h.Add(PLongHi); h.Add(PLongT1); h.Add(PLongT2); h.Add(PShortTrig); h.Add(PShortT1); h.Add(PShortT2);
        h.Add(PStart); h.Add(PEnd); h.Add(PMaxRisk); h.Add(PStopPad);
        h.Add(ShowFlips); h.Add(FlipPct); h.Add(FlipMin);
        return h.ToHashCode();
    }

    /// <summary>Podpis ustawień, które zmieniają LICZENIE (wygląd — pasek, czcionka, linie — nie liczy niczego od nowa).</summary>
    public int ComputeSignature()
    {
        var h = new HashCode();
        h.Add(Show); h.Add(AsiaStartMin); h.Add(LondonStartMin);
        h.Add(OutlierMult); h.Add(OutlierRowPts); h.Add(MaxOutliers); h.Add(MergePts); h.Add(MinDelta); h.Add(QuietMins); h.Add(MarkCandles); h.Add(MaxContrib); h.Add(MinSharePct);
        h.Add(ShowOr); h.Add(OrMins); h.Add(ShowOpens); h.Add(ShowVwaps); h.Add(ShowCw); h.Add(VwapDays); h.Add(PlanLevels);
        h.Add(ShowZones); h.Add(ZonesEach); h.Add(MinStars); h.Add(ZoneRange); h.Add(RowPts); h.Add(LvaPct); h.Add(LineHalf); h.Add(MaxZoneW); h.Add(AbsMult);
        return h.ToHashCode();
    }

    [JsonIgnore] public bool Any => Enabled;

    public void Normalize()
    {
        if (!Enum.IsDefined(Show)) Show = FlowSession.Active;
        AsiaStartMin = Math.Clamp(AsiaStartMin, 0, 1439); LondonStartMin = Math.Clamp(LondonStartMin, 0, 1439);
        StripWidth = Math.Clamp(StripWidth, 200, 700); FontSize = Math.Clamp(FontSize, 8, 20); RowTicks = Math.Clamp(RowTicks, 0, 800);
        BarScale = Math.Clamp(BarScale, 20, 400);
        OutlierMult = Math.Clamp(OutlierMult, 1, 20); OutlierRowPts = Math.Clamp(OutlierRowPts, 0.05, 100); MaxOutliers = Math.Clamp(MaxOutliers, 0, 10);
        MergePts = Math.Clamp(MergePts, 0, 200); MinDelta = Math.Max(0, MinDelta); QuietMins = Math.Clamp(QuietMins, 0, 120);
        MaxContrib = Math.Clamp(MaxContrib, 1, 10); MinSharePct = Math.Clamp(MinSharePct, 1, 100);
        OrMins = Math.Clamp(OrMins, 1, 60); VwapDays = Math.Clamp(VwapDays, 1, 10);
        LabRange = Math.Clamp(LabRange, 1, 100_000); LabMerge = Math.Clamp(LabMerge, 0, 1000);
        PlanLevels ??= "";
        ZonesEach = Math.Clamp(ZonesEach, 0, 10); MinStars = Math.Clamp(MinStars, 1, 6); ZoneRange = Math.Clamp(ZoneRange, 1, 100_000);
        RowPts = Math.Clamp(RowPts, 0.1, 1000); LvaPct = Math.Clamp(LvaPct, 0.05, 0.9); LineHalf = Math.Clamp(LineHalf, 0, 500);
        MaxZoneW = Math.Clamp(MaxZoneW, 1, 5000); AbsMult = Math.Clamp(AbsMult, 0.5, 20);
        AlertStars = Math.Clamp(AlertStars, 1, 6); ExtremeStars = Math.Clamp(ExtremeStars, 1, 6); SigMin = Math.Clamp(SigMin, 1, 4);
        ExhRatio = Math.Clamp(ExhRatio, 0, 5); FlipMult = Math.Clamp(FlipMult, 0.1, 20); WideZone = Math.Clamp(WideZone, 0, 5000); EdgePts = Math.Clamp(EdgePts, 0, 5000);
        MeterBars = Math.Clamp(MeterBars, 3, 15); MeterMult = Math.Clamp(MeterMult, 0.5, 20);
        PlanDate ??= "";
        PStart = Math.Clamp(PStart, 0, 1439); PEnd = Math.Clamp(PEnd, 1, 1440); PMaxRisk = Math.Clamp(PMaxRisk, 1, 100_000); PStopPad = Math.Clamp(PStopPad, 0, 5000);
        PMaxTrades = Math.Clamp(PMaxTrades, 0, 50); PPointValue = Math.Clamp(PPointValue, 0, 100_000);
        FlipPct = Math.Clamp(FlipPct, 51, 100); FlipMin = Math.Clamp(FlipMin, 1, 100_000);
    }
}
