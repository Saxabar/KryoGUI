// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;

namespace KryoFluxGui
{
    /// <summary>
    /// CP/M file system. Nothing on the disk tells where things are, because every computer had its own layout: the sectors
    /// tell the possible ones, and the directory which of them is right. An entry of the directory holds up to 16 blocks.
    /// </summary>
    public sealed class CpmVolume : Volume
    {
        const int EntryBytes = 32, RecordBytes = 128, ExtentRecords = 128;
        const byte Unused = 0xE5, EndOfText = 0x1A;

        /// <summary>Where a computer puts things on its disks.</summary>
        sealed class Layout
        {
            public string Name;
            public bool Fm;
            public int Cylinders = 40;
            public int Sides, SectorBytes, First;   // First: number of the first sector
            public int SecondSide;                  // added to the numbers of the sectors on the second side
            public int[] Order;                     // the sectors from 0, in the order of the files
            public int SystemTracks, BlockBytes, DirectoryEntries;
            public int LastUnused;                  // blocks at the end that the system never uses
            public bool Careful;                    // the same sectors as the disks of other systems: there must be files to believe it
            public bool Plain;                      // also in plain sector images

            public int PerTrack { get { return Order.Length; } }
            public int PerBlock { get { return BlockBytes / SectorBytes; } }
            public int DirectoryBlocks { get { return DirectoryEntries * EntryBytes / BlockBytes; } }
            public int Blocks { get { return (Cylinders * Sides - SystemTracks) * PerTrack * SectorBytes / BlockBytes; } }
            /// <summary>Also those of the two cylinders more that some Amstrad disks have.</summary>
            public int AllBlocks { get { return Plain ? Blocks + 2 * Sides * PerTrack * SectorBytes / BlockBytes : Blocks; } }
            /// <summary>A number of block takes two bytes when there are more than 256.</summary>
            public int NumberBytes { get { return Blocks > 256 ? 2 : 1; } }
            public int ExtentsPerEntry { get { return BlockBytes / 1024 / NumberBytes; } }

            public Layout(string name, bool fm, int sides, int sectorBytes, int first, int secondSide, int[] order, int systemTracks, int blockBytes, int directoryEntries, int lastUnused)
            {
                Name = name; Fm = fm; Sides = sides; SectorBytes = sectorBytes; First = first; SecondSide = secondSide; Order = order;
                SystemTracks = systemTracks; BlockBytes = blockBytes; DirectoryEntries = directoryEntries; LastUnused = lastUnused;
            }
        }

        static readonly int[] Straight5 = { 0, 1, 2, 3, 4 }, Straight8 = { 0, 1, 2, 3, 4, 5, 6, 7 }, Straight9 = { 0, 1, 2, 3, 4, 5, 6, 7, 8 }, Straight10 = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 };

        // When two of them fit equally well the first one is taken.
        static readonly Layout[] Layouts =
        {
            new Layout("Morrow, two sides", false, 2, 1024, 1, 0, new int[] { 0, 3, 1, 4, 2 }, 2, 2048, 192, 0),
            new Layout("Osborne Vixen", false, 2, 1024, 1, 0, new int[] { 0, 2, 4, 1, 3 }, 2, 2048, 128, 0),
            new Layout("Osborne, double density", false, 1, 1024, 1, 0, Straight5, 3, 1024, 64, 0),
            new Layout("Morrow, one side", false, 1, 1024, 1, 0, new int[] { 0, 3, 1, 4, 2 }, 2, 2048, 128, 3),
            new Layout("Osborne 1, single density", true, 1, 256, 1, 0, new int[] { 0, 2, 4, 6, 8, 1, 3, 5, 7, 9 }, 3, 2048, 64, 0),
            new Layout("Kaypro 1 or 4", false, 2, 512, 0, 10, Straight10, 1, 2048, 64, 0),
            new Layout("Kaypro II", false, 1, 512, 0, 0, Straight10, 1, 1024, 64, 0),
            // The format that everybody could read. Every sixth sector.
            new Layout("standard 8\"", true, 1, 128, 1, 0, new int[] { 0, 6, 12, 18, 24, 4, 10, 16, 22, 2, 8, 14, 20, 1, 7, 13, 19, 25, 5, 11, 17, 23, 3, 9, 15, 21 }, 2, 1024, 64, 0) { Cylinders = 77 },
            new Layout("Amstrad CPC, data", false, 1, 512, 0xC1, 0, Straight9, 0, 1024, 64, 0) { Careful = true, Plain = true },
            new Layout("Amstrad CPC, system", false, 1, 512, 0x41, 0, Straight9, 2, 1024, 64, 0) { Careful = true, Plain = true },
            new Layout("DEC VT180", false, 1, 512, 1, 0, new int[] { 0, 2, 4, 6, 8, 1, 3, 5, 7 }, 2, 1024, 64, 0) { Careful = true },
            new Layout("DEC Rainbow", false, 1, 512, 1, 0, new int[] { 0, 2, 4, 6, 8, 1, 3, 5, 7, 9 }, 2, 2048, 128, 0) { Careful = true, Cylinders = 80 },
            new Layout("IBM PC, CP/M-86", false, 1, 512, 1, 0, Straight8, 1, 1024, 64, 0) { Careful = true },
            new Layout("Zenith Z-100", false, 1, 512, 1, 0, Straight8, 2, 1024, 128, 0) { Careful = true },
        };

