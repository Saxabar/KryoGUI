// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;

namespace KryoFluxGui
{
    /// <summary>A piece of a track: a header, the data of a sector, or what is between them.</summary>
    public sealed class TrackPart
    {
        public string Name = "", State = "";
        public bool Gap, Bad, Data;
        public int Number;              // of the sector
        public int Offset, Count;       // in the bytes shown
        public double Ms;               // after the index
        public int Changing;            // bytes that are not the same in every revolution
    }

    /// <summary>
    /// All the bytes of a revolution, from index to index, as a controller that starts again at every sync mark reads them.
    /// The Amiga, the Macintosh and the Commodore 64 encode the sectors once more: they can be shown decoded, in their place.
    /// </summary>
    public sealed class TrackBytes
    {
        public enum Kind : byte { Gap, Sync, Header, Data, Bad }
        public enum Show { Decoded, Plain, Clock }

        sealed class Region
        {
            public bool Data;
            public Sector Sector;
            public int From, To;        // cells
            public byte[] Clear;        // decoded, null when the bytes are shown as they are
        }

        public byte[] Bytes = new byte[0];
        public Kind[] Kinds = new Kind[0];
        public bool[] Changes = new bool[0];
        public readonly List<TrackPart> Parts = new List<TrackPart>();
        public int Revolutions, Changing;
        public bool Encoded;            // the plain bytes of the sectors are not their data
        public bool Marks;              // the track has sync marks, so its bytes are in step with them
        public string Coding = "MFM";

        readonly List<byte> cells = new List<byte>();
        readonly List<double> time = new List<double>();
        int width = 16;                 // cells of a byte
        bool syncOnes;                  // the sync marks are ones in a row, without a clock

        /// <summary>The first revolution is 1.</summary>
        public static TrackBytes Read(FluxStream s, TrackAnalysis a, int revolution, Show show)
        {
            TrackBytes t = new TrackBytes();
            t.Revolutions = Math.Max(0, s.IndexTime.Length - 1);
            if (revolution < 1 || revolution > t.Revolutions) throw new ArgumentException("The track has no whole revolution.");
            t.Coding = a.Mac || a.C64 ? "GCR" : a.Fm ? "FM" : "MFM";
            t.Encoded = a.Own;
            if (a.Mac || a.C64) t.width = 8;
            t.syncOnes = a.C64;
            if (a.C64) C64.ToCells(s, a.CellUs, t.cells, t.time); else Mfm.ToCells(s, a.CellUs, t.cells, t.time);
            List<Region> l = t.Regions(a);
            if (show == Show.Decoded && a.Own) foreach (Region g in l) g.Clear = a.Mac ? t.MacClear(g) : a.C64 ? t.C64Clear(g) : t.AmigaClear(g);
            t.Build(s, l, revolution, show == Show.Clock && t.width == 16);
            return t;
        }

        static bool FmMark(int v) { return v == 0xF57E || v == 0xF56F || v == 0xF56A || v == 0xF77A; }

