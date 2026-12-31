// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.Text;
using System.IO;

namespace KryoFluxGui
{
    /// <summary>
    /// ADFS file system of Acorn floppies. BBC Master and Master Compact: S, M and L, with sectors of 256 bytes.
    /// Archimedes and Risc PC: D has the old map as well, E and F the new one.
    /// The format is described in the FileCore chapter of the RISC OS Programmer's Reference Manual.
    /// </summary>
    public sealed class AdfsVolume : Volume
    {
        const int RecordBits = 60 * 8;

        /// <summary>A piece of an object, in bytes from the beginning of the disk.</summary>
        struct Piece
        {
            public long Start, Length;
        }

        readonly int sectorBytes = 1024, folderBytes = 2048, folderEntries = 77;
        readonly bool bbc, linear;     // linear: an L image with all the first side before the second one, or without the second one
        readonly int sides;            // of a BBC disk
        readonly DiskSource disk;
        readonly int perTrack;
        readonly bool newMap;
        readonly long size;
        readonly int root;
        int idLength, unitShift, zones, zoneBits;
        readonly List<List<KeyValuePair<int, Piece>>> map = new List<List<KeyValuePair<int, Piece>>>(); // by zone, null when unreadable
        readonly HashSet<int> visited = new HashSet<int>();

        /// <summary>The image has all the first side before the second one.</summary>
        public bool Linear { get { return linear; } }
        public override int KBytes { get { return (int)(size / 1024); } }
        public override int CodePage { get { return 28591; } }

        /// <summary>S, M or L disk: 16 sectors of 256 bytes on a track, and the first side is used before the second one.</summary>
        AdfsVolume(DiskSource d, bool linearImage)
        {
            disk = d; perTrack = 16; bbc = true; linear = linearImage;
            sectorBytes = 256; folderBytes = 1280; folderEntries = 47;
            root = 2;
            bool ok0, ok1;
            byte[] s0 = Sector(0, true, out ok0), s1 = Sector(1, true, out ok1);
            int total = ok0 ? Triple(s0, 252) : 0;
            // Some originals declare less than they have.
            sides = total > 1280 || total < 7 ? 2 : 1;
            size = Math.Max(sides == 2 ? 2560 : total > 640 ? 1280 : 640, d.ImageBytes / 256) * 256L;
            if (ok0 && ok1)
            {
                byte[] m = new byte[512];
                s0.CopyTo(m, 0); s1.CopyTo(m, 256);
                LoadOldMap(m);
            }
            else TableDamaged = true;
            ReadFolder("", root, 0);
        }

        /// <summary>Lists a BBC disk. L images nearly always have the sides in turn: the folders tell the other ones.</summary>
        public static AdfsVolume OpenBbc(DiskSource d)
        {
            // Images of one side are often made from a disk with two.
            bool first = d.IsImage && d.ImageBytes <= 1280 * 256;
            AdfsVolume v = new AdfsVolume(d, first);
            if (!d.IsImage || first || v.sides == 1 || v.DamagedFolders == 0) return v;
            AdfsVolume other = new AdfsVolume(d, true);
            return other.DamagedFolders < v.DamagedFolders ? other : v;
        }

        AdfsVolume(DiskSource d, int sectors)
        {
            disk = d; perTrack = sectors;
            size = sectors * 160L * sectorBytes;
            bool ok0, ok1;
            byte[] s0 = Sector(0, false, out ok0), s1 = Sector(1, true, out ok1);
            byte[] record = null;
            if (sectors == 10)
            {
                // The boot block tells where the map is: at the beginning of the middle zone.
                bool ok;
                byte[] boot = Sector(3, true, out ok);
                if (ok) record = Record(boot, 0x1C0);
                if (record == null) throw new InvalidDataException(ok ? NoFiles : "The boot block cannot be read, so the file map cannot be found.");
            }
            else
            {
                if (ok0) record = Record(s0, 4);
                if (record == null && ok1) record = Record(s1, 4); // second copy of the map
            }
            if (record != null)
            {
                newMap = true;
                root = BitConverter.ToInt32(record, 12);
                LoadMap(record);
            }
            else
            {
                root = 4; // the old map is 1024 bytes long, and the root directory follows it
                if (ok1 && !IsFolder(s1)) throw new InvalidDataException(NoFiles);
                if (ok0) LoadOldMap(s0); else { Sector(0, true, out ok0); TableDamaged = true; }
            }
            ReadFolder("", root, 0);
        }

        const string NoFiles = "No ADFS file system found on this Archimedes disk: it may have its own.";

        /// <summary>Lists a disk with 5 or 10 sectors of 1024 bytes on a track, numbered from 0.</summary>
        public static AdfsVolume Open(DiskSource d, int sectors) { return new AdfsVolume(d, sectors); }

