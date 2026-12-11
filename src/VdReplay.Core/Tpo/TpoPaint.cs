namespace VdReplay.Core.Tpo;

/// <summary>Rola koloru litery/komórki — kolor dobiera widok z palety albo z ustawień użytkownika.</summary>
public enum TpoPaintRole
{
    Single, Up, Down, None, Heat, OutOfVa, Ib, Midpoint, PocFinal, PocMigrating, OpenMarker, CloseMarker, EachOpen, EachClose, EachHalf,
    DeltaUp, DeltaDown, DeltaNone, Volume, NotLoaded,
}

/// <summary>Wynik kolorowania litery: rola, pozycja w gradiencie (HeatMap, 0..1), siła (Delta/Volume: krycie 0..1), przyciemnienie poza Value Area (Shadow).</summary>
public readonly record struct TpoPaint(TpoPaintRole Role, double Heat = 0, bool Shadow = false, double Strength = 1);

/// <summary>Dane Volume Analysis dla kolorowania Delta*/Volume* (§7.1.9 pkt 1): wartość i zakres min/max w obrębie odpowiedniego zbioru.</summary>
public readonly record struct TpoFlowValue(bool Loaded, double Value, double Min, double Max);

/// <summary>
/// Kolorowanie liter (§7.1.9) w kolejności nadpisywania: tryb kolorowania → poza Value Area (Custom color) → IB (Area) → Midpoint → POC (Final, potem Migrating)
/// → markery open/close typu „Letters/Boxes” → markery na każdej świecy typu „Letters/Boxes”.
/// </summary>
public static class TpoPainter
{
    public static TpoPaint Resolve(TpoSettings s, TpoProfile p, int lvl, in TpoLetter l, TpoFlowValue flow = default)
    {
        var role = TpoPaintRole.Single; double heat = 0, strength = 1;
        switch (s.Coloring)
        {
            case TpoColoring.UpDownBars: role = DirRole(l.Dir); break;
            case TpoColoring.UpDownProfile: role = DirRole(p.Direction); break;
            case TpoColoring.HeatMap: role = TpoPaintRole.Heat; heat = p.Bars <= 0 ? 0 : (double)l.Bar / p.Bars; break;
            case TpoColoring.DeltaBars or TpoColoring.DeltaPrice or TpoColoring.DeltaProfile:
                if (!flow.Loaded) role = TpoPaintRole.NotLoaded;
                else { role = flow.Value > 0 ? TpoPaintRole.DeltaUp : flow.Value < 0 ? TpoPaintRole.DeltaDown : TpoPaintRole.DeltaNone; strength = DeltaAlpha(flow) / 255.0; }
                break;
            case TpoColoring.VolumeBars or TpoColoring.VolumePrice or TpoColoring.VolumeProfile:
                if (!flow.Loaded) role = TpoPaintRole.NotLoaded;
                else { role = TpoPaintRole.Volume; strength = VolumeAlpha(flow) / 255.0; }
                break;
        }
        var outside = s.ShowValueArea && p.HasVa && (lvl > p.VahLvl || lvl < p.ValLvl);
        var shadow = outside && s.OutOfVa == TpoOutOfVa.Shadow;
        if (outside && s.OutOfVa == TpoOutOfVa.CustomColor) role = TpoPaintRole.OutOfVa;
        if (s.ShowIb && s.IbStyle == TpoIbStyle.Area && l.Bar < p.IbBars) role = TpoPaintRole.Ib;
        if (s.ShowMidpoint && lvl == p.MidLvl) role = TpoPaintRole.Midpoint;
        if (s.Poc is TpoPoc.Final or TpoPoc.FinalMigrating && lvl == p.PocLvl) role = TpoPaintRole.PocFinal;
        else if (s.Poc is TpoPoc.Migrating or TpoPoc.FinalMigrating && l.MigPoc) role = TpoPaintRole.PocMigrating;
        if (s.ShowOpen && s.OpenMarker == TpoMarker.LetterBack && l.Type.HasFlag(TpoLetterType.OpenOfProfile)) role = TpoPaintRole.OpenMarker;
        if (s.ShowClose && s.CloseMarker == TpoMarker.LetterBack && l.Type.HasFlag(TpoLetterType.CloseOfProfile)) role = TpoPaintRole.CloseMarker;
        if (s.EachBarType == TpoEachBarType.LetterBack && EachRole(s.EachBar, l.Type) is { } each) role = each;
        return new TpoPaint(role, heat, shadow, strength);
    }