        /// <summary>The headers and the data of the known sectors. The analysis has read the same cells, so the times are the same.</summary>
        List<Region> Regions(TrackAnalysis a)
        {
            List<Region> l = new List<Region>();
            if (a.Sectors.Count == 0) return l;
            Dictionary<double, Sector> byStart = new Dictionary<double, Sector>();
            foreach (Sector x in a.Sectors) byStart[x.Start] = x;
            Sector last = null; bool found = false; ulong shift = 0;
            for (int i = 0; i < cells.Count; i++)
            {
                shift = shift << 1 | cells[i];
                int p = i + 1; Sector x;
                if (a.C64)
                {
                    if (cells[i] != 0 || (shift >> 1 & 0x3FF) != 0x3FF) continue;
                    bool ok;
                    byte[] kind = C64.Decode(cells, i, 1, out ok);
                    if (byStart.TryGetValue(time[i], out x)) { Add(l, false, x, i, i + C64.HeaderGcr * 8); last = x; found = false; }
                    else if (ok && kind[0] == 7 && last != null && !found) { if (last.Data != null) Add(l, true, last, i, i + C64.DataGcr * 8); found = true; }
                }
                else if (a.Mac)
                {
                    uint v = (uint)shift & 0xFFFFFF;
                    if (v == 0xD5AA96 && byStart.TryGetValue(time[i], out x)) { Add(l, false, x, p - 24, p + 7 * 8); last = x; found = false; }
                    else if (v == 0xD5AAAD && last != null && !found) { if (last.Data != null) Add(l, true, last, p - 24, p + 706 * 8); found = true; }
                }
                else if (a.Fm)
                {
                    int v = (int)shift & 0xFFFF;
                    if (i < 15) continue;
                    p = i - 15;
                    if (v == 0xF57E && byStart.TryGetValue(time[p], out x)) { Add(l, false, x, p, p + 7 * 16); last = x; found = false; }
                    else if ((v == 0xF56F || v == 0xF56A) && last != null && !found && time[p] >= last.Start && last.Data != null && time[p] < last.End) { Add(l, true, last, p, p + (last.Data.Length + 3) * 16); found = true; }
                }
                else if (a.Amiga)
                {
                    if ((uint)shift != 0x44894489 || !byStart.TryGetValue(time[i], out x)) continue;
                    Add(l, false, x, p, p + 14 * 32);
                    if (x.Data != null) Add(l, true, x, p + 14 * 32, p + 270 * 32);
                }
                else
                {
                    if ((shift & 0xFFFFFFFFFFFFUL) != 0x448944894489UL || p + 16 > cells.Count) continue;
                    byte mark = Byte(p);
                    if (mark == 0xFE) { if (byStart.TryGetValue(time[i], out x)) { Add(l, false, x, p, p + 7 * 16); last = x; found = false; } }
                    else if (mark >= 0xF8 && mark <= 0xFB && last != null && !found) { if (last.Data != null) Add(l, true, last, p, p + (last.Data.Length + 3) * 16); found = true; }
                }
            }
            return l;
        }

        byte[] AmigaClear(Region g)
        {
            if (g.To - g.From != (g.Data ? 256 : 14) * 32) return null;
            if (g.Data) return g.Sector.Data;
            byte[] r = new byte[28];
            int at = 0;
            // The long of the sector, the label of four, the checksums of the header and of the data: in each one first all the odd bits.
            foreach (int longs in new int[] { 1, 4, 1, 1 })
            {
                for (int k = 0; k < longs; k++)
                {
                    uint v = Mfm.AmigaLong(Mfm.Bits(cells, g.From + (at + k) * 32 * 2 - k * 32, 32), Mfm.Bits(cells, g.From + (at * 2 + longs + k) * 32, 32));
                    for (int b = 0; b < 4; b++) r[(at + k) * 4 + b] = (byte)(v >> 24 - 8 * b);
                }
                at += longs;
            }
            return r;
        }

        /// <summary>The three bytes of the mark stay as they are, and the two after the sector too.</summary>
        byte[] MacClear(Region g)
        {
            if (g.To - g.From != (g.Data ? 709 : 10) * 8 || g.Data && g.Sector.Undecoded) return null;
            List<byte> r = new List<byte>();
            for (int i = 0; i < 3; i++) r.Add(Byte(g.From + i * 8));
            if (!g.Data) for (int i = 3; i < 8; i++) { int v = Mac.Value(Byte(g.From + i * 8)); if (v < 0) return null; r.Add((byte)v); }
            else
            {
                r.Add((byte)Mac.Value(Byte(g.From + 3 * 8)));
                r.AddRange(g.Sector.Tag); r.AddRange(g.Sector.Data);
                int[] v = new int[4];
                for (int i = 0; i < 4; i++) v[i] = Mac.Value(Byte(g.From + (703 + i) * 8));
                for (int i = 1; i < 4; i++) r.Add((byte)(v[i] | v[0] << i * 2 & 0xC0));
            }
            for (int p = g.To - 16; p < g.To; p += 8) r.Add(Byte(p));
            return r.ToArray();
        }

