// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// Creates STX images from the dump of an Atari ST disk: what the controller of the computer would find in a revolution,
    /// with the bits that change from one revolution to the next marked as weak.
    /// </summary>
    public static class StxWriter
    {
        const int Weak = 0x80, NoData = 0x10, BadCrc = 0x08, Deleted = 0x20, Uneven = 0x01; // state of a sector
        const int Turn = 50000;                 // units of 4 us in a revolution
        const double TurnUs = 200000;
        const int MarkReach = 50 * 16;          // the controller looks for the data mark this far after the header
        const int SamePlace = 100;              // units between two readings of the same header
        const double SpeedChange = 0.025;       // smallest change inside a sector that is not the motor

        /// <summary>A header found in one revolution, and the data after it.</summary>
        sealed class Seen
        {
            public byte[] Header;               // C, H, R, N and checksum
            public bool HeaderOk, DataOk, Deleted, Cut;
            public int Revolution, DataCell;
            public double Position, TimeUs;     // in units from the index, and time of the data for a turn of 200 ms
            public byte[] Data, Mask;
            public double[] Blocks;             // us of every 16 bytes

            public bool Same(Seen o)
            {
                for (int i = 0; i < 6; i++) if (Header[i] != o.Header[i]) return false;
                return Away(o) <= SamePlace;
            }

            public double Away(Seen o) { double d = Math.Abs(Position - o.Position); return Math.Min(d, Turn - d); }
        }

        /// <summary>One capture of a track.</summary>
        sealed class Capture
        {
            public readonly List<byte> Cells = new List<byte>();
            public readonly List<double> Time = new List<double>(); // end of every cell
            public readonly List<Seen> Found = new List<Seen>();
            public readonly FluxStream Stream;
            public int Best;

            public Capture(FluxStream s, double cellUs)
            {
                Stream = s;
                Mfm.ToCells(s, cellUs, Cells, Time);
                // ToCells gives the cells without a pulse the time of the next pulse.
                double before = 0;
                for (int i = 0; i < Time.Count; )
                {
                    int end = i;
                    while (Cells[end] == 0 && end + 1 < Time.Count) end++;
                    double t = Time[end], one = (t - before) / (end - i + 1);
                    for (int k = i; k <= end; k++) Time[k] = before + one * (k - i + 1);
                    before = t; i = end + 1;
                }
                Scan();
                int most = -1;
                for (int r = 1; r < s.IndexTime.Length; r++)
                {
                    int points = 0;
                    foreach (Seen x in Found) if (x.Revolution == r) points += (x.HeaderOk ? 1 : 0) + (x.DataOk ? 2 : 0) - (x.Cut ? 2 : 0);
                    if (points > most) { most = points; Best = r; }
                }
            }

            public int Good { get { int n = 0; foreach (Seen x in Found) if (x.Revolution == Best && x.DataOk) n++; return n; } }

            double TurnTicks(int r) { r = Math.Max(1, Math.Min(r, Stream.IndexTime.Length - 1)); return Stream.IndexTime[r] - Stream.IndexTime[r - 1]; }

            byte[] Read(int p, int count)
            {
                if (p + count * 16 > Cells.Count) return null;
                byte[] d = new byte[count];
                for (int i = 0; i < count * 8; i++) d[i / 8] = (byte)(d[i / 8] << 1 | Cells[p + i * 2 + 1]);
                return d;
            }

            void Scan()
            {
                ulong shift = 0;
                Seen last = null; int headerEnd = 0;
                for (int i = 0; i < Cells.Count; i++)
                {
                    shift = shift << 1 | Cells[i];
                    if ((shift & 0xFFFFFFFFFFFFUL) != 0x448944894489UL) continue;
                    int p = i + 1;
                    byte[] mark = Read(p, 1);
                    if (mark == null) break;
                    if (mark[0] == 0xFE)
                    {
                        byte[] h = Read(p, 7);
                        if (h == null) break;
                        last = new Seen();
                        last.Header = new byte[6];
                        Array.Copy(h, 1, last.Header, 0, 6);
                        last.HeaderOk = Mfm.CrcAfterSync(h) == 0;
                        headerEnd = p + 7 * 16;
                        double t = Time[headerEnd - 1];
                        foreach (double x in Stream.IndexTime) if (x <= t) last.Revolution++;
                        if (last.Revolution > 0) last.Position = (t - Stream.IndexTime[last.Revolution - 1]) / TurnTicks(last.Revolution) * Turn;
                        last.Cut = headerEnd + MarkReach > Cells.Count;
                        Found.Add(last);
                    }
                    else if (mark[0] >= 0xF8 && mark[0] <= 0xFB && last != null && last.Data == null && last.HeaderOk && p <= headerEnd + MarkReach)
                    {
                        int size = 128 << (last.Header[3] & 3);
                        byte[] d = Read(p, size + 3);
                        last.Cut = d == null;
                        if (d == null) continue;
                        last.DataOk = Mfm.CrcAfterSync(d) == 0;
                        last.Deleted = mark[0] <= 0xF9;
                        last.Data = new byte[size];
                        Array.Copy(d, 1, last.Data, 0, size);
                        last.DataCell = p + 16;
                        double us = TurnUs / TurnTicks(last.Revolution);
                        last.Blocks = new double[size / 16];
                        for (int k = 0; k < last.Blocks.Length; k++)
                            last.Blocks[k] = (Time[last.DataCell + (k + 1) * 256 - 1] - Time[last.DataCell + k * 256 - 1]) * us;
                        last.TimeUs = (Time[last.DataCell + size * 16 - 1] - Time[last.DataCell - 1]) * us;
                    }
                }
            }

            /// <summary>The sectors of the best revolution, with those that only the others show and the weak bits.</summary>
            public List<Seen> Sectors()
            {
                List<Seen> l = new List<Seen>();
                foreach (Seen x in Found) if (x.Revolution == Best && x.HeaderOk) l.Add(x);
                int complete = Stream.IndexTime.Length - 1;
                foreach (Seen x in Found)
                {
                    if (x.Revolution < 1 || x.Revolution > complete) continue;
                    bool known = false; int times = 0;
                    foreach (Seen o in l) known |= x.Same(o) || !x.HeaderOk && x.Away(o) <= SamePlace;
                    if (known) continue;
                    foreach (Seen o in Found) if (o.Revolution >= 1 && o.Revolution <= complete && o.Same(x)) times++;
                    // A damaged header that always reads the same was made so. Otherwise the controller finds nothing there.
                    if (x.HeaderOk || times > 1 && times >= complete - 1) l.Add(x);
                }
                for (int i = 0; i < l.Count; i++)
                {
                    Seen s = l[i];
                    if (s.DataOk || !s.HeaderOk) continue;
                    List<Seen> copies = new List<Seen>();
                    foreach (Seen o in Found) if (o != s && o.HeaderOk && o.Data != null && o.Same(s)) copies.Add(o);
                    Seen better = copies.Find(delegate(Seen o) { return o.DataOk; });
                    if (better == null && s.Data == null && copies.Count > 0) better = copies[0];
                    if (better != null) { double at = s.Position; l[i] = s = better; s.Position = at; copies.Remove(s); }
                    if (s.DataOk || s.Data == null) continue;
                    bool[] changes = new bool[s.Data.Length * 8];
                    foreach (Seen o in copies) HfeV3.Compare(Cells, s.DataCell, o.DataCell, changes);
                    for (int b = 0; b < changes.Length; b++)
                    {
                        if (!changes[b]) continue;
                        if (s.Mask == null) { s.Mask = new byte[s.Data.Length]; for (int k = 0; k < s.Mask.Length; k++) s.Mask[k] = 0xFF; }
                        s.Mask[b / 8] &= (byte)~(0x80 >> b % 8);
                    }
                }
                l.Sort(delegate(Seen a, Seen b) { return a.Position.CompareTo(b.Position); });
                return l;
            }

            /// <summary>The bytes that the controller reads from one index to the next: it starts again at every sync mark.</summary>
            public byte[] Image()
            {
                if (Best == 0) return new byte[0];
                int from = Mfm.FirstCell(Stream, Time, Best), to = Mfm.FirstCell(Stream, Time, Best + 1), shift = 0, count = 0;
                List<byte> d = new List<byte>();
                // It comes to the index already in step with the last mark.
                for (int i = Math.Max(0, from - 20000); i < to; i++)
                {
                    shift = (shift << 1 | Cells[i]) & 0xFFFF; count++;
                    bool sync = shift == 0x4489 && count != 16;
                    if (i < from) { if (sync || count == 16) count = 0; continue; }
                    if (sync ? count < 8 : count < 16) { if (sync) count = 0; continue; }
                    int v = 0;
                    for (int k = 14; k >= 0; k -= 2) v = v << 1 | shift >> k & 1;
                    d.Add((byte)v); count = 0;
                }
                return d.ToArray();
            }
        }

        /// <summary>
        /// One or more dumps of the same disk, the first being the main one. The report tells what was not good on the disk.
        /// </summary>
        public static string FromStreams(IList<string> folders, string output)
        {
            SortedDictionary<int, List<string>> files = new SortedDictionary<int, List<string>>();
            foreach (string folder in folders)
                foreach (KeyValuePair<int, string> f in DiskConvert.FindTracks(folder))
                {
                    if (!files.ContainsKey(f.Key)) files[f.Key] = new List<string>();
                    files[f.Key].Add(f.Value);
                }
            if (files.Count == 0) throw new InvalidDataException("No stream files in " + folders[0]);

            SortedDictionary<int, byte[]> records = new SortedDictionary<int, byte[]>();
            Dictionary<int, TrackAnalysis> analyses = new Dictionary<int, TrackAnalysis>();
            int last = -1, heads = 1, sectors = 0, weak = 0, bad = 0, none = 0;
            SortedDictionary<int, int[]> counts = new SortedDictionary<int, int[]>();
            foreach (KeyValuePair<int, List<string>> f in files)
            {
                List<Capture> captures = new List<Capture>();
                foreach (string file in f.Value)
                {
                    FluxStream s = FluxStream.Load(file);
                    TrackAnalysis a = Mfm.Analyse(s);
                    if (a.Amiga || a.Mac || a.Fm && a.GoodCount > 0) throw new InvalidDataException("STX images are only for Atari ST disks.");
                    if (a.GoodCount > 0 && a.CellUs < 1.33) throw new InvalidDataException("STX images cannot hold high density disks.");
                    if (!analyses.ContainsKey(f.Key) || a.GoodCount > analyses[f.Key].GoodCount) analyses[f.Key] = a;
                    // A revolution from index to index is needed.
                    if (s.IndexTime.Length >= 2) captures.Add(new Capture(s, a.GoodCount > 0 ? a.CellUs : s.RevolutionMs > 0 && s.RevolutionMs < 180 ? 5.0 / 3 : 2));
                }
                if (captures.Count == 0) continue;
                Capture best = captures[0];
                foreach (Capture c in captures) if (c.Good > best.Good) best = c;
                List<Seen> l = best.Sectors();
                // A sector that only another dump has good.
                for (int i = 0; i < l.Count; i++)
                    foreach (Capture c in captures)
                    {
                        if (c == best || l[i].DataOk) continue;
                        Seen good = c.Found.Find(delegate(Seen o) { return o.DataOk && o.Same(l[i]); });
                        if (good != null) { good.Position = l[i].Position; l[i] = good; }
                    }
                byte[] image = best.Image();
                int[] n = new int[4];
                foreach (Seen s in l) { n[0]++; if (s.Data == null) n[3]++; else if (s.Mask != null) n[1]++; else if (!s.DataOk) n[2]++; }
                counts[f.Key] = n;
                records[f.Key] = Record(l, image);
                if (l.Count > 0 || Stx.Marks(image).Count > 0) { last = Math.Max(last, f.Key / 2); if (f.Key % 2 == 1) heads = 2; }
            }
            if (last < 0) throw new InvalidDataException("There is nothing to put in an STX image: no track has sectors, or a whole revolution.");

            int step = DiskConvert.DetectStep(analyses), cylinders = last / step + 1;
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("RSY\0"));
            w.Write((short)3); w.Write((short)1); w.Write((short)0);
            w.Write((byte)(cylinders * heads)); w.Write((byte)2); w.Write(0);
            for (int c = 0; c < cylinders; c++)
                for (int h = 0; h < heads; h++)
                {
                    int key = c * step * 2 + h;
                    byte[] r;
                    if (!records.TryGetValue(key, out r)) r = Record(new List<Seen>(), new byte[0]);
                    else { sectors += counts[key][0]; weak += counts[key][1]; bad += counts[key][2]; none += counts[key][3]; }
                    r[14] = (byte)(c | h << 7);
                    w.Write(r);
                }
            File.WriteAllBytes(output, ms.ToArray());
            string m = string.Format("Image created: {0} cylinders, {1} side(s), {2} sectors.", cylinders, heads, sectors);
            if (weak > 0) m += string.Format(" With weak bits: {0}.", weak);
            if (bad > 0) m += string.Format(" With a wrong checksum: {0}.", bad);
            if (none > 0) m += string.Format(" Without data: {0}.", none);
            if (weak + bad + none > 0) m += " These can be a protection or damage.";
            return m;
        }

        static bool Changes(Seen s)
        {
            int part = s.Blocks.Length / 4;
            if (part == 0) return false;
            double mean = s.TimeUs / s.Blocks.Length;
            for (int q = 0; q < 4; q++)
            {
                double sum = 0;
                for (int k = 0; k < part; k++) sum += s.Blocks[q * part + k];
                if (Math.Abs(sum / part / mean - 1) > SpeedChange) return true;
            }
            return false;
        }

        static byte[] Record(List<Seen> l, byte[] image)
        {
            MemoryStream masks = new MemoryStream(), data = new MemoryStream(), times = new MemoryStream();
            BinaryWriter d = new BinaryWriter(data);
            byte[][] heads = new byte[l.Count][];
            if (image.Length > 0) { d.Write((ushort)image.Length); d.Write(image); if (data.Length % 2 == 1) d.Write((byte)0); }
            for (int i = 0; i < l.Count; i++)
            {
                Seen s = l[i];
                int state = s.Data == null ? NoData | (s.HeaderOk ? 0 : BadCrc) : (s.DataOk ? 0 : BadCrc) | (s.Mask != null ? Weak : 0) | (s.Deleted ? Deleted : 0);
                MemoryStream h = new MemoryStream(); BinaryWriter b = new BinaryWriter(h);
                if (s.Data != null && Changes(s))
                {
                    state |= Uneven;
                    // Units of 4 us, and 3.5 us more for the whole block. The high byte comes first.
                    foreach (double us in s.Blocks) { int v = (int)Math.Round((us * 8 - 28) / 32); times.WriteByte((byte)(v >> 8)); times.WriteByte((byte)v); }
                }
                b.Write(s.Data == null ? 0 : (int)data.Length);
                b.Write((ushort)Math.Min(Turn - 1, (int)Math.Round(s.Position)));
                b.Write((ushort)(s.Data == null ? 0 : Math.Min(65535, (int)Math.Round(s.TimeUs))));
                b.Write(s.Header); b.Write((byte)state); b.Write((byte)0);
                heads[i] = h.ToArray();
                if (s.Data != null) d.Write(s.Data);
                if (s.Mask != null) masks.Write(s.Mask, 0, s.Mask.Length);
            }
            if (times.Length > 0) { d.Write((ushort)5); d.Write((ushort)(times.Length + 4)); d.Write(times.ToArray()); }
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write((int)(16 + l.Count * 16 + masks.Length + data.Length));
            w.Write((int)masks.Length); w.Write((ushort)l.Count);
            w.Write((ushort)(image.Length > 0 ? 0x61 : 0x21));
            w.Write((ushort)(image.Length > 0 ? image.Length : 6250));
            w.Write((byte)0); w.Write((byte)0); // the track is written later
            foreach (byte[] h in heads) w.Write(h);
            w.Write(masks.ToArray()); w.Write(data.ToArray());
            return ms.ToArray();
        }
    }
}
