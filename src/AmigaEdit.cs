// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>Changes to the files of an ADF with the OFS or FFS file system, in normal or international mode.</summary>
    public sealed class AmigaEditor : ImageEditor
    {
        const int Size = 512, Entries = 72, NameLength = 30;
        static readonly Encoding Latin = Encoding.GetEncoding(28591);

        AmigaVolume v;
        int root, blocks, bitmap;
        bool[] used;

        internal AmigaEditor(byte[] b) : base(b, StringComparer.OrdinalIgnoreCase) { }

        protected override void Load()
        {
            volume = v = (AmigaVolume)Volume.Open(DiskSource.FromBytes(image));
            blocks = v.Blocks; root = blocks / 2; bitmap = Long(root, 316);
            if (v.Type < 0) throw new NotSupportedException("The boot block of this Amiga disk does not tell its file system: its files cannot be changed.");
            if (v.Type > 3) throw new NotSupportedException("The files of Amiga disks with directory cache cannot be changed.");
            if (v.HasLinks) throw new NotSupportedException("This Amiga disk has links between its files: they cannot be changed.");
            if (v.DamagedFolders > 0 || Long(root, 312) != -1 || bitmap < 2 || bitmap >= blocks || bitmap == root || Sum(bitmap) != 0 || Long(root, 12) != Entries)
                throw new InvalidDataException("The file system of this image is damaged or not standard: it is not safe to change its files.");
            FindUsed();
        }

        /// <summary>Blocks of the files and folders. They must be taken in the table too, and by one file only.</summary>
        void FindUsed()
        {
            used = new bool[blocks];
            foreach (int n in new int[] { 0, 1, root, bitmap }) used[n] = true;
            foreach (int h in v.Headers.Values)
                foreach (int n in BlocksOf(h))
                {
                    if (used[n]) throw new InvalidDataException("Some files of this disk share the same blocks: it is not safe to change them.");
                    used[n] = true;
                }
        }

        int Long(int block, int at) { int i = block * Size + at; return image[i] << 24 | image[i + 1] << 16 | image[i + 2] << 8 | image[i + 3]; }

        void Put(int block, int at, int value)
        {
            int i = block * Size + at;
            image[i] = (byte)(value >> 24); image[i + 1] = (byte)(value >> 16); image[i + 2] = (byte)(value >> 8); image[i + 3] = (byte)value;
        }

        int Sum(int block)
        {
            int sum = 0;
            for (int i = 0; i < Size; i += 4) sum = unchecked(sum + Long(block, i));
            return sum;
        }

        void Close(int block) { int at = block == bitmap ? 0 : 20; Put(block, at, 0); Put(block, at, unchecked(-Sum(block))); }

        void PutDate(int block, int at, DateTime t)
        {
            DateTime first = new DateTime(1978, 1, 1);
            if (t < first) t = first;
            TimeSpan s = t.TimeOfDay;
            Put(block, at, (int)(t.Date - first).TotalDays);
            Put(block, at + 4, (int)s.TotalMinutes);
            Put(block, at + 8, (int)((s.TotalSeconds - (int)s.TotalMinutes * 60) * 50));
        }

        /// <summary>The header of a file or folder, its lists and its data.</summary>
        List<int> BlocksOf(int header)
        {
            List<int> l = new List<int>();
            l.Add(header);
            if (Long(header, 508) != -3) return l;
            long left = (uint)Long(header, 324);
            int per = v.Old ? 488 : 512;
            for (int n = header; ; l.Add(n))
            {
                for (int i = 0; i < Entries && left > 0; i++, left -= per) l.Add(Checked(Long(n, 308 - i * 4)));
                n = Long(n, 504);
                if (n == 0) break;
                if (l.Contains(Checked(n))) throw Broken();
            }
            if (left > 0) throw Broken();
            return l;
        }

        static Exception Broken() { return new InvalidDataException("Some files of this disk are incomplete: it is not safe to change them."); }

        int Checked(int n) { if (n < 2 || n >= blocks) throw Broken(); return n; }

        // A bit of the table is 1 for a free block. The boot blocks are not in it.
        bool IsFree(int n) { return !used[n] && (Long(bitmap, 4 + (n - 2) / 32 * 4) >> (n - 2) % 32 & 1) != 0; }

        void Mark(int n, bool free)
        {
            int at = 4 + (n - 2) / 32 * 4, bit = 1 << (n - 2) % 32, old = Long(bitmap, at);
            Put(bitmap, at, free ? old | bit : old & ~bit);
            used[n] = !free;
        }

        /// <summary>Takes free blocks, from the middle of the disk as AmigaDOS does.</summary>
        List<int> Take(int count)
        {
            List<int> l = new List<int>();
            for (int i = 1; i < blocks && l.Count < count; i++)
            {
                int n = (root + i) % blocks;
                if (n >= 2 && IsFree(n)) l.Add(n);
            }
            if (l.Count < count) throw new IOException("There is not enough room on the disk: nothing was changed.");
            foreach (int n in l) { Mark(n, false); Array.Clear(image, n * Size, Size); }
            Close(bitmap);
            return l;
        }

        char Upper(char c) { return c >= 'a' && c <= 'z' || v.Type >= 2 && c >= '\u00E0' && c <= '\u00FE' && c != '\u00F7' ? (char)(c - 32) : c; }

        string Upper(string s) { StringBuilder b = new StringBuilder(); foreach (char c in s) b.Append(Upper(c)); return b.ToString(); }

        /// <summary>Place of a name in the table of a folder.</summary>
        int Slot(string name)
        {
            int hash = name.Length;
            foreach (char c in name) hash = hash * 13 + Upper(c) & 0x7FF;
            return 24 + hash % Entries * 4;
        }

        string NameOf(int header) { return Latin.GetString(image, header * Size + 433, Math.Min((int)image[header * Size + 432], NameLength)); }

        void PutName(int block, string name)
        {
            Array.Clear(image, block * Size + 432, NameLength + 2);
            image[block * Size + 432] = (byte)name.Length;
            Latin.GetBytes(name).CopyTo(image, block * Size + 433);
        }

        int HeaderOf(string path) { return path == "" ? root : v.Headers[path]; }

        /// <summary>The names with the same place are in a chain, ordered by block.</summary>
        void Link(int folder, int header)
        {
            int block = folder, at = Slot(NameOf(header));
            for (int n = Long(block, at); n != 0 && n < header; n = Long(block, at)) { block = n; at = 496; }
            Put(header, 496, Long(block, at));
            Put(header, 500, folder);
            Close(header);
            Put(block, at, header);
            Close(block);
        }

        void Unlink(int folder, int header)
        {
            int block = folder, at = Slot(NameOf(header));
            for (int n = Long(block, at); n != header; n = Long(block, at))
            {
                if (n == 0) throw new InvalidDataException("This folder is damaged: nothing was changed.");
                block = n; at = 496;
            }
            Put(block, at, Long(header, 496));
            Close(block);
        }

        /// <summary>The date of the last change of the disk.</summary>
        void Touch() { PutDate(root, 472, DateTime.Now); Close(root); }

        static bool IsGood(string name) { return name != "" && name.Length <= NameLength && Cleaned(name) == name; }

        static string Cleaned(string name)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in name) b.Append(c < ' ' || c == ':' || c == '/' || c >= 127 && c < 160 || c > 255 ? '_' : c);
            return b.ToString();
        }

        string Find(string folder, string name)
        {
            foreach (KeyValuePair<string, int> h in v.Headers)
                if (string.Equals(Parent(h.Key), folder, StringComparison.OrdinalIgnoreCase) && Upper(NameOf(h.Value)) == Upper(name)) return h.Key;
            return null;
        }

        public override string Existing(string folder, string name) { return IsGood(name) ? Find(folder, name) : null; }

        string FreeName(string folder, string name)
        {
            if (IsGood(name)) return name;
            string s = Cleaned(name), dot = Path.GetExtension(s);
            if (dot.Length > 8) dot = "";
            string stem = s.Substring(0, s.Length - dot.Length);
            s = stem.Substring(0, Math.Min(stem.Length, NameLength - dot.Length)) + dot;
            for (int n = 1; Find(folder, s) != null; n++) s = stem.Substring(0, Math.Min(stem.Length, NameLength - dot.Length - 1 - n.ToString().Length)) + "~" + n + dot;
            Renamed.Add(name + " -> " + s);
            return s;
        }

        string PathOf(int header)
        {
            foreach (KeyValuePair<string, int> h in v.Headers) if (h.Value == header) return h.Key;
            throw new InvalidDataException("The change would damage the folder: nothing was saved.");
        }

        public override void Add(string folder, string name, byte[] data, DateTime time)
        {
            string old = Existing(folder, name);
            if (old != null)
            {
                if (v.Folders.Contains(old)) throw new IOException("There is a folder with this name: " + old);
                Delete(old);
            }
            int per = v.Old ? 488 : 512, count = (data.Length + per - 1) / per, lists = Math.Max(1, (count + Entries - 1) / Entries);
            if (count + lists > blocks) throw new IOException("There is not enough room on the disk: nothing was changed.");
            // Each list is before the data it tells about.
            List<int> taken = Take(count + lists), heads = new List<int>(), body = new List<int>();
            for (int i = 0; i < taken.Count; i++) (i % (Entries + 1) == 0 ? heads : body).Add(taken[i]);
            int header = heads[0];
            for (int k = 0; k < heads.Count; k++)
            {
                int h = heads[k], here = Math.Min(Entries, count - k * Entries);
                Put(h, 0, k == 0 ? 2 : 16); Put(h, 4, h); Put(h, 8, here);
                for (int i = 0; i < here; i++) Put(h, 308 - i * 4, body[k * Entries + i]);
                Put(h, 504, k + 1 < heads.Count ? heads[k + 1] : 0);
                Put(h, 508, -3);
                if (k > 0) { Put(h, 500, header); Close(h); }
            }
            for (int i = 0; i < count; i++)
            {
                int size = Math.Min(per, data.Length - i * per);
                Array.Copy(data, i * per, image, body[i] * Size + Size - per, size);
                if (!v.Old) continue;
                Put(body[i], 0, 8); Put(body[i], 4, header); Put(body[i], 8, i + 1); Put(body[i], 12, size);
                Put(body[i], 16, i + 1 < count ? body[i + 1] : 0);
                Close(body[i]);
            }
            if (count > 0) Put(header, 16, body[0]);
            Put(header, 324, data.Length);
            PutDate(header, 420, time);
            PutName(header, FreeName(folder, name));
            Link(HeaderOf(folder), header);
            Touch();
            Load();
            expected[PathOf(header)] = data;
        }

        public override string AddFolder(string folder, string name, DateTime time)
        {
            string old = Existing(folder, name);
            if (old != null)
            {
                if (!v.Folders.Contains(old)) throw new IOException("There is a file with this name: " + old);
                return old;
            }
            int h = Take(1)[0];
            Put(h, 0, 2); Put(h, 4, h); Put(h, 508, 2);
            PutDate(h, 420, time);
            PutName(h, FreeName(folder, name));
            Link(HeaderOf(folder), h);
            Touch();
            Load();
            return PathOf(h);
        }

        public override void Delete(string path)
        {
            if (v.Folders.Contains(path)) Empty(path);
            int h = HeaderOf(path);
            Unlink(HeaderOf(Parent(path)), h);
            foreach (int n in BlocksOf(h)) Mark(n, true);
            Close(bitmap);
            Touch();
            expected.Remove(path);
            Load();
        }

        public override void Rename(string path, string name)
        {
            if (!IsGood(name)) throw new ArgumentException("This disk allows names of up to 30 characters, without / and :");
            string other = Find(Parent(path), name);
            int h = HeaderOf(path), folder = HeaderOf(Parent(path));
            if (other != null && v.Headers[other] != h) throw new IOException("This name is already used: " + other);
            bool wasFolder = v.Folders.Contains(path);
            Unlink(folder, h);
            PutName(h, name);
            Link(folder, h);
            Touch();
            Load();
            Moved(path, PathOf(h), wasFolder);
        }

        public override void SetProperties(string path, int mask, int attributes, DateTime? time)
        {
            int h = HeaderOf(path);
            // The list shows what is allowed, and the disk has a 1 for what is not.
            Put(h, 320, (Long(h, 320) ^ 15) & ~mask ^ attributes & mask ^ 15);
            if (time != null) PutDate(h, 420, time.Value);
            Close(h);
            Touch();
            Load();
        }

        public override void SetLabel(string label)
        {
            if (!IsGood(label)) throw new ArgumentException("An Amiga disk needs a name of up to 30 characters, without / and :");
            PutName(root, label);
            Touch();
            Load();
        }
    }
}
