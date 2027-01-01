// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;

namespace KryoFluxGui
{
    /// <summary>
    /// Macintosh 400K and 800K disks: GCR, with 12 sectors on the outer tracks down to 8 on the inner ones. The drive of
    /// the Mac changes its speed to keep the same data rate; a PC drive turns at a fixed speed, so here it is the length
    /// of the cells that changes, and the data takes the same place on the disk.
    /// </summary>
    public static class Mac
    {
        const int Cylinders = 80, TagBytes = 12, SectorBytes = 512;
        // Cells of one revolution in each group of 16 cylinders.
        static readonly int[] TrackCells = { 74640, 68240, 62200, 55980, 49760 };

        static readonly byte[] Nibbles = {
            0x96, 0x97, 0x9A, 0x9B, 0x9D, 0x9E, 0x9F, 0xA6, 0xA7, 0xAB, 0xAC, 0xAD, 0xAE, 0xAF, 0xB2, 0xB3,
            0xB4, 0xB5, 0xB6, 0xB7, 0xB9, 0xBA, 0xBB, 0xBC, 0xBD, 0xBE, 0xBF, 0xCB, 0xCD, 0xCE, 0xCF, 0xD3,
            0xD6, 0xD7, 0xD9, 0xDA, 0xDB, 0xDC, 0xDD, 0xDE, 0xDF, 0xE5, 0xE6, 0xE7, 0xE9, 0xEA, 0xEB, 0xEC,
            0xED, 0xEE, 0xEF, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF9, 0xFA, 0xFB, 0xFC, 0xFD, 0xFE, 0xFF };
        static readonly int[] Values = MakeValues();

        static int[] MakeValues()
        {
            int[] v = new int[256];
            for (int i = 0; i < 256; i++) v[i] = -1;
            for (int i = 0; i < 64; i++) v[Nibbles[i]] = i;
            return v;
        }

        public static int SectorsOf(int cylinder) { return 12 - Math.Min(cylinder, Cylinders - 1) / 16; }

        /// <summary>First sector of a track in an image: the two sides of a cylinder follow each other.</summary>
        static int FirstSector(int cylinder, int head, int heads)
        {
            int n = 0;
            for (int c = 0; c < cylinder; c++) n += SectorsOf(c);
            return n * heads + head * SectorsOf(cylinder);
        }

        // ---------------------------------------------------------------- images

        static int Long(byte[] b, int at) { return b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]; }

        /// <summary>DiskCopy 4.2 file: a header of 84 bytes, the sectors, then 12 more bytes (tags) for each sector.</summary>
        public static bool IsDiskCopy(byte[] b)
        {
            if (b.Length < 84 + 409600 || b[0] > 63 || b[82] != 1 || b[83] != 0) return false;
            int data = Long(b, 64), tags = Long(b, 68);
            return data >= 409600 && data % 512 == 0 && tags >= 0 && (long)84 + data + tags <= b.Length;
        }

        /// <summary>The sectors of a DiskCopy file.</summary>
        public static byte[] ReadDiskCopy(byte[] b, out string note)
        {
            byte[] d = new byte[Long(b, 64)];
            Array.Copy(b, 84, d, 0, d.Length);
            uint sum = 0;
            for (int i = 0; i < d.Length; i += 2)
            {
                sum += (uint)(d[i] << 8 | d[i + 1]);
                sum = sum >> 1 | sum << 31;
            }
            note = sum == (uint)Long(b, 72) ? "" : " Warning: the checksum of this DiskCopy file is wrong, its data may be damaged.";
            return d;
        }

        /// <summary>
        /// Tells whether an image is for a 400K or 800K Mac disk. Other computers have 800K disks too: a plain image of
        /// that size must have a Mac file system or boot sector.
        /// </summary>
        public static bool IsImage(byte[] b)
        {
            if (IsDiskCopy(b)) return Long(b, 64) == 409600 || Long(b, 64) == 819200;
            if (b.Length == 409600) return true;
            if (b.Length != 819200) return false;
            int volume = b[1024] << 8 | b[1025];
            return volume == 0x4244 || volume == 0xD2D7 || b[0] == 'L' && b[1] == 'K';
        }

