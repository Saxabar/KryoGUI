// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// D88 images of the Japanese computers: every sector has its header, its state and its density, so odd formats and
    /// wrong checksums are kept. A file can hold several disks, one after another. The FDD images of PC-98 disks (Virtual98) are
    /// read here too: they have the same description of the sectors, without their state. IMD and TD0 images become the same thing, like
    /// the FDI ones of the ZX Spectrum, the DSK ones of Amstrad and Spectrum +3 disks and the DIM ones with odd numbers of the sectors.
    /// </summary>
    public sealed class D88
    {
        const int Names = 17, TableAt = 0x20, Entries = 164, HeaderBytes = TableAt + Entries * 4, OldHeaderBytes = TableAt + 160 * 4;
        const int SectorHeader = 16;

        public static readonly string[] Extensions = { ".d88", ".d77", ".d68", ".88d", ".fdd", ".imd", ".td0" };

        /// <summary>Sectors in the order of the track, by cylinder * 2 + side. All those of a track have the same density.</summary>
        public readonly SortedDictionary<int, List<Sector>> Tracks = new SortedDictionary<int, List<Sector>>();
        public readonly HashSet<int> Single = new HashSet<int>(); // tracks in single density
        public string Name = "", Kind = "D88";
        public int Media;
        public int Broken;              // TD0: sectors damaged in the file itself
        public int Unused, Nameless;    // TD0: sectors that DOS did not use, without their data, and sectors without a header, left out
        public int Weak;                // DSK: sectors with more readings, of which only the first is used
        public int Mixed;               // sectors left out, because their density is not that of the track

        public bool HighDensity { get { return Media == 0x20; } }

        /// <summary>FDI, DIM and DSK images are read here only when they need it: the content tells.</summary>
        public static bool Is(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (Array.IndexOf(Extensions, ext) >= 0) return true;
            if (ext != ".fdi" && ext != ".dim" && ext != ".dsk" || !File.Exists(path)) return false;
            byte[] b = new byte[512];
            long length;
            using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                length = f.Length;
                if (f.Read(b, 0, b.Length) < b.Length) return false;
            }
            return ext == ".dsk" ? Cpcemu.Is(b) : ext == ".fdi" ? SpectrumFdi.Is(b) : Dim.IsNine(b, length);
        }

        public string MediaName
        {
            get { return Kind == "IMD" || Kind == "TD0" || Kind == "FDI" || Kind == "DSK" ? (HighDensity ? "high" : "double") + " density rate" : Media == 0x20 ? "2HD" : Media == 0x10 ? "2DD" : Media == 0x30 ? "1D" : Media == 0x40 ? "1DD" : "2D"; }
        }

        /// <summary>Size of the disk that begins here, 0 when there is none.</summary>
        static int DiskAt(byte[] b, int at)
        {
            if (at + OldHeaderBytes > b.Length || b[at + 0x1B] > 0x40 || b[at + 0x1B] % 16 != 0) return 0;
            uint size = BitConverter.ToUInt32(b, at + 0x1C);
            if (size < OldHeaderBytes || size > 8 * 1024 * 1024) return 0;
            int first = FirstOffset(b, at);
            if (first == 0 && size <= HeaderBytes) return (int)size; // an unformatted disk
            return first == HeaderBytes || first == OldHeaderBytes ? (int)size : 0;
        }

        static int FirstOffset(byte[] b, int at)
        {
            for (int t = 0; t < 160; t++)
            {
                if (at + TableAt + t * 4 + 4 > b.Length) break;
                uint o = BitConverter.ToUInt32(b, at + TableAt + t * 4);
                if (o != 0) return o < int.MaxValue ? (int)o : 0;
            }
            return 0;
        }

        /// <summary>The disks of a file as separate images, with their names.</summary>
        public static List<KeyValuePair<string, byte[]>> Split(byte[] b)
        {
            List<KeyValuePair<string, byte[]>> l = new List<KeyValuePair<string, byte[]>>();
            int size;
            for (int at = 0; at < b.Length && (size = DiskAt(b, at)) > 0; at += size)
            {
                byte[] d = new byte[Math.Min(size, b.Length - at)];
                Array.Copy(b, at, d, 0, d.Length);
                l.Add(new KeyValuePair<string, byte[]>(NameAt(b, at), d));
            }
            return l;
        }

        static string NameAt(byte[] b, int at)
        {
            int n = 0;
            while (n < Names && b[at + n] != 0) n++;
            return Text(b, at, n);
        }

        static string Text(byte[] b, int at, int count)
        {
            StringBuilder s = new StringBuilder();
            foreach (char c in Encoding.GetEncoding(932).GetString(b, at, count)) if (!char.IsControl(c)) s.Append(c);
            return s.ToString().Trim();
        }

        public static D88 Load(string path)
        {
            if (new FileInfo(path).Length > 64 * 1024 * 1024) throw new InvalidDataException("This file is too large to be a floppy image.");
            return Parse(File.ReadAllBytes(path));
        }

        /// <summary>The first lines of a comment, short enough to be shown on one.</summary>
        internal static string Title(string s)
        {
            string r = "";
            foreach (string line in s.Split('\0', '\n', '\r'))
            {
                StringBuilder b = new StringBuilder();
                foreach (char c in line) if (!char.IsControl(c)) b.Append(c);
                string t = b.ToString().Trim();
                if (t == "") continue;
                if (r != "" && r.Length + t.Length > 59) break;
                r += (r == "" ? "" : " ") + t;
            }
            return r.Length > 60 ? r.Substring(0, 57) + "..." : r;
        }

        internal static byte[] Filled(int size, byte value)
        {
            byte[] r = new byte[size];
            for (int i = 0; i < size; i++) r[i] = value;
            return r;
        }

        static bool IsFdd(byte[] b) { return b.Length >= FddHeader && Encoding.ASCII.GetString(b, 0, 4) == "VFD1"; }

        const int FddTable = 0xDC, FddTracks = 160, FddSectors = 26, FddEntry = 12, FddHeader = FddTable + FddTracks * FddSectors * FddEntry;

        /// <summary>
        /// FDD image: a comment, then 26 entries for each track with the header of the sector, a byte that fills it, the two
        /// flags of double and of high density, and the position of the data, -1 when the sector has only the filling byte.
        /// </summary>
        static D88 ParseFdd(byte[] b)
        {
            D88 d = new D88();
            d.Kind = "FDD";
            int n = 8, high = 0;
            while (n < FddTable && b[n] != 0) n++;
            d.Name = Text(b, 8, n - 8);
            for (int t = 0; t < FddTracks; t++)
            {
                List<Sector> l = new List<Sector>();
                bool single = false;
                for (int k = 0; k < FddSectors; k++)
                {
                    int at = FddTable + (t * FddSectors + k) * FddEntry;
                    if (b[at] == 0xFF) continue;
                    Sector s = new Sector();
                    s.C = b[at]; s.H = b[at + 1]; s.R = b[at + 2]; s.N = b[at + 3];
                    s.HeaderOk = s.DataOk = true; s.Revolution = 1;
                    s.Data = new byte[128 << (s.N & 7)];
                    uint from = BitConverter.ToUInt32(b, at + 8);
                    if (from == 0xFFFFFFFF) for (int i = 0; i < s.Data.Length; i++) s.Data[i] = b[at + 4];
                    else
                    {
                        if (from < FddHeader || from + s.Data.Length > b.Length) throw new InvalidDataException(string.Format("This FDD image is damaged at track {0}.{1}.", t / 2, t % 2));
                        Array.Copy(b, (int)from, s.Data, 0, s.Data.Length);
                    }
                    if (l.Count == 0) single = b[at + 6] == 0;
                    if (b[at + 6] == 0 != single) { d.Mixed++; continue; }
                    high += b[at + 7] != 0 ? 1 : -1;
                    l.Add(s);
                }
                if (l.Count == 0) continue;
                d.Tracks[t] = l;
                if (single) d.Single.Add(t);
            }
            d.Media = high > 0 ? 0x20 : 0x10;
            return d;
        }

        public static D88 Parse(byte[] b)
        {
            if (IsFdd(b)) return ParseFdd(b);
            if (Imd.Is(b)) return Imd.Parse(b);
            if (Td0.Is(b)) return Td0.Parse(b);
            if (Cpcemu.Is(b)) return Cpcemu.Parse(b);
            if (SpectrumFdi.Is(b)) return SpectrumFdi.Parse(b);
            if (b.Length >= 512 && Dim.IsNine(b, b.Length)) return Dim.ReadNine(b);
            int size = DiskAt(b, 0);
            if (size == 0) throw new InvalidDataException("This is not a D88, FDD (Virtual98), DSK, IMD or TD0 image, or its header is damaged.");
            size = Math.Min(size, b.Length);
            D88 d = new D88();
            d.Name = NameAt(b, 0); d.Media = b[0x1B];
            int entries = Math.Max(0, FirstOffset(b, 0) - TableAt) / 4;
            List<int> starts = new List<int>();
            for (int t = 0; t < entries; t++)
            {
                uint o = BitConverter.ToUInt32(b, TableAt + t * 4);
                starts.Add(o < TableAt || o >= size ? 0 : (int)o); // some tools fill the unused ones with the end of the disk
            }
            List<int> sorted = new List<int>(starts); sorted.Add(size); sorted.Sort();
            List<KeyValuePair<int, List<Sector>>> found = new List<KeyValuePair<int, List<Sector>>>();
            for (int t = 0; t < entries; t++)
            {
                if (starts[t] == 0) continue;
                int end = sorted[sorted.FindIndex(delegate(int x) { return x > starts[t]; })];
                // The size of the data is not always right: the one of the sector header takes its place when the next headers do not match.
                bool whole;
                List<Sector> l = d.ReadTrack(b, starts[t], end, false, t, out whole);
                if (!whole)
                {
                    List<Sector> other = d.ReadTrack(b, starts[t], end, true, t, out whole);
                    if (whole || other.Count > l.Count) l = other;
                    if (!whole) throw new InvalidDataException(string.Format("This D88 image is damaged at track {0}.{1}.", t / 2, t % 2));
                }
                if (l.Count > 0) found.Add(new KeyValuePair<int, List<Sector>>(t, l));
            }
            // In the images of one side the second track can be the next cylinder.
            bool packed = false;
            if (d.Media >= 0x30) foreach (KeyValuePair<int, List<Sector>> t in found) if (t.Key == 1) packed = t.Value[0].C == 1;
            foreach (KeyValuePair<int, List<Sector>> t in found)
            {
                int key = packed ? t.Key * 2 : t.Key;
                d.Tracks[key] = t.Value;
                if (d.Single.Remove(~t.Key)) d.Single.Add(key);
            }
            d.Single.RemoveWhere(delegate(int k) { return k < 0; });
            return d;
        }

        List<Sector> ReadTrack(byte[] b, int at, int end, bool fromHeader, int track, out bool whole)
        {
            List<Sector> l = new List<Sector>();
            whole = true;
            if (at + SectorHeader > end) return l;
            int count = BitConverter.ToUInt16(b, at + 4), declared = count, mixed = 0;
            if (count == 0x1000) count = 0x10; // made by a wrong converter
            bool single = b[at + 6] == 0x40;
            for (int i = 0; i < count; i++)
            {
                if (at + SectorHeader > end || BitConverter.ToUInt16(b, at + 4) != declared) { whole = false; break; }
                int length = fromHeader ? 128 << (b[at + 3] & 7) : BitConverter.ToUInt16(b, at + 14);
                if (at + SectorHeader + length > end) { whole = false; break; }
                Sector s = new Sector();
                s.C = b[at]; s.H = b[at + 1]; s.R = b[at + 2]; s.N = b[at + 3];
                int state = b[at + 8];
                s.HeaderOk = state != 0xA0;
                s.Deleted = b[at + 7] != 0;
                s.Revolution = 1;
                if (length > 0 && state != 0xF0 && state != 0xE0)
                {
                    s.DataOk = state != 0xB0 && state != 0xA0;
                    s.Data = new byte[128 << (s.N & 7)];
                    Array.Copy(b, at + SectorHeader, s.Data, 0, Math.Min(length, s.Data.Length));
                }
                if (b[at + 6] == 0x40 == single) l.Add(s); else mixed++;
                at += SectorHeader + length;
            }
            if (whole) { Mixed += mixed; if (single) Single.Add(~track); }
            return l;
        }

        /// <summary>The tracks as if they had been read from a disk.</summary>
        public Dictionary<int, TrackAnalysis> Analyses()
        {
            Dictionary<int, TrackAnalysis> r = new Dictionary<int, TrackAnalysis>();
            foreach (KeyValuePair<int, List<Sector>> t in Tracks)
            {
                TrackAnalysis a = new TrackAnalysis();
                a.Fm = Single.Contains(t.Key);
                a.CellUs = (HighDensity ? 1 : 2) * (a.Fm ? 2 : 1);
                a.Sectors.AddRange(t.Value);
                for (int i = 0; i < t.Value.Count; i++) { t.Value[i].Start = i; t.Value[i].End = i + 1; } // only their order is known
                r[t.Key] = a;
            }
            return r;
        }

        /// <summary>The tracks as cells. full lists those with more data than a track can hold, whose last sectors are left out.</summary>
        public CellDisk ToCells(List<string> full)
        {
            int last = 0, heads = 1;
            foreach (int key in Tracks.Keys) { last = Math.Max(last, key / 2); if (key % 2 == 1) heads = 2; }
            // 1.2M disks turn at 360 rpm, those with 18 sectors at 300.
            int bytes = HighDensity ? 10416 : 6250;
            foreach (KeyValuePair<int, List<Sector>> t in Tracks)
                if (HighDensity && !Single.Contains(t.Key) && Mfm.TrackBytes(t.Value, false) > bytes) { bytes = 12500; break; }
            CellDisk d = new CellDisk(last + 1, heads);
            for (int key = 0; key < (last + 1) * 2; key++)
            {
                if (key % 2 >= heads) continue;
                List<Sector> l;
                bool fm = Single.Contains(key);
                // A track that is not in the image becomes one without sectors, so that nothing remains of an old disk.
                if (!Tracks.TryGetValue(key, out l)) l = new List<Sector>();
                CellTrack t = new CellTrack();
                t.CellUs = (HighDensity ? 1 : 2) * (fm ? 2 : 1);
                int lost;
                t.Cells = Mfm.EncodeSectors(l, fm, fm ? bytes / 2 : bytes, out lost);
                if (lost > 0) full.Add(string.Format("{0}.{1}", key / 2, key % 2));
                d.Tracks[key / 2, key % 2] = t;
            }
            return d;
        }

        /// <summary>For writing: an image that does not fit on a disk is refused.</summary>
        public static CellDisk LoadCells(string path)
        {
            List<string> full = new List<string>();
            D88 image = Load(path);
            if (image.Tracks.Count == 0) throw new InvalidDataException("This image is an unformatted disk.");
            CellDisk d = image.ToCells(full);
            if (full.Count > 0) throw new InvalidDataException("These tracks hold more data than a real one, so they cannot be written: " + string.Join(", ", full.ToArray()));
            return d;
        }

        /// <summary>Creates an image from one or more readings of a disk with MFM or FM sectors.</summary>
        internal static byte[] Build(IEnumerable<Dictionary<int, TrackAnalysis>> readings, string name, out string msg)
        {
            SortedDictionary<int, List<Sector>> tracks = new SortedDictionary<int, List<Sector>>();
            HashSet<int> single = new HashSet<int>();
            int high = 0;
            foreach (Dictionary<int, TrackAnalysis> an in readings)
            {
                int step = DiskConvert.DetectStep(an);
                foreach (KeyValuePair<int, TrackAnalysis> t in an)
                {
                    TrackAnalysis a = t.Value;
                    if (a.Own) throw new InvalidDataException("Amiga, Macintosh and Commodore 64 disks cannot be stored in a D88 image.");
                    Dictionary<int, Sector> best = a.Best();
                    int c = t.Key / 2 / step, key = c * 2 + t.Key % 2;
                    if (t.Key / 2 % step != 0 || best.Count == 0) continue;
                    // After the end, a drive that cannot go further reads the last track again.
                    bool own = false;
                    foreach (Sector s in best.Values) own |= s.C == c;
                    if (c >= 80 && !own) continue;
                    if (a.GoodCount > 0) high += a.MfmCellUs < 1.33 ? 1 : -1;
                    List<Sector> l;
                    if (!tracks.TryGetValue(key, out l))
                    {
                        tracks[key] = l = InOrder(a, best);
                        if (a.Fm) single.Add(key);
                        continue;
                    }
                    if (a.Fm != single.Contains(key)) continue;
                    foreach (Sector s in best.Values)
                    {
                        int i = l.FindIndex(delegate(Sector o) { return o.Key == s.Key; });
                        if (i < 0) l.Add(s); else if (!l[i].DataOk && (s.DataOk || l[i].Data == null)) l[i] = s;
                    }
                }
            }
            if (tracks.Count == 0) throw new InvalidDataException("No MFM or FM sectors found: only disks with them can become a D88 image.");
            int last = 0, damaged = 0, count = 0, outside = 0;
            byte[] head = new byte[HeaderBytes];
            using (MemoryStream m = new MemoryStream())
            {
                m.Write(head, 0, head.Length);
                foreach (KeyValuePair<int, List<Sector>> t in tracks)
                {
                    if (t.Key >= Entries) { outside++; continue; }
                    last = t.Key / 2;
                    BitConverter.GetBytes((int)m.Length).CopyTo(head, TableAt + t.Key * 4);
                    foreach (Sector s in t.Value)
                    {
                        byte[] h = new byte[SectorHeader];
                        h[0] = (byte)s.C; h[1] = (byte)s.H; h[2] = (byte)s.R; h[3] = (byte)s.N;
                        BitConverter.GetBytes((ushort)t.Value.Count).CopyTo(h, 4);
                        h[6] = (byte)(single.Contains(t.Key) ? 0x40 : 0); h[7] = (byte)(s.Deleted ? 0x10 : 0);
                        h[8] = (byte)(s.Data == null ? 0xF0 : s.DataOk ? 0 : 0xB0);
                        BitConverter.GetBytes((ushort)(s.Data == null ? 0 : s.Data.Length)).CopyTo(h, 14);
                        m.Write(h, 0, h.Length);
                        if (s.Data != null) m.Write(s.Data, 0, s.Data.Length);
                        count++; if (!s.DataOk) damaged++;
                    }
                }
                byte[] r = m.ToArray();
                StringBuilder ascii = new StringBuilder();
                foreach (char ch in name) if (ascii.Length < Names - 1) ascii.Append(ch >= ' ' && ch < 127 ? ch : '_');
                Encoding.ASCII.GetBytes(ascii.ToString()).CopyTo(head, 0);
                head[0x1B] = (byte)(high > 0 ? 0x20 : last < 42 ? 0 : 0x10);
                BitConverter.GetBytes(r.Length).CopyTo(head, 0x1C);
                head.CopyTo(r, 0);
                msg = string.Format("D88 image created: {0} tracks, {1} sectors.", tracks.Count - outside, count);
                if (damaged > 0) msg += Environment.NewLine + string.Format("Damaged sectors, marked as such in the image: {0}", damaged);
                if (outside > 0) msg += Environment.NewLine + string.Format("Warning: {0} tracks after cylinder 81 were left out.", outside);
                return r;
            }
        }

        /// <summary>The best copy of every sector, in the order of the revolution that has the most of them.</summary>
        static List<Sector> InOrder(TrackAnalysis a, Dictionary<int, Sector> best)
        {
            Dictionary<int, int> votes = new Dictionary<int, int>();
            int revolution = 0, most = 0;
            foreach (Sector s in a.Sectors)
            {
                if (!s.HeaderOk) continue;
                int n;
                votes.TryGetValue(s.Revolution, out n); votes[s.Revolution] = ++n;
                if (s.Revolution > 0 && n > most) { most = n; revolution = s.Revolution; }
            }
            List<Sector> turn = a.Sectors.FindAll(delegate(Sector s) { return s.HeaderOk && s.Revolution == revolution; }), l = new List<Sector>();
            turn.Sort(delegate(Sector x, Sector y) { return x.Start.CompareTo(y.Start); });
            HashSet<int> done = new HashSet<int>();
            foreach (Sector s in turn) if (done.Add(s.Key)) l.Add(best[s.Key]);
            foreach (KeyValuePair<int, Sector> s in best) if (done.Add(s.Key)) l.Add(s.Value);
            return l;
        }
    }
}
