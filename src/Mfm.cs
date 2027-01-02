// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;

namespace KryoFluxGui
{
    public sealed class Sector
    {
        public int C, H, R, N;
        public bool HeaderOk, DataOk;
        public bool Deleted;            // data mark F8
        public byte[] Data;
        public int OnTrack;            // bytes of Data that are really on the track, 0 when all: a sector can be larger than its place
        public bool Undecoded;          // Data is only zeros, because the bytes on the disk have no meaning
        public int Id;                  // of the disk, in the headers of the Commodore 64
        public byte[] Tag;              // 12 more bytes of the Mac sectors
        public bool Restored;           // good only with the pulses that the drive has lost put back
        public bool HeaderOnly;         // made without data on purpose: the next header comes before there is room for it
        public int Revolution;
        public double Start, End;       // in ticks from the start of the capture

        public int Key { get { return C << 24 | H << 16 | R << 8 | N; } }
    }

    /// <summary>Result of decoding one stream file as IBM MFM or, when it has no such sectors, as AmigaDOS, Macintosh, IBM FM or Commodore 64.</summary>
    public sealed class TrackAnalysis
    {
        public double CellUs;
        public double RevolutionMs;
        public double[] IndexTime;      // the index pulses, in ticks from the start of the capture
        public List<Sector> Sectors = new List<Sector>();
        public bool Amiga, Mac, C64;
        public bool Turned;             // found with the time reversed: see C64.Hidden
        public bool Fm;                 // single density: CellUs is twice that of the same disk in MFM

        /// <summary>The sectors are not those of a PC controller.</summary>
        public bool Own { get { return Amiga || Mac || C64; } }

        /// <summary>Cells short enough for the flux of any density at this data rate.</summary>
        public double MfmCellUs { get { return Fm ? CellUs / 2 : CellUs; } }

        /// <summary>
        /// AmigaDOS, Mac or C64 sectors of which not even the header was found: an Amiga track always holds 11 of them, or 22
        /// in high density, a Mac track from 12 to 8 and a C64 track from 21 to 17. The number of sectors of an IBM track is not known, so it is always 0 there.
        /// </summary>
        public int MissingCount
        {
            get
            {
                int n = Best().Count;
                if (Mac && n > 0) return Math.Max(0, KryoFluxGui.Mac.SectorsOf(Sectors[0].C) - n);
                if (C64 && n > 0) return KryoFluxGui.C64.Missing(Best());
                return !Amiga || n == 0 ? 0 : Math.Max(0, (n > 11 ? 22 : 11) - n);
            }
        }

        /// <summary>One copy of every sector seen; a copy with a valid CRC wins.</summary>
        public Dictionary<int, Sector> Best()
        {
            Dictionary<int, Sector> d = new Dictionary<int, Sector>();
            foreach (Sector s in Sectors)
            {
                if (!s.HeaderOk) continue;
                Sector old;
                if (!d.TryGetValue(s.Key, out old) || (!old.DataOk && (s.DataOk || (old.Data == null && s.Data != null))))
                    d[s.Key] = s;
            }
            return d;
        }

        /// <summary>
        /// Sectors of a standard Archimedes track, 0 when this is something else. Protected tracks can have more
        /// sectors, with other numbers or sizes.
        /// </summary>
        public int ArchimedesSectors
        {
            get
            {
                int found = 0, others = 0; bool zero = false;
                foreach (Sector s in Best().Values)
                {
                    if (s.N != 3) { others++; continue; }
                    if (s.R < 5) { found++; zero |= s.R == 0; }
                }
                return Amiga || !zero || found < 3 || others > found ? 0 : CellUs < 1.33 ? 10 : 5;
            }
        }

        public int GoodCount { get { int n = 0; foreach (Sector s in Best().Values) if (s.DataOk) n++; return n; } }
        public int BadCount { get { int n = 0; foreach (Sector s in Best().Values) if (!s.DataOk && !s.HeaderOnly) n++; return n + MissingCount; } }
        public int HeaderOnlyCount { get { int n = 0; foreach (Sector s in Best().Values) if (s.HeaderOnly) n++; return n; } }

