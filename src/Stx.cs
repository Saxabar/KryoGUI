// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// STX (Pasti) images of Atari ST disks. They hold what a drive controller can tell about a protected disk: the sectors
    /// with their position, state, weak bits and speed, and for some tracks all the bytes between two index pulses. The bit
    /// cells are built again from that.
    /// </summary>
    public sealed class Stx
    {
        const int Weak = 0x80, NoData = 0x10, BadCrc = 0x08, Deleted = 0x20, Uneven = 0x01; // state of a sector
        const int HasTimes = 5;                 // mark of the block with the speeds
        const double PositionUnits = 50000;     // of 4 us, in a revolution
        const double UsualBlock = 127;          // time of 16 bytes, in units of 4 us

        sealed class Item
        {
            public Sector Sector;
            public int Position, Time, State;   // Position: end of the header
            public byte H1, H2;                 // checksum of the header
            public byte[] Mask;                 // the bits at 0 are weak
            public double[] Speeds;             // relative time of every 16 bytes
            public int At, DataAt = -1;         // cells where the header and the data mark are, after their sync marks
            public int Kept;                    // bytes of a damaged sector that no other sector covers

            public int Size { get { return Sector.Data == null ? 0 : Sector.Data.Length; } }
        }

        sealed class Track
        {
            public int Length;
            public byte[] Image;
            public List<Item> Items = new List<Item>();
            public List<int> Marks = new List<int>(); // bytes after the sync marks of a track without sectors, with a format of its own
        }

        readonly SortedDictionary<int, Track> tracks = new SortedDictionary<int, Track>();

        /// <summary>Tracks with something that a sector image cannot hold, and those that cannot be built as they were.</summary>
        public readonly List<string> Protected = new List<string>(), Failed = new List<string>();

        /// <summary>Tracks without sectors that hold data all the same.</summary>
        public int OwnTracks { get { int n = 0; foreach (Track t in tracks.Values) if (t.Marks.Count > 0) n++; return n; } }

        public static bool Is(string path) { return Path.GetExtension(path).ToLowerInvariant() == ".stx"; }

        public static Stx Load(string path) { return Parse(File.ReadAllBytes(path)); }

        public static Stx Parse(byte[] b)
        {
            if (b.Length < 16 || Encoding.ASCII.GetString(b, 0, 4) != "RSY\0") throw new InvalidDataException("This is not an STX image.");
            if (b[4] != 3) throw new InvalidDataException("This version of the STX format is not supported: " + b[4]);
            Stx x = new Stx();
            int p = 16;
            for (int t = 0; t < b[10]; t++)
            {
                if (p + 16 > b.Length) throw new InvalidDataException("This STX image is cut.");
                uint size = BitConverter.ToUInt32(b, p);
                if (size < 16 || size > b.Length - p) throw new InvalidDataException(string.Format("This STX image is damaged at track {0}.{1}.", b[p + 14] & 127, b[p + 14] >> 7));
                byte[] r = new byte[size];
                Array.Copy(b, p, r, 0, r.Length);
                int key = (b[p + 14] & 127) * 2 + (b[p + 14] >> 7);
                try { x.tracks[key] = ParseTrack(r, b[11]); }
                catch (ArgumentException) { throw new InvalidDataException(string.Format("This STX image is damaged at track {0}.{1}.", key / 2, key % 2)); }
                p += r.Length;
            }
            if (x.tracks.Count == 0) throw new InvalidDataException("This STX image is empty.");
            foreach (KeyValuePair<int, Track> t in x.tracks)
            {
                string why = Why(t.Value);
                if (why != "") x.Protected.Add(string.Format("{0}.{1} ({2})", t.Key / 2, t.Key % 2, why));
            }
            return x;
        }

        static Track ParseTrack(byte[] r, int revision)
        {
            Track t = new Track();
            int weakBytes = BitConverter.ToInt32(r, 4), count = BitConverter.ToUInt16(r, 8), flags = BitConverter.ToUInt16(r, 10), at = 16;
            t.Length = BitConverter.ToUInt16(r, 12);
            if ((flags & 1) == 0)
            {
                // Plain sectors of 512 bytes, numbered from 1.
                for (int i = 0; i < count; i++)
                {
                    Item s = new Item();
                    s.Sector = new Sector();
                    s.Sector.C = r[14] & 127; s.Sector.H = r[14] >> 7; s.Sector.R = i + 1; s.Sector.N = 2;
                    s.Sector.Data = Part(r, at, 512); at += 512;
                    s.Position = (int)((153 + i * PositionUnits / 8 * 0.97 / Math.Max(9, count)) * 8);
                    SetHeader(s);
                    Finish(s); t.Items.Add(s);
                }
                return t;
            }
            int masks = at + count * 16, data = masks + weakBytes, uneven = 0;
            if ((flags & 0x40) != 0)
            {
                int start = data + ((flags & 0x80) != 0 ? 4 : 2);
                t.Image = Part(r, start, BitConverter.ToUInt16(r, start - 2));
                if (t.Image.Length < 1000) t.Image = null;
            }
            for (int i = 0; i < count; i++, at += 16)
            {
                Item s = new Item();
                s.Sector = new Sector();
                s.Position = BitConverter.ToUInt16(r, at + 4); s.Time = BitConverter.ToUInt16(r, at + 6);
                s.Sector.C = r[at + 8]; s.Sector.H = r[at + 9]; s.Sector.R = r[at + 10]; s.Sector.N = r[at + 11];
                s.State = r[at + 14];
                SetHeader(s);
                byte h1 = r[at + 12], h2 = r[at + 13];
                // Some images have the two bytes exchanged.
                if ((s.State & (NoData | BadCrc)) == (NoData | BadCrc) && !(h1 == s.H2 && h2 == s.H1))
                {
                    if (h1 == s.H1 && h2 == s.H2) { h1 ^= 0xFF; h2 ^= 0xFF; }
                    s.H1 = h1; s.H2 = h2; s.Sector.HeaderOk = false;
                }
                if ((s.State & NoData) == 0)
                {
                    int size = 128 << (s.Sector.N & 3);
                    s.Sector.Data = Part(r, data + BitConverter.ToInt32(r, at), size);
                    if ((s.State & Weak) != 0 && weakBytes >= size) { s.Mask = Part(r, masks, size); masks += size; weakBytes -= size; }
                    if ((s.State & Uneven) != 0) uneven += size / 16;
                }
                Finish(s);
                t.Items.Add(s);
            }
            if (count == 0 && t.Image != null) t.Marks = Marks(t.Image);
            if (uneven > 0) SetSpeeds(t, r, revision, uneven);
            t.Items.Sort(delegate(Item a, Item b) { return a.Position.CompareTo(b.Position); });
            return t;
        }

        /// <summary>
        /// Sync marks after a run of equal bytes. The controller finds its place on the first one, so it reads that badly
        /// and only the others are A1.
        /// </summary>
        internal static List<int> Marks(byte[] b)
        {
            List<int> l = new List<int>();
            for (int i = 10; i + 2 < b.Length; i++)
            {
                if (b[i] != 0xA1 || b[i + 1] != 0xA1 || b[i - 1] == 0xA1) continue;
                bool run = b[i - 8] == 0 || b[i - 8] == 0xFF;
                for (int k = 3; k < 8; k++) run &= b[i - k] == b[i - 8];
                if (!run) continue;
                int end = i + 2;
                while (end < b.Length - 1 && b[end] == 0xA1) end++;
                l.Add(end);
            }
            return l;
        }

        static void SetSpeeds(Track t, byte[] r, int revision, int blocks)
        {
            int at = r.Length - blocks * 2 - 4;
            bool own = revision == 2 && at >= 16 && BitConverter.ToUInt16(r, at) == HasTimes && BitConverter.ToUInt16(r, at + 2) == blocks * 2 + 4;
            at += 4;
            foreach (Item s in t.Items)
            {
                if ((s.State & Uneven) == 0 || s.Size == 0) continue;
                s.Speeds = new double[s.Size / 16];
                // Old images only tell that the speed changes: it was always the same protection, with these times.
                double[] usual = { 127, 133, 121, 127 };
                for (int i = 0; i < s.Speeds.Length; i++, at += 2)
                {
                    double v = own ? r[at] << 8 | r[at + 1] : usual[i * 4 / s.Speeds.Length];
                    s.Speeds[i] = v < 100 || v > 160 ? 1 : v / UsualBlock;
                }
            }
        }

        static void SetHeader(Item s)
        {
            byte[] h = Header(s);
            ushort crc = Mfm.CrcAfterSync(h);
            s.H1 = (byte)(crc >> 8); s.H2 = (byte)crc;
            s.Sector.HeaderOk = true;
        }

        static byte[] Header(Item s) { return new byte[] { 0xFE, (byte)s.Sector.C, (byte)s.Sector.H, (byte)s.Sector.R, (byte)s.Sector.N }; }

        static void Finish(Item s)
        {
            s.Sector.Deleted = (s.State & Deleted) != 0;
            s.Sector.DataOk = s.Sector.Data != null && (s.State & BadCrc) == 0;
            s.Sector.Revolution = 1;
        }

        static byte[] Part(byte[] b, int at, int count)
        {
            if (at < 0 || count < 0 || at + (long)count > b.Length) throw new ArgumentException();
            byte[] r = new byte[count];
            Array.Copy(b, at, r, 0, count);
            return r;
        }

        static double Speed(Item s) { return s.Time == 0 || s.Size == 0 ? 1 : s.Time / (s.Size * 32.0); }

        /// <summary>A time that a disk can really have. Others come from errors of the program that made the image.</summary>
        static bool OwnSpeed(Item s) { double v = Speed(s); return Math.Abs(v - 1) > 0.02 && v > 0.8 && v < 1.25; }

        static string Why(Track t)
        {
            bool weak = false, speed = false, bad = false, none = false, odd = false, inside = false;
            for (int i = 0; i < t.Items.Count; i++)
            {
                Item s = t.Items[i];
                weak |= s.Mask != null;
                speed |= s.Speeds != null || OwnSpeed(s);
                bad |= (s.State & (BadCrc | NoData)) == BadCrc && s.Mask == null;
                none |= s.Sector.Data == null;
                odd |= s.Sector.N != 2;
                inside |= i > 0 && t.Items[i - 1].Size > 0 && t.Items[i].Position - t.Items[i - 1].Position < t.Items[i - 1].Size * 8;
            }
            List<string> l = new List<string>();
            if (t.Marks.Count > 0) l.Add("own format");
            if (weak) l.Add("weak bits");
            if (speed) l.Add("speed");
            if (bad) l.Add("wrong checksum");
            if (none) l.Add("sector without data");
            if (inside) l.Add("sector inside another");
            if (odd) l.Add("sector size");
            if (t.Items.Count > 0 && t.Length > 6330 && t.Length <= 6700) l.Add("long track");
            return string.Join(", ", l.ToArray());
        }

        /// <summary>The sectors as the image describes them, without building the tracks.</summary>
        public Dictionary<int, TrackAnalysis> Analyses()
        {
            Dictionary<int, TrackAnalysis> r = new Dictionary<int, TrackAnalysis>();
            foreach (KeyValuePair<int, Track> t in tracks)
            {
                TrackAnalysis a = new TrackAnalysis();
                a.CellUs = 2;
                foreach (Item s in t.Value.Items) { s.Sector.Start = s.Position; s.Sector.End = s.Position + s.Size * 8; a.Sectors.Add(s.Sector); }
                Mfm.MarkHeaderOnly(a, 8);
                r[t.Key] = a;
            }
            return r;
        }

        /// <summary>Builds the tracks. Failed tells the sectors that could not be put in them as they were.</summary>
        public CellDisk ToCells()
        {
            int last = 0, heads = 1;
            foreach (int key in tracks.Keys) { last = Math.Max(last, key / 2); if (key % 2 == 1) heads = 2; }
            CellDisk d = new CellDisk(last + 1, heads);
            Failed.Clear();
            for (int key = 0; key < (last + 1) * 2; key++)
            {
                if (key % 2 >= heads) continue;
                Track t;
                if (!tracks.TryGetValue(key, out t)) t = new Track();
                d.Tracks[key / 2, key % 2] = Build(t, string.Format("{0}.{1}", key / 2, key % 2));
            }
            return d;
        }

        CellTrack Build(Track t, string name)
        {
            // Some images did not see the end of the track: what comes after a revolution is of no use.
            int n = t.Image != null ? t.Image.Length : t.Length;
            if (n < 5900 || n > 6700) n = 6250;
            byte[] c = new byte[n * 16];
            byte[] bytes = new byte[n];
            for (int i = 0; i < n; i++) bytes[i] = t.Image != null && i < t.Image.Length ? t.Image[i] : (byte)0x4E;
            Put(c, 0, bytes, null);
            foreach (int m in t.Marks) if (m < n) { Zeros(c, m * 16); Sync(c, m * 16); }
            double cellsPerUnit = c.Length / PositionUnits;
            int end = 0, tail = 0, was = 0; // end of the last sector, position of the last header in cells and in units
            foreach (Item s in t.Items)
            {
                byte[] h = new byte[7];
                Header(s).CopyTo(h, 0); h[5] = s.H1; h[6] = s.H2;
                int guess = tail == 0 ? (int)(s.Position * cellsPerUnit) - 112 : tail + (int)((s.Position - was) * cellsPerUnit);
                int at = Find(c, guess, 60 * 16, tail == 0 ? 0 : tail + 112, h, null);
                bool inside = guess < end - 40 * 16;
                if (at < 0)
                {
                    // A damaged sector can be so because the next one was written over its end.
                    if (inside && !Cut(t, s, guess)) { Failed.Add(name + "/" + s.Sector.R); s.At = -1; continue; }
                    // The bytes of the track do not show it: it goes where its time says, after the sector before.
                    at = inside ? guess : Math.Max(end + 6 * 16, (guess + 8) / 16 * 16);
                    int zeros = inside ? 12 : Math.Min(12, (at - end) / 16 - 3);
                    Put(c, at - (3 + zeros) * 16, new byte[zeros], null);
                    Put(c, at, h, null);
                }
                if (t.Image != null) Zeros(c, at);
                Sync(c, at);
                s.At = at; tail = at; was = s.Position;
                if (s.Sector.Data == null) { end = Math.Max(end, at + 112); continue; }

                byte mark = (byte)(s.Sector.Deleted ? 0xF8 : 0xFB);
                byte[] first = new byte[9], mask = null;
                first[0] = mark; Array.Copy(s.Sector.Data, 0, first, 1, 8);
                if (s.Mask != null) { mask = new byte[9]; mask[0] = 0xFF; Array.Copy(s.Mask, 0, mask, 1, 8); }
                int usual = at + (7 + 37) * 16, data = Find(c, usual, 22 * 16, at + 112, first, mask);
                bool found = data >= 0;
                if (!found)
                {
                    if (inside && !Cut(t, s, at)) { Failed.Add(name + "/" + s.Sector.R); s.At = -1; continue; }
                    data = usual;
                    // The first bytes can differ: look only for the marks.
                    for (int k = -9; t.Image != null && k <= 13; k++)
                        if (Read(c, usual + k * 16) == mark && Read(c, usual + (k - 1) * 16) == 0xA1) { data = usual + k * 16; break; }
                    Put(c, data - 15 * 16, new byte[12], null);
                }
                if (t.Image != null) Zeros(c, data);
                Sync(c, data);
                byte[] all = new byte[s.Size + 3];
                all[0] = mark; s.Sector.Data.CopyTo(all, 1);
                byte[] body = new byte[s.Size + 1];
                Array.Copy(all, body, body.Length);
                ushort crc = Mfm.CrcAfterSync(body);
                int sum = data + body.Length * 16;
                byte e1 = (byte)(crc >> 8), e2 = (byte)crc;
                if (!s.Sector.DataOk)
                {
                    // The wrong checksum is known only when the bytes of the track are.
                    byte o1 = Read(c, sum), o2 = Read(c, sum + 16);
                    if (t.Image == null || !found || o1 == e1 && o2 == e2) { o1 = (byte)~e1; o2 = (byte)~e2; }
                    e1 = o1; e2 = o2;
                }
                all[body.Length] = e1; all[body.Length + 1] = e2;
                byte[] weak = null;
                if (s.Mask != null)
                {
                    weak = new byte[all.Length];
                    for (int i = 0; i < weak.Length; i++) weak[i] = 0xFF;
                    s.Mask.CopyTo(weak, 1);
                }
                s.DataAt = data; s.Kept = s.Size;
                // The last sector can go on after the index: when it is damaged, those at the start come first.
                int start = t.Items[0].At > 0 ? t.Items[0].At + c.Length - 15 * 16 : int.MaxValue;
                if (!s.Sector.DataOk && t.Items[0] != s && data + all.Length * 16 > start)
                {
                    s.Kept = Math.Max(0, (start - data) / 16 - 1);
                    Array.Resize(ref all, Math.Max(1, (start - data) / 16));
                }
                Put(c, data, all, weak);
                end = Math.Max(end, data + all.Length * 16);
            }
            // A sector can be written over another one: everything must still be there.
            foreach (Item s in t.Items)
            {
                if (s.At < 0) continue;
                bool ok = Read(c, s.At) == 0xFE && Read(c, s.At + 48) == s.Sector.R && Synced(c, s.At) && (s.DataAt < 0 || Synced(c, s.DataAt));
                for (int i = 0; ok && i < s.Kept; i++)
                    if (((Read(c, s.DataAt + 16 + i * 16) ^ s.Sector.Data[i]) & (s.Mask == null ? 0xFF : s.Mask[i])) != 0) ok = false;
                if (!ok) Failed.Add(name + "/" + s.Sector.R);
            }
            CellTrack r = new CellTrack();
            r.Cells = c;
            r.CellUs = 200000.0 / c.Length;
            r.Widths = Widths(t, c.Length);
            return r;
        }

        /// <summary>Tells whether all the sectors that a new one would cover are damaged, and notes how much of them remains.</summary>
        static bool Cut(Track t, Item s, int at)
        {
            List<Item> covered = new List<Item>();
            foreach (Item o in t.Items)
            {
                if (o == s) break;
                if (o.At < 0 || o.DataAt < 0 || o.DataAt + (o.Size + 3) * 16 <= at - 15 * 16) continue;
                if (o.Sector.DataOk) return false;
                covered.Add(o);
            }
            foreach (Item o in covered) o.Kept = Math.Max(0, Math.Min(o.Kept, (at - 15 * 16 - o.DataAt) / 16 - 1));
            return true;
        }

        /// <summary>Relative width of every cell, null when they are all the same.</summary>
        static float[] Widths(Track t, int count)
        {
            float[] w = null;
            foreach (Item s in t.Items)
            {
                if (s.DataAt < 0 || s.Speeds == null && !OwnSpeed(s)) continue;
                if (w == null) w = new float[count];
                for (int i = 0; i < (s.Size + 2) * 16; i++)
                {
                    double v = s.Speeds != null ? s.Speeds[Math.Min(s.Speeds.Length - 1, i / 256)] : Speed(s);
                    w[(s.DataAt + 16 + i) % count] = (float)(v * 2 * count / 200000);
                }
            }
            if (w == null) return null;
            // The other cells share what remains of the revolution.
            double sum = 0; int others = 0;
            foreach (float v in w) if (v == 0) others++; else sum += v;
            float rest = others == 0 ? 1 : (float)((count - sum) / others);
            if (rest < 0.93 || rest > 1.07) rest = 1;
            for (int i = 0; i < count; i++) if (w[i] == 0) w[i] = rest;
            return w;
        }

        static int At(byte[] c, int p) { p %= c.Length; return p < 0 ? p + c.Length : p; }

        /// <summary>The data bits of a byte.</summary>
        static byte Read(byte[] c, int p)
        {
            int v = 0;
            for (int i = 0; i < 8; i++) v = v << 1 | (c[At(c, p + i * 2 + 1)] != 0 ? 1 : 0);
            return (byte)v;
        }

        /// <summary>
        /// Encodes bytes from a cell on. The bits at 0 in the mask are weak: the pulse goes halfway between the places it has
        /// for a 0 and for a 1, so that every reading decides by itself.
        /// </summary>
        static void Put(byte[] c, int p, byte[] d, byte[] mask)
        {
            bool last = c[At(c, p - 1)] != 0;
            for (int i = 0; i < d.Length * 8; i++)
            {
                bool bit = (d[i / 8] >> 7 - i % 8 & 1) != 0, weak = mask != null && (mask[i / 8] >> 7 - i % 8 & 1) == 0;
                c[At(c, p + i * 2)] = (byte)(last || bit || weak ? 0 : 1);
                c[At(c, p + i * 2 + 1)] = (byte)(weak ? CellTrack.WeakPulse : bit ? 1 : 0);
                last = bit || weak;
            }
            // The clock of the bit that follows.
            int next = p + d.Length * 16;
            c[At(c, next)] = (byte)(last || c[At(c, next + 1)] != 0 ? 0 : 1);
        }

        /// <summary>The zeros before the sync marks are seen as FF when the controller still reads half a bit late.</summary>
        static void Zeros(byte[] c, int p)
        {
            int n = 0;
            while (n < 16 && Read(c, p - (5 + n) * 16) == 0xFF) n++;
            if (n > 2) Put(c, p - (4 + n) * 16, new byte[n + 1], null);
        }

        /// <summary>Three sync marks before this cell.</summary>
        static void Sync(byte[] c, int p)
        {
            for (int k = 0; k < 48; k++) c[At(c, p - 48 + k)] = (byte)(0x4489 >> 15 - k % 16 & 1);
            // The last bit of the mark is a 1: there is no clock after it.
            c[At(c, p)] = 0;
        }

        static bool Synced(byte[] c, int p)
        {
            for (int k = 0; k < 48; k++) if (c[At(c, p - 48 + k)] != (0x4489 >> 15 - k % 16 & 1)) return false;
            return true;
        }

        /// <summary>Nearest place to p where these bytes are, at any alignment, -1 when there is none.</summary>
        static int Find(byte[] c, int p, int range, int from, byte[] d, byte[] mask)
        {
            for (int k = 0; k <= range * 2; k++)
            {
                int at = p + (k % 2 == 0 ? k / 2 : -(k + 1) / 2);
                if (at < from) continue;
                bool ok = true;
                for (int i = 0; ok && i < d.Length * 8; i++)
                    if (mask == null || (mask[i / 8] >> 7 - i % 8 & 1) != 0) ok = c[At(c, at + i * 2 + 1)] != 0 == ((d[i / 8] >> 7 - i % 8 & 1) != 0);
                // The clocks must be there too, or this would be the same thing half a bit later.
                for (int i = 1; ok && mask == null && i < d.Length * 8; i++)
                    if (c[At(c, at + i * 2 - 1)] == 0 && c[At(c, at + i * 2 + 1)] == 0 && c[At(c, at + i * 2)] == 0) ok = false;
                if (ok) return at;
            }
            return -1;
        }
    }
}