        byte[] C64Clear(Region g)
        {
            bool ok;
            byte[] b = C64.Decode(cells, g.From, (g.To - g.From) / 10, out ok);
            return g.Data || ok ? b : null;
        }

        void Add(List<Region> l, bool data, Sector s, int from, int to)
        {
            Region r = new Region(); r.Data = data; r.Sector = s; r.From = from; r.To = Math.Min(to, cells.Count);
            l.Add(r);
        }

        byte Byte(int p)
        {
            int v = 0;
            if (width == 8) for (int k = 0; k < 8; k++) v = v << 1 | cells[p + k];
            else for (int k = 1; k < 16; k += 2) v = v << 1 | cells[p + k];
            return (byte)v;
        }

        /// <summary>The first cell of every byte, and whether it is a sync mark.</summary>
        void Frames(int from, int to, List<int> at, List<bool> sync)
        {
            int shift = 0, count = 0, ones = 0;
            // It comes to the index already in step with the last mark.
            for (int i = Math.Max(0, from - 20000); i < to; i++)
            {
                shift = (shift << 1 | cells[i]) & 0xFFFF; count++;
                bool mark = false, whole;
                if (syncOnes)
                {
                    // The first zero after the mark begins a byte.
                    if (cells[i] == 0 && ones >= C64.Sync) count = 1;
                    ones = cells[i] == 0 ? 0 : ones + 1;
                    whole = count == 8;
                }
                else if (width == 8)
                {
                    // A byte of a GCR track always begins with a pulse.
                    if (count == 1 && cells[i] == 0) { count = 0; continue; }
                    whole = count == 8;
                }
                else
                {
                    mark = Coding == "FM" ? FmMark(shift) : shift == 0x4489;
                    whole = mark || count == 16;
                }
                if (!whole) continue;
                int first = i - width + 1;
                count = 0;
                if (syncOnes) mark = ones >= C64.Sync;
                if (mark) Marks = true;
                // A mark that comes before the byte ends takes its place, when most of it is missing.
                if (at.Count > 0 && first < at[at.Count - 1] + width / 2) { at.RemoveAt(at.Count - 1); sync.RemoveAt(sync.Count - 1); }
                if (first < from) continue;
                at.Add(first); sync.Add(mark);
            }
        }

        void Build(FluxStream s, List<Region> regions, int revolution, bool clock)
        {
            int from = Mfm.FirstCell(s, time, revolution), to = Mfm.FirstCell(s, time, revolution + 1);
            List<int> at = new List<int>(); List<bool> sync = new List<bool>();
            Frames(from, to, at, sync);
            int n = at.Count;
            int[] owner = new int[n];
            for (int i = 0; i < n; i++) owner[i] = -1;
            // A sector can begin inside another one: the last that begins is the one shown.
            for (int r = 0; r < regions.Count; r++)
            {
                Region g = regions[r];
                if (g.To <= from || g.From >= to) continue;
                for (int i = Lower(at, g.From - width / 2); i < n && at[i] + width / 2 <= g.To; i++) owner[i] = r;
            }
            List<byte> bytes = new List<byte>(); List<Kind> kinds = new List<Kind>(); List<bool> changes = new List<bool>();
            double turn = s.IndexTime[revolution - 1];
            for (int i = 0; i < n; )
            {
                int end = i + 1;
                while (end < n && owner[end] == owner[i]) end++;
                Region g = owner[i] < 0 ? null : regions[owner[i]];
                TrackPart p = new TrackPart();
                p.Offset = bytes.Count;
                p.Ms = Math.Max(0, (time[at[i]] - turn) / FluxStream.TicksPerUs / 1000);
                bool[] differ = g == null ? null : Compare(s, regions, g);
                Kind kind = g == null ? Kind.Gap : (g.Data ? g.Sector.DataOk : g.Sector.HeaderOk) ? g.Data ? Kind.Data : Kind.Header : Kind.Bad;
                // A sector with another one inside, or that began before the index, has not all its bytes here.
                bool whole = g != null && g.Clear != null && g.From >= from && (end == n ? g.To >= to - width : at[end] >= g.To - width) && at[i] < g.From + width;
                if (whole)
                    for (int k = 0; k < g.Clear.Length; k++) { bytes.Add(g.Clear[k]); kinds.Add(kind); changes.Add(differ != null && differ[k]); }
                else for (int k = i; k < end; k++)
                {
                    int place = g == null ? 0 : (at[k] - g.From + width / 2) / width;
                    bool other = differ != null && g.Clear == null && place >= 0 && place < differ.Length && differ[place];
                    for (int u = 0; u < (clock ? 2 : 1); u++)
                    {
                        bytes.Add(clock ? (byte)Mfm.Bits(cells, at[k] + u * 8, 8) : Byte(at[k]));
                        kinds.Add(sync[k] && (g == null || Coding == "MFM") ? Kind.Sync : kind); changes.Add(other);
                    }
                }
                p.Count = bytes.Count - p.Offset;
                for (int k = p.Offset; k < bytes.Count; k++) if (changes[k]) p.Changing++;
                Name(p, g, i, end, sync, from, to);
                if (g != null && g.Clear != null && !whole) p.State += ", not decoded";
                Changing += p.Changing;
                Parts.Add(p);
                i = end;
            }
            Bytes = bytes.ToArray(); Kinds = kinds.ToArray(); Changes = changes.ToArray();
        }

