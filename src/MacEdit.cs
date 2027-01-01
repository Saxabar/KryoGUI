// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// Changes to the files of a Macintosh image, MFS and HFS. On HFS the records of the two trees are kept in memory, and the
    /// trees are written again whole after each change. A MacBinary file gives its two forks, its type and its creator.
    /// </summary>
    public sealed class MacEditor : ImageEditor
    {
        const int Info = 1024, Node = 512;
        static readonly Encoding Roman = Encoding.GetEncoding(10000);

        // Order of the letters in the catalog of HFS: capitals, small letters and some accents count as the same.
        static readonly byte[] Order = Convert.FromBase64String(
            "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8gIiMoKSorLC8wMTIzNDU2Nzg5Ojs8PT4/QEFCQ0RFRkdIV1ldX2ZoamxydHZ4en6MjpCSlZeeoKKkp6mqq6ytTkhXWV1fZmhq" +
            "bHJ0dnh6foyOkJKVl56goqSnr7CxsrNKTFpge3+YT0lRSktMWmBjZGVub3Bxe4SFhn+AmpucmLS1tre4ubqUu7y9vr/ATYHBwsPExcbHyMnKy1WKzE2Bzc7P0NHS0yYn1CBJS4CCgtXW" +
            "JCUtLtfYptna29zd3t/g4eLj5OXm5+jp6uvs7e7v8PHy8/T19vf4+fr7/P3+/w==");

        sealed class Record
        {
            public byte[] Key, Data;    // the key is without its length
            public int Parent { get { return Long(Key, 1); } }
        }

        MacVolume v;
        bool hfs;
        int count, blockBytes, first;   // allocation blocks, their size and where they begin
        bool[] used;
        List<Record> catalog, extents;

        internal MacEditor(byte[] b) : base(b, StringComparer.OrdinalIgnoreCase) { }

        static int Word(byte[] b, int i) { return b[i] << 8 | b[i + 1]; }
        static int Long(byte[] b, int i) { return b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]; }
        static void PutWord(byte[] b, int i, int n) { b[i] = (byte)(n >> 8); b[i + 1] = (byte)n; }
        static void PutLong(byte[] b, int i, int n) { PutWord(b, i, n >> 16); PutWord(b, i + 2, n); }
        static int MacDate(DateTime t) { return unchecked((int)(uint)Math.Max(0, Math.Min(uint.MaxValue, (t - new DateTime(1904, 1, 1)).TotalSeconds))); }

        static Exception Damaged() { return new InvalidDataException("The file system of this image is damaged or not standard: it is not safe to change its files."); }

        protected override void Load()
        {
            volume = v = (MacVolume)Volume.Open(DiskSource.FromBytes(image));
            if (v.TableDamaged || v.DamagedFolders > 0) throw Damaged();
            hfs = Word(image, Info) == 0x4244;
            count = Word(image, Info + 18); blockBytes = Long(image, Info + 20); first = Word(image, Info + 28) * 512;
            if (first + (long)count * blockBytes > image.Length) throw Damaged();
            used = new bool[count];
            if (hfs)
            {
                extents = null;
                catalog = ReadTree(Info + 150, 4, 37); extents = ReadTree(Info + 134, 3, 7);
                for (int i = 1; i < catalog.Count; i++) if (Compare(catalog[i - 1].Key, catalog[i].Key) >= 0) throw Damaged();
                foreach (Record r in catalog)
                    if (r.Data[0] == 2) for (int k = 0; k < 2; k++) foreach (int b in BlocksOf(r, k == 1)) Use(b);
            }
            else foreach (MacVolume.Entry e in v.Entries.Values)
            {
                foreach (int b in Chain(Word(image, e.At + 22))) Use(b);
                foreach (int b in Chain(Word(image, e.At + 32))) Use(b);
            }
        }

        void Use(int block)
        {
            if (block < 0 || block >= count || used[block]) throw Damaged();
            used[block] = true;
        }

        // ---------------------------------------------------------------- blocks

        bool MapFree(int b) { return hfs ? (image[Word(image, Info + 14) * 512 + b / 8] & 0x80 >> b % 8) == 0 : Next(b) == 0; }

        void Mark(int b, bool taken)
        {
            int at = Word(image, Info + 14) * 512 + b / 8, bit = 0x80 >> b % 8;
            image[at] = (byte)(taken ? image[at] | bit : image[at] & ~bit);
            used[b] = taken;
        }

        /// <summary>Free blocks, together when there is room for it, otherwise in the fewest pieces.</summary>
        List<int[]> FindFree(int needed)
        {
            List<int[]> runs = new List<int[]>(), l = new List<int[]>();
            if (needed == 0) return l;
            for (int b = 0; b < count; b++)
            {
                if (used[b] || !MapFree(b)) continue;
                if (runs.Count > 0 && runs[runs.Count - 1][0] + runs[runs.Count - 1][1] == b) runs[runs.Count - 1][1]++; else runs.Add(new int[] { b, 1 });
            }
            foreach (int[] r in runs) if (r[1] >= needed) { l.Add(new int[] { r[0], needed }); return l; }
            runs.Sort(delegate(int[] x, int[] y) { return x[1] != y[1] ? y[1].CompareTo(x[1]) : x[0].CompareTo(y[0]); });
            foreach (int[] r in runs)
            {
                if (needed == 0) break;
                l.Add(new int[] { r[0], Math.Min(r[1], needed) });
                needed -= l[l.Count - 1][1];
            }
            if (needed > 0) throw NoRoom();
            return l;
        }

        static Exception NoRoom() { return new IOException("There is not enough room on the disk: nothing was changed."); }

        int BlocksFor(int bytes) { return (bytes + blockBytes - 1) / blockBytes; }

        void CountFree()
        {
            int free = 0;
            for (int b = 0; b < count; b++) if (!used[b] && MapFree(b)) free++;
            PutWord(image, Info + 34, free);
        }

        void Write(List<int> blocks, byte[] data)
        {
            for (int i = 0; i < blocks.Count; i++)
            {
                int at = first + blocks[i] * blockBytes, size = Math.Max(0, Math.Min(blockBytes, data.Length - i * blockBytes));
                Array.Clear(image, at, blockBytes);
                if (size > 0) Array.Copy(data, i * blockBytes, image, at, size);
            }
        }

        static List<int> Flat(List<int[]> runs)
        {
            List<int> l = new List<int>();
            foreach (int[] r in runs) for (int i = 0; i < r[1]; i++) l.Add(r[0] + i);
            return l;
        }

        /// <summary>The changes end here: date, number of free blocks, and the second copy of the volume information.</summary>
        void Finish()
        {
            CountFree();
            if (hfs) PutLong(image, Info + 6, MacDate(DateTime.Now));
            int copy = image.Length - 1024;
            if (hfs || Word(image, copy) == 0xD2D7) Array.Copy(image, Info, image, copy, 512);
            Load();
        }

        // ---------------------------------------------------------------- MFS

        int MapAt(int b) { return Info + 64 + b * 3 / 2; }

        /// <summary>12 bits for each block: 0 when it is free, 1 for the last of a file, otherwise the next one, where the first is 2.</summary>
        int Next(int b) { int w = Word(image, MapAt(b)); return b % 2 == 0 ? w >> 4 : w & 0xFFF; }

        void SetNext(int b, int n)
        {
            int w = Word(image, MapAt(b));
            PutWord(image, MapAt(b), b % 2 == 0 ? w & 15 | n << 4 : w & 0xF000 | n);
        }

        List<int> Chain(int start)
        {
            List<int> l = new List<int>();
            for (int b = start; b > 1; b = Next(b - 2))
            {
                if (b - 2 >= count || l.Count > count) throw Damaged();
                l.Add(b - 2);
            }
            return l;
        }

        int PutChain(byte[] data)
        {
            List<int> l = Flat(FindFree(BlocksFor(data.Length)));
            for (int i = 0; i < l.Count; i++) { SetNext(l[i], i + 1 < l.Count ? l[i + 1] + 2 : 1); used[l[i]] = true; }
            Write(l, data);
            return l.Count > 0 ? l[0] + 2 : 0;
        }

        static int EntryBytes(int name) { return 51 + name + (51 + name) % 2; }

        /// <summary>End of the entries in a sector of the directory.</summary>
        int EndOf(int sector)
        {
            int e = sector;
            while (e + 51 < sector + 512 && (image[e] & 0x80) != 0) e += EntryBytes(image[e + 50]);
            return e;
        }

        void AddEntry(byte[] entry)
        {
            for (int s = Word(image, Info + 14), n = 0; n < Word(image, Info + 16); n++)
            {
                int sector = (s + n) * 512, end = EndOf(sector);
                if (end + entry.Length > sector + 512) continue;
                Array.Clear(image, end, sector + 512 - end);
                entry.CopyTo(image, end);
                return;
            }
            throw new IOException("The list of the files of this disk is full: nothing was changed.");
        }

        /// <summary>Takes an entry out. The next ones of its sector move back.</summary>
        byte[] TakeEntry(int at)
        {
            int size = EntryBytes(image[at + 50]), sector = at / 512 * 512, end = Math.Min(EndOf(sector), sector + 512);
            byte[] e = new byte[size];
            Array.Copy(image, at, e, 0, size);
            Array.Copy(image, at + size, image, at, end - at - size);
            Array.Clear(image, end - size, sector + 512 - end + size);
            return e;
        }

        // ---------------------------------------------------------------- HFS

        static int Compare(byte[] x, byte[] y)
        {
            uint p = (uint)Long(x, 1), q = (uint)Long(y, 1);
            if (p != q) return p.CompareTo(q);
            for (int i = 0; i < x[5] && i < y[5]; i++) if (Order[x[6 + i]] != Order[y[6 + i]]) return Order[x[6 + i]].CompareTo(Order[y[6 + i]]);
            return x[5].CompareTo(y[5]);
        }

        static int CompareExtents(Record x, Record y)
        {
            uint p = (uint)Long(x.Key, 1), q = (uint)Long(y.Key, 1);
            return p != q ? p.CompareTo(q) : x.Key[0] != y.Key[0] ? x.Key[0].CompareTo(y.Key[0]) : Word(x.Key, 5).CompareTo(Word(y.Key, 5));
        }

        static byte[] Key(int parent, byte[] name)
        {
            byte[] k = new byte[6 + name.Length];
            PutLong(k, 1, parent); k[5] = (byte)name.Length;
            name.CopyTo(k, 6);
            return k;
        }

        /// <summary>Blocks of a fork, those after the end of its data included.</summary>
        List<int> BlocksOf(Record file, bool resource) { return Blocks(file.Data, resource ? 86 : 74, Long(file.Data, 20), resource); }

        List<int> Blocks(byte[] b, int at, int id, bool resource)
        {
            List<int[]> runs = new List<int[]>();
            for (int i = 0; i < 3; i++) runs.Add(new int[] { Word(b, at + i * 4), Word(b, at + i * 4 + 2) });
            if (extents != null)
                foreach (Record r in extents)
                    if (Long(r.Key, 1) == id && r.Key[0] != 0 == resource) for (int i = 0; i < 3; i++) runs.Add(new int[] { Word(r.Data, i * 4), Word(r.Data, i * 4 + 2) });
            return Flat(runs);
        }

        List<Record> ReadTree(int at, int id, int keyBytes)
        {
            List<Record> l = new List<Record>();
            List<int> blocks = Blocks(image, at, id, false);
            if (id == 4 && blocks.Count * blockBytes < Long(image, Info + 146)) throw new NotSupportedException("The catalog of this disk is in too many pieces to be changed.");
            foreach (int b in blocks) Use(b);
            byte[] t = Gather(blocks);
            if (t.Length == 0) return l;
            if (t[8] != 1 || Word(t, 32) != Node || Word(t, 34) != keyBytes) throw Damaged();
            int left = t.Length / Node;
            for (int n = Long(t, 24); n != 0; n = Long(t, n * Node))
            {
                if (n < 0 || n >= t.Length / Node || t[n * Node + 8] != 0xFF || left-- == 0) throw Damaged();
                for (int i = 0; i < Word(t, n * Node + 10); i++)
                {
                    int r = Word(t, n * Node + Node - 2 - 2 * i), end = Word(t, n * Node + Node - 4 - 2 * i), data = r + 1 + t[n * Node + r];
                    data += data % 2;
                    if (r < 14 || t[n * Node + r] < 6 || data >= end || end > Node) throw Damaged();
                    Record x = new Record();
                    x.Key = new byte[t[n * Node + r]]; x.Data = new byte[end - data];
                    Array.Copy(t, n * Node + r + 1, x.Key, 0, x.Key.Length); Array.Copy(t, n * Node + data, x.Data, 0, x.Data.Length);
                    l.Add(x);
                }
            }
            if (l.Count != Long(t, 20)) throw Damaged();
            return l;
        }

        byte[] Gather(List<int> blocks)
        {
            byte[] t = new byte[blocks.Count * blockBytes];
            for (int i = 0; i < blocks.Count; i++) Array.Copy(image, first + blocks[i] * blockBytes, t, i * blockBytes, blockBytes);
            return t;
        }

        static byte[] Joined(byte[] key, byte[] data, int keyBytes)
        {
            // In the upper levels all the keys have the same length.
            int size = 1 + Math.Max(key.Length, keyBytes), start = size + size % 2;
            byte[] r = new byte[start + data.Length];
            r[0] = (byte)(size - 1);
            key.CopyTo(r, 1); data.CopyTo(r, start);
            return r;
        }

        /// <summary>Makes a tree from its records. The header of the old one keeps what it has more.</summary>
        static byte[] BuildTree(List<Record> records, byte[] header, int keyBytes, int nodes)
        {
            List<byte[]> done = new List<byte[]>();
            byte[] head = new byte[Node];
            Array.Copy(header, head, Node);
            done.Add(head);
            List<byte[]> level = records.ConvertAll(delegate(Record r) { return Joined(r.Key, r.Data, 0); });
            List<byte[]> keys = records.ConvertAll(delegate(Record r) { return r.Key; });
            int height = 0, firstLeaf = 0, lastLeaf = 0, root = 0;
            while (level.Count > 0)
            {
                height++;
                int start = done.Count;
                List<byte[]> up = new List<byte[]>(), upKeys = new List<byte[]>();
                for (int i = 0; i < level.Count; )
                {
                    byte[] n = new byte[Node];
                    int at = 14, k = 0;
                    for (; i < level.Count && at + level[i].Length + 2 * (k + 2) <= Node; i++, k++)
                    {
                        if (k == 0)
                        {
                            byte[] number = new byte[4]; PutLong(number, 0, done.Count);
                            up.Add(Joined(keys[i], number, keyBytes)); upKeys.Add(keys[i]);
                        }
                        PutWord(n, Node - 2 - 2 * k, at);
                        level[i].CopyTo(n, at); at += level[i].Length;
                    }
                    if (k == 0) throw Damaged();
                    PutWord(n, Node - 2 - 2 * k, at);
                    n[8] = (byte)(height == 1 ? 0xFF : 0); n[9] = (byte)height; PutWord(n, 10, k);
                    done.Add(n);
                }
                for (int n = start; n < done.Count; n++) { PutLong(done[n], 0, n + 1 < done.Count ? n + 1 : 0); PutLong(done[n], 4, n > start ? n - 1 : 0); }
                if (height == 1) { firstLeaf = start; lastLeaf = done.Count - 1; }
                root = start;
                if (done.Count - start == 1) break;
                level = up; keys = upKeys;
            }
            int total = Math.Max(nodes, done.Count);
            if (total > 2048) throw NoRoom(); // what the map in the header can tell
            PutLong(head, 0, 0); // no other node for the map
            PutWord(head, 14, height); PutLong(head, 16, root); PutLong(head, 20, records.Count); PutLong(head, 24, firstLeaf); PutLong(head, 28, lastLeaf);
            PutLong(head, 36, total); PutLong(head, 40, total - done.Count);
            Array.Clear(head, 0xF8, 256);
            for (int i = 0; i < done.Count; i++) head[0xF8 + i / 8] |= (byte)(0x80 >> i % 8);
            byte[] t = new byte[total * Node];
            for (int i = 0; i < done.Count; i++) done[i].CopyTo(t, i * Node);
            return t;
        }

        /// <summary>Writes a tree where it was, or in another place when it has become larger.</summary>
        void WriteTree(List<Record> records, int sizeAt, int extentsAt, int id, int keyBytes)
        {
            List<Record> all = extents;
            extents = null; // the trees have no more than three pieces
            List<int> blocks = Blocks(image, extentsAt, id, false);
            extents = all;
            if (blocks.Count == 0 && records.Count == 0) return;
            if (blocks.Count == 0) throw Damaged();
            int room = blocks.Count * blockBytes;
            byte[] header = new byte[Node];
            Array.Copy(image, first + blocks[0] * blockBytes, header, 0, Node);
            byte[] t = BuildTree(records, header, keyBytes, room / Node);
            if (t.Length > room)
            {
                foreach (int b in blocks) Mark(b, false);
                List<int[]> runs = FindFree(BlocksFor(t.Length + 4 * Node));
                if (runs.Count > 3) throw new IOException("The free space of the disk is in too many pieces for a larger list of the files: nothing was changed.");
                blocks = Flat(runs);
                foreach (int b in blocks) Mark(b, true);
                PutExtents(image, extentsAt, runs, 0);
                PutLong(image, sizeAt, blocks.Count * blockBytes);
                t = BuildTree(records, header, keyBytes, blocks.Count * blockBytes / Node);
            }
            Write(blocks, t);
        }

        static void PutExtents(byte[] b, int at, List<int[]> runs, int from)
        {
            for (int i = 0; i < 3; i++) { PutWord(b, at + i * 4, from + i < runs.Count ? runs[from + i][0] : 0); PutWord(b, at + i * 4 + 2, from + i < runs.Count ? runs[from + i][1] : 0); }
        }

        void Commit()
        {
            catalog.Sort(delegate(Record x, Record y) { return Compare(x.Key, y.Key); });
            extents.Sort(CompareExtents);
            WriteTree(extents, Info + 130, Info + 134, 3, 7);
            WriteTree(catalog, Info + 146, Info + 150, 4, 37);
            Finish();
        }

        Record FindRecord(int parent, byte[] name)
        {
            byte[] k = Key(parent, name);
            foreach (Record r in catalog) if (Compare(r.Key, k) == 0) return r;
            return null;
        }

        /// <summary>Counts a file or a folder more, or less, in the folder that holds it and on the disk.</summary>
        void CountItem(int parent, bool folder, int change)
        {
            foreach (Record r in catalog) if (r.Data[0] == 1 && Long(r.Data, 6) == parent) PutWord(r.Data, 4, Word(r.Data, 4) + change);
            int all = Info + (folder ? 88 : 84), main = Info + (folder ? 82 : 12);
            PutLong(image, all, Long(image, all) + change);
            if (parent == 2) PutWord(image, main, Word(image, main) + change);
        }

        void PutFork(Record file, bool resource, byte[] data)
        {
            List<int[]> runs = FindFree(BlocksFor(data.Length));
            List<int> blocks = Flat(runs);
            foreach (int b in blocks) Mark(b, true);
            Write(blocks, data);
            PutLong(file.Data, resource ? 36 : 26, data.Length); PutLong(file.Data, resource ? 40 : 30, blocks.Count * blockBytes);
            PutExtents(file.Data, resource ? 86 : 74, runs, 0);
            int before = 0;
            for (int i = 0; i < runs.Count; before += runs[i++][1])
            {
                if (i < 3 || i % 3 != 0) continue;
                Record r = new Record(); r.Key = new byte[7]; r.Data = new byte[12];
                r.Key[0] = (byte)(resource ? 0xFF : 0); PutLong(r.Key, 1, Long(file.Data, 20)); PutWord(r.Key, 5, before);
                PutExtents(r.Data, 0, runs, i);
                extents.Add(r);
            }
        }

        // ---------------------------------------------------------------- names

        bool IsGood(string name) { return name != "" && name.Length <= 31 && Cleaned(name) == name; }

        static string Cleaned(string name)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in name) b.Append(c < ' ' || c == ':' || c == 127 || Roman.GetString(Roman.GetBytes(c.ToString())) != c.ToString() ? '_' : c);
            return b.ToString();
        }

        static string NameOf(MacVolume.Entry e) { return Roman.GetString(e.Name); }

        int IdOf(string folder) { return folder == "" ? 2 : v.Entries[folder].Id; }

        /// <summary>Path of what has this name on the disk, null when there is nothing.</summary>
        string Find(string folder, string name)
        {
            byte[] n = Roman.GetBytes(name);
            foreach (KeyValuePair<string, MacVolume.Entry> e in v.Entries)
                if (string.Equals(Parent(e.Key), folder, StringComparison.OrdinalIgnoreCase) && e.Value.Name.Length == n.Length && Compare(Key(2, n), Key(2, e.Value.Name)) == 0) return e.Key;
            return null;
        }

        static string WithoutBin(string name) { return name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name; }

        public override string Existing(string folder, string name)
        {
            // A file with two forks is on the disk without the ending that it has in Windows.
            return Find(folder, name) ?? (v.Entries.ContainsKey(folder == "" ? name : folder + "\\" + name) ? folder == "" ? name : folder + "\\" + name : Find(folder, WithoutBin(name)));
        }

        string FreeName(string folder, string name)
        {
            if (IsGood(name)) return name;
            string s = Cleaned(name), dot = Path.GetExtension(s);
            if (dot.Length > 8) dot = "";
            string stem = s.Substring(0, s.Length - dot.Length);
            s = stem.Substring(0, Math.Min(stem.Length, 31 - dot.Length)) + dot;
            for (int n = 1; Find(folder, s) != null; n++) s = stem.Substring(0, Math.Min(stem.Length, 31 - dot.Length - 1 - n.ToString().Length)) + "~" + n + dot;
            Renamed.Add(name + " -> " + s);
            return s;
        }

        string PathOf(int parent, string name)
        {
            byte[] n = Roman.GetBytes(name);
            foreach (KeyValuePair<string, MacVolume.Entry> e in v.Entries) if (e.Value.Parent == parent && Compare(Key(2, n), Key(2, e.Value.Name)) == 0) return e.Key;
            throw new InvalidDataException("The change would damage the folder: nothing was saved.");
        }

        protected override byte[] Content(DiskFile f) { return v.Forks(f); }

        /// <summary>Whether a file is a MacBinary, of any version, and where its parts are.</summary>
        static bool IsMacBinary(byte[] b)
        {
            if (b.Length < 128 || b[0] != 0 || b[1] == 0 || b[1] > 63 || b[74] != 0 || b[82] != 0) return false;
            int data = Long(b, 83), resource = Long(b, 87);
            if (data < 0 || resource < 0 || data > 0x7FFFFF || resource > 0x7FFFFF || data + resource == 0) return false;
            if (128 + (data + 127) / 128 * 128 + resource > b.Length) return false;
            // The first version has no checksum, but leaves the rest of the header empty.
            if (Mfm.Crc(b, 0, 124, 0) == Word(b, 124)) return true;
            for (int i = 99; i < 128; i++) if (b[i] != 0) return false;
            return true;
        }

        public override void Add(string folder, string name, byte[] data, DateTime time)
        {
            byte[] finder = new byte[16], resource = new byte[0];
            int created = MacDate(time), changed = created;
            string real = name;
            if (IsMacBinary(data))
            {
                byte[] b = data;
                real = WithoutBin(name);
                byte[] own = new byte[b[1]]; Array.Copy(b, 2, own, 0, own.Length);
                string inside = Roman.GetString(own);
                // The name inside has the letters that Windows does not allow.
                if (string.Equals(MacVolume.WindowsName(inside), real, StringComparison.OrdinalIgnoreCase)) real = inside;
                Array.Copy(b, 65, finder, 0, 9); finder[9] = b[101];
                // As for a new file, the Finder chooses its place.
                finder[8] &= 0xFE;
                data = new byte[Long(b, 83)]; resource = new byte[Long(b, 87)];
                Array.Copy(b, 128, data, 0, data.Length); Array.Copy(b, 128 + (data.Length + 127) / 128 * 128, resource, 0, resource.Length);
                if (Long(b, 91) != 0) created = Long(b, 91);
                if (Long(b, 95) != 0) changed = Long(b, 95);
            }
            else Encoding.ASCII.GetBytes(Path.GetExtension(name).ToLowerInvariant() == ".txt" ? "TEXTttxt" : "????????").CopyTo(finder, 0);
            string old = Find(folder, real);
            if (old != null)
            {
                if (v.Folders.Contains(old)) throw new IOException("There is a folder with this name: " + old);
                Delete(old);
            }
            if ((long)data.Length + resource.Length > (long)count * blockBytes) throw NoRoom();
            real = FreeName(folder, real);
            byte[] on = Roman.GetBytes(real);
            int id = Long(image, Info + 30), parent = IdOf(folder);
            if (hfs)
            {
                Record r = new Record(); r.Key = Key(parent, on); r.Data = new byte[102];
                r.Data[0] = 2; finder.CopyTo(r.Data, 4);
                PutLong(r.Data, 20, id); PutLong(r.Data, 44, created); PutLong(r.Data, 48, changed);
                PutFork(r, false, data); PutFork(r, true, resource);
                catalog.Add(r);
                CountItem(parent, false, 1);
                PutLong(image, Info + 30, id + 1);
                Commit();
            }
            else
            {
                byte[] e = new byte[EntryBytes(on.Length)];
                e[0] = 0x80; finder.CopyTo(e, 2); PutLong(e, 18, id);
                PutWord(e, 22, PutChain(data)); PutLong(e, 24, data.Length); PutLong(e, 28, BlocksFor(data.Length) * blockBytes);
                PutWord(e, 32, PutChain(resource)); PutLong(e, 34, resource.Length); PutLong(e, 38, BlocksFor(resource.Length) * blockBytes);
                PutLong(e, 42, created); PutLong(e, 46, changed);
                e[50] = (byte)on.Length; on.CopyTo(e, 51);
                AddEntry(e);
                PutWord(image, Info + 12, Word(image, Info + 12) + 1);
                PutLong(image, Info + 30, id + 1);
                Finish();
            }
            byte[] both = new byte[data.Length + resource.Length];
            data.CopyTo(both, 0); resource.CopyTo(both, data.Length);
            expected[PathOf(parent, real)] = both;
        }

        public override string AddFolder(string folder, string name, DateTime time)
        {
            if (!hfs) throw new NotSupportedException("Macintosh 400K disks (MFS) have no folders: add the files only.");
            string old = Find(folder, name);
            if (old != null)
            {
                if (!v.Folders.Contains(old)) throw new IOException("There is a file with this name: " + old);
                return old;
            }
            string real = FreeName(folder, name);
            byte[] on = Roman.GetBytes(real);
            int id = Long(image, Info + 30), parent = IdOf(folder);
            Record r = new Record(), thread = new Record();
            r.Key = Key(parent, on); r.Data = new byte[70];
            r.Data[0] = 1; PutLong(r.Data, 6, id); PutLong(r.Data, 10, MacDate(time)); PutLong(r.Data, 14, MacDate(time));
            thread.Key = Key(id, new byte[0]); thread.Data = new byte[46];
            thread.Data[0] = 3; PutLong(thread.Data, 10, parent); PutThread(thread, on);
            catalog.Add(r); catalog.Add(thread);
            CountItem(parent, true, 1);
            PutLong(image, Info + 30, id + 1);
            Commit();
            return PathOf(parent, real);
        }

        static void PutThread(Record thread, byte[] name)
        {
            Array.Clear(thread.Data, 14, 32);
            thread.Data[14] = (byte)name.Length; name.CopyTo(thread.Data, 15);
        }

        public override void Delete(string path)
        {
            bool folder = v.Folders.Contains(path);
            if (folder) Empty(path);
            MacVolume.Entry e = v.Entries[path];
            if (hfs)
            {
                Record r = FindRecord(e.Parent, e.Name);
                if (!folder)
                {
                    for (int k = 0; k < 2; k++) foreach (int b in BlocksOf(r, k == 1)) Mark(b, false);
                    extents.RemoveAll(delegate(Record x) { return Long(x.Key, 1) == e.Id; });
                }
                catalog.Remove(r);
                Record thread = FindRecord(e.Id, new byte[0]);
                if (thread != null) catalog.Remove(thread);
                CountItem(e.Parent, folder, -1);
                Commit();
            }
            else
            {
                byte[] x = TakeEntry(e.At);
                foreach (int start in new int[] { Word(x, 22), Word(x, 32) }) foreach (int b in Chain(start)) { SetNext(b, 0); used[b] = false; }
                PutWord(image, Info + 12, Word(image, Info + 12) - 1);
                Finish();
            }
            expected.Remove(path);
        }

        public override void Rename(string path, string name)
        {
            MacVolume.Entry e = v.Entries[path];
            // The list shows this ending for a file with two forks, but the disk does not have it.
            if (path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) && !NameOf(e).EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) name = WithoutBin(name);
            if (!IsGood(name)) throw new ArgumentException("This disk allows names of up to 31 characters, without :");
            string other = Find(Parent(path), name);
            if (other != null && v.Entries[other] != e) throw new IOException("This name is already used: " + other);
            bool folder = v.Folders.Contains(path);
            byte[] on = Roman.GetBytes(name);
            if (hfs)
            {
                FindRecord(e.Parent, e.Name).Key = Key(e.Parent, on);
                Record thread = FindRecord(e.Id, new byte[0]);
                if (thread != null) PutThread(thread, on);
                Commit();
            }
            else
            {
                byte[] old = TakeEntry(e.At), x = new byte[EntryBytes(on.Length)];
                Array.Copy(old, x, 50);
                x[50] = (byte)on.Length; on.CopyTo(x, 51);
                AddEntry(x);
                Finish();
            }
            Moved(path, PathOf(e.Parent, name), folder);
        }

        public override void SetProperties(string path, int mask, int attributes, DateTime? time)
        {
            MacVolume.Entry e = v.Entries[path];
            bool folder = v.Folders.Contains(path);
            Record r = hfs ? FindRecord(e.Parent, e.Name) : null;
            byte[] b = hfs ? r.Data : image;
            int flags = hfs ? folder ? 30 : 12 : e.At + 10, locked = hfs ? folder ? -1 : 2 : e.At, changed = hfs ? folder ? 14 : 48 : e.At + 46;
            if ((mask & MacVolume.Locked) != 0 && locked >= 0) b[locked] = (byte)(b[locked] & ~1 | ((attributes & MacVolume.Locked) != 0 ? 1 : 0));
            if ((mask & MacVolume.Invisible) != 0) b[flags] = (byte)(b[flags] & ~0x40 | ((attributes & MacVolume.Invisible) != 0 ? 0x40 : 0));
            if (time != null) PutLong(b, changed, MacDate(time.Value));
            if (hfs) Commit(); else Finish();
        }

        public override void SetLabel(string label)
        {
            if (label == "" || label.Length > 27 || Cleaned(label) != label) throw new ArgumentException("A Macintosh disk needs a name of up to 27 characters, without :");
            byte[] on = Roman.GetBytes(label), old = new byte[image[Info + 36]];
            Array.Copy(image, Info + 37, old, 0, old.Length);
            if (hfs)
            {
                Record main = FindRecord(1, old), thread = FindRecord(2, new byte[0]);
                if (main == null) throw Damaged();
                main.Key = Key(1, on);
                if (thread != null) PutThread(thread, on);
            }
            Array.Clear(image, Info + 36, 28);
            // On MFS the map begins at 64, right after the name.
            image[Info + 36] = (byte)on.Length; on.CopyTo(image, Info + 37);
            if (hfs) Commit(); else Finish();
        }
    }
}