        /// <summary>The disk record at a position, null when it does not describe this disk.</summary>
        byte[] Record(byte[] b, int at)
        {
            byte[] r = new byte[60];
            Array.Copy(b, at, r, 0, 60);
            int spare = BitConverter.ToUInt16(r, 10);
            bool good = r[0] == 10 && r[1] == perTrack && r[2] == 2 && r[4] >= 13 && r[4] <= 15 && r[5] >= 5 && r[5] <= 12
                && r[9] >= 1 && r[9] <= 16 && spare >= 32 && spare < 8 * sectorBytes - RecordBits && BitConverter.ToUInt32(r, 16) == size;
            return good ? r : null;
        }

        /// <summary>
        /// RISC OS keeps the type and the date in place of the addresses. On a BBC disk an address of the computer itself
        /// begins with FFFF, which looks the same: the date must make sense, and the
        /// type be one of the usual ones, from F80.
        /// </summary>
        static bool IsStamp(uint load, uint exec)
        {
            int year = 1900 + (int)(((long)(load & 0xFF) << 32 | exec) / 100 / 86400 / 365.25);
            return year >= 1986 && year <= 2040 && (load >> 16 != 0xFFFF || (load >> 8 & 0xFFF) >= 0xF80);
        }

        /// <summary>The signature at the end of a folder is that of its beginning.</summary>
        static bool Same(byte[] d, int at)
        {
            for (int i = 0; i < 5; i++) if (d[at + i] != d[i]) return false;
            return true;
        }

        static bool IsFolder(byte[] b)
        {
            string id = Encoding.ASCII.GetString(b, 1, 4);
            return id == "Hugo" || id == "Nick";
        }

        static int Bits(byte[] b, int at, int count)
        {
            int v = 0;
            for (int i = 0; i < count && at + i < b.Length * 8; i++) v |= (b[at + i >> 3] >> (at + i & 7) & 1) << i;
            return v;
        }

        static int Triple(byte[] b, int i) { return b[i] | b[i + 1] << 8 | b[i + 2] << 16; }

        string Text(byte[] b, int at, int length)
        {
            StringBuilder s = new StringBuilder();
            for (int i = 0; i < length; i++)
            {
                int c = bbc ? b[at + i] & 0x7F : b[at + i]; // bit 7 has the attributes
                if (c < 32 || c == 127) break;
                s.Append((char)c);
            }
            return s.ToString();
        }

        void LoadOldMap(byte[] m)
        {
            byte[] name = new byte[10];
            for (int i = 0; i < 10; i++) name[i] = (byte)(m[(i % 2 == 0 ? 0xF7 : 0x1F6) + i / 2] & 0x7F);
            Label = Text(name, 0, 10).Trim();
            for (int i = 0; i < m[0x1FE] && i < 246; i += 3) FreeBytes += Triple(m, 0x100 + i) * 256L;
        }

        void LoadMap(byte[] record)
        {
            idLength = record[4]; unitShift = record[5]; zones = record[9];
            zoneBits = 8 * sectorBytes - BitConverter.ToUInt16(record, 10);
            Label = Text(record, 22, 10).Trim();
            int start = (int)((zones / 2 * (long)zoneBits - (zones > 1 ? RecordBits : 0) << unitShift) / sectorBytes);
            for (int z = 0; z < zones; z++)
            {
                bool ok;
                byte[] m = Sector(start + z, false, out ok);
                if (!ok) m = Sector(start + zones + z, true, out ok); // second copy
                if (!ok) { map.Add(null); TableDamaged = true; continue; }
                map.Add(LoadZone(m, z));
            }
        }

        /// <summary>The fragments of a zone in use. Bit 0 of the zone data is after the header, and in zone 0 after the disk record.</summary>
        List<KeyValuePair<int, Piece>> LoadZone(byte[] m, int zone)
        {
            int first = 32 + (zone == 0 ? RecordBits : 0), end = 32 + zoneBits;
            long origin = zone == 0 ? 0 : zone * (long)zoneBits - RecordBits;
            // Free fragments hold the distance to the next one instead of an identifier.
            HashSet<int> free = new HashSet<int>();
            for (int at = 8, next = Bits(m, 8, 15); next != 0 && at + next < end; next = Bits(m, at, idLength)) { at += next; free.Add(at); }
            List<KeyValuePair<int, Piece>> l = new List<KeyValuePair<int, Piece>>();
            for (int at = first; at + idLength < end; )
            {
                int last = at + idLength;
                while (last < end && Bits(m, last, 1) == 0) last++;
                if (last == end)
                {
                    // Fragment 1 fills what is left of the zone, often without an end mark.
                    if (Bits(m, at, idLength) != 1) TableDamaged = true;
                    break;
                }
                Piece p = new Piece();
                p.Start = origin + at - first << unitShift; p.Length = (long)(last + 1 - at) << unitShift;
                if (free.Contains(at)) FreeBytes += p.Length;
                else l.Add(new KeyValuePair<int, Piece>(Bits(m, at, idLength), p));
                at = last + 1;
            }
            return l;
        }

