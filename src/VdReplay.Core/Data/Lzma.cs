namespace VdReplay.Core.Data;

/// <summary>
/// Dekoder LZMA („LZMA alone”: 5 B właściwości + 8 B długości + strumień) — przepisany z dekodera LZMA SDK Igora Pavlova (domena publiczna).
/// Wystarcza do plików Dukascopy .bi5 (kilkaset KB na godzinę); cały wynik w pamięci. Uszkodzony strumień = <see cref="InvalidDataException"/>.
/// </summary>
public static class Lzma
{
    private const int NumStates = 12, NumPosBitsMax = 4, NumLenToPosStates = 4, NumAlignBits = 4;
    private const int StartPosModelIndex = 4, EndPosModelIndex = 14, NumFullDistances = 1 << (EndPosModelIndex >> 1);
    private const int MatchMinLen = 2;

    /// <summary>Rozpakowuje cały plik w formacie LZMA alone. Pusty wejściowy = pusty wynik.</summary>
    public static byte[] Decode(ReadOnlySpan<byte> src)
    {
        if (src.Length == 0) return [];
        if (src.Length < 13) throw new InvalidDataException("LZMA: header too short");
        int d = src[0];
        if (d >= 9 * 5 * 5) throw new InvalidDataException("LZMA: bad properties");
        var lc = d % 9; d /= 9; var lp = d % 5; var pb = d / 5;
        long size = BitConverter.ToInt64(src.Slice(5, 8));
        if (size > 512L * 1024 * 1024) throw new InvalidDataException("LZMA: output too large");
        var dec = new Decoder(src[13..].ToArray(), lc, lp, pb);
        return dec.Run(size);
    }

    private sealed class Range(byte[] buf)
    {
        private int _p;
        public uint R = 0xFFFFFFFF, C;
        public void Init() { for (var i = 0; i < 5; i++) C = (C << 8) | Next(); }
        private byte Next() => _p < buf.Length ? buf[_p++] : throw new InvalidDataException("LZMA: unexpected end of data");

        public int Bit(ref ushort prob)
        {
            var bound = (R >> 11) * prob;
            int bit;
            if (C < bound) { R = bound; prob += (ushort)((2048 - prob) >> 5); bit = 0; }
            else { R -= bound; C -= bound; prob -= (ushort)(prob >> 5); bit = 1; }
            if (R < (1u << 24)) { R <<= 8; C = (C << 8) | Next(); }
            return bit;
        }

        public uint Direct(int n)
        {
            uint res = 0;
            for (var i = 0; i < n; i++)
            {
                R >>= 1;
                var t = (C - R) >> 31;
                C -= R & (t - 1);
                res = (res << 1) | (1 - t);
                if (R < (1u << 24)) { R <<= 8; C = (C << 8) | Next(); }
            }
            return res;
        }

        public uint Tree(ushort[] p, int start, int bits)
        {
            uint m = 1;
            for (var i = 0; i < bits; i++) m = (m << 1) + (uint)Bit(ref p[start + m]);
            return m - (1u << bits);
        }

        public uint Reverse(ushort[] p, int start, int bits)
        {
            uint m = 1, sym = 0;
            for (var i = 0; i < bits; i++) { var b = (uint)Bit(ref p[start + m]); m = (m << 1) + b; sym |= b << i; }
            return sym;
        }
    }

    private static ushort[] Probs(int n) { var a = new ushort[n]; Array.Fill(a, (ushort)1024); return a; }

    private sealed class Len(int posStates)
    {
        private readonly ushort[] _choice = Probs(2), _low = Probs(posStates << 4), _mid = Probs(posStates << 4), _high = Probs(1 << 9);
        public uint Decode(Range rc, int posState)
        {
            if (rc.Bit(ref _choice[0]) == 0) return rc.Tree(_low, posState << 4, 3);
            if (rc.Bit(ref _choice[1]) == 0) return 8 + rc.Tree(_mid, posState << 4, 3);
            return 16 + rc.Tree(_high, 0, 8);
        }
    }

    private sealed class Decoder(byte[] data, int lc, int lp, int pb)
    {
        private readonly Range _rc = new(data);
        private readonly ushort[] _isMatch = Probs(NumStates << NumPosBitsMax), _isRep = Probs(NumStates), _isRepG0 = Probs(NumStates),
            _isRepG1 = Probs(NumStates), _isRepG2 = Probs(NumStates), _isRep0Long = Probs(NumStates << NumPosBitsMax),
            _posSlot = Probs(NumLenToPosStates << 6), _posDec = Probs(1 + NumFullDistances - EndPosModelIndex), _align = Probs(1 << NumAlignBits),
            _lit = Probs(0x300 << (lc + lp));
        private readonly Len _len = new(1 << pb), _repLen = new(1 << pb);

