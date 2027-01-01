// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// Disks of the Akai samplers: blocks of 1024 bytes, which are also the sectors. The directory comes first, then the map of the
    /// blocks with a 16-bit number for each, then the label. The S3000 has a longer directory of its own after them.
    /// </summary>
    public sealed class AkaiVolume : Volume
    {
        const int BlockBytes = 1024, EntryBytes = 24, MapAt = 0x600, ShortDirectory = 64, LongDirectory = 510, LongDirectoryAt = 5, Reserved = 0x4000;
        const string Letters = "0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ#+-.";

        readonly DiskSource disk;
        readonly int blocks, perTrack;
        readonly byte[] head;
        readonly bool old, large; // S900 or S950, S3000
        readonly Dictionary<DiskFile, int> starts = new Dictionary<DiskFile, int>();

        public override int KBytes { get { return blocks; } }
        public override int CodePage { get { return 437; } }
        public override string Kind { get { return old ? "Akai S900 / S950" : large ? "Akai S3000" : "Akai S1000"; } }

        static int HeadBlocks(int blocks) { return blocks > 800 ? 5 : 4; }
        static int Word(byte[] b, int at) { return b[at] | b[at + 1] << 8; }

        /// <summary>Tells the first blocks of an Akai disk. They have no signature, so all the entries of the directory must make sense.</summary>
        static bool IsHead(byte[] b, int blocks)
        {
            int system = HeadBlocks(blocks), files = 0;
            bool old = Word(b, MapAt) == 0;
            for (int i = 0; i < system; i++) if (Word(b, MapAt + i * 2) != (old ? 0 : Reserved)) return false;
            if (!old && b[16] == 0xFF) return true; // the directory of an S3000 is elsewhere
            for (int e = 0; e < ShortDirectory * EntryBytes; e += EntryBytes)
            {
                if (b[e + 16] == 0) continue;
                if (!IsFile(b, e, blocks, old)) return false;
                int next = MapAt + Word(b, e + 20) * 2;
                if (next < 2 * BlockBytes && Word(b, next) == 0) return false;
                files++;
            }
            return files > 0 || !old;
        }

        static bool IsFile(byte[] b, int e, int blocks, bool old)
        {
            int type = b[e + 16] & 0x7F, size = b[e + 17] | b[e + 18] << 8 | b[e + 19] << 16, start = Word(b, e + 20);
            if ((type < 'a' || type > 'z') && (b[e + 16] < 'A' || b[e + 16] > 'Z')) return false;
            if (size == 0 || size > blocks * BlockBytes || start < HeadBlocks(blocks) || start >= blocks) return false;
            for (int i = 0; i < (old ? 10 : 12); i++) if (old ? b[e + i] != 0 && (b[e + i] < 32 || b[e + i] > 126) : b[e + i] >= Letters.Length) return false;
            return true;
        }

        /// <summary>Blocks of an Akai image, 0 when it is something else.</summary>
        internal static int Blocks(byte[] image)
        {
            int n = image.Length / BlockBytes;
            return image.Length % BlockBytes == 0 && (n == 800 || n == 1600) && IsHead(image, n) ? n : 0;
        }

        /// <summary>The same from track 0 of a disk.</summary>
        internal static int Blocks(TrackAnalysis a)
        {
            if (a == null || a.Amiga || a.Mac || a.Fm) return 0;
            byte[] b = new byte[10 * BlockBytes];
            int found = 0, n = a.CellUs < 1.33 ? 1600 : 800;
            foreach (Sector s in a.Best().Values)
            {
                if (s.N != 3 || s.R < 1 || s.R > n / 160) return 0;
                if (!s.DataOk) continue;
                s.Data.CopyTo(b, (s.R - 1) * BlockBytes);
                found |= 1 << s.R;
            }
            return (found & 6) == 6 && IsHead(b, n) ? n : 0;
        }

        internal static string Preset(int blocks) { return blocks > 800 ? "Akai S950 / S1000 1.6M" : "Akai S900 / S1000 800K"; }

        internal static Geometry GeometryOf(int blocks)
        {
            Geometry g = new Geometry();
            g.Cylinders = 80; g.Heads = 2; g.Sectors = blocks / 160; g.SectorBytes = BlockBytes;
            g.TrackBytes = blocks > 800 ? 12500 : 6250; g.CellUs = blocks > 800 ? 1 : 2;
            return g;
        }

        public AkaiVolume(DiskSource d, int blocks)
        {
            disk = d; this.blocks = blocks; perTrack = blocks / 160;
            int system = HeadBlocks(blocks), count = ShortDirectory;
            head = new byte[system * BlockBytes];
            bool ok;
            for (int i = 0; i < system; i++)
            {
                byte[] b = Block(i, true, out ok);
                if (b != null) b.CopyTo(head, i * BlockBytes);
                if (!ok) { TableDamaged = true; if (i < 2) DamagedFolders = 1; }
            }
            old = Word(head, MapAt) == 0; large = !old && head[16] == 0xFF;
            if (!old) Label = Name(head, MapAt + blocks * 2);
            for (int i = system; i < blocks; i++) if (Next(i) == 0) FreeBytes += BlockBytes;
            byte[] directory = head;
            if (large)
            {
                count = LongDirectory;
                directory = new byte[12 * BlockBytes];
                for (int i = 0; i < 12; i++)
                {
                    byte[] b = Block(LongDirectoryAt + i, true, out ok);
                    if (b != null) b.CopyTo(directory, i * BlockBytes);
                    if (!ok) DamagedFolders = 1;
                }
            }
            for (int e = 0; e < count * EntryBytes; e += EntryBytes)
            {
                int type = directory[e + 16];
                if (type == 0) continue;
                if (!IsFile(directory, e, blocks, old)) { DamagedFolders = 1; continue; }
                DiskFile f = new DiskFile();
                // S for samples and P for programs, then the sampler: those of an S950 can be compressed.
                string kind = type < 'a' ? (char)type + "9" + (type == 'S' && Word(directory, e + 22) != 0 ? "C" : "") : char.ToUpperInvariant((char)(type & 0x7F)) + (type > 0x80 ? "3" : "1");
                f.Path = SafeName(Name(directory, e) + "." + kind);
                f.Size = directory[e + 17] | directory[e + 18] << 8 | directory[e + 19] << 16;
                Files.Add(f); starts[f] = Word(directory, e + 20);
            }
        }

        string Name(byte[] b, int at)
        {
            StringBuilder s = new StringBuilder();
            for (int i = 0; i < (old ? 10 : 12) && !(old && b[at + i] == 0); i++) s.Append(old ? (char)b[at + i] : b[at + i] < Letters.Length ? Letters[b[at + i]] : '_');
            return s.ToString().Trim();
        }

        int Next(int block) { return Word(head, MapAt + block * 2); }

        byte[] Block(int n, bool needed, out bool ok)
        {
            int track = n / perTrack;
            return disk.Read(track / 2, track % 2, n % perTrack + 1, n * BlockBytes, BlockBytes, needed, out ok);
        }

        static string KindOf(DiskFile f) { return Path.GetExtension(f.Path); }

        public override bool HasSounds(DiskFile f) { return Array.IndexOf(new string[] { ".S9", ".S9C", ".S1", ".S3" }, KindOf(f)) >= 0; }

        protected override List<Sound> Sounds(DiskFile f, byte[] b)
        {
            string kind = KindOf(f);
            List<Sound> l = new List<Sound>();
            l.Add(kind == ".S1" ? Samples.Akai1000(b, 150) : kind == ".S3" ? Samples.Akai1000(b, 192) : Samples.Akai900(b, kind == ".S9C"));
            return l;
        }

        public override byte[] ReadFile(DiskFile f)
        {
            byte[] r = new byte[f.Size];
            int bad = 0, block = starts[f], at = 0;
            HashSet<int> used = new HashSet<int>();
            for (; at < r.Length && block >= HeadBlocks(blocks) && block < blocks && used.Add(block); at += BlockBytes, block = Next(block))
            {
                bool ok;
                byte[] b = Block(block, true, out ok);
                if (b != null) Array.Copy(b, 0, r, at, Math.Min(BlockBytes, r.Length - at));
                if (!ok) bad++;
            }
            f.Problem = bad == 0 ? "" : bad + (disk.IsImage ? " sectors missing in the image" : " damaged sectors");
            if (at < r.Length) f.Problem += (bad > 0 ? ", and " : "") + "the list of its blocks is damaged";
            f.Damaged = f.Problem != "";
            return r;
        }
    }

    /// <summary>
    /// Disks of the Ensoniq samplers (EPS, EPS-16 Plus, ASR) and of the VFX-SD and SD-1 synthesizers, which are the same: sectors of 512
    /// bytes from 0, the main directory in the blocks 3 and 4, then the map with 3 bytes for each block. The numbers begin with the high byte.
    /// The files of the samplers are extracted as EFE or EFA ones, with the header that other programs expect.
    /// </summary>
    public sealed class EnsoniqVolume : Volume
    {
        const int BlockBytes = 512, EntryBytes = 26, DirectoryEntries = 39, MapStart = 5, PerMapBlock = 170, Folder = 2, Parent = 8, Instrument = 3;

        sealed class Entry { public int Type, Blocks, Joined, Start, Index, Bytes; public byte[] Name; }

        static readonly string[] Types = { "", "OS", "", "", "Bank", "Sequence", "Song", "SysEx", "", "Macro",
            "1 program", "6 programs", "30 programs", "60 programs", "1 preset", "10 presets", "20 presets", "1 sequence", "30 sequences", "60 sequences", "SysEx", "Setup", "OS",
            "Bank", "Effect", "Sequence", "Song", "OS" };
        /// <summary>The same in the header of an EFE.</summary>
        static readonly Dictionary<int, string> HeaderTypes = new Dictionary<int, string> { { 1, "EPS-OS" }, { 3, "Instr" }, { 4, "EPS-Bnk" }, { 5, "Seq" }, { 6, "Song" }, { 7, "Sys-Ex" }, { 9, "Macro" },
            { 23, "Bank" }, { 24, "Effect" }, { 25, "Seq" }, { 26, "Song" }, { 27, "EPS-OS" } };

        readonly DiskSource disk;
        readonly int blocks, perTrack;
        readonly int[] map;
        readonly Dictionary<DiskFile, Entry> entries = new Dictionary<DiskFile, Entry>();

        public override int KBytes { get { return blocks / 2; } }
        public override int CodePage { get { return 437; } }
        public override string Kind { get { return "Ensoniq"; } }

        static int Number(byte[] b, int at, int bytes) { int n = 0; for (int i = 0; i < bytes; i++) n = n << 8 | b[at + i]; return n; }

        static bool Has(byte[] b, int at, string id) { return b[at] == id[0] && b[at + 1] == id[1]; }

        /// <summary>Signatures of the first blocks: two are enough, because one of the sectors can be damaged.</summary>
        static bool IsHead(byte[] b)
        {
            return (Has(b, BlockBytes + 38, "ID") ? 1 : 0) + (Has(b, 2 * BlockBytes + 28, "OS") ? 1 : 0) + (Has(b, 5 * BlockBytes - 2, "DR") ? 1 : 0) + (Has(b, 6 * BlockBytes - 2, "FB") ? 1 : 0) >= 2;
        }

        /// <summary>Blocks of an Ensoniq image, 0 when it is something else.</summary>
        internal static int Blocks(byte[] image)
        {
            return (image.Length == 1600 * BlockBytes || image.Length == 3200 * BlockBytes) && IsHead(image) ? image.Length / BlockBytes : 0;
        }

        /// <summary>The same from track 0 of a disk.</summary>
        internal static int Blocks(TrackAnalysis a)
        {
            if (a == null || a.Amiga || a.Mac || a.Fm) return 0;
            byte[] b = new byte[20 * BlockBytes];
            int n = a.CellUs < 1.33 ? 3200 : 1600;
            foreach (Sector s in a.Best().Values)
            {
                if (s.N != 2 || s.R >= n / 160) return 0;
                if (s.DataOk) s.Data.CopyTo(b, s.R * BlockBytes);
            }
            return IsHead(b) ? n : 0;
        }

        internal static string Preset(int blocks) { return blocks > 1600 ? "Ensoniq ASR 1.6M" : "Ensoniq EPS / ASR 800K"; }

        internal static Geometry GeometryOf(int blocks)
        {
            Geometry g = new Geometry();
            g.Cylinders = 80; g.Heads = 2; g.Sectors = blocks / 160; g.FirstSector = 0;
            g.TrackBytes = blocks > 1600 ? 12500 : 6250; g.CellUs = blocks > 1600 ? 1 : 2;
            return g;
        }

        public EnsoniqVolume(DiskSource d, int blocks)
        {
            disk = d; this.blocks = blocks; perTrack = blocks / 160;
            bool ok;
            byte[] b = Block(1, true, out ok);
            if (ok && b[30] == 0xFF) Label = Text(b, 31, 7);
            b = Block(2, true, out ok);
            if (ok) FreeBytes = (long)Math.Min(blocks, (uint)Number(b, 0, 4)) * BlockBytes;
            map = new int[blocks];
            for (int i = 0; i < blocks; i += PerMapBlock)
            {
                b = Block(MapStart + i / PerMapBlock, true, out ok);
                if (!ok) TableDamaged = true;
                for (int k = 0; b != null && k < PerMapBlock && i + k < blocks; k++) map[i + k] = Number(b, k * 3, 3);
            }
            Entry root = new Entry();
            root.Start = 3; root.Blocks = root.Joined = 2;
            List(root, "", new HashSet<int>());
        }

        static string Text(byte[] b, int at, int length) { return Encoding.ASCII.GetString(b, at, length).Replace('\0', ' ').Trim(); }

        void List(Entry folder, string path, HashSet<int> seen)
        {
            if (!seen.Add(folder.Start)) return;
            byte[] b = new byte[2 * BlockBytes];
            int bad = Copy(folder, b, 0);
            if (bad > 0) DamagedFolders++;
            for (int at = 0; at < DirectoryEntries * EntryBytes; at += EntryBytes)
            {
                Entry e = new Entry();
                e.Type = b[at + 1];
                if (e.Type == 0 || e.Type == Parent) continue;
                e.Blocks = Number(b, at + 14, 2); e.Joined = Number(b, at + 16, 2); e.Start = Number(b, at + 18, 4);
                e.Index = b[at + 22]; e.Bytes = Number(b, at + 23, 3);
                if (e.Blocks == 0 || e.Blocks > blocks || e.Start < MapStart || e.Start >= blocks) { if (bad == 0) DamagedFolders++; continue; }
                e.Name = new byte[12];
                Array.Copy(b, at + 2, e.Name, 0, 12);
                string name = Text(e.Name, 0, 12);
                if (e.Type == Folder)
                {
                    string inner = Path.Combine(path, SafeName(name == "" ? "Folder " + (at / EntryBytes + 1) : name));
                    Folders.Add(inner);
                    List(e, inner, seen);
                    continue;
                }
                if (name == "") name = "File " + (at / EntryBytes + 1);
                string kind = e.Type < Types.Length ? Types[e.Type] : "type " + e.Type;
                DiskFile f = new DiskFile();
                f.Path = Path.Combine(path, SafeName(name + (kind == "" || e.Type == Instrument ? "" : " [" + kind + "]") + (IsSynth(e) ? ".SD1" : blocks > 1600 ? ".EFA" : ".EFE")));
                f.Size = IsSynth(e) ? SynthBytes(e) : (e.Blocks + 1) * BlockBytes;
                Files.Add(f); entries[f] = e;
            }
        }

        static bool IsSynth(Entry e) { return e.Type >= 10 && e.Type <= 22; }

        /// <summary>Only the synthesizers note the length in bytes.</summary>
        static int SynthBytes(Entry e) { return (e.Bytes + BlockBytes - 1) / BlockBytes == e.Blocks ? e.Bytes : e.Blocks * BlockBytes; }

        byte[] Block(int n, bool needed, out bool ok)
        {
            int track = n / perTrack;
            return disk.Read(track / 2, track % 2, n % perTrack, n * BlockBytes, BlockBytes, needed, out ok);
        }

        /// <summary>Copies the blocks of a file and returns how many could not be read, or -1 when the map does not lead to all of them.</summary>
        int Copy(Entry e, byte[] to, int at)
        {
            int bad = 0, block = e.Start;
            for (int i = 0; i < e.Blocks && at < to.Length; i++, at += BlockBytes)
            {
                // The entry tells how many blocks are in a row from the first: the map is needed only after them.
                if (i > 0) block = i < e.Joined ? block + 1 : map[block];
                if (block < MapStart - 2 || block >= blocks) return -1;
                bool ok;
                byte[] b = Block(block, true, out ok);
                if (b != null) Array.Copy(b, 0, to, at, Math.Min(BlockBytes, to.Length - at));
                if (!ok) bad++;
            }
            return bad;
        }

        public override bool HasSounds(DiskFile f) { return entries[f].Type == Instrument; }

        protected override List<Sound> Sounds(DiskFile f, byte[] b) { return Samples.Ensoniq(b, BlockBytes); }

        public override byte[] ReadFile(DiskFile f)
        {
            Entry e = entries[f];
            byte[] r = new byte[f.Size];
            int lead = IsSynth(e) ? 0 : BlockBytes, bad = Copy(e, r, lead);
            if (lead > 0)
            {
                string type;
                if (!HeaderTypes.TryGetValue(e.Type, out type)) type = "Unknown";
                Encoding.ASCII.GetBytes("\r\n" + (blocks > 1600 ? "Asr" : "Eps") + " File:       ").CopyTo(r, 0);
                for (int i = 0; i < 12; i++) r[0x12 + i] = e.Name[i] == 0 ? (byte)' ' : e.Name[i];
                Encoding.ASCII.GetBytes(type.PadRight(15)).CopyTo(r, 0x1E);
                r[0x2F] = 0x0D; r[0x30] = 0x0A; r[0x31] = 0x1A; r[0x32] = (byte)e.Type;
                r[0x34] = (byte)(e.Blocks >> 8); r[0x35] = (byte)e.Blocks; r[0x36] = (byte)(e.Joined >> 8); r[0x37] = (byte)e.Joined;
                r[0x38] = (byte)(e.Start >> 16); r[0x39] = (byte)(e.Start >> 8); r[0x3A] = (byte)e.Start; r[0x3B] = (byte)e.Index;
            }
            f.Problem = bad == 0 ? "" : bad < 0 ? "the list of its blocks is damaged" : bad + (disk.IsImage ? " sectors missing in the image" : " damaged sectors");
            f.Damaged = bad != 0;
            return r;
        }
    }
}