        /// <summary>Good sectors that failed in at least one revolution: readable, but worth re-reading.</summary>
        public int UnstableCount
        {
            get
            {
                HashSet<int> bad = new HashSet<int>();
                foreach (Sector s in Sectors) if (s.HeaderOk && s.Data != null && !s.DataOk) bad.Add(s.Key);
                int n = 0;
                foreach (Sector s in Best().Values) if (s.DataOk && bad.Contains(s.Key)) n++;
                return n;
            }
        }
    }

    public static class Mfm
    {
        const ulong SyncPattern = 0x448944894489UL;
        const ulong SyncMask = 0xFFFFFFFFFFFFUL;

        public static ushort Crc(byte[] d, int start, int count, ushort crc)
        {
            for (int i = 0; i < count; i++)
            {
                crc ^= (ushort)(d[start + i] << 8);
                for (int k = 0; k < 8; k++) crc = (ushort)((crc & 0x8000) != 0 ? crc << 1 ^ 0x1021 : crc << 1);
            }
            return crc;
        }

        /// <summary>Finds the bit cell length from the shortest frequent flux interval.</summary>
        public static double DetectCell(FluxStream s)
        {
            int[] h = new int[60];
            int total = 0;
            foreach (int f in s.Flux)
            {
                int b = (int)(f / FluxStream.TicksPerUs * 10);
                if (b < 15 || b >= 60) continue;
                h[b]++; total++;
            }
            for (int b = 15; b < 58 && total > 0; b++)
            {
                int near = h[b] + h[b + 1] + h[b + 2];
                if (near < total / 5) continue;
                double sum = 0; int n = 0;
                for (int k = b; k <= Math.Min(b + 4, 59); k++) { sum += h[k] * (k + 0.5) / 10; n += h[k]; }
                double cell = sum / n / 2;
                return cell < 1.33 ? 1.0 : cell < 1.83 ? 5.0 / 3 : 2.0;
            }
            return 2.0;
        }

        /// <summary>Digital PLL: turns flux intervals into bit cells; time[i] is the end of cell i.</summary>
        public static void ToCells(FluxStream s, double cellUs, List<byte> cells, List<double> time)
        {
            double nominal = cellUs * FluxStream.TicksPerUs, cell = nominal, phase = 0, t = 0;
            foreach (int f in s.Flux)
            {
                t += f;
                double x = f + phase;
                int n = Math.Max(1, (int)(x / cell + 0.5));
                if (n > 20000) n = 20000;
                double err = x - n * cell;
                for (int k = 1; k < n; k++) { cells.Add(0); time.Add(t); }
                cells.Add(1); time.Add(t);
                if (n <= 5)
                {
                    phase = err * 0.4;
                    cell = Math.Min(Math.Max(cell + err / n * 0.05, nominal * 0.85), nominal * 1.15);
                }
                else phase = 0;
            }
        }

        static byte[] Read(List<byte> cells, int p, int count)
        {
            count = Math.Max(0, Math.Min(count, (cells.Count - p) / 16));
            byte[] r = new byte[count];
            for (int k = 0; k < count; k++)
            {
                int v = 0;
                for (int b = 1; b < 16; b += 2) v = v << 1 | cells[p + 16 * k + b];
                r[k] = (byte)v;
            }
            return r;
        }

        internal static ushort CrcAfterSync(byte[] d)
        {
            return Crc(d, 0, d.Length, 0xCDB4); // CRC state after A1 A1 A1
        }

        public static TrackAnalysis Analyse(FluxStream s)
        {
            double guess = DetectCell(s);
            TrackAnalysis a = Analyse(s, guess);
            if (HasHeader(a)) return a;
            // The data can hide the shortest interval, for example a track full of one pattern: try the other cells.
            foreach (double cell in new double[] { 1.0, 5.0 / 3, 2.0 })
            {
                if (cell == guess) continue;
                TrackAnalysis b = Analyse(s, cell);
                if (HasHeader(b)) return b;
            }
            TrackAnalysis m = Mac.Analyse(s);
            if (m.Mac) return m;
            TrackAnalysis f = AnalyseFm(s);
            if (f.Fm) return f;
            TrackAnalysis c = C64.Analyse(s);
            if (!c.C64 && c.CellUs != 0)
            {
                // The second side of a C64 disk, read without turning the disk. The stream stays reversed, like the sectors found in it.
                s.Turn();
                c = C64.Analyse(s);
                int headers = 0;
                foreach (Sector x in c.Sectors) if (x.HeaderOk) headers++;
                if (headers < 3) { s.Turn(); return a; }
            }
            c.Turned = s.Turned;
            return c.C64 ? c : a;
        }

