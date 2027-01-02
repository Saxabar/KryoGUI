// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace KryoFluxGui
{
    /// <summary>
    /// Tracks of the Commodore 1541 and 1571: sectors of 256 bytes in GCR, more of them on the outer tracks, which have shorter cells.
    /// The cylinders are counted from 0 as everywhere else here, while the Commodore counts its tracks from 1.
    /// </summary>
    public static class C64
    {
        public const int SectorBytes = 256, SideTracks = 35;
        internal const int Sync = 10;           // ones in a row, which the data never has
        internal const int HeaderGcr = 10, DataGcr = 325;
        const int HeaderMark = 8, DataMark = 7;

        static readonly int[] Gcr = { 0x0A, 0x0B, 0x12, 0x13, 0x0E, 0x0F, 0x16, 0x17, 0x09, 0x19, 0x1A, 0x1B, 0x0D, 0x1D, 0x1E, 0x15 };

        static readonly int[] PerTrack = { 21, 19, 18, 17 };

        /// <summary>Sectors on a track, which is the one of the header. After the 35 tracks of a side there are more of them, or the second side of a 1571.</summary>
        public static int SectorsOf(int cylinder, bool twoSides = false) { return PerTrack[Zone(twoSides ? cylinder % SideTracks : cylinder)]; }

        /// <summary>From 0, the outer tracks, to 3.</summary>
        static int Zone(int cylinder) { return cylinder < 17 ? 0 : cylinder < 24 ? 1 : cylinder < 30 ? 2 : 3; }

        /// <summary>Length of the cells at 300 rpm.</summary>
        internal static double CellOf(int cylinder, bool twoSides) { return 3.25 + 0.25 * Zone(twoSides ? cylinder % SideTracks : cylinder); }

        /// <summary>Sectors that are not on a track. Its numbers tell the second side of a 1571.</summary>
        internal static int Missing(Dictionary<int, Sector> best)
        {
            int c = -1; bool more = false;
            foreach (Sector s in best.Values) { if (c < 0) c = s.C; more |= s.R > 16; }
            return Math.Max(0, SectorsOf(c, c >= SideTracks + 7 || c >= SideTracks && more) - best.Count);
        }

        internal static TrackAnalysis Analyse(FluxStream s)
        {
            TrackAnalysis a = new TrackAnalysis();
            a.RevolutionMs = s.RevolutionMs; a.IndexTime = s.IndexTime;
            a.CellUs = FindCell(s);
            if (a.CellUs == 0) return a;
            List<byte> cells = new List<byte>(s.Flux.Length * 2); List<double> time = new List<double>(s.Flux.Length * 2);
            ToCells(s, a.CellUs, cells, time);
            Sector last = null;
            int ones = 0;
            for (int i = 0; i + HeaderGcr * 8 <= cells.Count; i++)
            {
                if (cells[i] != 0) { ones++; continue; }
                bool mark = ones >= Sync;
                ones = 0;
                if (!mark) continue;
                bool ok;
                int kind = Decode(cells, i, 1, out ok)[0];
                if (!ok) continue;
                if (kind == HeaderMark)
                {
                    byte[] h = Decode(cells, i, 8, out ok);
                    if (!ok || h[3] < 1 || h[3] > 84) continue;
                    last = new Sector();
                    last.C = h[3] - 1; last.R = h[2]; last.N = 1; last.Id = h[5] << 8 | h[4];
                    last.HeaderOk = h[1] == (h[2] ^ h[3] ^ h[4] ^ h[5]);
                    foreach (double ix in s.IndexTime) if (ix <= time[i]) last.Revolution++;
                    last.Start = time[i]; last.End = time[i + HeaderGcr * 8 - 1];
                    a.C64 |= last.HeaderOk;
                    a.Sectors.Add(last);
                }
                else if (kind == DataMark && last != null && last.Data == null)
                {
                    if (i + DataGcr * 8 > cells.Count) break; // cut by the end of the capture: not a disk error
                    byte[] d = Decode(cells, i, 2 + SectorBytes, out ok);
                    last.End = time[i + DataGcr * 8 - 1];
                    last.Data = new byte[SectorBytes];
                    Array.Copy(d, 1, last.Data, 0, SectorBytes);
                    int sum = 0;
                    for (int k = 1; k <= SectorBytes + 1; k++) sum ^= d[k];
                    last.DataOk = ok && sum == 0;
                }
            }
            if (!a.C64) a.Sectors.Clear();
            return a;
        }

        /// <summary>
        /// Like Mfm.ToCells, without the false pulses of the drive. In three cells without pulses, the longest time of these disks, the drives
        /// made for PC disks often hear two pulses, half a cell from each other: too near to be true. The three intervals become one again.
        /// </summary>
        internal static void ToCells(FluxStream s, double cellUs, List<byte> cells, List<double> time)
        {
            int pairs;
            FluxStream clean = new FluxStream();
            clean.Flux = RealPulses(s.Flux, cellUs, out pairs); clean.IndexTime = s.IndexTime;
            Mfm.ToCells(clean, cellUs, cells, time);
        }

        /// <summary>The intervals without the false pulses, which come in pairs.</summary>
        static int[] RealPulses(int[] all, double cellUs, out int pairs)
        {
            double cell = cellUs * FluxStream.TicksPerUs;
            List<int> flux = new List<int>(all.Length);
            pairs = 0;
            for (int i = 0; i < all.Length; i++)
            {
                int f = all[i];
                if (f < cell * 0.75 && flux.Count > 0 && i + 1 < all.Length)
                {
                    double sum = (flux[flux.Count - 1] + (double)f + all[i + 1]) / cell;
                    if (sum > 2.6 && sum < 3.4) { flux[flux.Count - 1] += f + all[++i]; pairs++; continue; }
                }
                flux.Add(f);
            }
            return flux.ToArray();
        }

        /// <summary>
        /// The drives of the C64 have one head, and to use the second side the disk is turned over by hand. A drive with two heads can read it without
        /// turning the disk, but backwards, and its upper head is 8 cylinders of 80 nearer to the centre: the first 4 tracks are out of its reach.
        /// </summary>
        internal const int Hidden = 8;

        /// <summary>A dump of a C64 disk made ready for DTC.</summary>
        internal sealed class Ready
        {
            public bool Made;           // false: nothing to change, and nothing was written
            public bool Turned;         // the second side, as the side 0 of a disk that was turned over
            public int Last = -1;       // the last cylinder with a track of its own: what comes after is the same track, or nothing
            public string Report = "";
        }

        /// <summary>
        /// DTC takes the false pulses for data, in the images that it creates and in the disks that it writes. Copies the dump of a C64 disk
        /// without them to output. For an image the second side is also turned, when side is 1 or there is no other.
        /// </summary>
        internal static Ready Clean(string folder, string output, bool forImage, int side = -1)
        {
            Ready r = new Ready();
            SortedDictionary<int, string> files = DiskConvert.FindTracks(folder);
            bool[] found = new bool[2];
            int[] seen = new int[2];
            foreach (KeyValuePair<int, string> f in files)
            {
                int h = f.Key % 2;
                if (f.Key / 2 % 2 != 0 || found[h] || ++seen[h] > 4) continue;
                TrackAnalysis a = Mfm.Analyse(FluxStream.Load(f.Value));
                found[h] = a.C64 && (h == 0 || a.Turned);
            }
            if (!forImage && !found[0] && !found[1]) return r;
            bool turn = r.Turned = forImage && found[1] && (side == 1 || !found[0]);

            SortedDictionary<int, byte[]> changed = new SortedDictionary<int, byte[]>();
            int total = 0;
            ParallelOptions few = new ParallelOptions();
            few.MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1));
            try
            {
                Parallel.ForEach(files, few, delegate(KeyValuePair<int, string> f)
                {
                    if (turn && f.Key % 2 == 0) return;
                    FluxStream s = FluxStream.Load(f.Value);
                    TrackAnalysis a = Mfm.Analyse(s);
                    double cell = a.C64 ? a.CellUs : a.Best().Count > 0 ? 0 : FindCell(s); // a track of its own format too
                    int pairs = 0, cylinder = f.Key / 2 + (turn ? Hidden : 0);
                    if (cell > 0) s.Flux = RealPulses(s.Flux, cell, out pairs);
                    if (s.Turned != turn) s.Turn(); // a disk is written as it was read
                    byte[] file = turn || pairs > 0 ? FluxStream.Build(s.Flux, s.IndexTime) : null;
                    lock (changed)
                    {
                        if (file != null) changed[f.Key] = file;
                        total += pairs;
                        if (a.C64 && (turn || f.Key % 2 == 0)) foreach (Sector x in a.Best().Values) if (x.C * 2 == cylinder) r.Last = Math.Max(r.Last, cylinder);
                    }
                });
            }
            catch (AggregateException e) { throw e.GetBaseException(); }
            if (changed.Count == 0) return r;
            r.Made = true;
            Directory.CreateDirectory(output);
            foreach (KeyValuePair<int, string> f in files)
            {
                int cylinder = f.Key / 2 + (turn ? Hidden : 0);
                if (turn && (f.Key % 2 == 0 || cylinder > 83)) continue;
                string to = Path.Combine(output, string.Format("track{0:00}.{1}.raw", cylinder, turn ? 0 : f.Key % 2));
                if (changed.ContainsKey(f.Key)) File.WriteAllBytes(to, changed[f.Key]); else File.Copy(f.Value, to);
            }
            if (turn) r.Report = "Second side of the disk, read without turning it: the image has the tracks from 5, because 1 to 4 cannot be reached.";
            if (total > 0) r.Report += (r.Report == "" ? "" : "\r\n") + "Removed " + total + " pairs of false pulses of the drive (the RAW files are not changed).";
            return r;
        }

        /// <summary>
        /// The one of the four cells that suits the intervals, which are of one, two or three of them; 0 when none does. The shortest interval
        /// alone does not tell: it is rare in the sectors that were never used.
        /// </summary>
        static double FindCell(FluxStream s)
        {
            double turn = s.RevolutionMs, scale = turn > 0 ? turn / 200 : 1, best = 0, least = 0.16; // noise gives 0.25
            for (int zone = 0; zone < 4; zone++)
            {
                double cell = (3.25 + 0.25 * zone) * scale * FluxStream.TicksPerUs, away = 0;
                int n = 0;
                foreach (int f in s.Flux)
                {
                    double x = f / cell;
                    if (x < 0.5 || x > 3.5) continue;
                    away += Math.Abs(x - Math.Round(x)); n++;
                }
                if (n > 1000 && n > s.Flux.Length / 2 && away / n < least) { least = away / n; best = cell / FluxStream.TicksPerUs; }
            }
            return best;
        }

        /// <summary>Bytes of 10 cells. ok is false when one has no meaning, and is then 0.</summary>
        internal static byte[] Decode(List<byte> cells, int p, int count, out bool ok)
        {
            byte[] r = new byte[count];
            ok = p >= 0 && p + count * 10 <= cells.Count;
            for (int i = 0; ok ? i < count : i < count && p >= 0 && p + i * 10 + 10 <= cells.Count; i++)
            {
                int high = Array.IndexOf(Gcr, (int)Mfm.Bits(cells, p + i * 10, 5)), low = Array.IndexOf(Gcr, (int)Mfm.Bits(cells, p + i * 10 + 5, 5));
                if (high < 0 || low < 0) ok = false; else r[i] = (byte)(high << 4 | low);
            }
            return r;
        }

        internal const string Vmax = "V-MAX!";
        internal const int VmaxTrack = 19; // from 0

        /// <summary>
        /// The protection that wrote this track, null when it is not one of the two that can be told for sure. V-MAX! (versions 2 to 4) fills a part
        /// of track 20 with the byte 5A: the caller must look at the number of the track, because other disks can have it elsewhere. RapidLok has its own marks after the sync, 75 for the headers and 6B for the data. Checked on 800 images
        /// of originals: never found on the disks of another protection.
        /// </summary>
        internal static string Scheme(FluxStream s)
        {
            double cell = FindCell(s);
            if (cell == 0) return null;
            List<byte> cells = new List<byte>(s.Flux.Length * 2);
            ToCells(s, cell, cells, new List<double>(s.Flux.Length * 2));
            int[] run = new int[8]; // bytes 5A in a row, for each of the 8 ways to divide the cells in bytes
            int ones = 0, headers = 0, data = 0;
            uint last = 0;
            bool loader = false;
            for (int i = 0; i < cells.Count; i++)
            {
                last = last << 1 | cells[i];
                run[i & 7] = (last & 0xFF) == 0x5A ? run[i & 7] + 1 : 0;
                loader |= run[i & 7] >= 16;
                if (cells[i] != 0) { ones++; continue; }
                if (ones >= Sync && i + 16 <= cells.Count)
                {
                    int mark = 0;
                    for (int k = 0; k < 16; k++) mark = mark << 1 | cells[i + k];
                    if (mark == 0x7592 || mark == 0x7593) headers++; // the first bits of its second byte are always the same
                    else if (mark >> 8 == 0x6B) data++;
                }
                ones = 0;
            }
            int turns = Math.Max(1, s.IndexTime.Length - 1);
            return headers >= 3 * turns && data >= 3 * turns ? "RapidLok" : loader ? Vmax : null;
        }

        /// <summary>A track with nothing but ones: the drive waits for the end of the sync mark and stops there.</summary>
        internal static bool OnlySync(FluxStream s)
        {
            double cell = Mac.FindCell(s) * FluxStream.TicksPerUs; // one length only, which FindCell cannot place
            if (cell == 0 || s.Flux.Length < 10000) return false;
            int n = 0;
            foreach (int f in s.Flux) if (f < cell * 1.5) n++;
            return n > s.Flux.Length * 0.98;
        }

        /// <summary>Tells a G64 image by its name.</summary>
        internal static bool IsG64(string path) { return Path.GetExtension(path).ToLowerInvariant() == ".g64"; }

        /// <summary>
        /// The tracks of a G64 image, with the half tracks: the cylinders are those of an 80-track drive, as in the dumps.
        /// </summary>
        internal static CellDisk LoadG64(byte[] b)
        {
            const int Halves = 84, Table = 12;
            string id = b.Length < Table ? "" : Encoding.ASCII.GetString(b, 0, 8);
            if (id != "GCR-1541" && id != "GCR-1571") throw new InvalidDataException("This is not a G64 image.");
            int count = b[9];
            if (b.Length < Table + count * 8) throw new InvalidDataException("This G64 image is cut.");
            CellDisk d = new CellDisk(Halves, count > Halves ? 2 : 1);
            for (int i = 0; i < count && i < Halves * 2; i++)
            {
                uint at = BitConverter.ToUInt32(b, Table + i * 4), speed = BitConverter.ToUInt32(b, Table + (count + i) * 4);
                if (at == 0) continue;
                int length = at + 2 <= b.Length ? b[at] | b[at + 1] << 8 : 0;
                if (length == 0 || at + 2 + length > b.Length) throw new InvalidDataException("This G64 image is damaged or cut at track " + Name(i % Halves) + ".");
                CellTrack t = new CellTrack();
                t.Cells = new byte[length * 8];
                for (int k = 0; k < t.Cells.Length; k++) t.Cells[k] = (byte)(b[at + 2 + k / 8] >> 7 - k % 8 & 1);
                t.CellUs = speed < 4 ? CellAt(speed) : 3.25;
                if (speed >= 4)
                {
                    // Two bits for the speed of every byte.
                    if (speed + (length + 3) / 4 > b.Length) throw new InvalidDataException("This G64 image is damaged or cut at track " + Name(i % Halves) + ".");
                    t.Widths = new float[t.Cells.Length];
                    for (int k = 0; k < t.Cells.Length; k++) t.Widths[k] = (float)(CellAt((uint)(b[speed + k / 32] >> 6 - k / 8 % 4 * 2 & 3)) / t.CellUs);
                }
                d.Tracks[i % Halves, i / Halves] = t;
            }
            return d;
        }

        static double CellAt(uint speed) { return 4 - 0.25 * speed; }
        static string Name(int half) { return half / 2 + 1 + (half % 2 == 1 ? ".5" : ""); }

        /// <summary>Tracks of a D64 or D71 image, 0 when this is something else. After the sectors there can be a byte for each one, with its error.</summary>
        internal static int ImageTracks(int bytes)
        {
            foreach (int tracks in new int[] { 35, 40, 42, 70 })
            {
                int sectors = Before(tracks + 1, tracks == 70);
                if (bytes == sectors * SectorBytes || bytes == sectors * (SectorBytes + 1)) return tracks;
            }
            return 0;
        }

        /// <summary>Sectors before a track, which counts from 1.</summary>
        internal static int Before(int track, bool twoSides)
        {
            int n = 0;
            for (int t = 1; t < track; t++) n += SectorsOf(t - 1, twoSides);
            return n;
        }
    }

    /// <summary>File system of the disks of the Commodore 64 and 128. A file is a chain: every sector tells the next one.</summary>
    public sealed class CbmVolume : Volume
    {
        const int DirTrack = 18, EntryBytes = 32, Content = 254;
        static readonly string[] Types = { ".del", ".seq", ".prg", ".usr", ".rel" };

        sealed class Chain
        {
            public readonly List<int> Sectors = new List<int>(); // track * 256 + sector
            public int LastBytes = Content;
            public bool Whole, Loop;
        }

        readonly DiskSource disk;
        readonly Dictionary<DiskFile, Chain> chains = new Dictionary<DiskFile, Chain>();
        readonly bool turned, twoSides;
        readonly int tracks;

        public override int KBytes { get { return C64.Before((twoSides ? 70 : 35) + 1, twoSides) / 4; } }
        public override int CodePage { get { return 28591; } }
        public override string Kind { get { return twoSides ? "Commodore 1571" : turned ? "Commodore 1541 (without tracks 1 to 4)" : "Commodore 1541"; } }

        public CbmVolume(DiskSource d)
        {
            disk = d;
            bool ok;
            tracks = d.IsImage ? C64.ImageTracks(d.ImageBytes) : 42;
            byte[] map = Sector(DirTrack, 0, out ok);
            twoSides = tracks == 70 || !d.IsImage && ok && (map[3] & 0x80) != 0 && d.HasC64Side; turned = d.IsTurned;
            if (twoSides) tracks = 70;
            if (ok)
            {
                Label = Text(map, 0x90, 16);
                for (int t = 1; t <= C64.SideTracks; t++)
                {
                    if (t != DirTrack) FreeBytes += Math.Min((int)map[t * 4], C64.SectorsOf(t - 1)) * Content;
                    if (twoSides && t != DirTrack) FreeBytes += Math.Min((int)map[0xDC + t], C64.SectorsOf(t - 1)) * Content;
                }
            }
            else TableDamaged = true;

            HashSet<int> seen = new HashSet<int>();
            int track = DirTrack, sector = 1, read = 0;
            while (track != 0)
            {
                if (!Exists(track, sector) || !seen.Add(track << 8 | sector)) { DamagedFolders++; break; }
                byte[] b = Sector(track, sector, out ok);
                if (b == null) { DamagedFolders++; break; }
                if (ok) read++; else DamagedFolders++;
                for (int i = 0; i < b.Length; i += EntryBytes) AddFile(b, i);
                if (!ok) break; // the next one cannot be trusted
                track = b[0]; sector = b[1];
            }
            if (!d.Live && read == 0) throw new InvalidDataException("This Commodore disk has no readable directory: many originals have their own.");
        }

        void AddFile(byte[] b, int i)
        {
            int type = b[i + 2] & 15, track = b[i + 3], sector = b[i + 4];
            if (b[i + 2] == 0 || type >= Types.Length || !Exists(track, sector)) return; // empty, or only a text in the list
            DiskFile f = new DiskFile();
            f.Path = SafeName(Text(b, i + 5, 16)) + Types[type];
            f.Cluster = track << 8 | sector;
            f.Size = (b[i + 30] | b[i + 31] << 8) * Content;
            if (b[i + 23] == 1 && b[i + 24] > 0) parts.Add(f);
            if (!disk.Live) { Chain c = Follow(f); f.Size = Length(c); }
            Files.Add(f);
        }

        readonly HashSet<DiskFile> parts = new HashSet<DiskFile>(); // of GEOS, made of many chains

        static int Length(Chain c) { return c.Sectors.Count == 0 ? 0 : (c.Sectors.Count - 1) * Content + c.LastBytes; }

        bool Exists(int track, int sector) { return track > 0 && track <= tracks && sector < C64.SectorsOf(track - 1, twoSides); }

        byte[] Sector(int track, int sector, out bool ok)
        {
            bool second = twoSides && track > C64.SideTracks;
            return disk.Read(track - 1 - (second ? C64.SideTracks : 0), second ? 1 : 0, sector, (C64.Before(track, twoSides) + sector) * C64.SectorBytes, C64.SectorBytes, true, out ok);
        }

        Chain Follow(DiskFile f)
        {
            Chain c;
            if (chains.TryGetValue(f, out c) && c.Whole) return c;
            chains[f] = c = new Chain();
            HashSet<int> seen = new HashSet<int>();
            int track = f.Cluster >> 8, sector = f.Cluster & 255;
            while (true)
            {
                if (!Exists(track, sector) || !seen.Add(track << 8 | sector)) { c.Loop = true; return c; }
                c.Sectors.Add(track << 8 | sector);
                bool ok;
                byte[] b = Sector(track, sector, out ok);
                if (!ok) return c;
                if (b[0] == 0) { c.LastBytes = Math.Max(0, b[1] - 1); c.Whole = true; return c; }
                track = b[0]; sector = b[1];
            }
        }

        public override byte[] ReadFile(DiskFile f)
        {
            Chain c;
            // When only the places are asked for, there is nothing to follow.
            if (disk.Located == null || !chains.TryGetValue(f, out c)) c = disk.Located == null ? Follow(f) : new Chain();
            byte[] r = new byte[Length(c)];
            bool bad = false;
            for (int i = 0; i < c.Sectors.Count; i++)
            {
                bool ok;
                byte[] b = Sector(c.Sectors[i] >> 8, c.Sectors[i] & 255, out ok);
                bad |= !ok;
                if (b != null) Array.Copy(b, 2, r, i * Content, Math.Min(Content, r.Length - i * Content));
            }
            // The chain stops at the first sector that cannot be read.
            f.OutOfReach = bad && turned && c.Sectors[c.Sectors.Count - 1] >> 8 <= C64.Hidden / 2;
            f.Problem = f.OutOfReach ? "incomplete: it uses the tracks 1 to 4, out of the reach of the head" : bad ? "a damaged sector: the rest of the file cannot be found" : c.Loop ? "its sectors do not end" : parts.Contains(f) ? "a GEOS file in many parts: only the list of them is extracted" : "";
            f.Damaged = f.Problem != "";
            return r;
        }

        /// <summary>A name ends where the filling begins. The letters are those of the first character set.</summary>
        static string Text(byte[] b, int at, int count)
        {
            StringBuilder s = new StringBuilder();
            for (int i = at; i < at + count && b[i] != 0xA0; i++)
            {
                int c = b[i];
                s.Append(c >= 0xC1 && c <= 0xDA ? (char)(c - 0x60) : c >= 0x20 && c < 0x5B || c == 0x5B || c == 0x5D ? (char)c : '_');
            }
            return s.ToString().Trim();
        }
    }
}