        /// <summary>The tracks of a 400K or 800K image, for a drive that turns at 300 rpm.</summary>
        public static CellDisk Load(byte[] b, int order = 0)
        {
            string note;
            bool copy = IsDiskCopy(b);
            byte[] data = copy ? ReadDiskCopy(b, out note) : b;
            if (data.Length != 409600 && data.Length != 819200) throw new InvalidDataException(string.Format("Not a 400K or 800K Mac image: {0} bytes", data.Length));
            int heads = data.Length / 409600, count = data.Length / SectorBytes, tags = copy && Long(b, 68) == count * TagBytes ? 84 + data.Length : -1;
            int format = heads == 2 ? 0x22 : 0x02;
            // Apple II disks have the sectors in another order.
            if (copy && b[81] == AppleII.Order) format = AppleII.Order;
            if (order != 0) format = order;
            CellDisk d = new CellDisk(Cylinders, heads);
            for (int c = 0; c < Cylinders; c++)
                for (int h = 0; h < heads; h++)
                {
                    int n = SectorsOf(c), first = FirstSector(c, h, heads);
                    byte[][] sectors = new byte[n][];
                    for (int r = 0; r < n; r++)
                    {
                        sectors[r] = new byte[TagBytes + SectorBytes];
                        if (tags >= 0) Array.Copy(b, tags + (first + r) * TagBytes, sectors[r], 0, TagBytes);
                        Array.Copy(data, (first + r) * SectorBytes, sectors[r], TagBytes, SectorBytes);
                    }
                    CellTrack t = new CellTrack();
                    t.Cells = EncodeTrack(c, h, format, sectors);
                    t.CellUs = 200000.0 / t.Cells.Length;
                    d.Tracks[c, h] = t;
                }
            return d;
        }

        /// <summary>Joins every reading of a disk into an image, using any good copy of each sector.</summary>
        public static byte[] BuildImage(IEnumerable<Dictionary<int, TrackAnalysis>> readings, int heads, out string msg, out int missing)
        {
            Dictionary<int, Sector> all = new Dictionary<int, Sector>();
            // A disk of 400K can be on side 1, when only that side was read.
            bool other = heads == 1;
            foreach (Dictionary<int, TrackAnalysis> an in readings) foreach (int key in an.Keys) if (key % 2 == 0) other = false;
            foreach (Dictionary<int, TrackAnalysis> an in readings)
                foreach (KeyValuePair<int, TrackAnalysis> t in an)
                {
                    if (!t.Value.Mac) continue;
                    foreach (Sector s in t.Value.Best().Values)
                    {
                        Sector old;
                        if (s.C != t.Key / 2 || (other ? s.H != 0 : s.H != t.Key % 2) || s.C >= Cylinders || s.R >= SectorsOf(s.C)) continue;
                        if (!all.TryGetValue(s.Key, out old) || !old.DataOk && (s.DataOk || old.Data == null)) all[s.Key] = s;
                    }
                }
            if (all.Count == 0) throw new InvalidDataException("No Macintosh sectors found.");
            byte[] image = new byte[409600 * heads];
            missing = 0;
            List<string> bad = new List<string>();
            for (int c = 0; c < Cylinders; c++)
                for (int h = 0; h < heads; h++)
                    for (int r = 0; r < SectorsOf(c); r++)
                    {
                        Sector s;
                        all.TryGetValue(c << 24 | h << 16 | r << 8 | 2, out s);
                        if (s != null && s.Data != null) Array.Copy(s.Data, 0, image, (FirstSector(c, h, heads) + r) * SectorBytes, SectorBytes);
                        if (s == null || !s.DataOk) { missing++; if (bad.Count < 40) bad.Add(string.Format("{0}.{1}/{2}", c, h, r)); }
                    }
            msg = string.Format("Image created: Macintosh {0}K.", 400 * heads);
            if (missing > 0) msg += Environment.NewLine + string.Format("Damaged or missing sectors: {0} ({1})", missing, string.Join(", ", bad.ToArray()));
            return image;
        }

        // ---------------------------------------------------------------- copying a dump

        /// <summary>
        /// A Mac ignores the index, so a sector can be across it, and DTC would break it there: it writes one revolution from
        /// index to index. The same pulses are saved with the index moved to the middle of the widest gap between two
        /// sectors. False when the dump has no Mac tracks: nothing is written then.
        /// </summary>
        public static bool MoveIndexes(string folder, string output)
        {
            SortedDictionary<int, string> files = DiskConvert.FindTracks(folder);
            Dictionary<int, byte[]> moved = new Dictionary<int, byte[]>();
            int seen = 0; bool mac = false;
            foreach (KeyValuePair<int, string> f in files)
            {
                if (!mac && ++seen > 8) return false;
                FluxStream s = FluxStream.Load(f.Value);
                TrackAnalysis a = Analyse(s);
                mac |= a.Mac;
                double[] index = a.Mac ? MovedIndex(s, a) : null;
                if (index != null) moved[f.Key] = FluxStream.Build(s.Flux, index);
            }
            if (moved.Count == 0) return false;
            Directory.CreateDirectory(output);
            foreach (KeyValuePair<int, string> f in files)
            {
                string to = Path.Combine(output, string.Format("track{0:00}.{1}.raw", f.Key / 2, f.Key % 2));
                if (moved.ContainsKey(f.Key)) File.WriteAllBytes(to, moved[f.Key]); else File.Copy(f.Value, to);
            }
            return true;
        }