        /// <summary>Pieces of an object from its address in a directory. missing is set when a part of the map cannot be read.</summary>
        List<Piece> Pieces(int address, out bool missing)
        {
            List<Piece> l = new List<Piece>();
            missing = false;
            if (!newMap)
            {
                Piece p = new Piece();
                p.Start = address * 256L; p.Length = Math.Max(0, size - p.Start);
                l.Add(p);
                return l;
            }
            // Small objects share a fragment: the low byte is the sector where this one begins, counted from 1.
            int id = address >> 8 & 0x7FFF;
            long skip = Math.Max(0, (address & 0xFF) - 1) * (long)sectorBytes;
            int start = id == 2 ? zones / 2 : id / (zoneBits / (idLength + 1));
            for (int i = 0; i < zones; i++)
            {
                List<KeyValuePair<int, Piece>> zone = map[(start + i) % zones];
                if (zone == null) { missing = true; continue; }
                foreach (KeyValuePair<int, Piece> f in zone)
                {
                    if (f.Key != id) continue;
                    Piece p = f.Value;
                    long cut = Math.Min(skip, p.Length);
                    skip -= cut; p.Start += cut; p.Length -= cut;
                    if (p.Length > 0) l.Add(p);
                }
            }
            return l;
        }

        byte[] Sector(int n, bool needed, out bool ok)
        {
            if (bbc)
            {
                int track = n / 16, cylinder = track % 80, head = track / 80;
                return disk.Read(cylinder, head, n % 16, ((linear ? track : cylinder * sides + head) * 16 + n % 16) * 256, 256, needed, out ok);
            }
            return disk.Read(n / (perTrack * 2), n / perTrack % 2, n % perTrack, n * sectorBytes, sectorBytes, needed, out ok);
        }

        /// <summary>Reads an object. bad holds the damaged sectors, broken tells that a part has no known place.</summary>
        byte[] ReadObject(int address, long length, HashSet<int> bad, out bool broken)
        {
            bool missing;
            byte[] b = new byte[length];
            long done = 0;
            foreach (Piece p in Pieces(address, out missing))
                for (long at = p.Start, left = p.Length; left > 0 && done < length; )
                {
                    int n = (int)(at / sectorBytes), offset = (int)(at % sectorBytes);
                    int count = (int)Math.Min(Math.Min(sectorBytes - offset, left), length - done);
                    if (at >= size) break;
                    bool ok;
                    byte[] s = Sector(n, true, out ok);
                    if (!ok) bad.Add(n);
                    if (s != null) Array.Copy(s, offset, b, done, count);
                    at += count; left -= count; done += count;
                }
            broken = done < length || missing;
            if (done < length) Array.Resize(ref b, (int)done);
            return b;
        }

        void ReadFolder(string path, int address, int depth)
        {
            if (depth > 32 || !visited.Add(address)) { DamagedFolders++; return; }
            HashSet<int> bad = new HashSet<int>();
            bool broken;
            byte[] d = ReadObject(address, folderBytes, bad, out broken);
            // Both ends hold the same signature, so a folder with one readable sector is still used.
            bool head = d.Length >= 5 && IsFolder(d), tail = d.Length == folderBytes && Same(d, folderBytes - 6);
            if (bad.Count > 0 || broken || !head || !tail) DamagedFolders++;
            if (!head)
            {
                if (depth == 0 && bad.Count == 0 && !broken) throw new InvalidDataException("The root folder of this disk has an unknown structure.");
                return;
            }
            for (int e = 0; e < folderEntries; e++)
            {
                int i = 5 + e * 26;
                if (i + 26 > d.Length || d[i] == 0) return;
                string name = Text(d, i, 10);
                if (name == "") { DamagedFolders++; return; }
                uint load = BitConverter.ToUInt32(d, i + 10), exec = BitConverter.ToUInt32(d, i + 14);
                int start = Triple(d, i + 22);
                // In RISC OS the dot separates folders, and "/" stands for the dot of other systems.
                string full = path + SafeName(name.Replace('/', '.'));
                if (bbc ? (d[i + 3] & 0x80) != 0 : (d[i + 25] & 8) != 0)
                {
                    Folders.Add(full);
                    ReadFolder(full + "\\", start, depth + 1);
                    continue;
                }
                DiskFile f = new DiskFile();
                f.Cluster = start; f.Size = BitConverter.ToUInt32(d, i + 18);
                if (load >> 20 == 0xFFF && (!bbc || IsStamp(load, exec)))
                {
                    full += string.Format(",{0:x3}", load >> 8 & 0xFFF);
                    f.Time = new DateTime(1900, 1, 1).AddMilliseconds(((long)(load & 0xFF) << 32 | exec) * 10.0);
                }
                else full += string.Format(",{0:x8}-{1:x8}", load, exec);
                f.Path = full;
                Files.Add(f);
            }
        }

        public override byte[] ReadFile(DiskFile f)
        {
            f.Damaged = false; f.Problem = "";
            if (f.Size == 0) return new byte[0];
            HashSet<int> bad = new HashSet<int>();
            bool broken = f.Size > size;
            byte[] b = broken ? new byte[0] : ReadObject(f.Cluster, f.Size, bad, out broken);
            if (bad.Count > 0) f.Problem = bad.Count + " damaged sectors";
            if (broken) f.Problem += (bad.Count > 0 ? ", " : "") + "incomplete";
            f.Damaged = f.Problem != "";
            return b;
        }
    }
}