    private static TpoPaintRole DirRole(TpoDir d) => d == TpoDir.Up ? TpoPaintRole.Up : d == TpoDir.Down ? TpoPaintRole.Down : TpoPaintRole.None;

    /// <summary>Marker na każdej świecy zgodny z flagami litery (Open→OpenOfBar, Close→CloseOfBar, Halfback→Halfback, kombinacje); null = brak.</summary>
    public static TpoPaintRole? EachRole(TpoEachBar mode, TpoLetterType t)
    {
        bool open = t.HasFlag(TpoLetterType.OpenOfBar), close = t.HasFlag(TpoLetterType.CloseOfBar), half = t.HasFlag(TpoLetterType.Halfback);
        return mode switch
        {
            TpoEachBar.Open when open => TpoPaintRole.EachOpen,
            TpoEachBar.Close when close => TpoPaintRole.EachClose,
            TpoEachBar.Halfback when half => TpoPaintRole.EachHalf,
            TpoEachBar.CloseAndOpen when close => TpoPaintRole.EachClose,
            TpoEachBar.CloseAndOpen when open => TpoPaintRole.EachOpen,
            TpoEachBar.CloseOpenHalfback when close => TpoPaintRole.EachClose,
            TpoEachBar.CloseOpenHalfback when open => TpoPaintRole.EachOpen,
            TpoEachBar.CloseOpenHalfback when half => TpoPaintRole.EachHalf,
            _ => null,
        };
    }

    /// <summary>Krycie Delta (§7.1.9): A·(|v|−min)/(max−min)+100 obcięte do 0..255 (A = 155), min/max wartości bezwzględnych; max=min → 255.</summary>
    public static int DeltaAlpha(TpoFlowValue f)
    {
        var mn = Math.Min(Math.Abs(f.Min), Math.Abs(f.Max)); var mx = Math.Max(Math.Abs(f.Min), Math.Abs(f.Max));
        if (f.Min < 0 && f.Max > 0) mn = 0;
        return Alpha(Math.Abs(f.Value), mn, mx);
    }

    public static int VolumeAlpha(TpoFlowValue f) => Alpha(f.Value, f.Min, f.Max);

    private static int Alpha(double v, double mn, double mx)
    {
        if (mx - mn <= 1e-12) return 255;
        return (int)Math.Clamp(155 * (v - mn) / (mx - mn) + 100, 0, 255);
    }

    /// <summary>Gradient HeatMap: sześć punktów (czerwony → pomarańczowy → żółto-zielony → zielony → turkus → niebieski), 5 przedziałów po 20 %, interpolacja liniowa.</summary>
    public static (byte R, byte G, byte B) Heat(double f, IReadOnlyList<(byte R, byte G, byte B)> stops)
    {
        if (stops.Count == 0) return (0, 0, 0);
        if (stops.Count == 1) return stops[0];
        f = Math.Clamp(double.IsNaN(f) ? 0 : f, 0, 1);
        var segs = stops.Count - 1;
        var x = f * segs;
        var i = Math.Min(segs - 1, (int)Math.Floor(x));
        var t = x - i;
        var a = stops[i]; var b = stops[i + 1];
        static byte L(byte p, byte q, double t) => (byte)Math.Round(p + (q - p) * t, MidpointRounding.AwayFromZero);
        return (L(a.R, b.R, t), L(a.G, b.G, t), L(a.B, b.B, t));
    }
}