        static bool HasHeader(TrackAnalysis a)
        {
            foreach (Sector x in a.Sectors) if (x.HeaderOk) return true;
            return false;
        }

        static TrackAnalysis Analyse(FluxStream s, double cellUs)
        {
            List<byte> cells = new List<byte>(s.Flux.Length * 3);
            List<double> time = new List<double>(s.Flux.Length * 3);
            ToCells(s, cellUs, cells, time);
            TrackAnalysis a = new TrackAnalysis();
            a.CellUs = cellUs;
            a.RevolutionMs = s.RevolutionMs;
            a.IndexTime = s.IndexTime;
            Sector last = null;
            ulong shift = 0;
            for (int i = 0; i < cells.Count; i++)
            {
                shift = shift << 1 | cells[i];
                if ((shift & SyncMask) != SyncPattern) continue;
                int p = i + 1;
                byte[] mark = Read(cells, p, 1);
                if (mark.Length == 0) break;
                if (mark[0] == 0xFE)
                {
                    byte[] d = Read(cells, p, 7);
                    if (d.Length < 7) break;
                    last = new Sector();
                    last.C = d[1]; last.H = d[2]; last.R = d[3]; last.N = d[4];
                    last.HeaderOk = CrcAfterSync(d) == 0;
                    foreach (double ix in s.IndexTime) if (ix <= time[i]) last.Revolution++;
                    last.Start = time[i]; last.End = time[Math.Min(p + 16 * 7, time.Count) - 1];
                    a.Sectors.Add(last);
                }
                else if (mark[0] >= 0xF8 && mark[0] <= 0xFB && last != null && last.Data == null)
                {
                    int size = 128 << (last.N & 7);
                    byte[] d = Read(cells, p, 3 + size);
                    if (d.Length < 3 + size) continue; // cut by the end of the capture: not a disk error, and a false size can hide other sectors
                    last.DataOk = CrcAfterSync(d) == 0;
                    last.End = time[p + 16 * (3 + size) - 1];
                    last.Deleted = d[0] == 0xF8;
                    last.Data = new byte[size];
                    Array.Copy(d, 1, last.Data, 0, size);
                }
            }
            if (a.Sectors.Count == 0) ReadAmiga(cells, time, s, a);
            else MarkHeaderOnly(a, cellUs * 16 * FluxStream.TicksPerUs);
            return a;
        }

        /// <summary>
        /// Some protections write headers one after the other, without data. They are not damage when the data would have no
        /// room before the next header. byteLength is in the units of Start; the sectors must be in the order of the track.
        /// </summary>
        public static void MarkHeaderOnly(TrackAnalysis a, double byteLength)
        {
            const int Around = 30; // bytes of header, marks and checksums
            HashSet<int> data = new HashSet<int>(), close = new HashSet<int>(), codes = new HashSet<int>();
            foreach (Sector s in a.Sectors) if (s.Data != null) data.Add(s.Key);
            for (int i = 0; i + 1 < a.Sectors.Count; i++)
            {
                Sector s = a.Sectors[i], next = a.Sectors[i + 1];
                if (!s.HeaderOk || !next.HeaderOk || data.Contains(s.Key)) continue;
                if ((next.Start - s.Start) / byteLength < (128 << (s.N & 7)) + Around) close.Add(s.Key);
            }
            if (close.Count < 2) return;
            foreach (Sector s in a.Sectors) if (close.Contains(s.Key)) codes.Add(s.N);
            // The last one of the row has room after it.
            foreach (Sector s in a.Sectors) s.HeaderOnly = s.HeaderOk && !data.Contains(s.Key) && codes.Contains(s.N);
        }

        /// <summary>The cells from p as a number, first cell in the highest bit.</summary>
        public static uint Bits(List<byte> cells, int p, int count)
        {
            uint v = 0;
            for (int i = 0; i < count; i++) v = v << 1 | cells[p + i];
            return v;
        }

        internal static uint AmigaLong(uint odd, uint even) { return (odd & 0x55555555) << 1 | even & 0x55555555; }

