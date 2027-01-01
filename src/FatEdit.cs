// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// Changes to the files of a FAT12 image: PC, Atari ST, MSX, PC-98, FM Towns and X68000. They are made on a copy in memory,
    /// that Save checks before it writes it. Names have 8 characters and 3 more, or 18 and 3 on the X68000.
    /// </summary>
    public sealed class FatEditor
    {
        readonly byte[] image;
        readonly Dictionary<string, byte[]> expected = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        FatVolume v;

        /// <summary>Files and folders that got another name, as "old -> new".</summary>
        public readonly List<string> Renamed = new List<string>();

        FatEditor(byte[] b) { image = b; Load(); }

        public static FatEditor Open(string path)
        {
            byte[] b = File.ReadAllBytes(path);
            string note;
            // Some images have a header or their sectors in another order.
            byte[] plain = D88.Is(path) || Stx.Is(path) ? null : ImageConvert.ReadSectors(path, out note);
            if (plain == null || plain.Length != b.Length || Array.IndexOf(new string[] { ".hfe", ".apd" }, Path.GetExtension(path).ToLowerInvariant()) >= 0)
                throw new NotSupportedException("The files can be changed only in a plain sector image: convert this one to IMG, ST or XDF in the Write page, then open the new image.");
            if (!(Volume.Open(DiskSource.FromBytes(b)) is FatVolume)) throw new NotSupportedException("The files can be changed only on PC, Atari ST, MSX, PC-98, FM Towns and X68000 disks.");
            FatEditor e = new FatEditor(b);
            foreach (DiskFile f in e.v.Files)
            {
                byte[] content = e.v.ReadFile(f);
                if (!f.Damaged && !e.expected.ContainsKey(f.Path)) e.expected[f.Path] = content;
            }
            return e;
        }

        void Load()
        {
            v = FatVolume.OpenFat(DiskSource.FromBytes(image));
            if (v.TableDamaged || v.DamagedFolders > 0) throw new InvalidDataException("The file system of this image is damaged or not standard: it is not safe to change its files.");
        }

        /// <summary>Path of the file or folder that a new name would replace, null when it is free.</summary>
        public string Existing(string folder, string name)
        {
            string s;
            bool same = v.Short(name, out s);
            return same ? v.Find(folder, s) : null;
        }

        static string Join(string folder, string name) { return folder == "" ? name : folder + "\\" + name; }

        /// <summary>Adds a file in a folder, "" for the main one. A file with the same name is replaced.</summary>
        public void Add(string folder, string name, byte[] data, DateTime time)
        {
            string old = Existing(folder, name);
            if (old != null)
            {
                if (v.Folders.Contains(old)) throw new IOException("There is a folder with this name: " + old);
                Delete(old);
            }
            string path = v.Create(image, folder, FreeName(folder, name), data, time, false);
            Load();
            expected[path] = data;
        }

        /// <summary>Makes a folder, or finds the one that is there. Returns its path.</summary>
        public string AddFolder(string folder, string name, DateTime time)
        {
            string old = Existing(folder, name);
            if (old != null)
            {
                if (!v.Folders.Contains(old)) throw new IOException("There is a file with this name: " + old);
                return old;
            }
            string path = v.Create(image, folder, FreeName(folder, name), null, time, true);
            Load();
            return path;
        }

        string FreeName(string folder, string name)
        {
            string s;
            if (v.Short(name, out s)) return s;
            string dot = Path.GetExtension(s), stem = s.Substring(0, s.Length - dot.Length);
            for (int n = 1; v.Find(folder, s) != null; n++) s = v.Cut(stem, "~" + n) + dot;
            Renamed.Add(name + " -> " + s);
            return s;
        }

        /// <summary>Deletes a file, or a folder with all it holds.</summary>
        public void Delete(string path)
        {
            if (v.Folders.Contains(path))
            {
                foreach (DiskFile f in new List<DiskFile>(v.Files)) if (f.Path.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)) Delete(f.Path);
                foreach (string f in new List<string>(v.Folders)) if (f.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase) && v.Folders.Contains(f)) Delete(f);
            }
            v.Remove(image, path);
            expected.Remove(path);
            Load();
        }

        public void Rename(string path, string name)
        {
            string s, folder = path.Contains("\\") ? path.Substring(0, path.LastIndexOf('\\')) : "";
            if (!v.Short(name, out s)) throw new ArgumentException("This disk allows " + v.NameRule + ".");
            string other = v.Find(folder, s);
            if (other != null && !string.Equals(other, path, StringComparison.OrdinalIgnoreCase)) throw new IOException("This name is already used: " + other);
            bool wasFolder = v.Folders.Contains(path);
            v.Rename(image, path, s);
            Load();
            string now = v.Find(folder, s);
            Dictionary<string, byte[]> moved = new Dictionary<string, byte[]>();
            foreach (string k in new List<string>(expected.Keys))
                if (string.Equals(k, path, StringComparison.OrdinalIgnoreCase) || wasFolder && k.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    moved[now + k.Substring(path.Length)] = expected[k];
                    expected.Remove(k);
                }
            foreach (KeyValuePair<string, byte[]> m in moved) expected[m.Key] = m.Value;
        }

        /// <summary>Changes the attributes in mask, and the date when there is one.</summary>
        public void SetProperties(string path, int mask, int attributes, DateTime? time)
        {
            v.SetProperties(image, path, mask, attributes, time);
            Load();
        }

        /// <summary>Sets the name of the disk, or removes it when it is empty.</summary>
        public void SetLabel(string label)
        {
            v.SetLabel(image, label);
            Load();
        }

        /// <summary>Checks that every file has the content it should have, then writes the image.</summary>
        public void Save(string output)
        {
            Dictionary<string, byte[]> found = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (DiskFile f in v.Files) if (!found.ContainsKey(f.Path)) found[f.Path] = v.ReadFile(f);
            foreach (KeyValuePair<string, byte[]> e in expected)
            {
                byte[] b;
                bool same = found.TryGetValue(e.Key, out b) && b.Length == e.Value.Length;
                for (int i = 0; same && i < b.Length; i++) same = b[i] == e.Value[i];
                if (!same) throw new InvalidDataException("The change would damage " + e.Key + ": nothing was saved.");
            }
            Write(output, image);
        }

        /// <summary>Writes a file so that the old one stays whole until the new one is complete.</summary>
        public static void Write(string output, byte[] image)
        {
            string temporary = output + ".new";
            File.WriteAllBytes(temporary, image);
            try { if (File.Exists(output)) File.Replace(temporary, output, null); else File.Move(temporary, output); }
            catch { File.Delete(temporary); throw; }
        }
    }

    public sealed partial class FatVolume
    {
        readonly Dictionary<string, int> entries = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // place in the image, by path
        readonly Dictionary<string, int> starts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);  // first cluster of files and folders

        internal string NameRule { get { return human ? "names of up to 18 characters and an extension of 3" : "names of up to 8 characters and an extension of 3, such as README.TXT"; } }

        void Note(string path, int entry, int cluster)
        {
            if (!entries.ContainsKey(path)) { entries[path] = entry; starts[path] = cluster; }
        }

        /// <summary>The name to use on the disk. Returns false when it is not the same one.</summary>
        internal bool Short(string name, out string result)
        {
            int dot = name.LastIndexOf('.');
            string stem = dot > 0 ? name.Substring(0, dot) : name, ext = dot > 0 ? name.Substring(dot + 1) : "";
            stem = Clean(stem); ext = Clean(ext);
            string s = Cut(stem, ""), e = Fit(ext, 3);
            if (s == "") s = "_";
            result = e == "" ? s : s + "." + e;
            return string.Equals(result, name, StringComparison.OrdinalIgnoreCase);
        }

        string Clean(string s)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in human ? s : s.ToUpperInvariant())
            {
                // What the code page lacks becomes a question mark, or another letter.
                string back = names.GetString(names.GetBytes(c.ToString()));
                b.Append(c <= ' ' || c == 127 || "\"*+,./:;<=>?[\\]|".IndexOf(c) >= 0 || back != c.ToString() ? '_' : c);
            }
            return b.ToString();
        }

        string Fit(string s, int size)
        {
            while (names.GetByteCount(s) > size) s = s.Substring(0, s.Length - 1);
            return s;
        }

        /// <summary>The part of a name before the dot, shortened to leave room for an ending.</summary>
        internal string Cut(string stem, string ending) { return Fit(stem, (human ? 18 : 8) - ending.Length) + ending; }

        /// <summary>Path of a file or folder with this name on the disk, null when there is none.</summary>
        internal string Find(string folder, string name)
        {
            string wanted = folder == "" ? SafeName(name) : folder + "\\" + SafeName(name);
            foreach (string p in entries.Keys)
            {
                if (string.Equals(p, wanted, StringComparison.OrdinalIgnoreCase)) return p;
                // The list shows the long name, but the disk also has a short one.
                int cut = p.LastIndexOf('\\');
                string parent = cut < 0 ? "" : p.Substring(0, cut);
                if (!string.Equals(parent, folder, StringComparison.OrdinalIgnoreCase)) continue;
                byte[] d = new byte[32];
                Array.Copy(raw, entries[p], d, 0, 32);
                if (string.Equals(ShortName(d, 0), name, StringComparison.OrdinalIgnoreCase)) return p;
            }
            return null;
        }

        int labelEntry = -1;            // place of the name of the disk in the image
        internal readonly Dictionary<string, KeyValuePair<DateTime?, int>> FolderInfo = new Dictionary<string, KeyValuePair<DateTime?, int>>(StringComparer.OrdinalIgnoreCase); // date and attributes

        internal const int ReadOnly = 1, Hidden = 2, SystemFile = 4, Archive = 32;

        /// <summary>The attributes as letters, empty when the disk has none.</summary>
        internal static string AttributeText(int a)
        {
            return a < 0 ? "" : ((a & ReadOnly) != 0 ? "R" : "") + ((a & Hidden) != 0 ? "H" : "") + ((a & SystemFile) != 0 ? "S" : "") + ((a & Archive) != 0 ? "A" : "");
        }

        internal void SetProperties(byte[] image, string path, int mask, int attributes, DateTime? time)
        {
            int at = entries[path];
            image[at + 11] = (byte)(image[at + 11] & ~mask | attributes & mask);
            if (time != null) PutTime(image, at + 22, time.Value);
        }

        internal void SetLabel(byte[] image, string label)
        {
            if (!human) label = label.ToUpperInvariant();
            byte[] b = names.GetBytes(label);
            bool good = b.Length <= 11 && names.GetString(b) == label;
            foreach (char c in label) good &= c >= ' ' && "\"*+,./:;<=>?[\\]|".IndexOf(c) < 0;
            if (!good) throw new ArgumentException("The label can have up to 11 characters, without \" * + , . / : ; < = > ? [ \\ ] |");
            if (label == "") { if (labelEntry >= 0) image[labelEntry] = 0xE5; }
            else
            {
                int at = labelEntry;
                if (at < 0)
                {
                    at = FreeSlot(image, "");
                    Array.Clear(image, at, 32);
                    image[at + 11] = 8;
                }
                for (int i = 0; i < 11; i++) image[at + i] = i < b.Length ? b[i] : (byte)' ';
                if (image[at] == 0xE5) image[at] = 5;
                PutTime(image, at + 22, DateTime.Now);
            }
            // DOS 4 and later keep a copy in the boot sector. On the Atari the sum of this sector tells whether it is a program.
            if (bytes != 512 || image[38] != 0x29 || Encoding.ASCII.GetString(image, 54, 5) != "FAT12" || AtariSum(image) == 0x1234) return;
            byte[] old = new byte[11];
            Array.Copy(image, 43, old, 0, 11);
            byte[] copy = label == "" ? Encoding.ASCII.GetBytes("NO NAME    ") : b;
            for (int i = 0; i < 11; i++) image[43 + i] = i < copy.Length ? copy[i] : (byte)' ';
            if (AtariSum(image) == 0x1234) old.CopyTo(image, 43);
        }

        static int AtariSum(byte[] image)
        {
            int sum = 0;
            for (int i = 0; i < 512; i += 2) sum += image[i] << 8 | image[i + 1];
            return sum & 0xFFFF;
        }

        byte[] raw { get { return disk.Bytes; } }

        /// <summary>Places in the image of all the entries of a folder, used or not.</summary>
        List<int> Slots(string folder)
        {
            bool broken = false;
            List<int> sectors = folder == "" ? RootSectors() : Chain(starts[folder], clusters, out broken), l = new List<int>();
            if (broken) throw new InvalidDataException("This folder is damaged: " + folder);
            foreach (int s in sectors) for (int i = 0; i + 32 <= bytes; i += 32) l.Add(s * bytes + i);
            return l;
        }

        /// <summary>How many files and folders use each cluster. Some old or protected disks use more than the table tells.</summary>
        int[] Users()
        {
            int[] n = new int[clusters + 2];
            foreach (KeyValuePair<string, int> s in starts)
            {
                if (s.Value < 2) continue;
                bool broken;
                List<int> chain = Chain(s.Value, clusters, out broken);
                for (int i = 0; i < chain.Count; i += perCluster) n[(chain[i] - dataStart) / perCluster + 2]++;
            }
            return n;
        }

        static void PutWord(byte[] b, int at, int value) { b[at] = (byte)value; b[at + 1] = (byte)(value >> 8); }

        List<int> copies; // the tables equal to the one in use: Human68k leaves the second one empty

        void SetNext(byte[] image, int c, int value)
        {
            if (copies == null)
            {
                copies = new List<int>();
                for (int copy = 0; copy < fats; copy++)
                {
                    bool same = true;
                    for (int k = 0; k < fat.Length && same; k++) same = image[(reserved + copy * perFat) * bytes + k] == fat[k];
                    if (same) copies.Add(copy);
                }
            }
            int i = c * 3 / 2, w = Word(fat, i);
            PutWord(fat, i, c % 2 == 0 ? w & 0xF000 | value : w & 0x000F | value << 4);
            foreach (int copy in copies) PutWord(image, (reserved + copy * perFat) * bytes + i, Word(fat, i));
        }

        /// <summary>Takes free clusters and chains them, after the given one when it is not 0.</summary>
        List<int> Take(byte[] image, int count, int after)
        {
            List<int> l = new List<int>();
            int[] users = Users();
            for (int c = 2; c < clusters + 2 && l.Count < count; c++)
                if (Next(c) == 0 && users[c] == 0 && Place(c) + perCluster * bytes <= image.Length) l.Add(c);
            if (l.Count < count) throw new IOException("There is not enough room on the disk: nothing was changed.");
            for (int i = 0; i < l.Count; i++)
            {
                SetNext(image, l[i], i + 1 < l.Count ? l[i + 1] : 0xFFF);
                Array.Clear(image, Place(l[i]), perCluster * bytes);
            }
            if (after != 0) SetNext(image, after, l[0]);
            return l;
        }

        int Place(int cluster) { return (dataStart + (cluster - 2) * perCluster) * bytes; }

        /// <summary>A free entry of a folder. The main folder has a fixed size, the others grow.</summary>
        int FreeSlot(byte[] image, string folder)
        {
            List<int> l = Slots(folder);
            for (int i = 0; i < l.Count; i++)
            {
                if (image[l[i]] != 0 && image[l[i]] != 0xE5) continue;
                // A zero ends the folder: what follows can be anything.
                if (image[l[i]] == 0 && i + 1 < l.Count) image[l[i + 1]] = 0;
                return l[i];
            }
            if (folder == "") throw new IOException("The main folder of the disk is full: nothing was changed. Put the files in another folder.");
            int last = starts[folder];
            for (int n = Next(last); n >= 2 && n < 0xFF8; n = Next(last)) last = n;
            return Place(Take(image, 1, last)[0]);
        }

        void PutName(byte[] image, int at, string name)
        {
            int dot = name.LastIndexOf('.');
            byte[] stem = names.GetBytes(dot > 0 ? name.Substring(0, dot) : name), ext = names.GetBytes(dot > 0 ? name.Substring(dot + 1) : "");
            for (int i = 0; i < 8; i++) image[at + i] = i < stem.Length ? stem[i] : (byte)' ';
            for (int i = 0; i < 3; i++) image[at + 8 + i] = i < ext.Length ? ext[i] : (byte)' ';
            if (image[at] == 0xE5) image[at] = 5;
            for (int i = 0; i < (human ? 10 : 1); i++) image[at + 12 + i] = human && i + 8 < stem.Length ? stem[i + 8] : (byte)0;
        }

        static void PutTime(byte[] image, int at, DateTime t)
        {
            if (t.Year < 1980) t = new DateTime(1980, 1, 1); else if (t.Year > 2107) t = new DateTime(2107, 12, 31);
            PutWord(image, at, t.Hour << 11 | t.Minute << 5 | t.Second / 2);
            PutWord(image, at + 2, t.Year - 1980 << 9 | t.Month << 5 | t.Day);
        }

        /// <summary>Makes a file, or a folder. Returns its path.</summary>
        internal string Create(byte[] image, string folder, string name, byte[] data, DateTime time, bool isFolder)
        {
            int unit = perCluster * bytes, count = isFolder ? 1 : (data.Length + unit - 1) / unit, at = FreeSlot(image, folder);
            List<int> l = count > 0 ? Take(image, count, 0) : new List<int>();
            for (int i = 0; i < l.Count && !isFolder; i++) Array.Copy(data, i * unit, image, Place(l[i]), Math.Min(unit, data.Length - i * unit));
            Array.Clear(image, at, 32);
            PutName(image, at, name);
            image[at + 11] = (byte)(isFolder ? 0x10 : 0x20);
            PutTime(image, at + 22, time);
            PutWord(image, at + 26, count > 0 ? l[0] : 0);
            if (!isFolder) BitConverter.GetBytes(data.Length).CopyTo(image, at + 28);
            else
                for (int k = 0; k < 2; k++)
                {
                    int p = Place(l[0]) + k * 32;
                    for (int i = 0; i < 11; i++) image[p + i] = (byte)(i <= k ? '.' : ' ');
                    image[p + 11] = 0x10;
                    PutTime(image, p + 22, time);
                    PutWord(image, p + 26, k == 0 ? l[0] : folder == "" ? 0 : starts[folder]);
                }
            return folder == "" ? SafeName(name) : folder + "\\" + SafeName(name);
        }

        /// <summary>Marks the long name before an entry as deleted.</summary>
        void DropLongName(byte[] image, string path)
        {
            List<int> l = Slots(path.Contains("\\") ? path.Substring(0, path.LastIndexOf('\\')) : "");
            for (int i = l.IndexOf(entries[path]) - 1; i >= 0 && image[l[i]] != 0xE5 && (image[l[i] + 11] & 0x3F) == 0x0F; i--) image[l[i]] = 0xE5;
        }

        internal void Remove(byte[] image, string path)
        {
            int[] users = Users();
            DropLongName(image, path);
            image[entries[path]] = 0xE5;
            bool broken;
            if (starts[path] < 2) return;
            List<int> chain = Chain(starts[path], clusters, out broken);
            for (int i = 0; i < chain.Count; i += perCluster)
            {
                int c = (chain[i] - dataStart) / perCluster + 2;
                if (users[c] == 1) SetNext(image, c, 0);
            }
        }

        internal void Rename(byte[] image, string path, string name)
        {
            DropLongName(image, path);
            PutName(image, entries[path], name);
        }
    }
}
