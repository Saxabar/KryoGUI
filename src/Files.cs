// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace KryoFluxGui
{
    /// <summary>
    /// Sectors of a disk, from an image, a dump or a disk still in the drive. Tracks are decoded only when a sector
    /// of them is needed. For a disk in the drive the tracks to read are collected in Wanted and Doubtful.
    /// </summary>
    public sealed class DiskSource
    {
        const int LastCylinder = 83;

        byte[] image;
        CellDisk cells;
        readonly Dictionary<int, List<string>> files = new Dictionary<int, List<string>>();
        readonly Dictionary<int, TrackAnalysis> cache = new Dictionary<int, TrackAnalysis>();
        readonly HashSet<int> done = new HashSet<int>(), retried = new HashSet<int>();
        int step;

        public string Name = "";
        public bool Live;       // the disk is in the drive
        public string Folder;   // dump that grows while a live disk is read

        /// <summary>
        /// While it is set, Read only notes where the sectors are, without data: number of the sectors with their size and
        /// position in an image, by physical track * 2 + side.
        /// </summary>
        public Dictionary<int, SortedDictionary<int, KeyValuePair<int, int>>> Located;

        /// <summary>Physical cylinders of a live disk: never read, and read with errors in a needed sector.</summary>
        public readonly SortedSet<int> Wanted = new SortedSet<int>(), Doubtful = new SortedSet<int>();

        public static DiskSource Open(string path)
        {
            DiskSource s = new DiskSource();
            s.Name = path;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (Directory.Exists(path) || ext == ".raw")
            {
                string folder = Directory.Exists(path) ? path.TrimEnd('\\') : Path.GetDirectoryName(path);
                s.AddFolder(folder);
                if (s.files.Count == 0) throw new InvalidDataException("No stream files in " + folder);
                foreach (string f in Directory.GetDirectories(folder, "reread-*")) s.AddFolder(f);
                foreach (string f in Directory.GetDirectories(folder, "replaced-*")) s.AddFolder(f);
            }
            else if (ext == ".hfe") s.cells = DiskConvert.LoadHfe(path);
            else if (ext == ".apd") s.cells = Apd.Load(path);
            else if (Udi.Is(path)) s.cells = Udi.Load(path);
            else if (C64.IsG64(path)) s.cells = C64.LoadG64(File.ReadAllBytes(path));
            else if (D88.Is(path))
            {
                foreach (KeyValuePair<int, TrackAnalysis> t in D88.Load(path).Analyses()) s.cache[t.Key] = t.Value;
                s.step = 1;
            }
            else if (Stx.Is(path))
            {
                foreach (KeyValuePair<int, TrackAnalysis> t in Stx.Load(path).Analyses()) s.cache[t.Key] = t.Value;
                s.step = 1;
            }
            else
            {
                if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException("This file is too large to be a floppy image.");
                string note;
                s.image = ImageConvert.ReadSectors(path, out note);
                if (s.image.Length < 1024) throw new InvalidDataException("This file is too small to be a floppy image.");
            }
            return s;
        }

        /// <summary>A plain sector image in memory.</summary>
        internal static DiskSource FromBytes(byte[] image)
        {
            DiskSource s = new DiskSource();
            s.image = image;
            return s;
        }

        internal byte[] Bytes { get { return image; } }

        public static DiskSource FromDrive(string folder, string name)
        {
            DiskSource s = new DiskSource();
            s.Live = true; s.Folder = folder; s.Name = name;
            return s;
        }

        void AddFolder(string folder)
        {
            foreach (KeyValuePair<int, string> f in DiskConvert.FindTracks(folder))
            {
                List<string> l;
                if (!files.TryGetValue(f.Key, out l)) files[f.Key] = l = new List<string>();
                if (!l.Contains(f.Value)) l.Add(f.Value);
            }
        }

        /// <summary>To be called when the drive has read these cylinders to a folder.</summary>
        public void Added(string folder, IEnumerable<int> cylinders, bool again)
        {
            AddFolder(folder);
            foreach (int c in cylinders) { (again ? retried : done).Add(c); cache.Remove(c * 2); cache.Remove(c * 2 + 1); }
        }

        /// <summary>Tracks decoded so far, keyed by physical track * 2 + side.</summary>
        public Dictionary<int, TrackAnalysis> Decoded { get { return new Dictionary<int, TrackAnalysis>(cache); } }

        /// <summary>A track with the sectors of all its readings, null when there is none.</summary>
        TrackAnalysis Track(int key)
        {
            TrackAnalysis a;
            if (!cache.TryGetValue(key, out a)) cache[key] = a = Decode(key);
            return a;
        }

        /// <summary>Decodes all the tracks together, which takes less than one at a time when all the files are to be read.</summary>
        internal void DecodeAll()
        {
            List<int> keys = new List<int>(files.Keys);
            if (cells != null) for (int k = 0; k < cells.Cylinders * 2; k++) keys.Add(k);
            keys.RemoveAll(delegate(int k) { return cache.ContainsKey(k); });
            ParallelOptions few = new ParallelOptions();
            few.MaxDegreeOfParallelism = Math.Max(1, Math.Min(6, Environment.ProcessorCount - 1));
            TrackAnalysis[] done = new TrackAnalysis[keys.Count];
            Parallel.For(0, keys.Count, few, delegate(int i) { done[i] = Decode(keys[i]); });
            for (int i = 0; i < done.Length; i++) cache[keys[i]] = done[i];
        }

        TrackAnalysis Decode(int key)
        {
            TrackAnalysis a = null;
            List<string> l;
            if (cells != null)
            {
                CellTrack t = key / 2 < cells.Cylinders && key % 2 < cells.Heads ? cells.Tracks[key / 2, key % 2] : null;
                if (t != null && t.Cells.Length > 0) a = Mfm.Analyse(FluxStream.Parse(FluxStream.Build(t.Cells, t.CellUs, 2, t.Widths)));
            }
            else if (files.TryGetValue(key, out l) && (l.Count != 1 || !Known.TryGetValue(l[0], out a)))
                foreach (string f in l)
                {
                    TrackAnalysis b = Mfm.Analyse(FluxStream.Load(f));
                    if (a == null) a = b; else a.Sectors.AddRange(b.Sectors);
                }
            return a;
        }

        /// <summary>Stream files already decoded elsewhere. Read only: the map shows the same ones.</summary>
        internal Dictionary<string, TrackAnalysis> Known = new Dictionary<string, TrackAnalysis>();

        /// <summary>Distance of the tracks, 2 for a 40-track disk in an 80-track drive. Found by itself when it is not set.</summary>
        public int Step
        {
            set { step = value; }
            get
            {
                if (step != 0) return step;
                Dictionary<int, TrackAnalysis> d = new Dictionary<int, TrackAnalysis>();
                for (int c = 2; c <= 6; c += 2)
                    if (Track(c * 2) != null) d[c * 2] = Track(c * 2);
                return step = DiskConvert.DetectStep(d);
            }
        }

        /// <summary>Sectors on a track of an Archimedes disk, 0 when the disk is something else or cannot be read yet.</summary>
        public int ArchimedesSectors
        {
            get
            {
                if (image != null)
                {
                    // Amiga, SAM and other images can have the same size or extension: the content decides.
                    if (image.Length == 1600 * 1024) return 10;
                    if (image.Length != 800 * 1024) return 0;
                    string id = Encoding.ASCII.GetString(image, 0x401, 4);
                    return id == "Hugo" || id == "Nick" || image[4] == 10 && image[5] == 5 && image[6] == 2 ? 5 : 0;
                }
                if (Live && !done.Contains(0)) return 0;
                TrackAnalysis a = Track(0);
                return a == null ? 0 : a.ArchimedesSectors;
            }
        }

        public bool IsImage { get { return image != null; } }
        public int ImageBytes { get { return image == null ? 0 : image.Length; } }

        /// <summary>Tells a BBC disk with ADFS: 16 sectors of 256 bytes, with the root folder from the third one.</summary>
        public bool IsBbcAdfs
        {
            get
            {
                if (image != null) return IsBbcAdfsImage(image);
                if (Live && !done.Contains(0)) return false;
                TrackAnalysis a = Track(0);
                if (a == null || a.Own || a.Fm) return false;
                int n = 0;
                foreach (Sector s in a.Best().Values)
                {
                    if (s.N != 1 || s.R > 15) return false; // Spectrum TR-DOS counts from 1 to 16
                    if (s.R == 2 && s.DataOk) return Encoding.ASCII.GetString(s.Data, 1, 4) == "Hugo";
                    n++;
                }
                return n >= 8;
            }
        }

        public static bool IsBbcAdfsImage(byte[] b)
        {
            return b.Length >= 1792 && b.Length <= 655360 && Encoding.ASCII.GetString(b, 0x201, 4) == "Hugo";
        }

        /// <summary>Sides of a BBC disk with DFS, 0 when this is something else.</summary>
        public int DfsSides
        {
            get
            {
                if (image != null) return DfsVolume.Sides(image, Name);
                return Live && !done.Contains(0) ? 0 : DfsVolume.Sides(Track(0), Track(1));
            }
        }

        /// <summary>Tells a disk of the Commodore 1541 or 1571. Protected originals can have other sectors on the first track.</summary>
        public bool IsC64
        {
            get
            {
                if (image != null) return C64.ImageTracks(image.Length) > 0;
                if (Live && !done.Contains(0)) return false;
                if (IsTurned) return true;
                TrackAnalysis a = Track(0);
                if ((a == null || !a.C64) && !Live && (a == null || a.Best().Count == 0)) a = Track(4);
                return a != null && a.C64;
            }
        }

        bool? turned;

        /// <summary>Only the second side of a C64 disk, read without turning the disk.</summary>
        internal bool IsTurned
        {
            get
            {
                if (image != null || cells != null || Live) return false;
                if (turned == null)
                {
                    TrackAnalysis a = Track(0);
                    turned = false;
                    for (int k = 1; k < 16 && (a == null || !a.C64); k += 4) { TrackAnalysis b = Track(k); if (b != null && b.Turned) { turned = true; break; } }
                }
                return turned.Value;
            }
        }

        /// <summary>The second side goes on with the tracks of the first one, as in the 1571.</summary>
        internal bool HasC64Side
        {
            get
            {
                TrackAnalysis a = Live && !done.Contains(0) ? null : Track(1);
                if (a != null && a.C64) foreach (Sector s in a.Best().Values) if (s.C == C64.SideTracks) return true;
                return false;
            }
        }

        /// <summary>Tells a Spectrum disk with TR-DOS.</summary>
        public bool IsTrDos
        {
            get
            {
                if (image != null) return TrDosVolume.IsImage(image);
                return (!Live || done.Contains(0)) && FormatDetector.IsTrDos(Track(0));
            }
        }

        /// <summary>Volume of a CP/M disk with a known layout, null when this is something else.</summary>
        internal CpmVolume OpenCpm() { return Live && !done.Contains(0) ? null : CpmVolume.OpenCpm(this, image != null ? null : Track(0)); }

        /// <summary>Volume of an Akai or Ensoniq disk, null when this is something else.</summary>
        internal Volume OpenSampler()
        {
            if (Live && !done.Contains(0)) return null;
            int akai = image != null ? AkaiVolume.Blocks(image) : AkaiVolume.Blocks(Track(0));
            if (akai > 0) return new AkaiVolume(this, akai);
            int ensoniq = image != null ? EnsoniqVolume.Blocks(image) : EnsoniqVolume.Blocks(Track(0));
            return ensoniq > 0 ? new EnsoniqVolume(this, ensoniq) : null;
        }

        /// <summary>Tells a SAM Coupe or Spectrum +D disk by its directory.</summary>
        public bool IsSam
        {
            get
            {
                byte[] first = null, boot = null;
                if (image != null)
                {
                    if (image.Length != 819200) return false;
                    first = new byte[512]; boot = new byte[512];
                    Array.Copy(image, first, 512); Array.Copy(image, 40960, boot, 0, 512);
                    return FormatDetector.IsSam(first, boot);
                }
                if (Live && !done.Contains(0)) return false;
                TrackAnalysis a = Track(0);
                if (a == null || a.Own || a.Best().Count != 10) return false;
                foreach (Sector s in a.Best().Values)
                {
                    if (s.N != 2) return false;
                    // When the first sector is damaged any other one of the directory will do.
                    if (s.DataOk && (first == null || s.R == 1)) first = s.Data;
                }
                return first != null && FormatDetector.IsSam(first, null);
            }
        }

        /// <summary>Sectors on a track of an Amiga disk, 0 when the disk is something else or cannot be read yet.</summary>
        public int AmigaSectors
        {
            get
            {
                if (image != null)
                {
                    // Atari ST images with 11 sectors have the same size.
                    int extra = Geometry.LongAmiga(image.Length), size = extra > 0 ? extra : image.Length, n = size == 901120 ? 11 : size == 1802240 ? 22 : 0, root = size / 2;
                    return n > 0 && (image[0] == 'D' && image[1] == 'O' && image[2] == 'S' || image[root + 3] == 2 && image[root + 511] == 1) ? n : 0;
                }
                if (Live && !done.Contains(0)) return 0;
                TrackAnalysis a = Track(0);
                return a == null || !a.Amiga ? 0 : a.Best().Count > 11 ? 22 : 11;
            }
        }

        /// <summary>Tells an Apple II disk with ProDOS. pc: it has the same sectors as a 1.44M PC disk.</summary>
        public bool IsProDos(out bool pc)
        {
            pc = image != null && image.Length == 1474560;
            if (image != null) return AppleII.IsProDos(image, 1024);
            if (Live && !done.Contains(0)) return false;
            TrackAnalysis a = Track(0);
            if (a == null || !a.Mac && (a.Own || a.Best().Count != 18)) return false;
            pc = !a.Mac;
            foreach (Sector s in a.Best().Values) if (s.R == (pc ? 3 : 2) && s.N == 2 && s.DataOk) return AppleII.IsProDos(s.Data, 0);
            return false;
        }

        /// <summary>Tells a Macintosh disk. pc: it has the same sectors as a 1.44M PC disk.</summary>
        public bool IsMac(out bool pc)
        {
            pc = false;
            if (image != null)
            {
                pc = image.Length == 1474560;
                return (pc || image.Length == 409600 || image.Length == 819200) && MacVolume.IsVolume(image, 1024);
            }
            if (Live && !done.Contains(0)) return false;
            TrackAnalysis a = Track(0);
            if (a == null || a.Mac) return a != null;
            if (a.Own || a.Best().Count != 18) return false;
            foreach (Sector s in a.Best().Values) if (s.R == 3 && s.N == 2 && s.DataOk) pc = MacVolume.IsVolume(s.Data, 0);
            return pc;
        }

        /// <summary>First sector and size of the sectors of track 0. False when it cannot be read.</summary>
        public bool Start(out byte[] boot, out int sectorBytes, out int sectors, out int heads)
        {
            boot = null; sectorBytes = 512; sectors = 0; heads = 1;
            if (image != null)
            {
                boot = new byte[512]; Array.Copy(image, boot, 512);
                Geometry g = Geometry.FromSize(image.Length == Geometry.Pc98LongBytes ? Geometry.Pc98Bytes : image.Length);
                if (g != null) { sectorBytes = g.SectorBytes; sectors = g.Sectors; heads = g.Heads; }
                return true;
            }
            if (Live && !done.Contains(0)) { Wanted.Add(0); return false; }
            TrackAnalysis a = Track(0);
            if (a == null || a.Best().Count == 0) { Retry(0); throw new InvalidDataException("Track 0 has no readable sectors."); }
            foreach (Sector s in a.Best().Values)
            {
                sectors = Math.Max(sectors, s.R);
                if (s.R != 1) continue;
                sectorBytes = 128 << (s.N & 7);
                if (s.DataOk) boot = s.Data;
            }
            if (sectorBytes == 1024 && sectors == 18) sectors = 9; // 2HS: from 10 to 18
            if (boot == null) Retry(0);
            a = Track(1);
            if (a != null) foreach (Sector s in a.Best().Values) if (s.C == 0 && (s.R == 1 || s.R == 10 && s.N == 3)) heads = 2;
            return true;
        }

        void Retry(int cylinder) { if (Live && !retried.Contains(cylinder)) Doubtful.Add(cylinder); }

        /// <summary>
        /// One sector, null when it is missing. ok tells whether its data can be trusted.
        /// With needed a live disk reads the track again when the sector is damaged.
        /// </summary>
        public byte[] Read(int cylinder, int head, int record, int position, int size, bool needed, out bool ok)
        {
            ok = false;
            int physical = image != null ? cylinder : cylinder * Step;
            if (IsTurned)
            {
                physical = cylinder * 2 - C64.Hidden; head = 1;
                if (physical < 0) return null;
            }
            if (Located != null)
            {
                int key = physical * 2 + head;
                SortedDictionary<int, KeyValuePair<int, int>> l;
                if (!Located.TryGetValue(key, out l)) Located[key] = l = new SortedDictionary<int, KeyValuePair<int, int>>();
                l[record] = new KeyValuePair<int, int>(size, position);
                ok = true;
                return null;
            }
            if (image != null)
            {
                if (position < 0 || position + size > image.Length) return null;
                byte[] b = new byte[size];
                Array.Copy(image, position, b, 0, size);
                ok = true;
                return b;
            }
            if (physical > LastCylinder) return null;
            if (Live && !done.Contains(physical)) { Wanted.Add(physical); return null; }
            Sector best = null;
            TrackAnalysis a = Track(physical * 2 + head);
            if (a != null)
            {
                // 2HS disks of the X68000 count from 10, up to 18. The Akai ones have a sector 10 too, but nothing after it.
                bool from10 = false;
                if (size == 1024) foreach (Sector s in a.Best().Values) from10 |= s.C == cylinder && s.R > 10 && s.N == 3;
                foreach (Sector s in a.Best().Values)
                    if ((s.C == cylinder || a.C64 && head == 1 && s.C == cylinder + C64.SideTracks) && (s.R == record || from10 && s.R == record + 9) && 128 << (s.N & 7) == size &&
                         (best == null || !best.DataOk && s.DataOk)) best = s;
            }
            if (best != null && best.DataOk) { ok = true; return best.Data; }
            if (needed) Retry(physical);
            return best == null ? null : best.Data;
        }

        /// <summary>One sector of an image, null when it cannot be read.</summary>
        public Sector ReadSector(int cylinder, int head, int record, int position, int size)
        {
            bool ok;
            byte[] b = Read(image != null ? cylinder : cylinder / Step, head, record, position, size, false, out ok);
            if (b == null) return null;
            Sector s = new Sector();
            s.C = cylinder; s.H = head; s.R = record; s.HeaderOk = true; s.DataOk = ok; s.Data = b;
            return s;
        }

        /// <summary>Compares a new reading of cylinder 0 with the first one, to notice a changed disk.</summary>
        public bool SameDisk(string folder)
        {
            int equal = 0;
            foreach (KeyValuePair<int, string> f in DiskConvert.FindTracks(folder))
            {
                TrackAnalysis old = f.Key < 2 ? Track(f.Key) : null;
                if (old == null) continue;
                Dictionary<int, Sector> known = old.Best();
                foreach (KeyValuePair<int, Sector> s in Mfm.Analyse(FluxStream.Load(f.Value)).Best())
                {
                    Sector o;
                    if (!s.Value.DataOk || !known.TryGetValue(s.Key, out o) || !o.DataOk) continue;
                    for (int i = 0; i < o.Data.Length; i++) if (o.Data[i] != s.Value.Data[i]) return false;
                    equal++;
                }
            }
            return equal > 0;
        }
    }

    public sealed class DiskFile
    {
        public string Path;        // with the folders, separated by \
        public long Size;
        public DateTime? Time;
        public int Cluster;
        public int Attributes = -1; // of FAT and Amiga disks, -1 on the others
        public bool Damaged;       // set by Extract
        public bool OutOfReach;    // damaged only because the drive cannot read a part of the disk
        public string Problem = "";
        public string Checksum = ""; // CRC32 of the file as it is extracted, "damaged", "incomplete", or empty for a disk in the drive
    }

    /// <summary>File system of a disk.</summary>
    public abstract class Volume
    {
        public readonly List<DiskFile> Files = new List<DiskFile>();
        public readonly List<string> Folders = new List<string>();
        public string Label = "";

        /// <summary>Date and attributes of the folders, for the disks whose folders are in the list.</summary>
        public readonly Dictionary<string, KeyValuePair<DateTime?, int>> FolderInfo = new Dictionary<string, KeyValuePair<DateTime?, int>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Longest name of the disk, 0 when the files of this kind of disk cannot be changed.</summary>
        public virtual int LabelLength { get { return 0; } }
        public virtual int[] AttributeBits { get { return new int[0]; } }
        public virtual string[] AttributeNames { get { return new string[0]; } }

        /// <summary>The attributes as letters, empty when the disk has none.</summary>
        public virtual string AttributeText(int a) { return ""; }

        public int DamagedFolders; // folders with unreadable parts: files may be missing from the list
        public bool TableDamaged;  // FAT or ADFS map
        public long FreeBytes;
        public abstract int KBytes { get; }

        /// <summary>What else to tell about the disk, empty when its format says it all.</summary>
        public virtual string Kind { get { return ""; } }

        /// <summary>Lists the disk. For a live disk the result is complete only when nothing is wanted any more.</summary>
        public static Volume Open(DiskSource d)
        {
            // Their images have the same size as those of other computers.
            bool c64 = d.IsC64;
            Volume sampler = c64 ? new CbmVolume(d) : d.OpenSampler();
            int acorn = sampler != null ? 0 : d.ArchimedesSectors, amiga = d.AmigaSectors; bool pc;
            Volume v = sampler ?? (acorn > 0 ? AdfsVolume.Open(d, acorn) : amiga > 0 ? new AmigaVolume(d, amiga) : d.IsProDos(out pc) ? new ProDosVolume(d, pc) : d.IsMac(out pc) ? new MacVolume(d, pc)
                : d.IsBbcAdfs ? AdfsVolume.OpenBbc(d) : d.IsSam ? new SamVolume(d) : d.IsTrDos ? new TrDosVolume(d) : d.DfsSides > 0 ? new DfsVolume(d, d.DfsSides) : d.OpenCpm() ?? OpenFat(d));
            if (v != null) v.Files.Sort(delegate(DiskFile x, DiskFile y) { return string.Compare(x.Path, y.Path, StringComparison.OrdinalIgnoreCase); });
            return v;
        }

        /// <summary>
        /// FAT comes last. The sectors that the other systems looked for in vain are no reason to read a FAT disk again,
        /// only one that is not recognised.
        /// </summary>
        static Volume OpenFat(DiskSource d)
        {
            int[] before = new int[d.Doubtful.Count];
            d.Doubtful.CopyTo(before);
            d.Doubtful.Clear();
            try { return FatVolume.OpenFat(d); }
            catch { d.Doubtful.UnionWith(before); throw; }
        }

        /// <summary>Reads a file. Damaged and Problem tell when the content cannot be trusted.</summary>
        public abstract byte[] ReadFile(DiskFile f);

        /// <summary>Code page of the texts made on this kind of computer.</summary>
        public abstract int CodePage { get; }

        /// <summary>The part of an extracted file to show as text.</summary>
        public virtual byte[] TextPart(DiskFile f, byte[] content) { return content; }

        /// <summary>Sectors of some files, as in DiskSource.Located. Nothing is read from the drive.</summary>
        public Dictionary<int, SortedDictionary<int, KeyValuePair<int, int>>> Locate(DiskSource d, IEnumerable<DiskFile> files)
        {
            Dictionary<int, SortedDictionary<int, KeyValuePair<int, int>>> r = new Dictionary<int, SortedDictionary<int, KeyValuePair<int, int>>>();
            d.Located = r;
            try
            {
                foreach (DiskFile f in files)
                {
                    bool damaged = f.Damaged; string problem = f.Problem; // from the last real reading
                    ReadFile(f);
                    f.Damaged = damaged; f.Problem = problem;
                }
            }
            finally { d.Located = null; }
            return r;
        }

        /// <summary>Two names of a disk can become the same in Windows.</summary>
        protected static string Unique(string path, Predicate<string> taken)
        {
            string s = path;
            for (int i = 2; taken(s); i++) s = path + " (" + i + ")";
            return s;
        }

        /// <summary>A name from the disk must stay a plain file name in Windows.</summary>
        protected static string SafeName(string s)
        {
            StringBuilder b = new StringBuilder(s);
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) b.Replace(c, '_');
            string n = b.ToString().TrimEnd(' ', '.');
            if (n == "") return "_";
            string stem = n.Split('.')[0].Trim().ToUpperInvariant();
            if (Array.IndexOf(new string[] { "CON", "PRN", "AUX", "NUL", "CLOCK$" }, stem) >= 0 || stem.Length == 4 && char.IsDigit(stem[3]) && (stem.StartsWith("COM") || stem.StartsWith("LPT"))) n = "_" + n;
            return n;
        }

        /// <summary>Names to create in a folder: two files of the disk never share one.</summary>
        public static Dictionary<DiskFile, string> Targets(IEnumerable<DiskFile> files, string folder)
        {
            Dictionary<DiskFile, string> d = new Dictionary<DiskFile, string>();
            HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DiskFile f in files)
            {
                string t = System.IO.Path.Combine(folder, f.Path), dir = System.IO.Path.GetDirectoryName(t), stem = System.IO.Path.GetFileNameWithoutExtension(t), ext = System.IO.Path.GetExtension(t);
                for (int n = 2; !used.Add(t); n++) t = System.IO.Path.Combine(dir, stem + " (" + n + ")" + ext);
                d[f] = t;
            }
            return d;
        }

        /// <summary>Finds the CRC32 of the files of an image or a dump. Those of a live disk are not read for this.</summary>
        public void FindChecksums(DiskSource d)
        {
            if (d.Live || Files.Count == 0) return;
            d.DecodeAll();
            foreach (DiskFile f in Files)
            {
                byte[] b;
                try { b = ReadFile(f); }
                catch (Exception) { continue; } // the list is shown anyway, and extracting the file tells the reason
                f.Checksum = f.OutOfReach ? "incomplete" : f.Damaged ? "damaged" : Archive.Crc32(b, 0, b.Length).ToString("X8");
            }
        }

        // ---- Sounds of the samplers ----

        /// <summary>Whether a file can hold sounds.</summary>
        public virtual bool HasSounds(DiskFile f) { return false; }

        /// <summary>The sounds of a file already read. A file that does not make sense throws.</summary>
        protected virtual List<Sound> Sounds(DiskFile f, byte[] b) { return new List<Sound>(); }

        /// <summary>
        /// Saves the sounds as WAV files and returns how many. A file with more than one sound becomes a folder. Nothing is replaced: a used name gets a number.
        /// </summary>
        public int ExtractSounds(IEnumerable<DiskFile> files, string folder, List<string> problems)
        {
            int count = 0;
            foreach (DiskFile f in files)
            {
                List<Sound> l;
                byte[] b = ReadFile(f);
                if (f.Damaged) problems.Add(f.Path + ": " + f.Problem);
                try { l = Sounds(f, b); }
                catch (InvalidDataException e) { problems.Add(f.Path + ": " + e.Message); continue; }
                if (l.Count == 0) problems.Add(f.Path + ": no samples in it");
                string to = System.IO.Path.Combine(folder, f.Path);
                to = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(to), SafeName(System.IO.Path.GetFileNameWithoutExtension(to)));
                if (l.Count > 1) to = Unique(to, Directory.Exists);
                foreach (Sound s in l)
                {
                    string path = Unique(l.Count > 1 ? System.IO.Path.Combine(to, SafeName(s.Name)) : to, delegate(string x) { return File.Exists(x + ".wav"); }) + ".wav";
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, s.Wave());
                    count++;
                }
            }
            return count;
        }

        public void Extract(Dictionary<DiskFile, string> targets)
        {
            foreach (KeyValuePair<DiskFile, string> t in targets)
            {
                byte[] b = ReadFile(t.Key);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(t.Value));
                File.WriteAllBytes(t.Value, b);
                if (t.Key.Time != null) File.SetLastWriteTime(t.Value, t.Key.Time.Value);
            }
        }
    }

    /// <summary>FAT12 file system of PC, Atari ST and PC-98 floppies.</summary>
    public sealed partial class FatVolume : Volume
    {
        readonly DiskSource disk;
        int bytes, perCluster, reserved, fats, rootEntries, total, perFat, perTrack, heads;
        int rootStart, dataStart, clusters;
        byte[] fat;
        bool[] fatOk;              // by sector
        Encoding names;
        bool human;                // Human68k of the X68000: names of up to 18 characters
        readonly HashSet<int> visited = new HashSet<int>();

        public override int KBytes { get { return (int)((long)total * bytes / 1024); } }
        public override int CodePage { get { return names.CodePage; } }

        FatVolume(DiskSource d) { disk = d; }

        internal static FatVolume OpenFat(DiskSource d)
        {
            FatVolume v = new FatVolume(d);
            byte[] boot; int size, sectors, sides;
            if (!d.Start(out boot, out size, out sectors, out sides)) return null;
            if (!v.FromBoot(boot, size) && !v.FromMedia(size, sectors, sides))
                throw new InvalidDataException(boot == null ? "The boot sector cannot be read, so the format of the disk is unknown." : "No known file system found. Files can be listed on PC, MSX, Spectrum TR-DOS, Atari ST, PC-98, FM Towns, X68000, Archimedes, BBC, SAM Coupe, Amiga, Macintosh, Apple II ProDOS, Akai, Ensoniq and CP/M (Morrow, Osborne, Kaypro, standard 8\") disks.");
            v.human = v.bytes == 1024 && boot != null && boot[0] == 0x60;
            v.LoadFat();
            v.ReadFolder("", v.RootSectors(), 0);
            return v;
        }

        static int Word(byte[] b, int i) { return b[i] | b[i + 1] << 8; }

        bool FromBoot(byte[] b, int actual)
        {
            if (b == null || b.Length < 32) return false;
            bytes = Word(b, 11); perCluster = b[13]; reserved = Word(b, 14); fats = b[16]; rootEntries = Word(b, 17);
            total = Word(b, 19); perFat = Word(b, 22); perTrack = Word(b, 24); heads = Word(b, 26);
            if (bytes != actual || perCluster == 0 || (perCluster & (perCluster - 1)) != 0 || reserved == 0 || fats == 0 || fats > 2 || rootEntries == 0) return false;
            if (perFat == 0 || perFat > 12 || perTrack == 0 || perTrack > 36 || heads == 0 || heads > 2) return false;
            return Layout();
        }

        /// <summary>Disks without a parameter block, as made by DOS 1: the first byte of the FAT tells the format.</summary>
        bool FromMedia(int size, int sectors, int sides)
        {
            int[][] known = {
                // media, bytes, sectors, sides, per cluster, root entries, per FAT, total, and number of FATs when it is not 2
                new int[] { 0xFE, 512, 8, 1, 1, 64, 1, 320 },     new int[] { 0xFC, 512, 9, 1, 1, 64, 2, 360 },
                new int[] { 0xFF, 512, 8, 2, 2, 112, 1, 640 },    new int[] { 0xFD, 512, 9, 2, 2, 112, 2, 720 },
                new int[] { 0xFB, 512, 8, 2, 2, 112, 2, 1280 },   new int[] { 0xF9, 512, 9, 2, 2, 112, 3, 1440 },
                new int[] { 0xF9, 512, 15, 2, 1, 224, 7, 2400 },  new int[] { 0xF0, 512, 18, 2, 1, 224, 9, 2880 },
                new int[] { 0xFE, 1024, 8, 2, 1, 192, 2, 1232 },
                // 2HDE and 2HS of the X68000, with the numbers of Human68k and of DOS
                new int[] { 0xEC, 1024, 9, 2, 1, 192, 3, 1440 },  new int[] { 0xF8, 1024, 9, 2, 1, 192, 3, 1440 },
                new int[] { 0xEB, 1024, 9, 2, 1, 192, 3, 1440, 1 }, new int[] { 0xFB, 1024, 9, 2, 1, 192, 3, 1440, 1 } };
            foreach (int[] k in known)
            {
                if (size != k[1] || sectors != k[2] || sides != k[3]) continue;
                bytes = size; perTrack = sectors; heads = sides; reserved = 1; fats = k.Length > 8 ? k[8] : 2; perCluster = k[4]; rootEntries = k[5]; perFat = k[6]; total = k[7];
                bool ok;
                byte[] f = Sector(1, true, out ok);
                if (ok && f[0] == k[0] && f[1] == 0xFF && f[2] == 0xFF) return Layout();
            }
            return false;
        }

        bool Layout()
        {
            rootStart = reserved + fats * perFat;
            dataStart = rootStart + (rootEntries * 32 + bytes - 1) / bytes;
            clusters = (total - dataStart) / perCluster;
            names = Encoding.GetEncoding(bytes == 1024 ? 932 : 437);
            // FAT12 only, with a table large enough for the disk.
            return clusters > 0 && clusters < 4085 && (clusters + 2) * 3 / 2 <= perFat * bytes;
        }

        byte[] Sector(int lba, bool needed, out bool ok)
        {
            return disk.Read(lba / (perTrack * heads), lba / perTrack % heads, lba % perTrack + 1, lba * bytes, bytes, needed, out ok);
        }

        void LoadFat()
        {
            fat = new byte[perFat * bytes]; fatOk = new bool[perFat];
            for (int i = 0; i < perFat; i++)
            {
                for (int copy = 0; copy < fats && !fatOk[i]; copy++)
                {
                    byte[] s = Sector(reserved + copy * perFat + i, copy == fats - 1, out fatOk[i]);
                    if (fatOk[i]) s.CopyTo(fat, i * bytes);
                }
                if (!fatOk[i] && i * bytes < (clusters + 2) * 3 / 2) TableDamaged = true;
            }
            for (int c = 2; c < clusters + 2; c++) if (Next(c) == 0) FreeBytes += perCluster * bytes;
        }

        /// <summary>Next cluster of a chain, -1 when the table is damaged there.</summary>
        int Next(int c)
        {
            int i = c * 3 / 2;
            if (!fatOk[i / bytes] || !fatOk[(i + 1) / bytes]) return -1;
            int w = Word(fat, i);
            return c % 2 == 0 ? w & 0xFFF : w >> 4;
        }

        List<int> RootSectors()
        {
            List<int> l = new List<int>();
            for (int s = rootStart; s < dataStart; s++) l.Add(s);
            return l;
        }

        /// <summary>Sectors of a chain, at most limit clusters. broken is set when the chain does not end properly.</summary>
        List<int> Chain(int cluster, int limit, out bool broken)
        {
            List<int> l = new List<int>();
            HashSet<int> seen = new HashSet<int>();
            broken = false;
            while (limit-- > 0)
            {
                if (cluster < 2 || cluster >= clusters + 2 || !seen.Add(cluster)) { broken = true; break; }
                for (int s = 0; s < perCluster; s++) l.Add(dataStart + (cluster - 2) * perCluster + s);
                cluster = Next(cluster);
                if (cluster >= 0xFF8) break;
            }
            return l;
        }

        void ReadFolder(string path, List<int> sectors, int depth)
        {
            bool damaged = false;
            string longName = ""; int sum = -1;
            foreach (int lba in sectors)
            {
                bool ok;
                byte[] d = Sector(lba, true, out ok);
                if (!ok) { damaged = true; longName = ""; continue; }
                for (int i = 0; i + 32 <= d.Length; i += 32)
                {
                    if (d[i] == 0) { if (damaged) DamagedFolders++; return; }
                    int attributes = d[i + 11];
                    if (d[i] == 0xE5) { longName = ""; continue; }
                    if ((attributes & 0x3F) == 0x0F)
                    {
                        if ((d[i] & 0x40) != 0) longName = "";
                        longName = LongPart(d, i) + longName; sum = d[i + 13];
                        continue;
                    }
                    string lfn = longName; longName = "";
                    if ((attributes & 0x08) != 0) { if (depth == 0 && Label == "") { Label = names.GetString(d, i, 11).Trim(); labelEntry = lba * bytes + i; } continue; }
                    if (d[i] == '.') continue;
                    bool garbage = false;
                    for (int k = 0; k < 11; k++) if (d[i + k] < 32 && !(k == 0 && d[i] == 5)) garbage = true;
                    if (garbage) { damaged = true; continue; }
                    string name = lfn != "" && sum == Checksum(d, i) ? lfn : ShortName(d, i);
                    string full = path + SafeName(name);
                    int cluster = Word(d, i + 26);
                    if ((attributes & 0x10) != 0)
                    {
                        FolderInfo[full] = new KeyValuePair<DateTime?, int>(Date(Word(d, i + 24), Word(d, i + 22)), attributes);
                        Folders.Add(full); Note(full, lba * bytes + i, cluster);
                        bool broken;
                        if (depth > 16 || !visited.Add(cluster)) { DamagedFolders++; continue; }
                        List<int> sub = Chain(cluster, clusters, out broken);
                        if (broken) DamagedFolders++;
                        ReadFolder(full + "\\", sub, depth + 1);
                        continue;
                    }
                    DiskFile f = new DiskFile();
                    f.Path = full; f.Cluster = cluster; f.Attributes = attributes; f.Size = BitConverter.ToUInt32(d, i + 28);
                    f.Time = Date(Word(d, i + 24), Word(d, i + 22));
                    Files.Add(f); Note(full, lba * bytes + i, cluster);
                }
            }
            if (damaged) DamagedFolders++;
        }

        string ShortName(byte[] d, int i)
        {
            byte[] n = new byte[8];
            Array.Copy(d, i, n, 0, 8);
            if (n[0] == 5) n[0] = 0xE5;
            string name = names.GetString(n).TrimEnd(' ');
            int more = 0;
            while (human && more < 10 && d[i + 12 + more] != 0) more++;
            if (more > 0) name = names.GetString(d, i, 8) + names.GetString(d, i + 12, more).TrimEnd(' ');
            string ext = names.GetString(d, i + 8, 3).TrimEnd(' ');
            return ext == "" ? name : name + "." + ext;
        }

        static string LongPart(byte[] d, int i)
        {
            StringBuilder b = new StringBuilder();
            foreach (int o in new int[] { 1, 3, 5, 7, 9, 14, 16, 18, 20, 22, 24, 28, 30 })
            {
                int c = Word(d, i + o);
                if (c == 0) break;
                b.Append((char)c);
            }
            return b.ToString();
        }

        static int Checksum(byte[] d, int i)
        {
            int s = 0;
            for (int k = 0; k < 11; k++) s = ((s & 1) << 7) + (s >> 1) + d[i + k] & 0xFF;
            return s;
        }

        static DateTime? Date(int date, int time)
        {
            try { return new DateTime(1980 + (date >> 9), date >> 5 & 15, date & 31, time >> 11, time >> 5 & 63, (time & 31) * 2); }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        public override byte[] ReadFile(DiskFile f)
        {
            f.Damaged = false; f.Problem = "";
            if (f.Size == 0) return new byte[0];
            int unit = perCluster * bytes;
            bool broken = f.Size > (long)clusters * unit;
            List<int> l = broken ? new List<int>() : Chain(f.Cluster, (int)((f.Size + unit - 1) / unit), out broken);
            byte[] b = new byte[Math.Min(f.Size, (long)l.Count * bytes)];
            int bad = 0;
            for (int i = 0; i * bytes < b.Length; i++)
            {
                bool ok;
                byte[] s = Sector(l[i], true, out ok);
                if (!ok) bad++;
                if (s != null) Array.Copy(s, 0, b, i * bytes, Math.Min(bytes, b.Length - i * bytes));
            }
            if (bad > 0) f.Problem = bad + " damaged sectors";
            if (broken || b.Length < f.Size) f.Problem += (bad > 0 ? ", " : "") + "incomplete";
            f.Damaged = f.Problem != "";
            return b;
        }

    }
}