        /// <summary>
        /// AmigaDOS sectors: after the sync, info (1 long), label (4), header checksum (1), data checksum (1) and data
        /// (128), each block stored as its odd bits followed by its even bits.
        /// </summary>
        static void ReadAmiga(List<byte> cells, List<double> time, FluxStream s, TrackAnalysis a)
        {
            uint shift = 0;
            for (int i = 0; i < cells.Count; i++)
            {
                shift = shift << 1 | cells[i];
                if (shift != 0x44894489) continue;
                int p = i + 1;
                if (p + 14 * 32 > cells.Count) break;
                uint sum = 0;
                for (int k = 0; k < 10; k++) sum ^= Bits(cells, p + k * 32, 32) & 0x55555555;
                uint info = AmigaLong(Bits(cells, p, 32), Bits(cells, p + 32, 32));
                int track = (int)(info >> 16 & 0xFF), sector = (int)(info >> 8 & 0xFF);
                if (info >> 24 != 0xFF || track > 167 || sector > 21 || sum != AmigaLong(Bits(cells, p + 320, 32), Bits(cells, p + 352, 32))) continue;
                Sector x = new Sector();
                x.C = track / 2; x.H = track % 2; x.R = sector; x.N = 2; x.HeaderOk = true;
                foreach (double ix in s.IndexTime) if (ix <= time[i]) x.Revolution++;
                a.Amiga = true;
                x.Start = time[i]; x.End = time[p + 14 * 32 - 1];
                a.Sectors.Add(x);
                int d = p + 14 * 32;
                if (d + 256 * 32 > cells.Count) break; // cut by the end of the capture: not a disk error
                x.Data = new byte[512];
                x.End = time[d + 256 * 32 - 1];
                sum = 0;
                for (int k = 0; k < 128; k++)
                {
                    uint odd = Bits(cells, d + k * 32, 32), even = Bits(cells, d + (128 + k) * 32, 32), v = AmigaLong(odd, even);
                    sum ^= (odd ^ even) & 0x55555555;
                    for (int b = 0; b < 4; b++) x.Data[k * 4 + b] = (byte)(v >> 24 - 8 * b);
                }
                x.DataOk = sum == AmigaLong(Bits(cells, p + 384, 32), Bits(cells, p + 416, 32));
            }
        }

        /// <summary>Sectors with a valid checksum in one revolution.</summary>
        public static int GoodIn(TrackAnalysis a, int revolution)
        {
            HashSet<int> good = new HashSet<int>();
            foreach (Sector x in a.Sectors) if (x.Revolution == revolution && x.HeaderOk && x.DataOk) good.Add(x.Key);
            return good.Count;
        }

        /// <summary>
        /// Number of the revolution with the most good sectors, index to index, 0 when there is no complete one.
        /// fm adds the single density sectors by revolution, and can be null.
        /// </summary>
        public static int BestRevolution(FluxStream s, TrackAnalysis a, int[] fm)
        {
            int best = 0, bestGood = -1;
            for (int rev = 1; rev < s.IndexTime.Length; rev++)
            {
                int good = GoodIn(a, rev) + (fm == null ? 0 : fm[rev]);
                if (good > bestGood) { bestGood = good; best = rev; }
            }
            return best;
        }

        /// <summary>Cells of the best revolution, null when the capture has no complete one.</summary>
        public static byte[] BestRevolution(FluxStream s, TrackAnalysis a, out int goodSectors)
        {
            int best = BestRevolution(s, a, null);
            goodSectors = best == 0 ? 0 : GoodIn(a, best);
            return best == 0 ? null : Revolution(s, a.MfmCellUs, best, false);
        }

        /// <summary>Place of the first cell of a revolution, the first one being 1, in the times of ToCells.</summary>
        public static int FirstCell(FluxStream s, List<double> time, int revolution)
        {
            int p = time.BinarySearch(s.IndexTime[revolution - 1]);
            if (p < 0) p = ~p;
            while (p > 0 && p < time.Count && time[p - 1] == time[p]) p--;
            return p;
        }