        readonly DiskSource disk;
        readonly Layout layout;
        readonly Dictionary<DiskFile, SortedDictionary<int, byte[]>> entries = new Dictionary<DiskFile, SortedDictionary<int, byte[]>>();

        public override int KBytes { get { return layout.Cylinders * layout.Sides * layout.PerTrack * layout.SectorBytes / 1024; } }
        public override int CodePage { get { return 437; } }
        public override string Kind { get { return "CP/M (" + layout.Name + ")"; } }

        /// <summary>Layouts with the sectors of this first track.</summary>
        static List<Layout> Suitable(TrackAnalysis a)
        {
            List<Layout> r = new List<Layout>();
            if (a == null || a.Amiga || a.Mac) return r;
            foreach (Layout l in Layouts)
            {
                if (l.Fm != a.Fm) continue;
                int n = 0; bool other = false, start = l.First > 0;
                foreach (Sector s in a.Best().Values)
                    if (128 << (s.N & 7) == l.SectorBytes && s.R >= l.First && s.R < l.First + l.PerTrack) { n++; start |= s.R == 0; } else other = true;
                if (!other && start && (l.Careful && !l.Plain ? n == l.PerTrack : n * 2 > l.PerTrack)) r.Add(l); // without a sector 0 it is a disk that counts from 1
            }
            return r;
        }

        /// <summary>Tells a disk that can be of one of these computers, from sectors that only they have.</summary>
        internal static bool IsPossible(TrackAnalysis first) { return Suitable(first).Exists(delegate(Layout l) { return !l.Careful; }); }

        /// <summary>
        /// The layout that the first sector of an Amstrad PCW or of a Spectrum +3 disk describes, null when it is something else. Those of 180K can
        /// have nothing in it, only the filling byte: certain is false then.
        /// </summary>
        static Layout Amstrad(byte[] b, out bool certain)
        {
            certain = false;
            if (b == null) return null;
            bool empty = true;
            for (int i = 0; i < 10; i++) empty &= b[i] == Unused;
            if (empty) return new Layout("Spectrum +3 or Amstrad PCW", false, 1, 512, 1, 0, Straight9, 1, 1024, 64, 0) { Careful = true, Plain = true };
            int sides = (b[1] & 3) + 1, block = 128 << b[6] % 8;
            if (b[0] != 0 && b[0] != 3 || sides > 2 || b[2] < 40 || b[2] > 84 || b[3] < 8 || b[3] > 10 || b[4] != 2 || b[5] > 4 || b[6] < 3 || b[6] > 5 || b[7] == 0 || b[7] > 16) return null;
            int[] order = new int[b[3]];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            certain = true;
            return new Layout("Spectrum +3 or Amstrad PCW", false, sides, 512, 1, 0, order, b[5], block, b[7] * block / EntryBytes, 0) { Cylinders = b[2], Careful = true, Plain = true };
        }

