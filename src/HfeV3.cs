// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// HFE version 3, for floppy emulators. The layout is that of version 1, but the cells of a track are mixed with commands:
    /// any byte whose first four cells are all 1. They tell the emulator the length of the next cells, and which ones
    /// to make up at every revolution.
    /// </summary>
    public static class HfeV3
    {
        const string Signature = "HXCHFEV3";
        const byte Nop = 0xF0, Index = 0xF1, Bitrate = 0xF2, SkipBits = 0xF3, Rand = 0xF4;
        const double TicksPerUs = 36;       // unit of the Bitrate command
        const int RateDistance = 64;        // bytes between two small corrections of the speed
        const int LongRun = 8;              // random cells in a row that are worth whole random bytes

        public static bool Is(byte[] b) { return b.Length >= 1024 && Encoding.ASCII.GetString(b, 0, 8) == Signature; }

        // ---- Reading ----

        /// <summary>One side of a track, from its bytes with the first cell in the highest bit.</summary>
        public static CellTrack Decode(byte[] d)
        {
            List<byte> cells = new List<byte>(d.Length * 8);
            List<int> rates = new List<int>(d.Length * 8);
            int rate = 0, skip = 0, weakFrom = -1;
            for (int i = 0; i < d.Length; i++)
            {
                byte x = d[i];
                if ((x & 0xF0) == 0xF0 && x != Rand)
                {
                    if (x == Bitrate && ++i < d.Length) rate = d[i];
                    else if (x == SkipBits && ++i < d.Length) skip = d[i] & 7;
                    else if (x > Rand) throw new InvalidDataException("Unknown command in this HFE version 3 file.");
                    continue;
                }
                if (x == Rand) { if (weakFrom < 0) weakFrom = cells.Count; }
                else if (weakFrom >= 0) { Weaken(cells, weakFrom); weakFrom = -1; }
                for (int k = 7 - skip; k >= 0; k--) { cells.Add((byte)(x == Rand ? 0 : x >> k & 1)); rates.Add(rate); }
                skip = 0;
            }
            if (weakFrom >= 0) Weaken(cells, weakFrom);

            CellTrack t = new CellTrack();
            t.Cells = cells.ToArray();
            // The speed can be told after the first cells: these have the last one, because the track is a ring.
            for (int i = 0; i < rates.Count && rates[i] == 0; i++) rates[i] = rate;
            int[] count = new int[256];
            foreach (int r in rates) count[r]++;
            int usual = 0;
            for (int r = 1; r < 256; r++) if (count[r] > count[usual] || usual == 0) usual = r;
            if (rates.Count > 0 && count[usual] == 0) throw new InvalidDataException("This HFE version 3 file does not tell the speed of a track.");
            t.CellUs = usual / TicksPerUs;
            if (count[usual] < rates.Count)
            {
                t.Widths = new float[rates.Count];
                for (int i = 0; i < t.Widths.Length; i++) t.Widths[i] = (float)rates[i] / usual;
            }
            return t;
        }

        /// <summary>Random cells up to the end of the list: a doubtful pulse in every second one, the last included, as in MFM.</summary>
        static void Weaken(List<byte> cells, int from)
        {
            for (int i = cells.Count - 1; i >= from; i -= 2) cells[i] = CellTrack.WeakPulse;
        }

        // ---- Writing ----

        /// <summary>The commands and the cells of one side, made a little at a time to stay level with the other side.</summary>
        sealed class Side
        {
            public readonly MemoryStream Out = new MemoryStream();
            public double Time;             // us of the disk, and of the file with its rounded speeds
            readonly CellTrack t;
            readonly bool[] random;
            readonly double nominal;
            double fileTime;
            int p, rate = -1;
            long rateAt;

            public Side(CellTrack track, double cellUs)
            {
                t = track; nominal = cellUs;
                random = new bool[t.Cells.Length];
                // Only the cells of the doubtful pulses, unless many follow each other: then also the clocks in between.
                int first = -1, last = -1, n = 0;
                for (int i = 0; i <= t.Cells.Length + 2; i++)
                {
                    bool weak = i < t.Cells.Length && t.Cells[i] == CellTrack.WeakPulse;
                    if (weak) { random[i] = true; if (first < 0) first = i; last = i; n++; continue; }
                    if (first < 0 || i - last < 2) continue;
                    if (n * 2 >= LongRun) for (int k = Math.Max(0, first - 1); k <= last; k++) random[k] = true;
                    first = -1; n = 0;
                }
                Out.WriteByte(Index);
            }

            public bool Done { get { return p >= t.Cells.Length; } }

            double Width(int i) { return nominal * (t.Widths == null ? 1 : t.Widths[i]); }

            /// <summary>Adds up to 8 cells. late: how many bytes this side is behind the other for the same time.</summary>
            public void Next(int late)
            {
                int n = 1;
                while (n < 8 && p + n < t.Cells.Length && random[p + n] == random[p]) n++;
                double length = 0;
                for (int i = 0; i < n; i++) length += Width(p + i);
                // What is lost by rounding comes back over the next bytes.
                int want = (int)Math.Round((length / n + (Time - fileTime) / (RateDistance * 8)) * TicksPerUs);
                want = Math.Max(1, Math.Min(255, want));
                if (want != rate && (rate < 0 || Math.Abs(want - rate) > 1 || Out.Length - rateAt > RateDistance))
                {
                    Out.WriteByte(Bitrate); Out.WriteByte((byte)want);
                    rate = want; rateAt = Out.Length; late -= 2;
                }
                if (late > 0) Out.WriteByte(Nop);
                int v = 0;
                for (int i = 0; i < n; i++) v = v << 1 | (t.Cells[p + i] != 0 ? 1 : 0);
                // Cells that look like a command go in a shorter byte.
                if (n == 8 && !random[p] && (v & 0xF0) == 0xF0) { n = 7; v >>= 1; length -= Width(p + 7); }
                if (n < 8) { Out.WriteByte(SkipBits); Out.WriteByte((byte)(8 - n)); }
                Out.WriteByte(random[p] ? Rand : (byte)v);
                p += n; Time += length; fileTime += n * rate / TicksPerUs;
            }
        }

        /// <summary>The bytes of the two sides, of the same length and with the same time in the same place.</summary>
        static byte[][] Encode(CellTrack[] tracks, double cellUs)
        {
            Side[] s = new Side[tracks.Length];
            for (int h = 0; h < s.Length; h++) s[h] = new Side(tracks[h], cellUs);
            while (true)
            {
                int h = 0;
                if (s.Length > 1 && (s[0].Done || !s[1].Done && s[1].Out.Length < s[0].Out.Length)) h = 1;
                if (s[h].Done) break;
                int late = 0;
                if (s.Length > 1)
                    late = (int)Math.Floor((s[h].Time - s[1 - h].Time) / (cellUs * 8) + (s[1 - h].Out.Length - s[h].Out.Length));
                s[h].Next(late);
            }
            int size = 0;
            foreach (Side x in s) size = Math.Max(size, (int)x.Out.Length);
            byte[][] r = new byte[s.Length][];
            for (int h = 0; h < s.Length; h++)
            {
                while (s[h].Out.Length < size) s[h].Out.WriteByte(Nop);
                r[h] = s[h].Out.ToArray();
            }
            return r;
        }

        /// <summary>Same disk and rate as for SaveHfe. Missing tracks become random cells, like those of an unformatted disk.</summary>
        public static void Save(CellDisk d, int rate, string output, bool fm)
        {
            double cellUs = 500.0 / rate;
            byte[] head = DiskConvert.HfeHeader(d, rate, fm, Signature);
            using (MemoryStream body = new MemoryStream())
            {
                int block = 2;
                for (int c = 0; c < d.Cylinders; c++)
                {
                    int cells = 0;
                    for (int h = 0; h < d.Heads; h++) if (d.Tracks[c, h] != null) cells = Math.Max(cells, d.Tracks[c, h].Cells.Length);
                    if (cells == 0) cells = rate >= 500 ? 200000 : 100000;
                    CellTrack[] tracks = new CellTrack[d.Heads];
                    for (int h = 0; h < d.Heads; h++)
                    {
                        tracks[h] = d.Tracks[c, h];
                        if (tracks[h] != null && tracks[h].Cells.Length > 0) continue;
                        tracks[h] = new CellTrack();
                        tracks[h].Cells = new byte[cells];
                        for (int i = 1; i < cells; i += 2) tracks[h].Cells[i] = CellTrack.WeakPulse;
                    }
                    byte[][] sides = Encode(tracks, cellUs);
                    int size = sides[0].Length, blocks = (size + 255) / 256;
                    if (size * 2 > ushort.MaxValue) throw new InvalidDataException("Track " + c + " is too long for an HFE.");
                    byte[] t = new byte[blocks * 512];
                    for (int i = 0; i < t.Length; i++)
                    {
                        int h = i / 256 % 2, at = i / 512 * 256 + i % 256;
                        byte x = h < sides.Length && at < size ? sides[h][at] : Nop;
                        t[i] = DiskConvert.Reverse(x);
                    }
                    BitConverter.GetBytes((ushort)block).CopyTo(head, 512 + c * 4);
                    BitConverter.GetBytes((ushort)(size * 2)).CopyTo(head, 512 + c * 4 + 2);
                    body.Write(t, 0, t.Length);
                    block += blocks;
                    if (block > ushort.MaxValue) throw new InvalidDataException("This disk is too large for an HFE.");
                }
                using (FileStream f = File.Create(output)) { f.Write(head, 0, head.Length); body.WriteTo(f); }
            }
        }

        // ---- Weak bits of a dump ----

        /// <summary>
        /// Marks the weak bits in the cells of a revolution: those that change between the copies of a sector that is never
        /// good. Returns the number of sectors with weak bits.
        /// </summary>
        public static int MarkWeak(FluxStream s, TrackAnalysis a, byte[] cells)
        {
            if (a.Fm || a.Amiga || a.Mac) return 0;
            Dictionary<int, bool> never = new Dictionary<int, bool>();
            foreach (Sector x in a.Best().Values) if (x.HeaderOk && !x.DataOk && x.Data != null) never[x.Key] = true;
            if (never.Count == 0) return 0;
            List<byte> all = new List<byte>(); List<double> time = new List<double>();
            Mfm.ToCells(s, a.MfmCellUs, all, time);
            int revolution = Mfm.BestRevolution(s, a, null), from = Mfm.FirstCell(s, time, revolution), found = 0;
            foreach (Sector x in a.Sectors)
            {
                if (x.Revolution != revolution || x.Data == null || !x.HeaderOk || !never.ContainsKey(x.Key)) continue;
                int at = DataCells(x, all, time), count = x.Data.Length * 16;
                if (at < 0 || at + count > all.Count) continue;
                bool[] changes = new bool[count / 2]; // one for each bit, clock and data
                foreach (Sector y in a.Sectors)
                {
                    if (y == x || y.Key != x.Key || !y.HeaderOk || y.Data == null) continue;
                    int other = DataCells(y, all, time);
                    if (other >= 0) Compare(all, at, other, changes);
                }
                bool any = false;
                for (int i = 0; i < changes.Length; i++)
                {
                    int p = at + i * 2 - from;
                    if (!changes[i] || p < 0 || p + 1 >= cells.Length) continue;
                    cells[p] = 0; cells[p + 1] = CellTrack.WeakPulse;
                    any = true;
                }
                if (any) found++;
            }
            return found;
        }

        /// <summary>First cell of the data of a sector, after its mark, -1 when it is not found.</summary>
        static int DataCells(Sector x, List<byte> cells, List<double> time)
        {
            int p = time.BinarySearch(x.Start);
            if (p < 0) p = ~p;
            ulong shift = 0;
            // The search begins inside the header, and the mark of the data comes within some 60 bytes.
            for (int i = p + 32; i < p + 1600 && i + 16 < cells.Count; i++)
            {
                shift = shift << 1 | cells[i];
                if ((shift & 0xFFFFFFFFFFFFUL) == 0x448944894489UL) return i + 1 + 16;
            }
            return -1;
        }

        /// <summary>
        /// Marks the bits that differ. Weak bits can also add or lose a cell: then the rest of the sector is looked for a
        /// few cells before or after.
        /// </summary>
        internal static void Compare(List<byte> c, int a, int b, bool[] changes)
        {
            int n = changes.Length * 2;
            for (int i = 0; i < n; i += 2)
            {
                if (Same(c, a + i, b + i, 2)) continue;
                changes[i / 2] = true;
                int left = Math.Min(64, n - i - 2);
                if (left < 16 || Same(c, a + i + 2, b + i + 2, left)) continue;
                for (int k = 1; k <= 8; k++)
                {
                    int move = Same(c, a + i + 2, b + i + 2 + k, left) ? k : Same(c, a + i + 2, b + i + 2 - k, left) ? -k : 0;
                    if (move == 0) continue;
                    b += move;
                    break;
                }
            }
        }

        static bool Same(List<byte> c, int a, int b, int count)
        {
            if (b < 0 || a + count > c.Count || b + count > c.Count) return false;
            for (int i = 0; i < count; i++) if (c[a + i] != c[b + i]) return false;
            return true;
        }
    }
}