        public byte[] Run(long size)
        {
            _rc.Init();
            var known = size >= 0;
            var outBuf = new byte[known ? size : 1 << 16];
            long pos = 0;
            int state = 0; uint rep0 = 0, rep1 = 0, rep2 = 0, rep3 = 0;
            var pbMask = (1 << pb) - 1; var lpMask = (1 << lp) - 1;
            void Put(byte b)
            {
                if (pos >= outBuf.Length)
                {
                    if (known) throw new InvalidDataException("LZMA: data longer than declared");
                    Array.Resize(ref outBuf, outBuf.Length * 2);
                }
                outBuf[pos++] = b;
            }
            while (!known || pos < size)
            {
                var posState = (int)(pos & pbMask);
                if (_rc.Bit(ref _isMatch[(state << NumPosBitsMax) + posState]) == 0)
                {
                    var prev = pos > 0 ? outBuf[pos - 1] : (byte)0;
                    var baseIdx = 0x300 * ((((int)pos & lpMask) << lc) + (prev >> (8 - lc)));
                    uint sym = 1;
                    if (state >= 7)
                    {
                        if (rep0 >= pos) throw new InvalidDataException("LZMA: bad distance");
                        uint match = outBuf[pos - rep0 - 1];
                        do
                        {
                            var mb = (match >> 7) & 1; match <<= 1;
                            var b = (uint)_rc.Bit(ref _lit[baseIdx + (int)(((1 + mb) << 8) + sym)]);
                            sym = (sym << 1) | b;
                            if (mb != b) { while (sym < 0x100) sym = (sym << 1) | (uint)_rc.Bit(ref _lit[baseIdx + (int)sym]); break; }
                        } while (sym < 0x100);
                    }
                    else
                        do sym = (sym << 1) | (uint)_rc.Bit(ref _lit[baseIdx + (int)sym]); while (sym < 0x100);
                    Put((byte)sym);
                    state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
                    continue;
                }
                uint len;
                if (_rc.Bit(ref _isRep[state]) == 1)
                {
                    if (pos == 0) throw new InvalidDataException("LZMA: bad repeat");
                    if (_rc.Bit(ref _isRepG0[state]) == 0)
                    {
                        if (_rc.Bit(ref _isRep0Long[(state << NumPosBitsMax) + posState]) == 0)
                        {
                            state = state < 7 ? 9 : 11;
                            Put(outBuf[pos - rep0 - 1]);
                            continue;
                        }
                    }
                    else
                    {
                        uint dist;
                        if (_rc.Bit(ref _isRepG1[state]) == 0) dist = rep1;
                        else
                        {
                            if (_rc.Bit(ref _isRepG2[state]) == 0) dist = rep2;
                            else { dist = rep3; rep3 = rep2; }
                            rep2 = rep1;
                        }
                        rep1 = rep0; rep0 = dist;
                    }
                    len = _repLen.Decode(_rc, posState) + MatchMinLen;
                    state = state < 7 ? 8 : 11;
                }
                else
                {
                    rep3 = rep2; rep2 = rep1; rep1 = rep0;
                    len = MatchMinLen + _len.Decode(_rc, posState);
                    state = state < 7 ? 7 : 10;
                    var lenState = (int)Math.Min(len - MatchMinLen, NumLenToPosStates - 1);
                    var slot = (int)_rc.Tree(_posSlot, lenState << 6, 6);
                    if (slot >= StartPosModelIndex)
                    {
                        var direct = (slot >> 1) - 1;
                        rep0 = (uint)((2 | (slot & 1)) << direct);
                        if (slot < EndPosModelIndex) rep0 += _rc.Reverse(_posDec, (int)rep0 - slot - 1, direct);
                        else
                        {
                            rep0 += _rc.Direct(direct - NumAlignBits) << NumAlignBits;
                            rep0 += _rc.Reverse(_align, 0, NumAlignBits);
                            if (rep0 == 0xFFFFFFFF) break;   // znacznik końca
                        }
                    }
                    else rep0 = (uint)slot;
                }
                if (rep0 >= pos) throw new InvalidDataException("LZMA: bad distance");
                for (var i = 0; i < len; i++)
                {
                    if (known && pos >= size) break;
                    Put(outBuf[pos - rep0 - 1]);
                }
            }
            if (!known) Array.Resize(ref outBuf, (int)pos);
            return outBuf;
        }
    }
}