        /// <summary>The same for the format detection: cylinders and sides, 0 when it is something else.</summary>
        internal static int AmstradSize(byte[] boot, out int sides)
        {
            bool certain;
            Layout l = Amstrad(boot, out certain);
            sides = certain ? l.Sides : 0;
            return certain ? l.Cylinders : 0;
        }

        /// <summary>A PC or Atari disk describes itself in the first sector; the oldest ones only have a FAT in the second.</summary>
        static bool IsFat(byte[] boot, byte[] fat)
        {
            return boot != null && boot[11] == 0 && boot[12] == 2 || fat != null && fat[0] >= 0xF0 && fat[1] == 0xFF && fat[2] == 0xFF;
        }

        /// <summary>Null when the disk has another layout.</summary>
        internal static CpmVolume OpenCpm(DiskSource d, TrackAnalysis first)
        {
            CpmVolume best = null;
            List<byte[]> list = null;
            int most = -1;
            List<Layout> all = Suitable(first);
            bool ok, certain = false;
            if (first == null || new List<Sector>(first.Best().Values).Exists(delegate(Sector s) { return s.R == 1 && s.N == 2; }))
            {
                int size = d.Bytes == null ? 0 : d.Bytes.Length;
                byte[] boot = d.Read(0, 0, 1, 0, 512, false, out ok), fat = d.Read(0, 0, 2, 512, 512, false, out ok);
                if (first == null) foreach (Layout l in Layouts) if (l.Plain && size == l.Cylinders * l.PerTrack * l.SectorBytes) all.Add(l);
                if (IsFat(boot, fat)) all.RemoveAll(delegate(Layout l) { return l.Careful; });
                else
                {
                    Layout own = Amstrad(boot, out certain);
                    if (own != null && (first == null ? size == own.Cylinders * own.Sides * own.PerTrack * own.SectorBytes : first.Best().Count >= own.PerTrack || certain))
                    {
                        if (certain) all.Clear();
                        all.Add(own);
                    }
                }
            }
            foreach (Layout l in all)
            {
                CpmVolume v = new CpmVolume(d, l);
                int active;
                List<byte[]> found = v.Directory(out active);
                if (found != null && active > most && (active > 0 || !l.Careful || certain)) { best = v; list = found; most = active; }
                else if (best == null && d.Live && d.Wanted.Count > 0) best = v; // found is not known yet
            }
            if (d.Live && d.Wanted.Count > 0) return best; // to be opened again when the tracks are there
            if (best != null) best.List(list);
            return best;
        }

        CpmVolume(DiskSource d, Layout l) { disk = d; layout = l; }

        byte[] Sector(int number, bool needed, out bool ok)
        {
            int track = layout.SystemTracks + number / layout.PerTrack, head = track % layout.Sides, record = layout.Order[number % layout.PerTrack];
            return disk.Read(track / layout.Sides, head, layout.First + record + head * layout.SecondSide, (track * layout.PerTrack + record) * layout.SectorBytes, layout.SectorBytes, needed, out ok);
        }

        /// <summary>The entries of the directory, null when something else is in its place. active: those of files.</summary>
        List<byte[]> Directory(out int active)
        {
            List<byte[]> l = new List<byte[]>();
            int read = 0;
            active = 0; DamagedFolders = 0;
            for (int n = 0; n < layout.DirectoryEntries * EntryBytes / layout.SectorBytes; n++)
            {
                bool ok;
                byte[] b = Sector(n, true, out ok);
                if (!ok) { DamagedFolders = 1; continue; }
                read++;
                for (int at = 0; at < b.Length; at += EntryBytes)
                {
                    if (b[at] == Unused) continue;
                    // The label, the dates and the passwords of CP/M 3 are not files.
                    if (layout.Careful && b[at] >= 16 && b[at] <= 0x21) continue;
                    // A CPC disk that a Spectrum +3 can use too begins with a description of itself.
                    if (layout.Plain && layout.SystemTracks == 0 && n == 0 && at == 0 && b[1] < 4 && b[3] == layout.PerTrack && b[4] == 2) continue;
                    byte[] e = new byte[EntryBytes];
                    Array.Copy(b, at, e, 0, EntryBytes);
                    if (!IsEntry(e)) { active = 0; return null; }
                    l.Add(e); active++;
                }
            }
            return read == 0 ? null : l;
        }