        /// <summary>The new index positions, null when no sector is across the old ones or there is no gap to use.</summary>
        static double[] MovedIndex(FluxStream s, TrackAnalysis a)
        {
            if (s.IndexTime.Length < 2) return null;
            double mark = 24 * a.CellUs * FluxStream.TicksPerUs, turn = (s.IndexTime[s.IndexTime.Length - 1] - s.IndexTime[0]) / (s.IndexTime.Length - 1), widest = 0, shift = 0;
            bool across = false;
            List<double> gaps = new List<double>();
            for (int i = 0; i < a.Sectors.Count; i++)
            {
                Sector q = a.Sectors[i];
                foreach (double x in s.IndexTime) across |= x > q.Start - 2 * mark && x < q.End + mark;
                if (i + 1 == a.Sectors.Count || q.Data == null) continue;
                double from = q.End + mark, to = a.Sectors[i + 1].Start - 2 * mark, middle = (from + to) / 2;
                if (to <= from) continue;
                gaps.Add(middle);
                if (to - from > widest && middle >= s.IndexTime[0] && middle < s.IndexTime[0] + turn) { widest = to - from; shift = middle - s.IndexTime[0]; }
            }
            if (!across || widest == 0) return null;
            double total = 0;
            foreach (int f in s.Flux) total += f;
            List<double> l = new List<double>();
            foreach (double x in s.IndexTime)
            {
                double at = x + shift, best = at;
                foreach (double g in gaps) if (Math.Abs(g - at) < turn / 100 && (best == at || Math.Abs(g - at) < Math.Abs(best - at))) best = g;
                if (best < total) l.Add(best);
            }
            return l.Count < 2 ? null : l.ToArray();
        }

        // ---------------------------------------------------------------- encoding

        static void Byte(List<byte> cells, int v) { for (int b = 7; b >= 0; b--) cells.Add((byte)(v >> b & 1)); }

        /// <summary>Self-synchronising bytes: FF after two empty cells.</summary>
        static void Sync(List<byte> cells, int count)
        {
            for (int i = 0; i < count; i++) { cells.Add(0); cells.Add(0); Byte(cells, 0xFF); }
        }

        static byte[] EncodeTrack(int cylinder, int head, int format, byte[][] sectors)
        {
            int n = sectors.Length, total = TrackCells[cylinder / 16], interleave = format & 0x0F;
            int[] order = new int[n];
            for (int i = 0; i < n; i++) order[i] = -1;
            for (int r = 0, at = 0; r < n; r++, at = (at + interleave) % n)
            {
                while (order[at] >= 0) at = (at + 1) % n;
                order[at] = r;
            }
            List<byte> cells = new List<byte>(total);
            int gap = (total / n - 5816) / 10; // the same before every sector, which takes 5816 cells
            foreach (int r in order)
            {
                Sync(cells, gap);
                int side = head << 5 | cylinder >> 6;
                foreach (int v in new int[] { 0xD5, 0xAA, 0x96, Nibbles[cylinder & 0x3F], Nibbles[r], Nibbles[side], Nibbles[format],
                    Nibbles[(cylinder & 0x3F) ^ r ^ side ^ format], 0xDE, 0xAA, 0xFF, 0xFF }) Byte(cells, v);
                Sync(cells, 4);
                foreach (int v in new int[] { 0xD5, 0xAA, 0xAD, Nibbles[r] }) Byte(cells, v);
                foreach (byte v in EncodeData(sectors[r])) Byte(cells, v);
                foreach (int v in new int[] { 0xDE, 0xAA, 0xFF }) Byte(cells, v);
            }
            while ((total - cells.Count) % 10 != 0) cells.Add(1);
            Sync(cells, (total - cells.Count) / 10);
            return cells.ToArray();
        }

