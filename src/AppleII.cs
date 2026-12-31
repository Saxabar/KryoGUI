// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>Images of Apple II and IIgs disks: 2MG, a header before the sectors, and PO, only the sectors.</summary>
    public static class AppleII
    {
        public const string Preset = "Apple II 3.5\" 800K";
        public const int Order = 0x24; // format byte of 800K Apple II disks, for the GCR tracks they share with the Mac

        const int HeaderBytes = 64, InDosOrder = 0, InProDosOrder = 1;
        static readonly int[] Sizes = { 143360, 409600, 737280, 819200, 1474560 };

        public static bool Is2mg(byte[] b) { return StartOf(b) >= 0; }

        /// <summary>Where the 2MG header is, -1 when there is none. Files that come from a Mac can have a MacBinary header before it.</summary>
        static int StartOf(byte[] b)
        {
            if (b.Length > HeaderBytes && Encoding.ASCII.GetString(b, 0, 4) == "2IMG") return 0;
            return b.Length > 128 + HeaderBytes && b[0] == 0 && b[1] > 0 && b[1] < 64 && Encoding.ASCII.GetString(b, 128, 4) == "2IMG" ? 128 : -1;
        }

        /// <summary>The sectors of a 2MG image. The sizes in the header are often wrong: the length of the file decides.</summary>
        public static byte[] Read2mg(byte[] b, out string note)
        {
            note = "";
            if (!Is2mg(b)) throw new InvalidDataException("This is not a 2MG image.");
            if (StartOf(b) > 0)
            {
                byte[] inside = new byte[b.Length - StartOf(b)];
                Array.Copy(b, StartOf(b), inside, 0, inside.Length);
                b = inside;
            }
            int format = BitConverter.ToInt32(b, 12), start = BitConverter.ToInt32(b, 24);
            if (start < 48 || start > 4096) start = HeaderBytes;
            int size = 0;
            foreach (int s in Sizes) if (b.Length - start >= s) size = s;
            if (b.Length - start > 2 * 1024 * 1024) throw new InvalidDataException("This 2MG image is of a hard disk, not of a floppy.");
            if (size == 0) throw new InvalidDataException("This 2MG image is cut.");
            if (format != InProDosOrder && !(format == InDosOrder && size == 143360)) throw new InvalidDataException("This kind of 2MG image is not supported.");
            byte[] r = new byte[size];
            Array.Copy(b, start, r, 0, size);
            if (format == InDosOrder) r = FromDosOrder(r);
            return r;
        }

        /// <summary>DOS 3.3 numbers the 256-byte sectors of a track in another way.</summary>
        static byte[] FromDosOrder(byte[] b)
        {
            byte[] r = new byte[b.Length];
            for (int i = 0; i < b.Length / 256; i++)
            {
                int s = i % 16;
                Array.Copy(b, (i - s + (s == 0 || s == 15 ? s : 15 - s)) * 256, r, i * 256, 256);
            }
            return r;
        }

        public static byte[] Build2mg(byte[] sectors)
        {
            byte[] r = new byte[HeaderBytes + sectors.Length];
            Encoding.ASCII.GetBytes("2IMGKFGU").CopyTo(r, 0);
            r[8] = HeaderBytes; r[10] = 1; r[12] = InProDosOrder;
            BitConverter.GetBytes(sectors.Length / 512).CopyTo(r, 20);
            BitConverter.GetBytes(HeaderBytes).CopyTo(r, 24);
            BitConverter.GetBytes(sectors.Length).CopyTo(r, 28);
            sectors.CopyTo(r, HeaderBytes);
            return r;
        }

        /// <summary>Tells the first block of the main folder of a ProDOS disk, which is always the third one.</summary>
        public static bool IsProDos(byte[] b, int at)
        {
            return b.Length >= at + 512 && b[at] == 0 && b[at + 1] == 0 && b[at + 4] >> 4 == 15 && (b[at + 4] & 15) > 0 && b[at + 5] >= 'A' && b[at + 5] <= 'Z'
                && b[at + 0x23] == 0x27 && b[at + 0x24] == 13;
        }

        /// <summary>The sectors of an 800K Apple II image, null when this is something else.</summary>
        public static byte[] Sectors(string path, byte[] b, out string note)
        {
            note = "";
            string ext = Path.GetExtension(path).ToLowerInvariant();
            byte[] d = Is2mg(b) ? Read2mg(b, out note) : Mac.IsDiskCopy(b) ? Mac.ReadDiskCopy(b, out note) : b;
            return d.Length == 819200 && (Is2mg(b) || ext == ".po" || IsProDos(d, 1024)) ? d : null;
        }
    }

    /// <summary>File system of Apple II ProDOS disks, used by the Apple IIgs too.</summary>
    public sealed class ProDosVolume : Volume
    {
        const int BlockBytes = 512, EntryBytes = 39, EntriesInBlock = 13;
        const int Seedling = 1, Sapling = 2, Tree = 3, Extended = 5, Folder = 13;

        sealed class Fork { public int Kind, Key, Size; }

        readonly DiskSource disk;
        readonly bool pc;
        readonly int total;
        readonly Dictionary<DiskFile, Fork> forks = new Dictionary<DiskFile, Fork>();
        readonly Dictionary<int, byte[]> indexes = new Dictionary<int, byte[]>();
        readonly HashSet<int> visited = new HashSet<int>();

        public override int KBytes { get { return total / 2; } }
        public override int CodePage { get { return 10000; } }

        public ProDosVolume(DiskSource d, bool pcSectors)
        {
            disk = d; pc = pcSectors;
            bool ok;
            total = pc ? 2880 : 1600;
            byte[] m = Block(2, true, out ok);
            if (!ok) throw new InvalidDataException("The main folder of this ProDOS disk cannot be read.");
            // Images of hard disks were also cut to the size of a floppy: the disk decides.
            int own = Word(m, 0x29);
            total = pc ? 2880 : disk.IsImage ? disk.ImageBytes / BlockBytes : 1600;
            if (own < total && own > 0) total = own;
            Label = Name(m, 4, 0x1A);
            CountFree(Word(m, 0x27));
            List(2, "", 0);
        }

        static int Word(byte[] b, int i) { return b[i] | b[i + 1] << 8; }

        /// <summary>GS/OS keeps the small letters of a name as bits in a field that ProDOS does not use.</summary>
        static string Name(byte[] b, int at, int bitsAt)
        {
            int bits = Word(b, bitsAt);
            StringBuilder s = new StringBuilder();
            for (int i = 0; i < (b[at] & 15); i++)
            {
                char c = (char)(b[at + 1 + i] & 0x7F);
                s.Append((bits & 0x8000) != 0 && (bits >> 14 - i & 1) != 0 ? char.ToLowerInvariant(c) : c);
            }
            return s.ToString();
        }

        static DateTime? Date(int day, int time)
        {
            int year = day >> 9, month = day >> 5 & 15, d = day & 31, hour = time >> 8 & 31, minute = time & 63;
            if (month < 1 || month > 12 || d < 1 || d > DateTime.DaysInMonth(2000, month) || hour > 23 || minute > 59) return null;
            try { return new DateTime(year % 100 + (year < 40 || year >= 100 ? 2000 : 1900), month, d, hour, minute, 0); }
            catch (ArgumentException) { return null; }
        }

        byte[] Block(int n, bool needed, out bool ok)
        {
            ok = false;
            return n < 0 || n >= total ? null : MacVolume.Block(disk, n, pc, 2, needed, out ok);
        }

        void CountFree(int first)
        {
            for (int i = 0; i < total; i += BlockBytes * 8)
            {
                bool ok;
                byte[] b = Block(first + i / (BlockBytes * 8), true, out ok);
                if (!ok) { TableDamaged = true; return; }
                for (int k = 0; k < BlockBytes * 8 && i + k < total; k++) if ((b[k / 8] >> 7 - k % 8 & 1) != 0) FreeBytes += BlockBytes;
            }
        }

        void List(int block, string path, int depth)
        {
            bool first = true;
            while (block != 0)
            {
                bool ok;
                if (!visited.Add(block)) return;
                byte[] b = Block(block, true, out ok);
                // The first entry of a folder describes the folder itself.
                if (!ok || first && b[4] >> 4 != (depth == 0 ? 15 : 14)) { DamagedFolders++; return; }
                for (int i = first ? 1 : 0; i < EntriesInBlock; i++) Add(b, 4 + i * EntryBytes, path, depth);
                first = false;
                block = Word(b, 2);
            }
        }

        void Add(byte[] b, int at, string path, int depth)
        {
            int kind = b[at] >> 4, key = Word(b, at + 17);
            if (kind == 0 || (b[at] & 15) == 0) return;
            string name = path + SafeName(Name(b, at, at + 28));
            if (kind == Folder)
            {
                Folders.Add(name);
                if (depth < 16) List(key, name + "\\", depth + 1);
                return;
            }
            DateTime? time = Date(Word(b, at + 33), Word(b, at + 35)) ?? Date(Word(b, at + 24), Word(b, at + 26));
            if (kind != Extended) { AddFork(name, time, kind, key, Size(b, at + 21), true); return; }
            // A GS/OS file with two parts: its first block tells where they are.
            bool ok;
            byte[] m = Block(key, true, out ok);
            if (!ok) { DamagedFolders++; return; }
            AddFork(name, time, m[0] & 15, Word(m, 1), Size(m, 5), false);
            AddFork(name + ".rsrc", time, m[256] & 15, Word(m, 257), Size(m, 261), false);
        }

        static int Size(byte[] b, int at) { return Word(b, at) | b[at + 2] << 16; }

        void AddFork(string name, DateTime? time, int kind, int key, int size, bool always)
        {
            if (size == 0 && !always && name.EndsWith(".rsrc")) return;
            DiskFile f = new DiskFile();
            f.Path = name; f.Size = size; f.Time = time; f.Cluster = key;
            Fork k = new Fork();
            k.Kind = kind; k.Key = key; k.Size = size;
            forks[f] = k; Files.Add(f);
        }

        /// <summary>A block with the numbers of others. It is needed also while the disk only tells where the files are.</summary>
        byte[] Index(int n)
        {
            byte[] b;
            if (indexes.TryGetValue(n, out b)) return b;
            bool ok;
            b = Block(n, true, out ok);
            if (disk.Located != null)
            {
                Dictionary<int, SortedDictionary<int, KeyValuePair<int, int>>> located = disk.Located;
                SortedSet<int> wanted = new SortedSet<int>(disk.Wanted), doubtful = new SortedSet<int>(disk.Doubtful);
                disk.Located = null;
                try { b = Block(n, false, out ok); }
                finally { disk.Located = located; disk.Wanted.IntersectWith(wanted); disk.Doubtful.IntersectWith(doubtful); }
            }
            if (!ok) return null;
            return indexes[n] = b;
        }

        static int Entry(byte[] index, int i) { return index[i] | index[256 + i] << 8; }

        public override byte[] ReadFile(DiskFile f)
        {
            Fork k = forks[f];
            f.Damaged = false; f.Problem = "";
            int blocks = (k.Size + BlockBytes - 1) / BlockBytes, bad = 0;
            int most = k.Kind == Seedling ? 1 : k.Kind == Sapling ? 256 : 32768;
            if (k.Kind < Seedling || k.Kind > Tree || blocks > total && blocks > most)
            {
                f.Damaged = true; f.Problem = "wrong size or kind in the folder";
                return new byte[0];
            }
            byte[] r = new byte[k.Size];
            bool lost = false, longer = blocks > most;
            for (int i = 0; i < Math.Min(blocks, most); i++)
            {
                int n = k.Key;
                if (k.Kind != Seedling)
                {
                    int index = k.Key;
                    if (k.Kind == Tree)
                    {
                        byte[] master = Index(k.Key);
                        if (master == null) { lost = true; break; }
                        index = Entry(master, i / 256);
                    }
                    byte[] l = index == 0 ? null : Index(index);
                    if (index != 0 && l == null) { lost = true; continue; }
                    n = l == null ? 0 : Entry(l, i % 256);
                }
                if (n == 0) continue; // never written: all zeros
                bool ok;
                byte[] b = Block(n, true, out ok);
                if (!ok) bad++;
                if (b != null) Array.Copy(b, 0, r, i * BlockBytes, Math.Min(BlockBytes, r.Length - i * BlockBytes));
            }
            if (longer && !lost && bad == 0) { f.Damaged = true; f.Problem = "longer in the folder than on the disk, completed with zeros"; }
            if (lost || bad > 0)
            {
                f.Damaged = true;
                f.Problem = lost ? "the list of its blocks cannot be read" : string.Format("{0} damaged sectors", bad);
            }
            return r;
        }

        /// <summary>Many Apple II texts have the highest bit set.</summary>
        public override byte[] TextPart(DiskFile f, byte[] content)
        {
            int high = 0;
            foreach (byte b in content) if (b >= 0x80) high++;
            if (high * 10 < content.Length * 9) return content;
            byte[] r = new byte[content.Length];
            for (int i = 0; i < r.Length; i++) r[i] = (byte)(content[i] & 0x7F);
            return r;
        }
    }
}