        bool IsEntry(byte[] e)
        {
            if (e[0] > 15 || e[12] > 31 || e[14] > 15 || e[15] > ExtentRecords) return false;
            bool named = false;
            for (int i = 1; i < 12; i++) { int c = e[i] & 0x7F; if (c < 32 || c == 127) return false; named |= c != 32; }
            if (!named) return false;
            foreach (int block in BlocksOf(e)) if (block != 0 && (block < layout.DirectoryBlocks || block >= layout.AllBlocks)) return false;
            return true;
        }

        /// <summary>The blocks of an entry, 0 for a part never written.</summary>
        int[] BlocksOf(byte[] e)
        {
            int[] r = new int[16 / layout.NumberBytes];
            for (int i = 0; i < r.Length; i++) r[i] = layout.NumberBytes == 2 ? e[16 + i * 2] | e[17 + i * 2] << 8 : e[16 + i];
            return r;
        }

        void List(List<byte[]> list)
        {
            HashSet<int> used = new HashSet<int>();
            Dictionary<string, DiskFile> known = new Dictionary<string, DiskFile>();
            foreach (byte[] e in list)
            {
                // Two entries with the same name belong to the same file. The high bits are for its attributes.
                char[] c = new char[11];
                for (int i = 0; i < 11; i++) c[i] = (char)(e[i + 1] & 0x7F);
                string name = new string(c, 0, 8).TrimEnd(), type = new string(c, 8, 3).TrimEnd(), id = e[0] + ":" + new string(c);
                DiskFile f;
                if (!known.TryGetValue(id, out f))
                {
                    known[id] = f = new DiskFile();
                    // The user areas are like folders. Nearly all the files are in the first one.
                    f.Path = (e[0] == 0 ? "" : "USER" + e[0] + "\\") + SafeName(type == "" ? name : name + "." + type);
                    if (e[0] != 0 && !Folders.Contains("USER" + e[0])) Folders.Add("USER" + e[0]);
                    entries[f] = new SortedDictionary<int, byte[]>();
                    Files.Add(f);
                }
                int extent = e[12] + e[14] * 32;
                entries[f][extent / layout.ExtentsPerEntry] = e;
                f.Size = Math.Max(f.Size, (extent * (long)ExtentRecords + e[15]) * RecordBytes);
                foreach (int block in BlocksOf(e)) if (block != 0) used.Add(block);
            }
            FreeBytes = Math.Max(0, layout.Blocks - layout.LastUnused - layout.DirectoryBlocks - used.Count) * (long)layout.BlockBytes;
        }

        public override byte[] ReadFile(DiskFile f)
        {
            f.Damaged = false; f.Problem = "";
            byte[] r = new byte[f.Size];
            int bad = 0;
            foreach (KeyValuePair<int, byte[]> e in entries[f])
            {
                int[] blocks = BlocksOf(e.Value);
                for (int i = 0; i < blocks.Length * layout.PerBlock; i++)
                {
                    long at = (long)e.Key * layout.ExtentsPerEntry * ExtentRecords * RecordBytes + i * layout.SectorBytes;
                    int block = blocks[i / layout.PerBlock];
                    if (at >= f.Size) break;
                    if (block == 0) continue; // a part never written: it stays empty
                    bool ok;
                    byte[] b = Sector(block * layout.PerBlock + i % layout.PerBlock, true, out ok);
                    if (disk.Located != null) continue;
                    if (b != null) Array.Copy(b, 0, r, at, Math.Min(layout.SectorBytes, f.Size - at));
                    if (!ok) bad++;
                }
            }
            if (bad > 0) { f.Problem = bad + " damaged sectors"; f.Damaged = true; }
            return r;
        }

        /// <summary>A text ends at a mark, and what follows is left from before. WordStar uses the high bit of the letters.</summary>
        public override byte[] TextPart(DiskFile f, byte[] content)
        {
            int n = Array.IndexOf(content, EndOfText);
            byte[] r = new byte[n < 0 ? content.Length : n];
            for (int i = 0; i < r.Length; i++) r[i] = (byte)(content[i] & 0x7F);
            return r;
        }
    }
}