        void Name(TrackPart p, Region g, int first, int end, List<bool> sync, int from, int to)
        {
            if (g == null)
            {
                int marks = 0;
                for (int i = first; i < end; i++) if (sync[i]) marks++;
                p.Gap = true; p.Name = marks > 0 ? "Gap and sync" : "Gap";
                return;
            }
            Sector s = g.Sector;
            p.Name = g.Data ? "Data of sector " + s.R : syncOnes ? string.Format("Header of track {0}, sector {1}", s.C + 1, s.R) : string.Format("Header {0}.{1}, sector {2}, {3} bytes", s.C, s.H, s.R, 128 << (s.N & 7));
            p.Data = g.Data; p.Number = s.R;
            p.Bad = g.Data ? !s.DataOk : !s.HeaderOk;
            p.State = p.Bad ? "Bad checksum" : "Good";
            if (g.Data && s.Deleted) p.State += ", deleted";
            if (!g.Data && s.HeaderOnly) p.State += ", no data";
            if (g.From < from || g.To > to) p.State += ", cut by the index";
        }

        /// <summary>First place not before a cell.</summary>
        static int Lower(List<int> at, int cell)
        {
            int i = at.BinarySearch(cell);
            return i < 0 ? ~i : i;
        }

        /// <summary>The bytes of a header or of the data of a sector that other revolutions read in another way, null when there is nothing to compare.</summary>
        bool[] Compare(FluxStream s, List<Region> regions, Region g)
        {
            bool[] r = null;
            double place = Place(s, g);
            foreach (Region o in regions)
            {
                // The same number can be on the track twice: only the sector in the same place is compared.
                if (o == g || o.Data != g.Data || o.Sector.Key != g.Sector.Key || o.To - o.From != g.To - g.From) continue;
                double away = Math.Abs(Place(s, o) - place);
                if (Math.Min(away, 1 - away) > 0.01) continue;
                if (r == null) r = new bool[g.Clear != null ? g.Clear.Length : (g.To - g.From) / width];
                if (g.Clear != null)
                {
                    for (int i = 0; i < r.Length; i++) if (o.Clear == null || o.Clear.Length != r.Length || o.Clear[i] != g.Clear[i]) r[i] = true;
                    continue;
                }
                for (int i = 0; i < r.Length; i++) if (!r[i] && Byte(g.From + i * width) != Byte(o.From + i * width)) r[i] = true;
            }
            return r;
        }

        /// <summary>Where it begins, as a part of the revolution.</summary>
        double Place(FluxStream s, Region g)
        {
            double t = time[g.From];
            int i = 0;
            while (i + 2 < s.IndexTime.Length && s.IndexTime[i + 1] <= t) i++;
            double p = (t - s.IndexTime[i]) / (s.IndexTime[i + 1] - s.IndexTime[i]);
            return p - Math.Floor(p);
        }
    }
}