        /// <summary>
        /// 524 bytes as 703 nibbles. Three running sums scramble the data and end up as its checksum; every three bytes
        /// become four values of 6 bits, the first of which holds the high bits of the other three.
        /// </summary>
        static byte[] EncodeData(byte[] d)
        {
            List<byte> o = new List<byte>(703);
            int a = 0, b = 0, c = 0;
            for (int i = 0; i < d.Length; i += 3)
            {
                int carry = c >> 7;
                c = c << 1 & 0xFF | carry;
                a += d[i] + carry; carry = a >> 8; a &= 0xFF;
                int x = d[i] ^ c;
                b += d[i + 1] + carry; carry = b >> 8; b &= 0xFF;
                int y = d[i + 1] ^ a, z = 0;
                bool last = i + 2 >= d.Length;
                if (!last) { c = c + d[i + 2] + carry & 0xFF; z = d[i + 2] ^ b; }
                o.Add(Nibbles[x >> 2 & 0x30 | y >> 4 & 0x0C | z >> 6]);
                o.Add(Nibbles[x & 0x3F]); o.Add(Nibbles[y & 0x3F]);
                if (!last) o.Add(Nibbles[z & 0x3F]);
            }
            o.Add(Nibbles[a >> 2 & 0x30 | b >> 4 & 0x0C | c >> 6]);
            o.Add(Nibbles[a & 0x3F]); o.Add(Nibbles[b & 0x3F]); o.Add(Nibbles[c & 0x3F]);
            return o.ToArray();
        }

        // ---------------------------------------------------------------- decoding

        /// <summary>Cells of a disk written at the speeds of the Mac, in parts of a revolution, for every group of 16 tracks.</summary>
        static readonly double[] Zones = { 1 / 75500.0, 1 / 68800.0, 1 / 62100.0, 1 / 55900.0, 1 / 49500.0 };

        /// <summary>Decodes a track, empty when it has no Mac sectors.</summary>
        public static TrackAnalysis Analyse(FluxStream s)
        {
            double guess = FindCell(s);
            TrackAnalysis best = Analyse(s, guess);
            if (best.GoodCount > 0 && best.BadCount == 0 && best.UnstableCount == 0) return best;
            // On an empty disk the same few bytes fill the track, and their shortest interval is longer than a cell.
            FluxStream part = new FluxStream(); // a header in the first third is enough to go on: most tracks are not of a Mac
            part.IndexTime = s.IndexTime; part.Flux = new int[s.Flux.Length / 3];
            Array.Copy(s.Flux, part.Flux, part.Flux.Length);
            foreach (double z in Zones)
            {
                double cell = z * s.RevolutionMs * 1000;
                if (cell == 0 || Math.Abs(cell - guess) < cell * 0.01) continue;
                if (!best.Mac && !Analyse(part, cell).Mac) continue;
                TrackAnalysis a = Analyse(s, cell);
                if (GoodReadings(a) > GoodReadings(best) || a.Mac && !best.Mac) best = a;
            }
            if (best.Mac) Restore(s, best);
            return best;
        }

        /// <summary>
        /// On the outer tracks a PC drive can lose the two pulses between three short intervals, which become one a little longer than
        /// three cells. Divides those again, and keeps the sectors whose checksum is then right.
        /// </summary>
        static void Restore(FluxStream s, TrackAnalysis a)
        {
            double cell = a.CellUs * FluxStream.TicksPerUs;
            for (int k = 0; k < 5; k++)
            {
                double sum = 0, count = 0;
                foreach (int f in s.Flux)
                {
                    double n = Math.Round(f / cell);
                    if (n >= 1 && n <= 3 && Math.Abs(f / cell - n) < 0.35) { sum += f; count += n; }
                }
                if (count > 0) cell = sum / count;
            }
            foreach (double limit in new double[] { 3.1, 3.05, 3.0, 3.15 })
            {
                if (a.BadCount == 0 && a.MissingCount == 0 && a.UnstableCount == 0) return;
                List<int> flux = new List<int>(s.Flux.Length + 64);
                foreach (int f in s.Flux)
                    if (f > limit * cell && f < 3.4 * cell) { flux.Add(f / 3); flux.Add(f / 3); flux.Add(f - f / 3 * 2); }
                    else flux.Add(f);
                if (flux.Count == s.Flux.Length) continue;
                FluxStream r = new FluxStream();
                r.Flux = flux.ToArray(); r.IndexTime = s.IndexTime;
                foreach (Sector x in Analyse(r, cell / FluxStream.TicksPerUs).Sectors)
                {
                    if (!x.DataOk) continue;
                    x.Restored = true;
                    int at = a.Sectors.FindIndex(delegate(Sector o) { return Math.Abs(o.Start - x.Start) < 100 * cell; });
                    if (at < 0) a.Sectors.Add(x);
                    else if (!a.Sectors[at].DataOk) a.Sectors[at] = x;
                }
            }
        }

        static int GoodReadings(TrackAnalysis a) { int n = 0; foreach (Sector x in a.Sectors) if (x.DataOk) n++; return n; }