        /// <summary>
        /// Cells of a revolution, cut to a multiple of 16. With exact the end is moved by a few cells to where the data
        /// of the beginning comes round again, so that a sector across the index stays whole.
        /// </summary>
        public static byte[] Revolution(FluxStream s, double cellUs, int revolution, bool exact)
        {
            List<byte> cells = new List<byte>(); List<double> time = new List<double>();
            ToCells(s, cellUs, cells, time);
            int from = FirstCell(s, time, revolution), to = FirstCell(s, time, revolution + 1);
            int n = to - from;
            if (exact)
            {
                int bestHits = 0, move = 0;
                for (int k = 0; k <= 32; k++)
                {
                    int m = k % 2 == 0 ? -k / 2 : (k + 1) / 2, hits = 0; // 0, 1, -1, 2, -2...
                    if (from + n + m < 0 || from + n + m + 512 > cells.Count) continue;
                    for (int i = 0; i < 512; i++) if (cells[from + i] == cells[from + n + m + i]) hits++;
                    if (hits > bestHits) { bestHits = hits; move = m; }
                }
                if (bestHits > 480) n += move;
            }
            else n = n / 16 * 16;
            return n <= 0 ? null : cells.GetRange(from, n).ToArray();
        }

        /// <summary>
        /// Single density (FM) sectors. The mark alone is too short, because it also appears by chance in other data: only
        /// headers with a valid checksum count, and the data must follow them at once.
        /// </summary>
        public static TrackAnalysis AnalyseFm(FluxStream s)
        {
            TrackAnalysis a = new TrackAnalysis();
            a.CellUs = 2 * DetectCell(s);
            a.RevolutionMs = s.RevolutionMs;
            a.IndexTime = s.IndexTime;
            List<byte> cells = new List<byte>(); List<double> time = new List<double>();
            ToCells(s, a.CellUs, cells, time);
            const int Reach = 60 * 16; // from the header to the data there are about 20 bytes
            int shift = 0, end = 0;
            Sector last = null;
            for (int i = 0; i < cells.Count; i++)
            {
                shift = (shift << 1 | cells[i]) & 0xFFFF;
                if (i < 15) continue;
                int p = i - 15;
                if (shift == 0xF57E)
                {
                    byte[] d = Read(cells, p, 7);
                    if (d.Length < 7 || Crc(d, 0, 7, 0xFFFF) != 0) continue;
                    last = new Sector();
                    last.C = d[1]; last.H = d[2]; last.R = d[3]; last.N = d[4]; last.HeaderOk = true;
                    foreach (double ix in s.IndexTime) if (ix <= time[i]) last.Revolution++;
                    end = p + 16 * 7;
                    last.Start = time[p]; last.End = time[end - 1];
                    a.Sectors.Add(last); a.Fm = true;
                }
                else if ((shift == 0xF56F || shift == 0xF56A) && last != null && last.Data == null && p >= end && p < end + Reach)
                {
                    int size = 128 << (last.N & 7);
                    byte[] d = Read(cells, p, 3 + size);
                    if (d.Length < 3 + size) break; // cut by the end of the capture: not a disk error
                    last.DataOk = Crc(d, 0, d.Length, 0xFFFF) == 0;
                    last.End = time[p + 16 * (3 + size) - 1];
                    last.Deleted = d[0] == 0xF8;
                    last.Data = new byte[size];
                    Array.Copy(d, 1, last.Data, 0, size);
                }
            }
            return a;
        }

        /// <summary>Single density headers and data blocks with a valid checksum, by revolution.</summary>
        public static int[] FmSectors(FluxStream s)
        {
            int[] count = new int[s.IndexTime.Length + 1];
            foreach (Sector x in AnalyseFm(s).Sectors) count[x.Revolution] += x.DataOk ? 2 : 1;
            count[0] = 0; // before the first index
            return count;
        }

        /// <summary>Encodes a single density (FM) track, with the sectors numbered from 0. The cells are twice as long as the MFM ones.</summary>
        public static byte[] EncodeFmTrack(int cyl, int head, int sectors, int size, byte[] image, int offset, int trackBytes)
        {
            // As in the MFM tracks, there is room at the end for a drive that runs slightly fast.
            const int Gap1 = 26, Gap2 = 11, Gap3 = 14, Sync = 6;
            List<byte> o = new List<byte>(trackBytes);
            List<int> marks = new List<int>();
            Fill(o, 0xFF, Gap1);
            for (int r = 0; r < sectors; r++)
            {
                Fill(o, 0, Sync);
                FmBlock(o, marks, new byte[] { 0xFE, (byte)cyl, (byte)head, (byte)r, (byte)(size == 256 ? 1 : size == 512 ? 2 : 0) });
                Fill(o, 0xFF, Gap2); Fill(o, 0, Sync);
                byte[] d = new byte[size + 1];
                d[0] = 0xFB;
                Array.Copy(image, offset + r * size, d, 1, size);
                FmBlock(o, marks, d);
                Fill(o, 0xFF, Gap3);
            }
            if (o.Count > trackBytes) throw new ArgumentException("Too many sectors for this density");
            Fill(o, 0xFF, trackBytes - o.Count);
            return FmCells(o, marks);
        }

