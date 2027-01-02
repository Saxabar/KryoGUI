// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>Takes the disk images out of ZIP, 7z, RAR, StuffIt and BinHex files, also when one is inside another. An SCP file counts as an archive that holds a RAW dump.</summary>
    public static class Archive
    {
        delegate byte[] Reader();

        sealed class Entry
        {
            public string Name;
            public Reader Read, Resources;    // the second one only when the file has that part of the Mac
            public Entry(string name, Reader read) { Name = name; Read = read; }
            public Entry(string name, Reader read, Reader resources) { Name = name; Read = read; Resources = resources; }
        }

        const int Largest = 1 << 30;
        static readonly string[] Extensions = { ".zip", ".7z", ".rar", ".sit", ".hqx", ".scp" };
        /// <summary>The extensions to open from Windows: images, RAW files and the archives of the Mac, not the common ones.</summary>
        public static string[] OpenTypes { get { List<string> l = new List<string>(Images); l.Add(".scp"); l.Add(".sit"); l.Add(".hqx"); return l.ToArray(); } }

        /// <summary>Files that the Write page can use.</summary>
        static readonly string[] Images = { ".ipf", ".adf", ".g64", ".d64", ".d71", ".img", ".ima", ".st", ".msa", ".mgt", ".sad", ".ssd", ".dsd", ".adl", ".adm", ".ads", ".hdm", ".xdf", ".dim", ".2hd", ".dsk", ".hfe", ".apd", ".akai", ".dc42", ".image", ".d88", ".d77", ".d68", ".88d", ".fdd", ".imd", ".td0", ".fdi", ".trd", ".scl", ".udi", ".stx", ".2mg", ".2img", ".po", ".raw" };

        static bool Has(string[] list, string name) { return Array.IndexOf(list, Ext(name)) >= 0; }

        static string Ext(string name)
        {
            int dot = name.LastIndexOf('.');
            return dot < 0 || name.IndexOf('/', dot) >= 0 ? "" : name.Substring(dot).ToLowerInvariant();
        }

        /// <summary>Tells an archive by its name. A D88 file with several disks counts as one.</summary>
        public static bool Is(string path)
        {
            if (Has(Extensions, path.Replace('\\', '/'))) return true;
            if (Array.IndexOf(new string[] { ".bin", ".img", ".image", ".dsk", ".smi" }, Ext(path.Replace('\\', '/'))) >= 0 && File.Exists(path) && new FileInfo(path).Length <= 8 * 1024 * 1024 && IsMacBinary(File.ReadAllBytes(path), true)) return true;
            return D88.Is(path) && File.Exists(path) && new FileInfo(path).Length <= 64 * 1024 * 1024 && D88.Split(File.ReadAllBytes(path)).Count > 1;
        }

        /// <summary>Extracts every image to a new folder and returns their paths. A RAW dump counts as one, with its first file.</summary>
        public static List<string> Extract(string path, string folder)
        {
            if (new FileInfo(path).Length > Largest) throw new InvalidDataException("This archive is too large.");
            List<string> found = new List<string>(), problems = new List<string>();
            HashSet<string> dumps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Directory.CreateDirectory(folder);
            try { Extract(File.ReadAllBytes(path), folder, 0, found, dumps, problems); }
            catch (Exception e)
            {
                if (!(e is IndexOutOfRangeException || e is OverflowException || e is ArgumentException || e is OutOfMemoryException || e is PathTooLongException)) throw;
                throw new InvalidDataException("This archive is damaged.");
            }
            if (found.Count == 0) throw new InvalidDataException(problems.Count > 0 ? problems[0] : "This archive has no disk image or RAW dump that can be used.");
            found.Sort(StringComparer.OrdinalIgnoreCase);
            return found;
        }

        static void Extract(byte[] b, string folder, int depth, List<string> found, HashSet<string> dumps, List<string> problems)
        {
            if (Scp.Is(b)) { AddDump(b, folder, found); return; }
            List<Entry> entries = Entries(b);
            foreach (Entry e in entries)
            {
                string name = e.Name.Replace('\\', '/');
                string last = name.Substring(name.LastIndexOf('/') + 1);
                if (last == "" || last.StartsWith("._") || name.StartsWith("__MACOSX/")) continue; // what a Mac adds to a ZIP
                bool image = Has(Images, last), archive = Has(Extensions, last);
                byte[] data;
                try { data = e.Read(); }
                catch (InvalidDataException x) { if (image || archive) problems.Add(last + ": " + x.Message); continue; }
                catch (NotSupportedException x) { if (image || archive) problems.Add(last + ": " + x.Message); continue; }
                try
                {
                    byte[] disk = archive ? null : Ndif.Read(data, ResourcesOf(e, entries));
                    if (disk != null) { data = disk; if (!image) name += ".img"; image = true; }
                }
                catch (InvalidDataException x) { problems.Add(last + ": " + x.Message); continue; }
                catch (NotSupportedException x) { problems.Add(last + ": " + x.Message); continue; }
                if (!archive && IsMacBinary(data, image)) archive = true;
                // Only the extension: a Mac name can have characters that Windows refuses.
                if (image && !archive && D88.Is("x" + Ext(last)) && D88.Split(data).Count > 1) archive = true;
                if (archive)
                {
                    if (Scp.Is(data))
                    {
                        try { AddDump(data, SafePath(folder, name.Substring(0, name.Length - Ext(last).Length)), found); }
                        catch (InvalidDataException x) { problems.Add(last + ": " + x.Message); }
                        catch (NotSupportedException x) { problems.Add(last + ": " + x.Message); }
                    }
                    else if (depth < 3) Extract(data, folder, depth + 1, found, dumps, problems);
                    continue;
                }
                // Mac files often have no extension: their content tells what they are.
                if (Mac.IsDiskCopy(data) && Ext(last) != ".dc42" && Ext(last) != ".image") name += ".image";
                else if (!image) { if (Mac.IsImage(data)) name += ".img"; else continue; }
                string file = SafePath(folder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllBytes(file, data);
                if (Ext(last) != ".raw" || dumps.Add(Path.GetDirectoryName(file))) found.Add(file);
            }
        }

        static void AddDump(byte[] scp, string folder, List<string> found)
        {
            string first = null;
            SortedDictionary<int, byte[]> tracks = Scp.Streams(scp);
            Directory.CreateDirectory(folder);
            foreach (KeyValuePair<int, byte[]> t in tracks)
            {
                string file = Path.Combine(folder, string.Format("track{0:00}.{1}.raw", t.Key / 2, t.Key % 2));
                File.WriteAllBytes(file, t.Value);
                if (first == null) first = file;
            }
            found.Add(first);
        }

        /// <summary>In a ZIP of a Mac this part is another file.</summary>
        static byte[] ResourcesOf(Entry e, List<Entry> entries)
        {
            if (e.Resources != null) return e.Resources();
            string name = e.Name.Replace('\\', '/');
            int cut = name.LastIndexOf('/') + 1;
            string other = name.Substring(0, cut) + "._" + name.Substring(cut);
            foreach (Entry x in entries) { string n = x.Name.Replace('\\', '/'); if (n == other || n == "__MACOSX/" + other) return Ndif.FromAppleDouble(x.Read()); }
            return null;
        }

        /// <summary>Path for a name of the archive, always inside the folder. A used name gets a number.</summary>
        static string SafePath(string folder, string name)
        {
            string path = folder;
            string[] parts = name.Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                StringBuilder s = new StringBuilder();
                foreach (char c in parts[i]) s.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
                string part = s.ToString().TrimEnd(' ', '.');
                if (i < parts.Length - 1 && (part == "" || part == "_")) continue;
                path = Path.Combine(path, part == "" ? "_" : part);
            }
            string file = path;
            for (int n = 2; File.Exists(file) || Directory.Exists(file); n++) file = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + " (" + n + ")" + Path.GetExtension(path));
            return file;
        }

        static bool Starts(byte[] b, int at, params byte[] s)
        {
            if (b.Length < at + s.Length) return false;
            for (int i = 0; i < s.Length; i++) if (b[at + i] != s[i]) return false;
            return true;
        }

        /// <summary>The content tells the format: a wrong extension is common.</summary>
        static List<Entry> Entries(byte[] b)
        {
            if (Starts(b, 0, 0x50, 0x4B)) return Zip(b);
            if (Starts(b, 0, 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C)) return new SevenZip(b).Entries();
            if (Starts(b, 0, 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07)) return Rar(b);
            if (IsStuffIt(b, 0)) return StuffIt(b, 0);
            if (IsStuffIt(b, 128)) return StuffIt(b, 128); // after a MacBinary header
            if (IsStuffIt5(b, 0)) return StuffIt5(b, 0);
            if (IsStuffIt5(b, 128)) return StuffIt5(b, 128);
            if (Encoding.ASCII.GetString(b, 0, Math.Min(b.Length, 8192)).Contains("BinHex 4.0")) return BinHex(b);
            if (IsMacBinary(b, false))
            {
                int size = Big(b, 83, 4), second = 128 + (size + 127) / 128 * 128;
                List<Entry> one = new List<Entry>();
                one.Add(new Entry(MacName(b, 2, b[1]), delegate { return Part(b, 128, size); }, delegate { return Part(b, second, Big(b, 87, 4)); }));
                return one;
            }
            List<Entry> disks = new List<Entry>();
            foreach (KeyValuePair<string, byte[]> d in D88.Split(b))
            {
                byte[] disk = d.Value;
                string number = (disks.Count + 1).ToString();
                disks.Add(new Entry("Disk " + number.PadLeft(2, '0') + (d.Key == "" ? "" : " " + d.Key.Replace('/', '_').Replace('\\', '_')) + ".d88", delegate { return disk; }));
            }
            if (disks.Count > 0) return disks;
            throw new InvalidDataException("Unknown archive format.");
        }

        // ---------------------------------------------------------------- ZIP

        static uint[] crcTable;

        internal static uint Crc32(byte[] b, int at, int count)
        {
            if (crcTable == null)
            {
                uint[] t = new uint[256];
                for (uint i = 0; i < 256; i++) { uint v = i; for (int k = 0; k < 8; k++) v = (v & 1) != 0 ? v >> 1 ^ 0xEDB88320 : v >> 1; t[i] = v; }
                crcTable = t;
            }
            uint c = 0xFFFFFFFF;
            for (int i = 0; i < count; i++) c = c >> 8 ^ crcTable[(c ^ b[at + i]) & 0xFF];
            return ~c;
        }

        static byte[] Part(byte[] b, int at, int count)
        {
            if (at < 0 || count < 0 || at > b.Length - count) throw new InvalidDataException("This archive is damaged or incomplete.");
            byte[] r = new byte[count];
            Array.Copy(b, at, r, 0, count);
            return r;
        }

        static byte[] Inflate(byte[] b, int at, int count, int size)
        {
            byte[] r = new byte[size];
            using (DeflateStream d = new DeflateStream(new MemoryStream(Part(b, at, count)), CompressionMode.Decompress))
                for (int n = 0; n < size; )
                {
                    int k = d.Read(r, n, size - n);
                    if (k == 0) throw new InvalidDataException("The compressed data ends too early");
                    n += k;
                }
            return r;
        }

        static List<Entry> Zip(byte[] b)
        {
            int tail = b.Length - 22;
            while (tail >= 0 && !Starts(b, tail, 0x50, 0x4B, 5, 6)) tail--;
            if (tail < 0) throw new InvalidDataException("This ZIP is damaged or incomplete.");
            List<Entry> l = new List<Entry>();
            int count = BitConverter.ToUInt16(b, tail + 10), p = BitConverter.ToInt32(b, tail + 16);
            for (int i = 0; i < count; i++)
            {
                if (p < 0 || !Starts(b, p, 0x50, 0x4B, 1, 2)) throw new InvalidDataException("This ZIP is damaged or has an unsupported format.");
                int flags = BitConverter.ToUInt16(b, p + 8), method = BitConverter.ToUInt16(b, p + 10), packed = BitConverter.ToInt32(b, p + 20), size = BitConverter.ToInt32(b, p + 24);
                int name = BitConverter.ToUInt16(b, p + 28), local = BitConverter.ToInt32(b, p + 42);
                uint crc = BitConverter.ToUInt32(b, p + 16);
                string n = ((flags & 0x800) != 0 ? Encoding.UTF8 : Encoding.Default).GetString(b, p + 46, name);
                l.Add(new Entry(n, delegate
                {
                    if ((flags & 1) != 0) throw new NotSupportedException("Archives with a password are not supported.");
                    if (method != 0 && method != 8) throw new NotSupportedException("Unsupported ZIP compression: " + method);
                    if (size < 0 || size > Largest) throw new NotSupportedException("This file is too large.");
                    int at = local + 30 + BitConverter.ToUInt16(b, local + 26) + BitConverter.ToUInt16(b, local + 28);
                    byte[] r = method == 0 ? Part(b, at, size) : Inflate(b, at, packed, size);
                    if (Crc32(r, 0, size) != crc) throw new InvalidDataException("Wrong checksum: the archive is damaged.");
                    return r;
                }));
                p += 46 + name + BitConverter.ToUInt16(b, p + 30) + BitConverter.ToUInt16(b, p + 32);
            }
            return l;
        }

        /// <summary>Every file of a 7z archive with its name.</summary>
        internal static Dictionary<string, byte[]> ReadAll(byte[] b)
        {
            Dictionary<string, byte[]> r = new Dictionary<string, byte[]>();
            foreach (Entry e in new SevenZip(b).Entries()) r[e.Name.Replace('\\', '/')] = e.Read();
            return r;
        }

        // ---------------------------------------------------------------- 7z

        sealed class SevenZip
        {
            sealed class Folder
            {
                public byte[] Method, Properties = new byte[0];
                public bool Simple;
                public int Streams, Coders, Offset, Packed, Size, Files;
                public byte[] Data;
            }

            readonly byte[] archive;
            byte[] b; // header being read
            int p;
            List<Folder> folders = new List<Folder>();
            readonly List<int> sizes = new List<int>(); // of the files, in order
            readonly List<uint?> sums = new List<uint?>();

            public SevenZip(byte[] archive) { this.archive = archive; }

            int Byte() { return b[p++]; }

            int Number()
            {
                int first = Byte(), mask = 0x80; long v = 0;
                for (int i = 0; i < 8; i++, mask >>= 1)
                {
                    if ((first & mask) == 0) { v |= (long)(first & mask - 1) << 8 * i; break; }
                    v |= (long)Byte() << 8 * i;
                }
                if (v < 0 || v > Largest) throw new NotSupportedException("This 7z archive is too large.");
                return (int)v;
            }

            bool[] Bits(int count, bool optional)
            {
                bool[] r = new bool[count];
                bool all = optional && Byte() != 0;
                for (int i = 0, v = 0; i < count; i++)
                {
                    if (!all && i % 8 == 0) v = Byte();
                    r[i] = all || (v >> 7 - i % 8 & 1) != 0;
                }
                return r;
            }

            uint?[] Digests(int count)
            {
                uint?[] r = new uint?[count];
                bool[] has = Bits(count, true);
                for (int i = 0; i < count; i++) if (has[i]) { r[i] = BitConverter.ToUInt32(b, p); p += 4; }
                return r;
            }

            public List<Entry> Entries()
            {
                long offset = BitConverter.ToInt64(archive, 12), size = BitConverter.ToInt64(archive, 20);
                if (size == 0) return new List<Entry>();
                if (offset < 0 || size < 0 || offset > archive.Length || size > archive.Length) throw new InvalidDataException("This 7z archive is incomplete.");
                b = Part(archive, 32 + (int)offset, (int)size);
                if (Crc32(b, 0, b.Length) != BitConverter.ToUInt32(archive, 28)) throw new InvalidDataException("This 7z archive is damaged.");
                int kind = Byte();
                while (kind == 0x17) // the header itself is compressed
                {
                    Streams();
                    if (folders.Count != 1) throw new InvalidDataException("This 7z archive is damaged.");
                    b = Unpack(folders[0]);
                    folders = new List<Folder>(); sizes.Clear(); sums.Clear();
                    p = 0; kind = Byte();
                }
                if (kind != 1) throw new InvalidDataException("This 7z archive is damaged.");
                return Header();
            }

            void Streams()
            {
                int packedAt = 0;
                List<int> packed = new List<int>();
                uint?[] folderSums = new uint?[0];
                bool listed = false;
                for (int id = Byte(); id != 0; id = Byte())
                {
                    if (id == 6)
                    {
                        packedAt = 32 + Number();
                        int n = Number();
                        for (id = Byte(); id != 0; id = Byte())
                            if (id == 9) for (int i = 0; i < n; i++) packed.Add(Number());
                            else if (id == 10) Digests(n);
                            else throw new InvalidDataException("This 7z archive is damaged.");
                    }
                    else if (id == 7)
                    {
                        if (Byte() != 11) throw new InvalidDataException("This 7z archive is damaged.");
                        int n = Number();
                        if (Byte() != 0) throw new NotSupportedException("Unsupported 7z archive.");
                        for (int i = 0; i < n; i++) folders.Add(ReadFolder());
                        if (Byte() != 12) throw new InvalidDataException("This 7z archive is damaged.");
                        foreach (Folder f in folders) for (int i = 0; i < f.Coders; i++) { int s = Number(); if (i == 0) f.Size = s; }
                        folderSums = new uint?[n];
                        for (id = Byte(); id != 0; id = Byte())
                            if (id == 10) folderSums = Digests(n); else throw new InvalidDataException("This 7z archive is damaged.");
                    }
                    else if (id == 8) { Files(folderSums); listed = true; }
                    else throw new InvalidDataException("This 7z archive is damaged.");
                }
                if (!listed) for (int i = 0; i < folders.Count; i++) { folders[i].Files = 1; sizes.Add(folders[i].Size); sums.Add(folderSums[i]); }
                int stream = 0;
                foreach (Folder f in folders)
                {
                    f.Offset = packedAt; f.Packed = packed[stream];
                    for (int i = 0; i < f.Streams; i++) packedAt += packed[stream++];
                }
            }

            Folder ReadFolder()
            {
                Folder f = new Folder();
                int coders = Number(), inputs = 0, outputs = 0;
                for (int i = 0; i < coders; i++)
                {
                    int flags = Byte();
                    byte[] method = Part(b, p, flags & 15); p += flags & 15;
                    int ins = 1, outs = 1;
                    if ((flags & 0x10) != 0) { ins = Number(); outs = Number(); }
                    inputs += ins; outputs += outs;
                    if (i == 0) f.Method = method;
                    if ((flags & 0x20) != 0) { int n = Number(); byte[] v = Part(b, p, n); p += n; if (i == 0) f.Properties = v; }
                    if (method.Length > 1 && method[0] == 6 && method[1] == 0xF1) f.Method = method; // encrypted
                }
                for (int i = 0; i < outputs - 1; i++) { Number(); Number(); }
                f.Streams = inputs - (outputs - 1);
                if (f.Streams > 1) for (int i = 0; i < f.Streams; i++) Number();
                f.Coders = outputs;
                f.Simple = coders == 1 && inputs == 1 && outputs == 1;
                return f;
            }

            void Files(uint?[] folderSums)
            {
                int id = Byte();
                foreach (Folder f in folders) f.Files = 1;
                if (id == 13) { foreach (Folder f in folders) f.Files = Number(); id = Byte(); }
                foreach (Folder f in folders)
                {
                    int left = f.Size;
                    for (int i = 0; i < f.Files; i++)
                    {
                        int s = i == f.Files - 1 ? left : id == 9 ? Number() : 0;
                        sizes.Add(s); left -= s;
                        if (left < 0) throw new InvalidDataException("This 7z archive is damaged.");
                    }
                }
                if (id == 9) id = Byte();
                // The sum of a folder with one file is not repeated.
                int unknown = 0;
                for (int i = 0; i < folders.Count; i++) if (folders[i].Files != 1 || folderSums[i] == null) unknown += folders[i].Files;
                uint?[] more = new uint?[unknown];
                for (; id != 0; id = Byte()) if (id == 10) more = Digests(unknown); else throw new InvalidDataException("This 7z archive is damaged.");
                int next = 0;
                for (int i = 0; i < folders.Count; i++)
                    if (folders[i].Files == 1 && folderSums[i] != null) sums.Add(folderSums[i]);
                    else for (int k = 0; k < folders[i].Files; k++) sums.Add(more[next++]);
            }

            List<Entry> Header()
            {
                List<Entry> l = new List<Entry>();
                string[] names = new string[0]; bool[] empty = new bool[0];
                for (int id = Byte(); id != 0; id = Byte())
                {
                    if (id == 4) { Streams(); continue; }
                    if (id != 5) throw new InvalidDataException("This 7z archive is damaged.");
                    int n = Number();
                    names = new string[n]; empty = new bool[n];
                    for (id = Byte(); id != 0; id = Byte())
                    {
                        int size = Number(), next = p + size;
                        if (id == 14) empty = Bits(n, false);
                        else if (id == 17)
                        {
                            if (Byte() != 0) throw new NotSupportedException("Unsupported 7z archive.");
                            for (int i = 0; i < n; i++)
                            {
                                int from = p;
                                while (b[p] != 0 || b[p + 1] != 0) p += 2;
                                names[i] = Encoding.Unicode.GetString(b, from, p - from); p += 2;
                            }
                        }
                        p = next;
                    }
                }
                int file = 0;
                foreach (Folder f in folders)
                    for (int k = 0, offset = 0; k < f.Files; k++)
                    {
                        while (file < names.Length && empty[file]) file++;
                        if (file >= names.Length) return l;
                        Folder folder = f; int at = offset, size = sizes[l.Count]; uint? sum = sums[l.Count];
                        l.Add(new Entry(names[file++] ?? "", delegate
                        {
                            if (folder.Data == null) folder.Data = Unpack(folder);
                            byte[] r = Part(folder.Data, at, size);
                            if (sum != null && Crc32(r, 0, size) != sum.Value) throw new InvalidDataException("Wrong checksum: the archive is damaged.");
                            return r;
                        }));
                        offset += size;
                    }
                return l;
            }

            byte[] Unpack(Folder f)
            {
                byte[] m = f.Method;
                if (m.Length > 1 && m[0] == 6 && m[1] == 0xF1) throw new NotSupportedException("Archives with a password are not supported.");
                if (f.Simple)
                {
                    if (f.Offset > archive.Length - f.Packed) throw new InvalidDataException("This 7z archive is incomplete.");
                    if (m.Length == 1 && m[0] == 0) return Part(archive, f.Offset, f.Size);
                    if (m.Length == 1 && m[0] == 0x21) return Lzma.Decode2(archive, f.Offset, f.Packed, f.Size);
                    if (m.Length == 3 && m[0] == 3 && m[1] == 1 && m[2] == 1) return Lzma.Decode(archive, f.Offset, f.Packed, f.Properties, f.Size);
                    if (m.Length == 3 && m[0] == 4 && m[1] == 1 && m[2] == 8) return Inflate(archive, f.Offset, f.Packed, f.Size);
                }
                throw new NotSupportedException("Unsupported 7z compression (" + BitConverter.ToString(m) + "): only LZMA, LZMA2 and Deflate are.");
            }
        }

        // ---------------------------------------------------------------- RAR

        /// <summary>
        /// RAR files are opened by the tar program that Windows has since Windows 10 version 1803. It does not know every
        /// variant: then 7-Zip or WinRAR do it, when they are installed.
        /// </summary>
        static List<Entry> Rar(byte[] b)
        {
            string folder = Path.Combine(Path.Combine(Path.GetTempPath(), "KryoGUI"), "rar-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllBytes(Path.Combine(folder, "a.rar"), b);
                List<string> all = new List<string>(Images); all.AddRange(Extensions);
                StringBuilder tarMasks = new StringBuilder(), zipMasks = new StringBuilder(), rarMasks = new StringBuilder();
                foreach (string ext in all)
                {
                    tarMasks.Append(" --include \"*");
                    foreach (char c in ext) if (char.IsLetter(c)) tarMasks.Append('[').Append(c).Append(char.ToUpperInvariant(c)).Append(']'); else tarMasks.Append(c);
                    tarMasks.Append('"');
                    zipMasks.Append(" -ir!*" + ext); rarMasks.Append(" *" + ext);
                }
                string windows = Environment.GetEnvironmentVariable("WINDIR") ?? "";
                List<string[]> tools = new List<string[]>();
                tools.Add(new string[] { Path.Combine(windows, "Sysnative\\tar.exe"), "-xf ..\\a.rar" + tarMasks });
                tools.Add(new string[] { Path.Combine(windows, "System32\\tar.exe"), "-xf ..\\a.rar" + tarMasks });
                foreach (string variable in new string[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
                {
                    string programs = Environment.GetEnvironmentVariable(variable);
                    if (string.IsNullOrEmpty(programs)) continue;
                    tools.Add(new string[] { Path.Combine(programs, "7-Zip\\7z.exe"), "x -y -p- ..\\a.rar" + zipMasks });
                    tools.Add(new string[] { Path.Combine(programs, "WinRAR\\UnRAR.exe"), "x -y -p- -r ..\\a.rar" + rarMasks });
                }
                string problem = null; int n = 0;
                HashSet<string> tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string[] t in tools)
                {
                    if (!File.Exists(t[0]) || !tried.Add(Path.GetFileName(t[0]))) continue;
                    string output = Path.Combine(folder, "out" + n++), error;
                    Directory.CreateDirectory(output);
                    error = RunTool(t[0], t[1], output);
                    // tar can leave wrong files without a word.
                    if (error == "" && t[0].EndsWith("tar.exe") && !SameSums(b, output)) error = "wrong checksum";
                    if (error == "")
                    {
                        List<Entry> l = new List<Entry>();
                        foreach (string f in Directory.GetFiles(output, "*", SearchOption.AllDirectories))
                        {
                            byte[] data = File.ReadAllBytes(f);
                            l.Add(new Entry(f.Substring(output.Length + 1), delegate { return data; }));
                        }
                        return l;
                    }
                    if (error.IndexOf("ncrypt", StringComparison.Ordinal) >= 0 || error.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0)
                        throw new NotSupportedException("Archives with a password are not supported.");
                    problem = error; // the last program is the one that knows more
                }
                if (problem == null) throw new NotSupportedException("RAR archives need Windows 10 version 1803 or later, 7-Zip or WinRAR: extract the image first.");
                throw new InvalidDataException("This RAR cannot be opened, it may be damaged (" + problem + ").");
            }
            finally { try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        /// <summary>Compares the extracted files with the sizes and checksums in the headers of the RAR.</summary>
        static bool SameSums(byte[] b, string folder)
        {
            HashSet<string> sums = new HashSet<string>();
            try
            {
                if (b[6] == 0) // RAR 1.5 to 4
                    for (int p = 7; p + 7 <= b.Length; )
                    {
                        int flags = BitConverter.ToUInt16(b, p + 3);
                        if (b[p + 2] == 0x74) sums.Add(BitConverter.ToUInt32(b, p + 11) + ":" + BitConverter.ToUInt32(b, p + 16));
                        p = checked(p + Math.Max(7, (int)BitConverter.ToUInt16(b, p + 5)) + ((flags & 0x8000) != 0 || b[p + 2] == 0x74 ? BitConverter.ToInt32(b, p + 7) : 0));
                        if (p <= 7) break;
                    }
                else
                    for (int p = 8; p + 7 <= b.Length; )
                    {
                        p += 4;
                        long header = Variable(b, ref p), data = 0; int end = checked(p + (int)header);
                        long type = Variable(b, ref p), flags = Variable(b, ref p);
                        if ((flags & 1) != 0) Variable(b, ref p);
                        if ((flags & 2) != 0) data = Variable(b, ref p);
                        if (type == 2)
                        {
                            long file = Variable(b, ref p), size = Variable(b, ref p);
                            Variable(b, ref p);
                            if ((file & 2) != 0) p += 4;
                            if ((file & 4) != 0) sums.Add(size + ":" + BitConverter.ToUInt32(b, p));
                        }
                        p = checked(end + (int)data);
                    }
            }
            catch (Exception e) { if (!(e is ArgumentException || e is IndexOutOfRangeException || e is OverflowException)) throw; } // the end is missing
            foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            {
                byte[] d = File.ReadAllBytes(f);
                if (!sums.Contains(d.Length + ":" + Crc32(d, 0, d.Length))) return false;
            }
            return true;
        }

        /// <summary>Number of RAR 5: 7 bits for each byte, the lowest first.</summary>
        static long Variable(byte[] b, ref int p)
        {
            long v = 0;
            for (int i = 0; i < 9; i++)
            {
                v |= (long)(b[p] & 0x7F) << 7 * i;
                if ((b[p++] & 0x80) == 0) break;
            }
            return v;
        }

        /// <summary>Extracts to a folder. Returns what went wrong, empty when every file is good.</summary>
        static string RunTool(string program, string args, string folder)
        {
            ProcessStartInfo i = new ProcessStartInfo(program, args);
            i.WorkingDirectory = folder; i.UseShellExecute = false; i.CreateNoWindow = true;
            i.RedirectStandardInput = i.RedirectStandardError = i.RedirectStandardOutput = true;
            List<string> lines = new List<string>();
            using (Process p = new Process())
            {
                p.StartInfo = i;
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null && e.Data.Trim() != "") lock (lines) lines.Add(e.Data.Trim()); };
                p.OutputDataReceived += delegate { };
                p.Start();
                p.StandardInput.Close(); // never waits for an answer
                p.BeginErrorReadLine(); p.BeginOutputReadLine();
                p.WaitForExit();
                if (p.ExitCode == 0) return "";
                bool unrar = program.EndsWith("UnRAR.exe", StringComparison.OrdinalIgnoreCase);
                if (unrar && p.ExitCode == 10) return ""; // no file has these extensions
                // tar also fails for the extensions that are not in the archive.
                lines.RemoveAll(delegate(string l) { return l.EndsWith("Not found in archive") || l.EndsWith("Error exit delayed from previous errors."); });
                if (lines.Count > 0) return lines[0];
                return program.EndsWith("tar.exe", StringComparison.OrdinalIgnoreCase) ? "" : "error " + p.ExitCode;
            }
        }

        // ---------------------------------------------------------------- StuffIt and BinHex

        static int Big(byte[] b, int at, int count)
        {
            int v = 0;
            for (int i = 0; i < count; i++) v = v << 8 | b[at + i];
            return v;
        }

        /// <summary>Whether a file is a MacBinary, with a checksum from the second version on.</summary>
        internal static bool IsMacBinary(byte[] b, bool sure)
        {
            if (b.Length < 128 || b[0] != 0 || b[1] == 0 || b[1] > 63 || b[74] != 0 || b[82] != 0) return false;
            int data = Big(b, 83, 4), resource = Big(b, 87, 4);
            if (data < 0 || resource < 0 || data > 0x7FFFFF || resource > 0x7FFFFF || data + resource == 0) return false;
            if (128 + (data + 127) / 128 * 128 + resource > b.Length) return false;
            // The first version has no checksum, but leaves the rest of the header empty.
            if (Mfm.Crc(b, 0, 124, 0) == Big(b, 124, 2)) return true;
            if (sure) return false;
            for (int i = 99; i < 128; i++) if (b[i] != 0) return false;
            return true;
        }

        static bool IsStuffIt(byte[] b, int at) { return Starts(b, at + 10, 0x72, 0x4C, 0x61, 0x75); }

        static string MacName(byte[] b, int at, int count) { return Encoding.GetEncoding(10000).GetString(b, at, count).Replace('/', '-').Replace('\\', '-'); }

        static List<Entry> StuffIt(byte[] b, int at)
        {
            List<Entry> l = new List<Entry>();
            string folder = "";
            for (int p = at + 22; p + 112 <= b.Length; )
            {
                int method = b[p + 1], name = Math.Min((int)b[p + 2], 63);
                if (b[p] == 33 || method == 33) { folder = folder.Substring(0, folder.TrimEnd('/').LastIndexOf('/') + 1); p += 112; continue; } // end of a folder
                string n = MacName(b, p + 3, name);
                if (b[p] == 32 || method == 32) { folder += n + "/"; p += 112; continue; }
                int resources = Big(b, p + 92, 4), packed = Big(b, p + 96, 4), data = p + 112 + resources, head = p;
                if (resources < 0 || packed < 0 || data > b.Length - packed) throw new InvalidDataException("This StuffIt archive is damaged or incomplete.");
                l.Add(new Entry(folder + n, delegate { return Unstuff(b, data, packed, Big(b, head + 88, 4), method, Big(b, head + 102, 2)); },
                    delegate { return Unstuff(b, head + 112, resources, Big(b, head + 84, 4), b[head], Big(b, head + 100, 2)); }));
                p = data + packed;
            }
            return l;
        }

        static byte[] Unstuff(byte[] b, int at, int packed, int size, int method, int sum)
        {
            byte[] r;
            if (size == 0) return new byte[0];
            if (size < 0 || size > Largest) throw new InvalidDataException("This StuffIt archive is damaged.");
            if ((method & 0xF0) != 0) throw new NotSupportedException("Archives with a password are not supported.");
            if (method == 0) r = Part(b, at, size);
            else if (method == 1) r = Expand(Part(b, at, packed), size);
            else if (method == 13) r = new StuffIt13(Part(b, at, packed)).Decode(size);
            else throw new NotSupportedException("Unsupported StuffIt compression (" + method + "): extract the image first.");
            if (r.Length != size || Crc16(r) != sum) throw new InvalidDataException("Wrong checksum: the archive is damaged.");
            return r;
        }

        static bool IsStuffIt5(byte[] b, int at) { return Starts(b, at, 0x53, 0x74, 0x75, 0x66, 0x66, 0x49, 0x74, 0x20) && b.Length > at + 100 && b[at + 82] == 5; }

        /// <summary>
        /// StuffIt 5: an entry after the other, each with the position of its folder. Only the data fork is of interest: disk images
        /// have nothing in the other one.
        /// </summary>
        static List<Entry> StuffIt5(byte[] b, int at)
        {
            List<Entry> l = new List<Entry>();
            Dictionary<int, string> folders = new Dictionary<int, string>();
            for (int p = at + Big(b, at + 94, 4); p >= at && p + 48 <= b.Length; )
            {
                if (!Starts(b, p, 0xA5, 0xA5, 0xA5, 0xA5)) throw new InvalidDataException("This StuffIt archive is damaged or incomplete.");
                int header = Big(b, p + 6, 2), flags = b[p + 9], name = Big(b, p + 30, 2), size = Big(b, p + 34, 4), packed = Big(b, p + 38, 4), sum = Big(b, p + 42, 2);
                bool folder = (flags & 0x40) != 0;
                int data = p + header;
                if (header < 48) throw new InvalidDataException("This StuffIt archive is damaged or incomplete.");
                if (folder && size == -1) { p = data; continue; } // the end of a folder, without a name
                int method = folder ? 0 : b[p + 46], text = p + 48 + (folder ? 0 : b[p + 47]);
                string parent;
                folders.TryGetValue(Big(b, p + 26, 4), out parent);
                string n = parent + MacName(b, text, name);
                if (folder) folders[p - at] = n + "/";
                // A second header has the type of the file and the size of the resource fork.
                bool resources = (b[data + 1] & 1) != 0;
                data += b[p + 4] == 1 ? 36 : 32;
                int second = data, text2 = 0;
                if (resources)
                {
                    int skip = Big(b, data + 4, 4);
                    data += 14 + b[data + 13];
                    if (skip < 0 || skip > b.Length - data) throw new InvalidDataException("This StuffIt archive is damaged or incomplete.");
                    text2 = data;
                    data += skip;
                }
                if (folder) { p = data; continue; }
                if (size < 0 || packed < 0 || packed > b.Length - data) throw new InvalidDataException("This StuffIt archive is damaged or incomplete.");
                int start = data;
                if (size > 0) l.Add(new Entry(n, delegate
                {
                    if ((flags & 0x20) != 0) throw new NotSupportedException("Archives with a password are not supported.");
                    return Unstuff5(b, start, packed, size, method, sum);
                }, !resources ? (Reader)null : delegate
                {
                    return Unstuff5(b, text2, Big(b, second + 4, 4), Big(b, second, 4), b[second + 12], Big(b, second + 8, 2));
                }));
                p = data + packed;
            }
            return l;
        }

        static byte[] Unstuff5(byte[] b, int at, int packed, int size, int method, int sum)
        {
            // This one has its own checksum.
            return method == 15 && size > 0 && size <= Largest ? new Arsenic(Part(b, at, packed)).Decode(size) : Unstuff(b, at, packed, size, method, sum);
        }

        static int Crc16(byte[] b)
        {
            int c = 0;
            foreach (byte x in b)
            {
                c ^= x;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? c >> 1 ^ 0xA001 : c >> 1;
            }
            return c;
        }

        /// <summary>Runs of a byte: the byte, 90, the count. A zero count is a real 90.</summary>
        static byte[] Expand(byte[] b, int limit)
        {
            List<byte> o = new List<byte>(b.Length);
            for (int i = 0; i < b.Length && o.Count < limit; i++)
            {
                if (b[i] != 0x90 || i + 1 >= b.Length) { o.Add(b[i]); continue; }
                int n = b[++i];
                if (n == 0) { o.Add(0x90); continue; }
                if (o.Count == 0) throw new InvalidDataException("Damaged data");
                byte v = o[o.Count - 1];
                for (int k = 1; k < n; k++) o.Add(v);
            }
            return o.ToArray();
        }

        static List<Entry> BinHex(byte[] b)
        {
            const string Alphabet = "!\"#$%&'()*+,-012345689@ABCDEFGHIJKLMNPQRSTUVXYZ[`abcdefhijklmpqr";
            string text = Encoding.GetEncoding(28591).GetString(b);
            int start = text.IndexOf(':', text.IndexOf("BinHex 4.0", StringComparison.Ordinal));
            if (start < 0) throw new InvalidDataException("This BinHex file is damaged.");
            List<byte> packed = new List<byte>(b.Length * 3 / 4);
            int bits = 0, value = 0; bool ended = false;
            for (int i = start + 1; i < text.Length; i++)
            {
                if (text[i] == ':') { ended = true; break; }
                if (char.IsWhiteSpace(text[i])) continue;
                int v = Alphabet.IndexOf(text[i]);
                if (v < 0) throw new InvalidDataException("This BinHex file is damaged.");
                value = (value << 6 | v) & 0xFFFF; bits += 6;
                if (bits >= 8) { bits -= 8; packed.Add((byte)(value >> bits)); }
            }
            byte[] d = Expand(packed.ToArray(), Largest);
            int name = d[0], header = name + 20; // length, name, version, type, creator, flags, two sizes
            int size = Big(d, header - 8, 4);
            if (!ended || size < 0 || header + 2 + size + 2 > d.Length) throw new InvalidDataException("This BinHex file is incomplete.");
            if (Mfm.Crc(d, 0, header, 0) != Big(d, header, 2)) throw new InvalidDataException("This BinHex file is damaged.");
            List<Entry> l = new List<Entry>();
            l.Add(new Entry(MacName(d, 1, name), delegate
            {
                if (Mfm.Crc(d, header + 2, size, 0) != Big(d, header + 2 + size, 2)) throw new InvalidDataException("Wrong checksum: the BinHex file is damaged.");
                return Part(d, header + 2, size);
            }, delegate { return Part(d, header + 2 + size + 2, Big(d, header - 4, 4)); }));
            return l;
        }

        /// <summary>The usual compression of StuffIt 3: LZ77 with a 64K window and Huffman codes stored in the data.</summary>
        sealed class StuffIt13
        {
            static readonly int[] MetaCodes = { 0x5D8, 0x058, 0x040, 0x0C0, 0x000, 0x078, 0x02B, 0x014, 0x00C, 0x01C, 0x01B, 0x00B, 0x010, 0x020, 0x038, 0x018, 0x0D8, 0xBD8,
                0x180, 0x680, 0x380, 0xF80, 0x780, 0x480, 0x080, 0x280, 0x3D8, 0xFD8, 0x7D8, 0x9D8, 0x1D8, 0x004, 0x001, 0x002, 0x007, 0x003, 0x008 };
            static readonly int[] MetaLengths = { 11, 8, 8, 8, 8, 7, 6, 5, 5, 5, 5, 6, 5, 6, 7, 7, 9, 12, 10, 11, 11, 12, 12, 11, 11, 11, 12, 12, 12, 12, 12, 5, 2, 2, 3, 4, 5 };

            /// <summary>Binary tree of a code: pairs of links, negative for a symbol, 0 for nothing.</summary>
            sealed class Code
            {
                readonly List<int> nodes = new List<int>(new int[] { 0, 0 });

                /// <summary>first bit of the code in the highest place.</summary>
                public void Add(int code, int length, int symbol)
                {
                    int n = 0;
                    for (int i = length - 1; i >= 0; i--)
                    {
                        int at = n * 2 + (code >> i & 1);
                        if (nodes[at] < 0 || i == 0 && nodes[at] != 0) throw new InvalidDataException("Damaged StuffIt data");
                        if (i == 0) { nodes[at] = -1 - symbol; return; }
                        if (nodes[at] == 0) { nodes[at] = nodes.Count / 2; nodes.Add(0); nodes.Add(0); }
                        n = nodes[at];
                    }
                }

                public int Read(StuffIt13 s)
                {
                    int n = 0;
                    while (true)
                    {
                        n = nodes[n * 2 + s.Bits(1)];
                        if (n < 0) return -1 - n;
                        if (n == 0) throw new InvalidDataException("Damaged StuffIt data");
                    }
                }
            }

            readonly byte[] b;
            int position;

            public StuffIt13(byte[] b) { this.b = b; }

            int Bits(int count)
            {
                int v = 0;
                for (int i = 0; i < count; i++, position++)
                {
                    if (position >> 3 >= b.Length) throw new InvalidDataException("The compressed data ends too early");
                    v |= (b[position >> 3] >> (position & 7) & 1) << i;
                }
                return v;
            }

            Code ReadCode(Code meta, int count)
            {
                int[] lengths = new int[count];
                for (int i = 0, length = 0; i < count; )
                {
                    int v = meta.Read(this), times = 1;
                    if (v == 31) length = -1;
                    else if (v == 32) length++;
                    else if (v == 33) length--;
                    else if (v == 34) times += Bits(1);
                    else if (v == 35) times += Bits(3) + 2;
                    else if (v == 36) times += Bits(6) + 10;
                    else length = v + 1;
                    if (times > count - i) throw new InvalidDataException("Damaged StuffIt data");
                    for (; times > 0; times--) lengths[i++] = length;
                }
                Code c = new Code();
                for (int length = 1, code = 0; length <= 31; length++, code <<= 1)
                    for (int i = 0; i < count; i++) if (lengths[i] == length) c.Add(code++, length, i);
                return c;
            }

            public byte[] Decode(int size)
            {
                byte[] o = new byte[size];
                if (size == 0) return o;
                int kind = Bits(8);
                if (kind >> 4 != 0) throw new NotSupportedException("Unsupported variant of the StuffIt compression: extract the image first.");
                Code meta = new Code();
                for (int i = 0; i < MetaCodes.Length; i++)
                {
                    int code = 0;
                    for (int k = 0; k < MetaLengths[i]; k++) code = code << 1 | MetaCodes[i] >> k & 1;
                    meta.Add(code, MetaLengths[i], i);
                }
                // One code after a literal, another after a match.
                Code literal = ReadCode(meta, 321), match = (kind & 8) != 0 ? literal : ReadCode(meta, 321), distances = ReadCode(meta, (kind & 7) + 10), now = literal;
                for (int n = 0; n < size; )
                {
                    int s = now.Read(this);
                    if (s < 256) { o[n++] = (byte)s; now = literal; continue; }
                    now = match;
                    if (s == 320) break;
                    int length = s < 318 ? s - 253 : 65 + Bits(s == 318 ? 10 : 15), d = distances.Read(this);
                    d = d == 0 ? 1 : (1 << d - 1) + Bits(d - 1) + 1;
                    if (d > n || length > size - n) throw new InvalidDataException("Damaged StuffIt data");
                    for (; length > 0; length--, n++) o[n] = o[n - d];
                }
                return o;
            }
        }
    }
}
