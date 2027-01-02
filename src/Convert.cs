// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace KryoFluxGui
{
    /// <summary>One disk side of cells, ready to be written as stream or HFE.</summary>
    public sealed class CellTrack
    {
        public const byte WeakPulse = 2;    // in Cells: a pulse half a cell early, that can be read in two ways
        public byte[] Cells;
        public double CellUs;
        public float[] Widths;              // relative width of every cell, null when they are all the same
    }

    public sealed class CellDisk
    {
        public int Cylinders, Heads;
        public CellTrack[,] Tracks;

        public CellDisk(int cylinders, int heads)
        {
            Cylinders = cylinders; Heads = heads;
            Tracks = new CellTrack[cylinders, heads];
        }
    }

    public sealed class Geometry
    {
        public int Cylinders, Heads, Sectors, TrackBytes, SectorBytes = 512, FirstSector = 1;
        public double CellUs;

        /// <summary>PC-98, X68000 and FM Towns: 77 cylinders, 2 sides, 8 sectors of 1024 bytes at 360 rpm.</summary>
        public const int Pc98Bytes = 77 * 2 * 8 * 1024;
        /// <summary>The same disk when DTC saved 80 cylinders.</summary>
        public const int Pc98LongBytes = 80 * 2 * 8 * 1024;

        /// <summary>Size of the first 80 cylinders of an Amiga image that has 81 to 84 of them, 0 for any other size.</summary>
        public static int LongAmiga(long size)
        {
            foreach (int cylinder in new int[] { 2 * 11 * 512, 2 * 22 * 512 })
                if (size % cylinder == 0 && size > 80 * cylinder && size <= 84 * cylinder) return 80 * cylinder;
            return 0;
        }

        /// <summary>
        /// Acorn Archimedes images share the .adf extension with the Amiga ones: only the size tells them apart.
        /// Null when the file is something else.
        /// </summary>
        public static Geometry Archimedes(string path, long size)
        {
            if (!path.EndsWith(".adf", StringComparison.OrdinalIgnoreCase) || size != 800 * 1024 && size != 1600 * 1024) return null;
            bool hd = size == 1600 * 1024;
            Geometry g = new Geometry();
            g.Cylinders = 80; g.Heads = 2; g.Sectors = hd ? 10 : 5; g.SectorBytes = 1024; g.FirstSector = 0;
            g.TrackBytes = hd ? 12500 : 6250; g.CellUs = hd ? 1 : 2;
            return g;
        }

        /// <summary>Images of Akai and Ensoniq disks, which have the size of others: the content tells. Null when the file is something else.</summary>
        internal static Geometry Sampler(byte[] b) { int akai = AkaiVolume.Blocks(b); return Sampler(akai, akai > 0 ? 0 : EnsoniqVolume.Blocks(b)); }

        /// <summary>The same from track 0 of a disk.</summary>
        internal static Geometry Sampler(TrackAnalysis a) { int akai = AkaiVolume.Blocks(a); return Sampler(akai, akai > 0 ? 0 : EnsoniqVolume.Blocks(a)); }

        static Geometry Sampler(int akai, int ensoniq)
        {
            return akai > 0 ? AkaiVolume.GeometryOf(akai) : ensoniq > 0 ? EnsoniqVolume.GeometryOf(ensoniq) : null;
        }

        /// <summary>A disk of double or high density with sectors of 512 bytes.</summary>
        internal static Geometry Sectors512(int cylinders, int heads, int sectors)
        {
            bool hd = sectors > 11;
            Geometry g = new Geometry();
            g.Cylinders = cylinders; g.Heads = heads; g.Sectors = sectors; g.TrackBytes = hd ? 12500 : 6250; g.CellUs = hd ? 1 : 2;
            // The eleventh sector of some Atari disks does not fit without slightly shorter cells.
            if (sectors == 11) { g.TrackBytes = 6375; g.CellUs = 1.96; }
            return g;
        }

        /// <summary>Atari ST disks with more cylinders or sectors than usual: the boot sector tells. Null when it does not describe the whole image.</summary>
        internal static Geometry FromBoot(byte[] b)
        {
            if (b.Length < 1024 || b.Length % 512 != 0 || BitConverter.ToUInt16(b, 11) != 512 || BitConverter.ToUInt16(b, 19) != b.Length / 512) return null;
            int sectors = BitConverter.ToUInt16(b, 24), heads = BitConverter.ToUInt16(b, 26);
            if (sectors < 9 || sectors > 11 || heads < 1 || heads > 2 || b.Length / 512 % (sectors * heads) != 0) return null;
            int cylinders = b.Length / 512 / (sectors * heads);
            return cylinders < 70 || cylinders > 84 ? null : Sectors512(cylinders, heads, sectors);
        }

        /// <summary>Raw sector images accepted for conversion, recognised by size. Null when unknown.</summary>
        public static Geometry FromSize(long size)
        {
            if (size == Pc98Bytes)
            {
                Geometry p = new Geometry();
                p.Cylinders = 77; p.Heads = 2; p.Sectors = 8; p.SectorBytes = 1024; p.TrackBytes = 10416; p.CellUs = 1;
                return p;
            }
            int[][] known = {
                // KB, cylinders, heads, sectors, bytes per track, cell in ns
                new int[] { 160, 40, 1, 8, 6250, 2000 },   new int[] { 180, 40, 1, 9, 6250, 2000 },
                new int[] { 320, 40, 2, 8, 6250, 2000 },   new int[] { 360, 40, 2, 9, 6250, 2000 },
                new int[] { 640, 80, 2, 8, 6250, 2000 },   new int[] { 720, 80, 2, 9, 6250, 2000 },
                new int[] { 800, 80, 2, 10, 6250, 2000 },  new int[] { 1200, 80, 2, 15, 10416, 1000 },
                new int[] { 1440, 80, 2, 18, 12500, 1000 }, new int[] { 1680, 80, 2, 21, 12500, 1000 } };
            foreach (int[] k in known)
                if (size == k[0] * 1024L)
                {
                    Geometry g = new Geometry();
                    g.Cylinders = k[1]; g.Heads = k[2]; g.Sectors = k[3]; g.TrackBytes = k[4]; g.CellUs = k[5] / 1000.0;
                    return g;
                }
            return null;
        }
    }

    public static class DiskConvert
    {
        static readonly Regex TrackName = new Regex(@"^(.*?)(\d\d)\.([01])\.raw$", RegexOptions.IgnoreCase);

        /// <summary>Stream files of a dump, keyed by physical track * 2 + side.</summary>
        public static SortedDictionary<int, string> FindTracks(string folder)
        {
            SortedDictionary<int, string> d = new SortedDictionary<int, string>();
            string prefix = null;
            string[] files = Directory.GetFiles(folder, "*.raw");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                Match m = TrackName.Match(Path.GetFileName(f));
                if (!m.Success) continue;
                if (prefix == null) prefix = m.Groups[1].Value;
                if (!string.Equals(prefix, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The folder contains more than one dump: " + folder);
                d[int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 2 + int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)] = f;
            }
            return d;
        }

        internal const string LongImage = "This PC-98 or X68000 image has 80 cylinders instead of 77: use Trim in the Write page.";

        /// <summary>
        /// Cylinders and sides of a BBC ADFS image. An image can hold less than its disk, whose size is in the free space map:
        /// one side of a disk with two, or the first 40 tracks of one with 80.
        /// </summary>
        internal static Geometry BbcGeometry(byte[] b)
        {
            Geometry g = new Geometry();
            g.Heads = b.Length > 327680 ? 2 : 1;
            g.Cylinders = b.Length > 163840 || BbcSectors(b) > 640 ? 80 : 40;
            g.Sectors = 16; g.SectorBytes = 256; g.FirstSector = 0; g.TrackBytes = 6250; g.CellUs = 2;
            return g;
        }

        /// <summary>Sectors of the disk from the free space map, in sector 0.</summary>
        internal static int BbcSectors(byte[] b) { return b[252] | b[253] << 8 | b[254] << 16; }

        static CellDisk LoadBbc(string path, byte[] b)
        {
            Geometry g = BbcGeometry(b);
            bool linear = false;
            if (g.Heads == 2)
                try { linear = AdfsVolume.OpenBbc(DiskSource.Open(path)).Linear; }
                catch (InvalidDataException) { } // no files: the usual order
            const int track = 16 * 256;
            Array.Resize(ref b, g.Cylinders * g.Heads * track); // short images lack the last tracks
            CellDisk d = new CellDisk(g.Cylinders, g.Heads);
            for (int c = 0; c < g.Cylinders; c++)
                for (int h = 0; h < g.Heads; h++)
                {
                    CellTrack t = new CellTrack();
                    t.CellUs = g.CellUs;
                    t.Cells = Mfm.EncodeTrack(c, h, 16, 256, b, (linear ? h * 80 + c : c * g.Heads + h) * track, g.TrackBytes, 0);
                    d.Tracks[c, h] = t;
                }
            return d;
        }

        static CellDisk LoadDfs(byte[] b, int sides)
        {
            Geometry g = DfsVolume.GeometryOf(b, sides);
            const int track = 10 * 256;
            byte[] full = new byte[g.Cylinders * sides * track];
            if (b.Length > full.Length) throw new InvalidDataException(string.Format("Unsupported image size: {0} bytes", b.Length));
            for (int i = b.Length; i < full.Length; i++) full[i] = 0xE5; // what a new disk contains
            b.CopyTo(full, 0);
            CellDisk d = new CellDisk(g.Cylinders, sides);
            for (int c = 0; c < g.Cylinders; c++)
                for (int h = 0; h < sides; h++)
                {
                    CellTrack t = new CellTrack();
                    t.CellUs = g.CellUs;
                    t.Cells = Mfm.EncodeFmTrack(c, 0, 10, 256, full, (c * sides + h) * track, g.TrackBytes); // each side is a disk of its own
                    d.Tracks[c, h] = t;
                }
            return d;
        }

        /// <summary>Sides that an image with this name must have, 0 when the name does not tell: those of BBC DFS disks.</summary>
        internal static int SidesFor(string output)
        {
            string ext = Path.GetExtension(output).ToLowerInvariant();
            return ext == ".ssd" ? 1 : ext == ".dsd" ? 2 : 0;
        }

        public static CellDisk LoadImg(string path)
        {
            string note;
            byte[] b = File.ReadAllBytes(path);
            if (TrDosVolume.IsImage(path, b)) return TrDosVolume.LoadImage(b);
            Geometry sampler = Geometry.Sampler(b);
            if (sampler != null) return LoadPlain(b, sampler);
            // Some have the size of a PC or Macintosh image.
            if (DiskSource.IsBbcAdfsImage(b)) return LoadBbc(path, b);
            int dfs = DfsVolume.Sides(b, path);
            if (dfs > 0) return LoadDfs(b, dfs);
            byte[] apple = AppleII.Sectors(path, b, out note);
            if (apple != null) return Mac.Load(apple, AppleII.Order);
            if (Mac.IsImage(b)) return Mac.Load(b);
            Geometry g = PlainGeometry(path, out b, out note);
            if (b.Length == Geometry.Pc98LongBytes) throw new InvalidDataException(LongImage);
            if (g == null) throw new InvalidDataException(string.Format("Unsupported image size: {0} bytes", b.Length));
            return LoadPlain(b, g);
        }

        /// <summary>The sectors of an image and their geometry, null when it is unknown.</summary>
        internal static Geometry PlainGeometry(string path, out byte[] b, out string note)
        {
            b = ImageConvert.ReadSectors(path, out note);
            if (Msa.Is(path)) return Msa.GeometryOf(File.ReadAllBytes(path));
            Geometry g = Geometry.Archimedes(path, b.Length) ?? Geometry.FromSize(b.Length) ?? Geometry.FromBoot(b);
            // 360K and 320K images are also those of 80-track disks with one side: the boot sector or the FAT tells.
            if (g != null && g.Cylinders == 40 && g.Heads == 2 && (BitConverter.ToUInt16(b, 11) == 512 && BitConverter.ToUInt16(b, 26) == 1 && BitConverter.ToUInt16(b, 24) == g.Sectors
                && BitConverter.ToUInt16(b, 19) == b.Length / 512 || b[512] == (g.Sectors == 9 ? 0xF8 : 0xFA) && b[513] == 0xFF && b[514] == 0xFF)) { g.Cylinders = 80; g.Heads = 1; }
            return g;
        }

        static CellDisk LoadPlain(byte[] b, Geometry g)
        {
            CellDisk d = new CellDisk(g.Cylinders, g.Heads);
            for (int c = 0; c < g.Cylinders; c++)
                for (int h = 0; h < g.Heads; h++)
                {
                    CellTrack t = new CellTrack();
                    t.CellUs = g.CellUs;
                    t.Cells = Mfm.EncodeTrack(c, h, g.Sectors, g.SectorBytes, b, (c * g.Heads + h) * g.Sectors * g.SectorBytes, g.TrackBytes, g.FirstSector);
                    d.Tracks[c, h] = t;
                }
            return d;
        }

        public static CellDisk LoadHfe(string path)
        {
            byte[] b = File.ReadAllBytes(path);
            bool v3 = HfeV3.Is(b);
            if (!v3 && (b.Length < 1024 || System.Text.Encoding.ASCII.GetString(b, 0, 8) != "HXCPICFE"))
                throw new InvalidDataException("Not an HFE file");
            // Version 2 has the same signature, but its tracks also contain commands for the emulator.
            if (b[8] != 0) throw new InvalidDataException("HFE version 2 files are not supported, only versions 1 and 3.");
            int tracks = b[9], sides = b[10], encoding = b[11], rate = BitConverter.ToUInt16(b, 12), list = BitConverter.ToUInt16(b, 18) * 512;
            if (encoding < 0 || encoding > 2 || rate == 0 || sides < 1 || sides > 2)
                throw new InvalidDataException("Unsupported HFE encoding");
            CellDisk d = new CellDisk(tracks, sides);
            for (int c = 0; c < tracks; c++)
            {
                int offset = BitConverter.ToUInt16(b, list + c * 4) * 512, len = BitConverter.ToUInt16(b, list + c * 4 + 2) / 2;
                for (int h = 0; h < sides; h++)
                {
                    byte[] cells = new byte[len * 8], bytes = new byte[len];
                    for (int i = 0; i < len; i++)
                    {
                        int at = offset + i / 256 * 512 + h * 256 + i % 256;
                        if (at >= b.Length) throw new InvalidDataException("Truncated HFE file");
                        bytes[i] = Reverse(b[at]);
                        for (int k = 0; k < 8; k++) cells[i * 8 + k] = (byte)(b[at] >> k & 1);
                    }
                    if (v3) { d.Tracks[c, h] = HfeV3.Decode(bytes); continue; }
                    CellTrack t = new CellTrack();
                    t.CellUs = 500.0 / rate;
                    t.Cells = cells;
                    d.Tracks[c, h] = t;
                }
            }
            return d;
        }

        /// <summary>
        /// Writes a dump folder for DTC. driveRpm 360 squeezes 300 rpm data into the shorter
        /// revolution of a 1.2 MB drive, and 300 stretches 360 rpm data, for 1.2M disks in a 3.5" drive: the
        /// data keeps its place on the disk. Step 2 uses even tracks only, for 40-track disks in 80-track drives.
        /// </summary>
        public static void SaveStreams(CellDisk d, string folder, int driveRpm, int step)
        {
            Directory.CreateDirectory(folder);
            if (Directory.GetFiles(folder, "*.raw").Length > 0)
                throw new IOException("The folder already contains stream files: " + folder);
            for (int c = 0; c < d.Cylinders; c++)
                for (int h = 0; h < d.Heads; h++)
                {
                    CellTrack t = d.Tracks[c, h];
                    if (t == null) continue;
                    double rev = t.Cells.Length * t.CellUs / 1000; // ms
                    double scale = 1;
                    // Nominal lengths only: data already made for 360 rpm stays untouched.
                    if (driveRpm == 360 && rev > 183) scale = 300.0 / 360;
                    if (driveRpm == 300 && rev < 183) scale = 360.0 / 300;
                    if (scale < 1 && t.CellUs < 1.5)
                        throw new InvalidDataException("This high density image does not match the drive speed");
                    File.WriteAllBytes(Path.Combine(folder, string.Format("track{0:00}.{1}.raw", c * step, h)), FluxStream.Build(t.Cells, t.CellUs * scale, 3, t.Widths));
                }
        }

        /// <summary>1 when stream numbers match the cylinders in the sector headers, 2 for double stepped dumps.</summary>
        public static int DetectStep(IDictionary<int, TrackAnalysis> tracks)
        {
            int one = 0, two = 0;
            foreach (KeyValuePair<int, TrackAnalysis> t in tracks)
                foreach (Sector s in t.Value.Best().Values)
                {
                    int phys = t.Key / 2 + (t.Value.Turned ? C64.Hidden : 0);
                    if (phys == 0) continue;
                    if (s.C == phys) one++;
                    else if (s.C * 2 == phys) two++;
                }
            return two > one ? 2 : 1;
        }

        /// <summary>Dump folder(s) to HFE. Extra folders are ignored: a revolution cannot be mixed. Version 3 keeps the weak bits.</summary>
        public static string StreamsToHfe(string folder, string output, bool v3 = false)
        {
            SortedDictionary<int, string> files = FindTracks(folder);
            if (files.Count == 0) throw new InvalidDataException("No stream files in " + folder);
            Dictionary<int, TrackAnalysis> an = new Dictionary<int, TrackAnalysis>();
            Dictionary<int, FluxStream> fl = new Dictionary<int, FluxStream>();
            int heads = 1, maxTrack = 0, single = 0;
            foreach (KeyValuePair<int, string> f in files)
            {
                FluxStream s = FluxStream.Load(f.Value);
                TrackAnalysis a = Mfm.Analyse(s);
                if (a.Amiga) throw new InvalidDataException("This is an Amiga disk: choose the ADF conversion.");
                if (a.Mac) throw new InvalidDataException("This is a Macintosh disk: choose a Macintosh preset.");
                if (a.C64) throw new InvalidDataException("This is a Commodore 64 disk: choose a Commodore 64 preset.");
                an[f.Key] = a; fl[f.Key] = s;
                if (a.GoodCount > 0) single += a.Fm ? 1 : -1;
                if (a.GoodCount > 0) { maxTrack = Math.Max(maxTrack, f.Key / 2); if (f.Key % 2 == 1) heads = 2; }
            }
            int step = DetectStep(an), cyl = maxTrack / step + 1, lost = 0, rate = 0, weak = 0;
            CellDisk d = new CellDisk(cyl, heads);
            for (int c = 0; c < cyl; c++)
                for (int h = 0; h < heads; h++)
                {
                    int key = c * step * 2 + h, good;
                    if (!fl.ContainsKey(key)) continue;
                    byte[] cells = Mfm.BestRevolution(fl[key], an[key], out good);
                    if (cells == null) continue;
                    if (v3) { int w = HfeV3.MarkWeak(fl[key], an[key], cells); weak += w; lost -= w; }
                    lost += an[key].Best().Count - an[key].HeaderOnlyCount - good;
                    int r = an[key].MfmCellUs < 1.33 ? 500 : 250;
                    if (an[key].GoodCount > 0) { if (rate != 0 && rate != r) throw new InvalidDataException("Mixed densities cannot be stored in one HFE"); rate = r; }
                    d.Tracks[c, h] = new CellTrack();
                    d.Tracks[c, h].Cells = cells;
                }
            if (rate == 0) throw new InvalidDataException("No MFM or FM sectors found: only disks with them can become an HFE");
            if (v3) HfeV3.Save(d, rate, output, single > 0); else SaveHfe(d, rate, output, single > 0);
            string msg = string.Format("HFE created: {0} cylinders, {1} side(s).", cyl, heads);
            if (lost > 0) msg += " " + string.Format("Warning: {0} sectors are damaged in the chosen revolution.", lost);
            if (weak > 0) msg += " " + string.Format("Sectors with weak bits, or damaged: {0}. The emulator will change those bits at every revolution.", weak);
            return msg;
        }

        /// <summary>The same byte with the first bit last.</summary>
        public static byte Reverse(byte x)
        {
            int r = 0;
            for (int k = 0; k < 8; k++) r = r << 1 | x >> k & 1;
            return (byte)r;
        }

        /// <summary>The first 1024 bytes of an HFE, still without the list of the tracks.</summary>
        public static byte[] HfeHeader(CellDisk d, int rate, bool fm, string signature)
        {
            byte[] head = new byte[1024];
            for (int i = 0; i < head.Length; i++) head[i] = 0xFF;
            System.Text.Encoding.ASCII.GetBytes(signature).CopyTo(head, 0);
            head[8] = 0; head[9] = (byte)d.Cylinders; head[10] = (byte)d.Heads; head[11] = (byte)(fm ? 2 : 0);
            head[12] = (byte)rate; head[13] = (byte)(rate >> 8); head[14] = head[15] = 0;
            head[16] = (byte)(rate >= 500 ? 1 : 7); // GENERIC_SHUGART_DD / IBMPC_HD
            head[17] = 1; head[18] = 1; head[19] = 0;
            return head;
        }

        /// <summary>fm: the disk is in single density. Its cells are stored like the others, but the header tells it.</summary>
        public static void SaveHfe(CellDisk d, int rate, string output, bool fm = false)
        {
            byte[] head = HfeHeader(d, rate, fm, "HXCPICFE");
            using (MemoryStream body = new MemoryStream())
            {
                int block = 2;
                for (int c = 0; c < d.Cylinders; c++)
                {
                    int len = 0;
                    for (int h = 0; h < d.Heads; h++) if (d.Tracks[c, h] != null) len = Math.Max(len, d.Tracks[c, h].Cells.Length / 8);
                    if (len == 0) len = rate >= 500 ? 25000 : 12500;
                    int blocks = (len + 255) / 256;
                    byte[] t = new byte[blocks * 512];
                    for (int h = 0; h < d.Heads; h++)
                    {
                        if (d.Tracks[c, h] == null) continue;
                        byte[] cells = d.Tracks[c, h].Cells;
                        for (int i = 0; i < blocks * 256 * 8 && i < len * 8; i++)
                        {
                            // The shorter side is completed with gap-like cells (4E pattern, 1001001001010100).
                            int bit = i < cells.Length ? cells[i] : 0x9254 >> (15 - i % 16) & 1;
                            if (bit != 0) t[i / 8 / 256 * 512 + h * 256 + i / 8 % 256] |= (byte)(1 << i % 8);
                        }
                    }
                    BitConverter.GetBytes((ushort)block).CopyTo(head, 512 + c * 4);
                    BitConverter.GetBytes((ushort)(len * 2)).CopyTo(head, 512 + c * 4 + 2);
                    body.Write(t, 0, t.Length);
                    block += blocks;
                }
                using (FileStream f = File.Create(output)) { f.Write(head, 0, head.Length); body.WriteTo(f); }
            }
        }

        /// <summary>
        /// Builds a sector image from one or more dumps of the same disk, using for each sector any
        /// copy with a valid CRC. The report lists what could not be recovered.
        /// </summary>
        public static string StreamsToImg(IList<string> folders, string output, out int missing)
        {
            string msg;
            byte[] img = BuildImg(Analyse(folders), out msg, out missing, SidesFor(output));
            File.WriteAllBytes(output, img);
            return msg;
        }

        /// <summary>The same for an MSA image of an Atari ST disk.</summary>
        public static string StreamsToMsa(IList<string> folders, string output)
        {
            string msg; int missing; Geometry g = new Geometry();
            byte[] img = BuildImg(Analyse(folders), out msg, out missing, 0, g);
            File.WriteAllBytes(output, Msa.Build(img, g));
            return msg;
        }

        /// <summary>The same for a D88 image, which keeps the headers and the state of the sectors.</summary>
        public static string StreamsToD88(IList<string> folders, string output)
        {
            string msg;
            byte[] img = D88.Build(Analyse(folders), Path.GetFileNameWithoutExtension(output), out msg);
            File.WriteAllBytes(output, img);
            return msg;
        }

        /// <summary>The same for an IMD image.</summary>
        public static string StreamsToImd(IList<string> folders, string output)
        {
            string msg, name = Path.GetFileNameWithoutExtension(output);
            byte[] img = Imd.Build(D88.Parse(D88.Build(Analyse(folders), name, out msg)), name, out msg);
            File.WriteAllBytes(output, img);
            return msg;
        }

        /// <summary>The same for a Macintosh disk of 400K (one side) or 800K.</summary>
        public static string StreamsToMac(IList<string> folders, int heads, string output)
        {
            string msg; int missing;
            byte[] img = Mac.BuildImage(Analyse(folders), heads, out msg, out missing);
            File.WriteAllBytes(output, img);
            return msg;
        }

        /// <summary>The same for an Apple II disk of 800K.</summary>
        public static string StreamsTo2mg(IList<string> folders, string output)
        {
            string msg; int missing;
            File.WriteAllBytes(output, AppleII.Build2mg(Mac.BuildImage(Analyse(folders), 2, out msg, out missing)));
            return msg.Replace("Macintosh 800K", "Apple II 800K");
        }

        static IEnumerable<Dictionary<int, TrackAnalysis>> Analyse(IList<string> folders)
        {
            foreach (string folder in folders)
            {
                Dictionary<int, TrackAnalysis> an = new Dictionary<int, TrackAnalysis>();
                foreach (KeyValuePair<int, string> f in FindTracks(folder)) an[f.Key] = Mfm.Analyse(FluxStream.Load(f.Value));
                yield return an;
            }
        }

        /// <summary>wantedSides: only for BBC DFS disks, 0 to look for a catalogue on the second side.</summary>
        internal static byte[] BuildImg(IEnumerable<Dictionary<int, TrackAnalysis>> source, out string msg, out int missing, int wantedSides = 0, Geometry made = null)
        {
            List<Dictionary<int, TrackAnalysis>> readings = new List<Dictionary<int, TrackAnalysis>>(source);
            // A few single density tracks on a double density disk are a protection, and have no place in the image.
            int single = 0;
            foreach (Dictionary<int, TrackAnalysis> an in readings) foreach (TrackAnalysis t in an.Values) if (t.GoodCount > 0) single += t.Fm ? 1 : -1;
            bool fm = single > 0;
            int fmTotal = 0, fmSides = 1;
            if (fm)
                foreach (Dictionary<int, TrackAnalysis> an in readings)
                {
                    TrackAnalysis one, two;
                    an.TryGetValue(0, out one); an.TryGetValue(1, out two);
                    if (DfsVolume.Sides(one, two) == 2) fmSides = 2;
                    fmTotal = Math.Max(fmTotal, Math.Max(DfsVolume.Total(one), wantedSides == 1 ? 0 : DfsVolume.Total(two)));
                }
            if (wantedSides > 0) fmSides = wantedSides;
            Dictionary<int, Sector> all = new Dictionary<int, Sector>();
            Dictionary<int, int> sizes = new Dictionary<int, int>();
            int odd = 0, fromZero = 0;
            Geometry sampler = null;
            foreach (Dictionary<int, TrackAnalysis> an in readings) { TrackAnalysis start; if (sampler == null && an.TryGetValue(0, out start)) sampler = Geometry.Sampler(start); }
            bool ensoniq = sampler != null && sampler.FirstSector == 0;
            foreach (Dictionary<int, TrackAnalysis> an in readings)
            {
                int step = DetectStep(an);
                foreach (KeyValuePair<int, TrackAnalysis> t in an)
                {
                    if (t.Value.Amiga) throw new InvalidDataException("This is an Amiga disk: choose the ADF conversion.");
                    if (t.Value.Mac) throw new InvalidDataException("This is a Macintosh disk: choose a Macintosh preset.");
                    if (t.Value.C64) throw new InvalidDataException("This is a Commodore 64 disk: choose a Commodore 64 preset.");
                    if (t.Key / 2 % step != 0) continue;
                    if (t.Value.Fm != fm) { if (t.Value.Fm && t.Value.GoodCount > 0) odd += t.Value.GoodCount; continue; }
                    foreach (Sector seen in t.Value.Best().Values)
                    {
                        // BBC disks can have any side number in the headers: the drives of the time did not look at it.
                        Sector s = seen.N == 1 && seen.H != t.Key % 2 ? OnSide(seen, t.Key % 2) : seen;
                        int count;
                        sizes.TryGetValue(s.N, out count); sizes[s.N] = count + 1;
                        if (s.R == 0 && s.N == 2 && !ensoniq) fromZero++;
                        if (s.N < 1 || s.N > 3 || s.C != t.Key / 2 / step || s.H != t.Key % 2 || s.R == 0 && s.N == 2 && !ensoniq) { odd++; continue; }
                        Sector old;
                        if (!all.TryGetValue(s.Key, out old) || !old.DataOk && (s.DataOk || old.Data == null)) all[s.Key] = s;
                    }
                }
            }
            int tiny, small, large;
            sizes.TryGetValue(1, out tiny); sizes.TryGetValue(2, out small); sizes.TryGetValue(3, out large);
            int n = tiny > small && tiny > large ? 1 : large > small ? 3 : 2, size = 128 << n;
            foreach (int key in new List<int>(all.Keys)) if ((key & 0xFF) != n) { all.Remove(key); odd++; }
            if (all.Count == 0) throw new InvalidDataException("No standard MFM sectors of 256, 512 or 1024 bytes found");
            int cyl = 0, heads = 1;
            Dictionary<int, int> perTrack = new Dictionary<int, int>();
            foreach (Sector s in all.Values)
            {
                cyl = Math.Max(cyl, s.C + 1); heads = Math.Max(heads, s.H + 1);
                int k = s.C * 2 + s.H, m;
                perTrack.TryGetValue(k, out m); perTrack[k] = Math.Max(m, s.R);
            }
            // Some CP/M computers have 512 byte sectors from 0: the first of every track would be lost.
            if (n == 2 && fromZero * 2 > perTrack.Count * readings.Count) throw new InvalidDataException("The sectors of this disk are numbered from 0, as on some CP/M computers: choose IMD.");
            // Only Acorn and Ensoniq disks number the sectors from 0.
            int zeros = 0;
            foreach (Sector s in all.Values) if (s.R == 0) zeros++;
            int first = zeros * 2 > perTrack.Count ? 0 : 1;
            if (first == 1) foreach (int key in new List<int>(all.Keys)) if ((key >> 8 & 0xFF) == 0) { all.Remove(key); odd++; }
            // The usual highest sector number, so that a protected track does not change the geometry.
            Dictionary<int, int> votes = new Dictionary<int, int>();
            int spt = 0;
            foreach (int m in perTrack.Values) { int v; votes.TryGetValue(m, out v); votes[m] = v + 1; if (spt == 0 || v + 1 > votes[spt]) spt = m; }
            spt += 1 - first;
            int extra = 0;
            if (fm)
            {
                if (n != 1 || first != 0 || spt < 8 || spt > 10) throw new InvalidDataException("Of the single density disks, only those of the BBC with DFS are supported.");
                spt = 10; heads = fmSides;
                cyl = fmTotal > 400 || fmTotal == 0 && cyl > 42 ? 80 : 40;
                foreach (Sector s in all.Values) if ((s.C >= cyl || s.H >= heads) && s.DataOk && !Uniform(s.Data, 0, s.Data.Length)) extra++;
            }
            else if (sampler != null && sampler.SectorBytes == size && sampler.FirstSector == first) { cyl = sampler.Cylinders; heads = sampler.Heads; spt = sampler.Sectors; }
            else if (n == 1)
            {
                Sector map;
                if (first != 0 || spt < 9 || spt > 16) throw new InvalidDataException("Of the disks with sectors of 256 bytes, only those of the BBC with ADFS are supported.");
                // The free space map tells the size of the disk. What is formatted beyond it is not used.
                int total = all.TryGetValue(1, out map) && map.DataOk ? BbcSectors(map.Data) : 0;
                spt = 16;
                if (total > 0 && total <= 1280) heads = 1;
                cyl = total > 640 || total == 0 && cyl > 42 ? 80 : 40;
                foreach (Sector s in all.Values) if ((s.C >= cyl || s.H >= heads) && s.DataOk && !Uniform(s.Data, 0, s.Data.Length)) extra++;
            }
            else if (first == 0)
            {
                // Protected tracks can have more sectors.
                spt = spt >= 10 ? 10 : spt >= 5 ? 5 : spt;
                if (spt < 5) throw new InvalidDataException(string.Format("Disks with {0} sectors of 1024 bytes are not supported", spt));
                cyl = 80; heads = 2;
            }
            else if (n == 3)
            {
                if (spt != 8) throw new InvalidDataException(string.Format("Disks with {0} sectors of 1024 bytes are not supported", spt));
                // The disks end at cylinder 76. What follows is not part of the image, but it must not vanish in silence.
                cyl = 77; heads = 2;
                foreach (Sector s in all.Values) if (s.C >= cyl && s.DataOk && !Uniform(s.Data, 0, s.Data.Length)) extra++;
            }
            else cyl = cyl <= 40 ? 40 : Math.Max(80, cyl);
            byte[] img = new byte[cyl * heads * spt * size];
            for (int i = 0; i < img.Length; i++) img[i] = 0xF6;
            missing = 0;
            List<string> bad = new List<string>();
            foreach (Sector s in all.Values) if (s.R >= first + spt) odd++;
            if (n == 3) foreach (int key in new List<int>(all.Keys)) if (key >> 24 >= cyl) all.Remove(key);
            for (int c = 0; c < cyl; c++)
                for (int h = 0; h < heads; h++)
                    for (int r = first; r < first + spt; r++)
                    {
                        Sector s;
                        all.TryGetValue(c << 24 | h << 16 | r << 8 | n, out s);
                        if (s != null && s.Data != null) Array.Copy(s.Data, 0, img, ((c * heads + h) * spt + r - first) * size, s.Data.Length);
                        if (s == null || !s.DataOk) { missing++; if (bad.Count < 40) bad.Add(string.Format("{0}.{1}/{2}", c, h, r)); }
                    }
            msg = string.Format("Image created: {0} cylinders, {1} side(s), {2} sectors.", cyl, heads, spt);
            if (made != null) { made.Cylinders = cyl; made.Heads = heads; made.Sectors = spt; made.SectorBytes = size; made.FirstSector = first; }
            if (missing > 0) msg += Environment.NewLine + string.Format("Damaged or missing sectors: {0} ({1})", missing, string.Join(", ", bad.ToArray()));
            if (extra > 0) msg += Environment.NewLine + string.Format(n == 1 ? "Warning: {0} sectors with data beyond the size of the image or on the other side were left out." : "Warning: {0} sectors with data after cylinder 76 were left out.", extra);
            if (odd > 0) msg += Environment.NewLine + string.Format("Warning: {0} non-standard sectors (probably a copy protection) cannot be stored in an IMG.", odd);
            return img;
        }

        static Sector OnSide(Sector s, int side)
        {
            Sector r = new Sector();
            r.C = s.C; r.H = side; r.R = s.R; r.N = s.N; r.HeaderOk = s.HeaderOk; r.DataOk = s.DataOk; r.Deleted = s.Deleted; r.Data = s.Data;
            r.Revolution = s.Revolution; r.Start = s.Start; r.End = s.End;
            return r;
        }

        internal static bool Uniform(byte[] b, int at, int length)
        {
            for (int i = 1; i < length; i++) if (b[at + i] != b[at]) return false;
            return true;
        }

        /// <summary>
        /// Length of an image without what is after the end of its disk, 0 when there is nothing to remove: the last 3 cylinders of
        /// a PC-98 or X68000 image, the cylinders after the 80th of an Amiga one, or the tracks that a BBC disk does not have.
        /// </summary>
        public static int TrimTo(string path, byte[] b)
        {
            if (b.Length == Geometry.Pc98LongBytes) return Geometry.Pc98Bytes;
            int size = IsLongAdf(path, b.Length) ? Geometry.LongAmiga(b.Length) : 0;
            // The root block is in the middle of the volume: there it tells that the files use all the cylinders.
            if (size > 0) return !AmigaRoot(b, size / 2) && AmigaRoot(b, b.Length / 2) ? 0 : size;
            if (DiskSource.IsBbcAdfsImage(b)) { if (b.Length <= 327680 && BbcSectors(b) == 640) size = 163840; }
            else
            {
                int sides = DfsVolume.Sides(b, path);
                if (sides > 0) size = DfsVolume.DiskBytes(b, sides);
            }
            return size < b.Length ? size : 0;
        }

        public static bool IsLongAdf(string path, long size)
        {
            return path.EndsWith(".adf", StringComparison.OrdinalIgnoreCase) && Geometry.LongAmiga(size) > 0;
        }

        internal static bool AmigaRoot(byte[] b, int at) { return b[at + 3] == 2 && b[at + 511] == 1; }

        /// <summary>Sectors that a trim removes, and how many of them have data. A sector of equal bytes is empty.</summary>
        public static int TrimmedSectors(string path, out int data)
        {
            byte[] b = File.ReadAllBytes(path);
            int from = TrimTo(path, b), size = b.Length == Geometry.Pc98LongBytes ? 1024 : IsLongAdf(path, b.Length) ? 512 : 256, n = 0;
            data = 0;
            if (from == 0) throw new InvalidDataException("There is nothing to trim: this image is not longer than its disk.");
            for (int i = from; i < b.Length; i += size, n++) if (!Uniform(b, i, Math.Min(size, b.Length - i))) data++;
            return n;
        }

        /// <summary>Saves a copy without what is after the end of the disk. The source is never changed.</summary>
        public static void Trim(string path, string output)
        {
            if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose another name: the original image is not overwritten.");
            byte[] b = File.ReadAllBytes(path);
            int size = TrimTo(path, b);
            if (size == 0) throw new InvalidDataException("There is nothing to trim: this image is not longer than its disk.");
            Array.Resize(ref b, size);
            File.WriteAllBytes(output, b);
        }

        /// <summary>Builds an ADF from one or more dumps of the same Amiga disk, like StreamsToImg.</summary>
        public static string StreamsToAdf(IList<string> folders, string output, out int missing)
        {
            string msg;
            byte[] adf = BuildAdf(Analyse(folders), out msg, out missing);
            File.WriteAllBytes(output, adf);
            return msg;
        }

        internal static byte[] BuildAdf(IEnumerable<Dictionary<int, TrackAnalysis>> readings, out string msg, out int missing)
        {
            Dictionary<int, Sector> all = new Dictionary<int, Sector>();
            int perTrack = 11;
            foreach (Dictionary<int, TrackAnalysis> an in readings)
                foreach (KeyValuePair<int, TrackAnalysis> f in an)
                {
                    TrackAnalysis a = f.Value;
                    if (!a.Amiga) continue;
                    foreach (Sector s in a.Best().Values)
                    {
                        if (s.C * 2 + s.H != f.Key || s.C >= 80) continue;
                        if (s.R >= 11) perTrack = 22;
                        Sector old;
                        if (!all.TryGetValue(s.Key, out old) || !old.DataOk && (s.DataOk || old.Data == null)) all[s.Key] = s;
                    }
                }
            if (all.Count == 0) throw new InvalidDataException("No AmigaDOS sectors found");
            byte[] adf = new byte[160 * perTrack * 512];
            missing = 0;
            List<string> bad = new List<string>();
            for (int t = 0; t < 160; t++)
                for (int r = 0; r < perTrack; r++)
                {
                    Sector s;
                    all.TryGetValue(t / 2 << 24 | t % 2 << 16 | r << 8 | 2, out s);
                    if (s != null && s.Data != null) Array.Copy(s.Data, 0, adf, (t * perTrack + r) * 512, 512);
                    if (s == null || !s.DataOk) { missing++; if (bad.Count < 40) bad.Add(string.Format("{0}.{1}/{2}", t / 2, t % 2, r)); }
                }
            msg = string.Format("ADF created: 80 cylinders, 2 sides, {0} sectors.", perTrack);
            if (missing > 0) msg += Environment.NewLine + string.Format("Damaged or missing sectors: {0} ({1})", missing, string.Join(", ", bad.ToArray()));
            return adf;
        }

        /// <summary>
        /// Compares two dumps sector by sector in a track range (side -1 or 2: both sides);
        /// returns the good sectors of the first that differ in the second.
        /// </summary>
        public static List<string> CompareStreams(string expected, string actual, int start, int end, int side, out int compared)
        {
            compared = 0;
            List<string> diff = new List<string>();
            SortedDictionary<int, string> have = FindTracks(actual);
            foreach (KeyValuePair<int, string> f in FindTracks(expected))
            {
                int t = f.Key / 2;
                if (t < start || t > end || (side == 0 || side == 1) && f.Key % 2 != side) continue;
                Dictionary<int, Sector> want = Mfm.Analyse(FluxStream.Load(f.Value)).Best();
                Dictionary<int, Sector> got = have.ContainsKey(f.Key) ? Mfm.Analyse(FluxStream.Load(have[f.Key])).Best() : new Dictionary<int, Sector>();
                foreach (Sector s in want.Values)
                {
                    if (!s.DataOk) continue;
                    compared++;
                    Sector g;
                    if (!got.TryGetValue(s.Key, out g) || !g.DataOk || !Same(s.Data, g.Data) || s.Tag != null && (g.Tag == null || !Same(s.Tag, g.Tag)))
                        diff.Add(string.Format("{0:00}.{1}/{2}", f.Key / 2, f.Key % 2, s.R));
                }
            }
            return diff;
        }

        /// <summary>The sectors of any known format found on one side of a dump, good or not.</summary>
        public static int CountSectors(string folder, int side, int start, int end)
        {
            int n = 0;
            foreach (KeyValuePair<int, string> f in FindTracks(folder))
                if (f.Key % 2 == side && f.Key / 2 >= start && f.Key / 2 <= end) n += Mfm.Analyse(FluxStream.Load(f.Value)).Best().Count;
            return n;
        }

        static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