        static byte[] FmCells(List<byte> o, List<int> marks)
        {
            byte[] cells = new byte[o.Count * 16];
            for (int i = 0; i < o.Count; i++)
                for (int b = 0; b < 8; b++) { cells[i * 16 + b * 2] = 1; cells[i * 16 + b * 2 + 1] = (byte)(o[i] >> (7 - b) & 1); }
            foreach (int p in marks) Mark(cells, p, o[p] == 0xFE ? 0xF57E : o[p] == 0xF8 ? 0xF56A : 0xF56F); // without some of the clock pulses
            return cells;
        }

        static void FmBlock(List<byte> o, List<int> marks, byte[] d, bool good = true)
        {
            marks.Add(o.Count);
            o.AddRange(d);
            ushort crc = (ushort)(Crc(d, 0, d.Length, 0xFFFF) ^ (good ? 0 : 0xFFFF));
            o.Add((byte)(crc >> 8)); o.Add((byte)crc);
        }

        /// <summary>Encodes a standard IBM MFM track of 256, 512 or 1024-byte sectors.</summary>
        public static byte[] EncodeTrack(int cyl, int head, int sectors, int size, byte[] image, int offset, int trackBytes, int first = 1)
        {
            // Dense tracks get short gaps, so that room is left at the end for a drive that runs slightly fast.
            int gap3 = Math.Min(size == 256 ? 54 : size == 1024 ? 116 : sectors == 21 ? 12 : sectors == 10 ? 30 : sectors > 9 ? 108 : 80, (trackBytes - 146 - sectors * (size + 62)) / sectors);
            // Eleven sectors leave room only for the shortest gaps, without the mark of the index.
            bool tight = size == 512 && sectors == 11;
            if (tight) gap3 = 4;
            else if (gap3 < 8) throw new ArgumentException("Too many sectors for this density");
            List<byte> o = new List<byte>(trackBytes);
            List<int> a1 = new List<int>(), c2 = new List<int>();
            if (tight) Fill(o, 0x4E, 40);
            else
            {
                Fill(o, 0x4E, 80); Fill(o, 0, 12);
                for (int k = 0; k < 3; k++) { c2.Add(o.Count); o.Add(0xC2); }
                o.Add(0xFC); Fill(o, 0x4E, 50);
            }
            for (int r = first; r < first + sectors; r++)
            {
                Fill(o, 0, tight ? 8 : 12);
                Block(o, a1, new byte[] { 0xFE, (byte)cyl, (byte)head, (byte)r, (byte)(size == 1024 ? 3 : size == 256 ? 1 : 2) });
                Fill(o, 0x4E, 22); Fill(o, 0, 12);
                byte[] d = new byte[size + 1];
                d[0] = 0xFB;
                Array.Copy(image, offset + (r - first) * size, d, 1, size);
                Block(o, a1, d);
                Fill(o, 0x4E, gap3);
            }
            Fill(o, 0x4E, trackBytes - o.Count);
            return MfmCells(o, a1, c2);
        }

        static byte[] MfmCells(List<byte> o, List<int> a1, List<int> c2)
        {
            byte[] cells = new byte[o.Count * 16];
            int last = 0;
            for (int i = 0; i < o.Count; i++)
                for (int b = 0; b < 8; b++)
                {
                    int bit = o[i] >> (7 - b) & 1;
                    cells[i * 16 + b * 2] = (byte)(last == 0 && bit == 0 ? 1 : 0);
                    cells[i * 16 + b * 2 + 1] = (byte)bit;
                    last = bit;
                }
            foreach (int p in a1) Mark(cells, p, 0x4489);
            foreach (int p in c2) Mark(cells, p, 0x5224);
            return cells;
        }

