// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// MFS and HFS file systems of Macintosh floppies, described in Inside Macintosh, volumes II and IV.
    /// Files with a resource fork are extracted as MacBinary, which keeps both forks and the type.
    /// </summary>
    public sealed class MacVolume : Volume
    {
        const int SectorBytes = 512, HeaderBytes = 128;

        /// <summary>A file or a folder of the disk, for the changes.</summary>
        internal sealed class Entry
        {
            public int Parent, Id, At;  // folder, number, and place of an MFS entry in the image
            public byte[] Name;
        }

        internal readonly Dictionary<string, Entry> Entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase); // by path
        internal const int Locked = 1, Invisible = 2;
        static readonly int[] bits = { Locked, Invisible };
        static readonly string[] bitNames = { "Locked (L)", "Invisible (I)" };
        public override int LabelLength { get { return 27; } }
        public override int[] AttributeBits { get { return bits; } }
        public override string[] AttributeNames { get { return bitNames; } }
        public override string AttributeText(int a) { return a < 0 ? "" : ((a & Locked) != 0 ? "L" : "") + ((a & Invisible) != 0 ? "I" : ""); }
        internal static string WindowsName(string name) { return SafeName(name); }

        sealed class Fork
        {
            public int Size;
            public List<int> Blocks = new List<int>(); // allocation blocks
            public bool Broken;
        }

        sealed class MacFile
        {
            public string Name;
            public byte[] Finder;  // type, creator, flags, position and folder: 16 bytes
            public int Created, Changed;
            public Fork Data, Resource;
            public int Attributes;
            public Entry Entry;
        }

        readonly DiskSource disk;
        readonly bool pc;          // 1440K disks have PC sectors
        readonly bool hfs;
        readonly int count, blockBytes, firstSector, total;
        readonly List<MacFile> files = new List<MacFile>();
        int[] chain;               // MFS: next allocation block
        readonly Dictionary<long, List<int[]>> overflow = new Dictionary<long, List<int[]>>(); // HFS: more extents of a fork

        public override int KBytes { get { return total / 2; } }
        public override int CodePage { get { return 10000; } }

        public MacVolume(DiskSource d, bool pcSectors)
        {
            disk = d; pc = pcSectors;
            bool ok;
            byte[] m = Sector(2, true, out ok);
            if (!ok) throw new InvalidDataException("The volume information of this Macintosh disk cannot be read.");
            if (!IsVolume(m, 0)) throw new InvalidDataException("No MFS or HFS file system found on this Macintosh disk: it may have its own.");
            hfs = Word(m, 0) == 0x4244;
            count = Word(m, 18); blockBytes = Long(m, 20); firstSector = Word(m, 28);
            int end = firstSector + count * (blockBytes / SectorBytes);
            total = pc ? 2880 : end > 800 ? 1600 : 800;
            FreeBytes = Word(m, 34) * (long)blockBytes;
            Label = Text(m, 36, 27);
            if (hfs) ListHfs(m); else ListMfs(m);
        }

        /// <summary>The volume information is in sector 2, at 1024 bytes from the beginning.</summary>
        public static bool IsVolume(byte[] b, int at)
        {
            if (b.Length < at + SectorBytes || Word(b, at) != 0x4244 && Word(b, at) != 0xD2D7) return false;
            int size = Long(b, at + 20);
            return size >= SectorBytes && size <= 65536 && size % SectorBytes == 0 && Word(b, at + 18) * (long)size <= 1474560;
        }

        static int Word(byte[] b, int i) { return b[i] << 8 | b[i + 1]; }
        static int Long(byte[] b, int i) { return b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]; }

        static string Text(byte[] b, int at, int limit) { return Encoding.GetEncoding(10000).GetString(b, at + 1, Math.Min((int)b[at], limit)); }

        static DateTime? Date(int seconds)
        {
            if (seconds == 0) return null;
            return new DateTime(1904, 1, 1).AddSeconds((uint)seconds);
        }

        byte[] Sector(int n, bool needed, out bool ok)
        {
            return Block(disk, n, pc, total > 800 ? 2 : 1, needed, out ok);
        }

        /// <summary>A block of 512 bytes, for the other file systems too that use these disks.</summary>
        internal static byte[] Block(DiskSource disk, int n, bool pc, int heads, bool needed, out bool ok)
        {
            if (pc) return disk.Read(n / 36, n / 18 % 2, n % 18 + 1, n * SectorBytes, SectorBytes, needed, out ok);
            int c = 0, left = n; // the outer tracks have more sectors
            while (c < 80 && left >= Mac.SectorsOf(c) * heads) left -= Mac.SectorsOf(c++) * heads;
            if (c == 80) { ok = false; return null; }
            return disk.Read(c, left / Mac.SectorsOf(c), left % Mac.SectorsOf(c), n * SectorBytes, SectorBytes, needed, out ok);
        }

        byte[] Sectors(int first, int number, HashSet<int> bad)
        {
            byte[] r = new byte[number * SectorBytes];
            for (int i = 0; i < number; i++)
            {
                bool ok;
                byte[] s = Sector(first + i, true, out ok);
                if (!ok) bad.Add(i);
                if (s != null) Array.Copy(s, 0, r, i * SectorBytes, SectorBytes);
            }
            return r;
        }

        /// <summary>bad gets the damaged sectors, counted from the beginning of the fork.</summary>
        byte[] ReadFork(Fork f, HashSet<int> bad)
        {
            int per = blockBytes / SectorBytes, sectors = Math.Min((f.Size + SectorBytes - 1) / SectorBytes, f.Blocks.Count * per);
            byte[] r = new byte[Math.Min(f.Size, sectors * SectorBytes)];
            for (int i = 0; i < sectors; i++)
            {
                bool ok;
                byte[] s = Sector(firstSector + f.Blocks[i / per] * per + i % per, true, out ok);
                if (!ok) bad.Add(i);
                if (s != null) Array.Copy(s, 0, r, i * SectorBytes, Math.Min(SectorBytes, r.Length - i * SectorBytes));
            }
            return r;
        }

        void Add(string path, MacFile m)
        {
            DiskFile f = new DiskFile();
            f.Path = Unique(path + SafeName(m.Name) + (m.Resource.Size > 0 ? ".bin" : ""), Entries.ContainsKey);
            Entries[f.Path] = m.Entry; f.Attributes = m.Attributes;
            f.Size = (long)m.Data.Size + m.Resource.Size;
            f.Time = Date(m.Changed);
            f.Cluster = files.Count;
            files.Add(m); Files.Add(f);
        }

        static Entry Note(int parent, int id, byte[] b, int name, int at)
        {
            Entry e = new Entry();
            e.Parent = parent; e.Id = id; e.At = at;
            e.Name = new byte[b[name]]; Array.Copy(b, name + 1, e.Name, 0, e.Name.Length);
            return e;
        }

        static int AttributesOf(int flags, byte[] finder) { return ((flags & 1) != 0 ? Locked : 0) | ((finder[8] & 0x40) != 0 ? Invisible : 0); }

        /// <summary>The data of a file, then its resources.</summary>
        internal byte[] Forks(DiskFile f)
        {
            MacFile m = files[f.Cluster];
            HashSet<int> bad = new HashSet<int>();
            List<byte> l = new List<byte>(ReadFork(m.Data, bad)); l.AddRange(ReadFork(m.Resource, bad));
            f.Damaged = bad.Count > 0 || m.Data.Broken || m.Resource.Broken;
            return l.ToArray();
        }

        int Needed(int size) { return size < 0 || size > 1474560 ? -1 : (size + blockBytes - 1) / blockBytes; }

        // ---------------------------------------------------------------- MFS

        void ListMfs(byte[] m)
        {
            // The map holds 12 bits for each block, and the first block is number 2.
            HashSet<int> bad = new HashSet<int>();
            byte[] map = Sectors(2, (64 + count * 3 / 2 + SectorBytes) / SectorBytes, bad);
            if (bad.Count > 0) TableDamaged = true;
            chain = new int[count];
            for (int i = 0; i < count; i++)
            {
                int at = 64 + i * 3 / 2;
                chain[i] = i % 2 == 0 ? map[at] << 4 | map[at + 1] >> 4 : (map[at] & 15) << 8 | map[at + 1];
            }
            bad.Clear();
            byte[] d = Sectors(Word(m, 14), Math.Min(Word(m, 16), 64), bad);
            DamagedFolders = bad.Count > 0 ? 1 : 0;
            for (int s = 0; s < d.Length; s += SectorBytes)
            {
                if (bad.Contains(s / SectorBytes)) continue;
                for (int e = s; e + 51 < s + SectorBytes && (d[e] & 0x80) != 0; )
                {
                    if (e + 51 + d[e + 50] > s + SectorBytes) { DamagedFolders = 1; break; }
                    MacFile f = new MacFile();
                    f.Name = Text(d, e + 50, 255);
                    f.Finder = new byte[16]; Array.Copy(d, e + 2, f.Finder, 0, 16);
                    f.Data = Chain(Word(d, e + 22), Long(d, e + 24)); f.Resource = Chain(Word(d, e + 32), Long(d, e + 34));
                    f.Created = Long(d, e + 42); f.Changed = Long(d, e + 46);
                    f.Entry = Note(2, Long(d, e + 18), d, e + 50, Word(m, 14) * SectorBytes + e);
                    f.Attributes = AttributesOf(d[e], f.Finder);
                    Add("", f);
                    e += 51 + d[e + 50]; e += e % 2;
                }
            }
        }

        Fork Chain(int start, int size)
        {
            Fork f = new Fork();
            f.Size = size;
            int needed = Needed(size);
            if (needed < 0) { f.Size = 0; f.Broken = true; return f; }
            for (int b = start; f.Blocks.Count < needed; b = chain[b - 2])
            {
                if (b < 2 || b - 2 >= count || f.Blocks.Count > count) { f.Broken = true; break; }
                f.Blocks.Add(b - 2);
            }
            return f;
        }

        // ---------------------------------------------------------------- HFS

        void ListHfs(byte[] m)
        {
            int size = Long(m, 130);
            if (size > 0)
            {
                byte[] t = Tree(Extents(3, false, size, m, 134));
                foreach (int r in Records(t))
                {
                    if (t[r] != 7 || r + 20 > t.Length) continue;
                    long key = (long)(uint)Long(t, r + 2) << 8 | t[r + 1];
                    List<int[]> l;
                    if (!overflow.TryGetValue(key, out l)) overflow[key] = l = new List<int[]>();
                    for (int i = 0; i < 3; i++) if (Word(t, r + 10 + i * 4) > 0) l.Add(new int[] { Word(t, r + 6) * 4 + i, Word(t, r + 8 + i * 4), Word(t, r + 10 + i * 4) });
                }
                foreach (List<int[]> l in overflow.Values) l.Sort(delegate(int[] x, int[] y) { return x[0].CompareTo(y[0]); });
            }
            byte[] c = Tree(Extents(4, false, Long(m, 146), m, 150));
            Dictionary<int, KeyValuePair<int, string>> folders = new Dictionary<int, KeyValuePair<int, string>>();
            Dictionary<int, KeyValuePair<DateTime?, int>> about = new Dictionary<int, KeyValuePair<DateTime?, int>>();
            Dictionary<int, Entry> notes = new Dictionary<int, Entry>();
            List<KeyValuePair<int, MacFile>> found = new List<KeyValuePair<int, MacFile>>();
            foreach (int r in Records(c))
            {
                int d = r + 1 + c[r]; d += d % 2;
                if (c[r] < 6 || d + 2 > c.Length) continue;
                int parent = Long(c, r + 2);
                string name = Text(c, r + 6, 31);
                if (c[d] == 1 && d + 70 <= c.Length)
                {
                    int id = Long(c, d + 6);
                    folders[id] = new KeyValuePair<int, string>(parent, name);
                    about[id] = new KeyValuePair<DateTime?, int>(Date(Long(c, d + 14)), (c[d + 30] & 0x40) != 0 ? Invisible : 0);
                    notes[id] = Note(parent, id, c, r + 6, 0);
                }
                else if (c[d] == 2 && d + 102 <= c.Length)
                {
                    MacFile f = new MacFile();
                    int id = Long(c, d + 20);
                    f.Name = name;
                    f.Finder = new byte[16]; Array.Copy(c, d + 4, f.Finder, 0, 16);
                    f.Data = Extents(id, false, Long(c, d + 26), c, d + 74); f.Resource = Extents(id, true, Long(c, d + 36), c, d + 86);
                    f.Created = Long(c, d + 44); f.Changed = Long(c, d + 48);
                    f.Entry = Note(parent, id, c, r + 6, 0); f.Attributes = AttributesOf(c[d + 2], f.Finder);
                    found.Add(new KeyValuePair<int, MacFile>(parent, f));
                }
            }
            foreach (int id in folders.Keys)
            {
                if (id == 2) continue;
                string path = PathOf(folders, id).TrimEnd('\\');
                if (Entries.ContainsKey(path)) continue; // the same name for Windows: its files are together with the others
                Folders.Add(path); FolderInfo[path] = about[id]; Entries[path] = notes[id];
            }
            foreach (KeyValuePair<int, MacFile> f in found) Add(PathOf(folders, f.Key), f.Value);
        }

        /// <summary>Path of a folder with a \ at the end. The root is folder 2.</summary>
        static string PathOf(Dictionary<int, KeyValuePair<int, string>> folders, int id)
        {
            string path = "";
            KeyValuePair<int, string> f;
            for (int depth = 0; id != 2 && depth < 32; depth++, id = f.Key)
            {
                if (!folders.TryGetValue(id, out f)) return "Lost folder " + id + "\\" + path;
                path = SafeName(f.Value) + "\\" + path;
            }
            return path;
        }

        /// <summary>The first three extents are in the record of the file, the others in their own tree.</summary>
        Fork Extents(int id, bool resource, int size, byte[] b, int at)
        {
            Fork f = new Fork();
            f.Size = size;
            int needed = Needed(size);
            if (needed < 0) { f.Size = 0; f.Broken = true; return f; }
            List<int[]> l = new List<int[]>(), more;
            for (int i = 0; i < 3; i++) l.Add(new int[] { i, Word(b, at + i * 4), Word(b, at + 2 + i * 4) });
            if (overflow.TryGetValue((long)(uint)id << 8 | (resource ? 0xFFu : 0u), out more)) l.AddRange(more);
            foreach (int[] e in l)
                for (int i = 0; i < e[2] && f.Blocks.Count < needed; i++)
                {
                    if (e[1] + i >= count) { f.Broken = true; return f; }
                    f.Blocks.Add(e[1] + i);
                }
            if (f.Blocks.Count < needed) f.Broken = true;
            return f;
        }

        /// <summary>Reads a B-tree. Damaged nodes are cleared, so that they have no records.</summary>
        byte[] Tree(Fork f)
        {
            HashSet<int> bad = new HashSet<int>();
            byte[] t = ReadFork(f, bad);
            foreach (int n in bad) Array.Clear(t, n * SectorBytes, Math.Min(SectorBytes, t.Length - n * SectorBytes));
            if (bad.Count > 0 || f.Broken) DamagedFolders++;
            return t;
        }

        /// <summary>Positions of the records in the leaves of a tree, in order.</summary>
        List<int> Records(byte[] t)
        {
            List<int> nodes = new List<int>(), l = new List<int>();
            HashSet<int> seen = new HashSet<int>();
            int count = t.Length / SectorBytes;
            bool whole = count > 0 && t[8] == 1;
            for (int n = whole ? Long(t, 24) : 0; n != 0; n = Long(t, n * SectorBytes))
            {
                if (n < 0 || n >= count || t[n * SectorBytes + 8] != 0xFF || !seen.Add(n)) { whole = false; break; }
                nodes.Add(n);
            }
            if (!whole)
            {
                // The chain is broken: any other leaf is better than nothing.
                if (DamagedFolders == 0) DamagedFolders++;
                for (int n = 1; n < count; n++) if (t[n * SectorBytes + 8] == 0xFF && seen.Add(n)) nodes.Add(n);
            }
            foreach (int n in nodes)
            {
                int start = n * SectorBytes, records = Word(t, start + 10);
                for (int i = 0; i < records && i < 200; i++)
                {
                    int at = Word(t, start + SectorBytes - 2 * (i + 1));
                    if (at >= 14 && at < SectorBytes - 8) l.Add(start + at);
                }
            }
            return l;
        }

        // ---------------------------------------------------------------- extraction

        public override byte[] ReadFile(DiskFile f)
        {
            MacFile m = files[f.Cluster];
            HashSet<int> bad = new HashSet<int>(), bad2 = new HashSet<int>();
            byte[] data = ReadFork(m.Data, bad), r = data;
            bool broken = m.Data.Broken || m.Resource.Broken;
            if (m.Resource.Size > 0) r = MacBinary(m, data, ReadFork(m.Resource, bad2));
            f.Problem = bad.Count + bad2.Count > 0 ? bad.Count + bad2.Count + " damaged sectors" : "";
            if (broken) f.Problem += (f.Problem != "" ? ", " : "") + "incomplete";
            f.Damaged = f.Problem != "";
            return r;
        }

        /// <summary>Texts are in the data fork.</summary>
        public override byte[] TextPart(DiskFile f, byte[] content)
        {
            if (files[f.Cluster].Resource.Size == 0) return content;
            byte[] r = new byte[Long(content, 83)];
            Array.Copy(content, HeaderBytes, r, 0, r.Length);
            return r;
        }

        static void Put(byte[] b, int at, int v) { for (int i = 0; i < 4; i++) b[at + i] = (byte)(v >> 24 - 8 * i); }

        /// <summary>MacBinary II: a header, then the two forks, each filled up to 128 bytes.</summary>
        static byte[] MacBinary(MacFile m, byte[] data, byte[] resource)
        {
            int second = HeaderBytes + (data.Length + 127) / 128 * 128;
            byte[] r = new byte[second + (resource.Length + 127) / 128 * 128], name = Encoding.GetEncoding(10000).GetBytes(m.Name);
            r[1] = (byte)Math.Min(name.Length, 63);
            Array.Copy(name, 0, r, 2, r[1]);
            Array.Copy(m.Finder, 0, r, 65, 9); // type, creator and the high byte of the flags
            Array.Copy(m.Finder, 10, r, 75, 6);
            r[101] = m.Finder[9];
            Put(r, 83, data.Length); Put(r, 87, resource.Length); Put(r, 91, m.Created); Put(r, 95, m.Changed);
            r[122] = r[123] = 129;
            int crc = Mfm.Crc(r, 0, 124, 0);
            r[124] = (byte)(crc >> 8); r[125] = (byte)crc;
            data.CopyTo(r, HeaderBytes); resource.CopyTo(r, second);
            return r;
        }
    }
}