        static TrackAnalysis Analyse(FluxStream s, double cellUs)
        {
            TrackAnalysis a = new TrackAnalysis();
            a.RevolutionMs = s.RevolutionMs;
            a.IndexTime = s.IndexTime;
            a.CellUs = cellUs;
            if (a.CellUs == 0) return a;
            List<byte> cells = new List<byte>(s.Flux.Length * 3);
            List<double> time = new List<double>(s.Flux.Length * 3);
            Mfm.ToCells(s, a.CellUs, cells, time);
            Sector last = null;
            uint shift = 0;
            for (int i = 0; i < cells.Count; i++)
            {
                shift = (shift << 1 | cells[i]) & 0xFFFFFF;
                int p = i + 1;
                if (shift == 0xD5AA96)
                {
                    last = null;
                    int[] h = Read(cells, ref p, 5);
                    if (h == null || (h[0] ^ h[1] ^ h[2] ^ h[3]) != h[4] || h[1] > 11) continue;
                    last = new Sector();
                    last.C = h[0] | (h[2] & 1) << 6; last.H = h[2] >> 5; last.R = h[1]; last.N = 2; last.HeaderOk = true;
                    foreach (double ix in s.IndexTime) if (ix <= time[i]) last.Revolution++;
                    last.Start = time[i]; last.End = time[p - 1];
                    a.Mac = true;
                    a.Sectors.Add(last);
                }
                else if (shift == 0xD5AAAD && last != null && last.Data == null)
                {
                    if (p + 704 * 8 > cells.Count) break; // cut by the end of the capture: not a disk error
                    last.End = time[p + 704 * 8 - 1];
                    int[] v = Read(cells, ref p, 704);
                    last.Data = new byte[SectorBytes]; last.Tag = new byte[TagBytes];
                    if (v == null) { last.Undecoded = true; continue; } // a value that does not exist: the sector is damaged
                    last.DataOk = v[0] == last.R && DecodeData(v, last);
                }
            }
            return a;
        }

        /// <summary>
        /// The cell length from the shortest frequent interval, 0 when it cannot be a Mac track. At 300 rpm the cells go
        /// from 2.7 to 4 us, at 360 rpm from 2.2.
        /// </summary>
        static double FindCell(FluxStream s)
        {
            int[] h = new int[60];
            int total = 0;
            foreach (int f in s.Flux)
            {
                int b = (int)(f / FluxStream.TicksPerUs * 10);
                if (b < 60) { h[b]++; total++; }
            }
            for (int b = 0; b < 55 && total > 0; b++)
            {
                if (h[b] + h[b + 1] + h[b + 2] < total / 5) continue;
                double sum = 0; int n = 0;
                for (int k = b; k <= b + 4; k++) { sum += h[k] * (k + 0.5) / 10; n += h[k]; }
                double cell = sum / n;
                return cell > 2.0 && cell < 4.6 ? cell : 0;
            }
            return 0;
        }

        /// <summary>The next values of 6 bits, null when one of the bytes is not valid.</summary>
        static int[] Read(List<byte> cells, ref int p, int count)
        {
            if (p + count * 8 > cells.Count) return null;
            int[] r = new int[count];
            for (int i = 0; i < count; i++, p += 8)
            {
                r[i] = Values[Mfm.Bits(cells, p, 8)];
                if (r[i] < 0) return null;
            }
            return r;
        }

        static bool DecodeData(int[] v, Sector s)
        {
            byte[] d = new byte[TagBytes + SectorBytes];
            int a = 0, b = 0, c = 0, p = 1;
            for (int i = 0; i < d.Length; i += 3)
            {
                bool last = i + 2 >= d.Length;
                int high = v[p++], x = v[p++] | high << 2 & 0xC0, y = v[p++] | high << 4 & 0xC0, z = last ? 0 : v[p++] | high << 6 & 0xC0;
                int carry = c >> 7;
                c = c << 1 & 0xFF | carry;
                d[i] = (byte)(x ^ c);
                a += d[i] + carry; carry = a >> 8; a &= 0xFF;
                d[i + 1] = (byte)(y ^ a);
                b += d[i + 1] + carry; carry = b >> 8; b &= 0xFF;
                if (last) break;
                d[i + 2] = (byte)(z ^ b);
                c = c + d[i + 2] + carry & 0xFF;
            }
            Array.Copy(d, 0, s.Tag, 0, TagBytes);
            Array.Copy(d, TagBytes, s.Data, 0, SectorBytes);
            int top = v[p++];
            return (v[p++] | top << 2 & 0xC0) == a && (v[p++] | top << 4 & 0xC0) == b && (v[p] | top << 6 & 0xC0) == c;
        }
    }
}