        const int Lead = 32, SmallestGap = 8;

        /// <summary>Bytes of a track with these sectors and the shortest gaps.</summary>
        public static int TrackBytes(IList<Sector> sectors, bool fm)
        {
            int n = Lead;
            foreach (Sector s in sectors) n += SectorBytes(s, fm) + SmallestGap;
            return n;
        }

        static int SectorBytes(Sector s, bool fm) { return (fm ? 24 : 44) + (s.Data == null ? 0 : (fm ? 9 : 18) + Written(s)); }

        static int Written(Sector s) { return s.OnTrack > 0 ? s.OnTrack : s.Data.Length; }

        /// <summary>
        /// Encodes any sectors in the given order, with their wrong checksums and missing data. lost counts the last ones,
        /// when they do not fit in the track.
        /// </summary>
        public static byte[] EncodeSectors(IList<Sector> all, bool fm, int trackBytes, out int lost)
        {
            List<Sector> l = new List<Sector>(all);
            lost = 0;
            while (l.Count > 0 && TrackBytes(l, fm) > trackBytes) { l.RemoveAt(l.Count - 1); lost++; }
            int data = 0, largest = 0;
            foreach (Sector s in l) { data += SectorBytes(s, fm); if (s.Data != null) largest = Math.Max(largest, s.Data.Length); }
            // The index mark needs 146 bytes. At the end 1% is left for a drive that runs slightly fast, when there is room.
            bool index = !fm && l.Count > 0 && data + 146 + l.Count * 20 < trackBytes * 0.99;
            int lead = index ? 146 : Lead, usual = fm ? 14 : largest <= 256 ? 54 : largest == 512 ? 80 : 116, gap3 = usual;
            if (l.Count > 0)
            {
                gap3 = (int)(trackBytes * 0.99 - lead - data) / l.Count;
                if (gap3 < SmallestGap) gap3 = (trackBytes - lead - data) / l.Count;
                gap3 = Math.Min(usual, gap3);
            }
            byte gap = (byte)(fm ? 0xFF : 0x4E);
            int sync = fm ? 6 : 12;
            List<byte> o = new List<byte>(trackBytes);
            List<int> marks = new List<int>(), c2 = new List<int>();
            if (index)
            {
                Fill(o, gap, 80); Fill(o, 0, 12);
                for (int k = 0; k < 3; k++) { c2.Add(o.Count); o.Add(0xC2); }
                o.Add(0xFC); Fill(o, gap, 50);
            }
            else Fill(o, gap, Lead);
            foreach (Sector s in l)
            {
                byte[] h = { 0xFE, (byte)s.C, (byte)s.H, (byte)s.R, (byte)s.N };
                Fill(o, 0, sync);
                if (fm) FmBlock(o, marks, h, s.HeaderOk); else Block(o, marks, h, s.HeaderOk);
                Fill(o, gap, fm ? 11 : 22);
                if (s.Data != null)
                {
                    byte[] d = new byte[Written(s) + 1];
                    d[0] = (byte)(s.Deleted ? 0xF8 : 0xFB);
                    Array.Copy(s.Data, 0, d, 1, d.Length - 1);
                    Fill(o, 0, sync);
                    if (fm) FmBlock(o, marks, d, s.DataOk || !s.HeaderOk); else Block(o, marks, d, s.DataOk || !s.HeaderOk);
                }
                Fill(o, gap, gap3);
            }
            Fill(o, gap, trackBytes - o.Count);
            return fm ? FmCells(o, marks) : MfmCells(o, marks, c2);
        }

        static void Fill(List<byte> o, byte v, int n) { for (int i = 0; i < n; i++) o.Add(v); }

        static void Block(List<byte> o, List<int> a1, byte[] d, bool good = true)
        {
            for (int k = 0; k < 3; k++) { a1.Add(o.Count); o.Add(0xA1); }
            o.AddRange(d);
            ushort crc = (ushort)(CrcAfterSync(d) ^ (good ? 0 : 0xFFFF));
            o.Add((byte)(crc >> 8)); o.Add((byte)crc);
        }

        static void Mark(byte[] cells, int bytePos, int word)
        {
            for (int b = 0; b < 16; b++) cells[bytePos * 16 + b] = (byte)(word >> (15 - b) & 1);
        }
    }
}
