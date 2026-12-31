// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// File system of SAM Coupe disks (SAMDOS and MasterDOS), nearly the same as that of the Spectrum +D and DISCiPLE.
    /// Every sector ends with the place of the next one, and every directory entry has a map of its sectors.
    /// </summary>
    public sealed class SamVolume : Volume
    {
        const int SectorBytes = 512, DataBytes = 510, EntryBytes = 256, HeaderBytes = 9, FirstTrack = 4, DataSectors = 1560;
        const int Snapshot48 = 5, Snapshot128 = 9, OpenType = 10, Folder = 21;

        readonly DiskSource disk;
        readonly Dictionary<DiskFile, byte[]> entries = new Dictionary<DiskFile, byte[]>();

        public override int KBytes { get { return 800; } }
        public override int CodePage { get { return 28591; } }

        public SamVolume(DiskSource d)
        {
            disk = d;
            List<byte[]> list = new List<byte[]>();
            byte[] first = null;
            bool end = false;
            for (int n = 0; n < FirstTrack * 10 && !end; n++) end = AddEntries(n / 10, n % 10 + 1, list, ref first);
            if (first != null) Label = LabelOf(first);
            // MasterDOS can make the directory longer. SAMDOS leaves anything in this byte, so the files must not be there.
            int more = first == null ? 0 : first[255];
            if (more > 35 || Overlaps(list, more)) more = 0;
            for (int n = 1; n < more * 10 && !end; n++) end = AddEntries(FirstTrack + n / 10, n % 10 + 1, list, ref first); // after the boot sector

            bool[] used = new bool[DataSectors];
            foreach (byte[] e in list) foreach (int s in Mapped(e)) used[s] = true;
            for (int i = 1; i < more * 10; i++) used[i] = true;
            foreach (bool u in used) if (!u) FreeBytes += SectorBytes;

            // The folders have a number, and their files hold it.
            Dictionary<int, byte[]> folders = new Dictionary<int, byte[]>();
            foreach (byte[] e in list) if (TypeOf(e) == Folder && e[250] != 0) folders[e[250]] = e;
            foreach (byte[] e in list)
            {
                string path = PathOf(e, folders);
                if (TypeOf(e) == Folder) { Folders.Add(path); continue; }
                int skip;
                DiskFile f = new DiskFile();
                f.Path = path; f.Size = Length(e, out skip); f.Time = TimeOf(e);
                Files.Add(f); entries[f] = e;
            }
        }

        static int TypeOf(byte[] e) { return e[0] & 0x3F; } // the other bits are for hidden and protected files

        /// <summary>Reads two entries. True at the first one never used: there is nothing after it.</summary>
        bool AddEntries(int cylinder, int record, List<byte[]> list, ref byte[] first)
        {
            bool ok;
            byte[] b = Sector(cylinder, record, true, out ok);
            if (!ok) { DamagedFolders++; return false; }
            for (int at = 0; at < SectorBytes; at += EntryBytes)
            {
                byte[] e = new byte[EntryBytes];
                Array.Copy(b, at, e, 0, EntryBytes);
                if (cylinder == 0 && record == 1 && at == 0) first = e;
                if (TypeOf(e) != 0) list.Add(e); else if (e[1] == 0) return true;
            }
            return false;
        }

        /// <summary>Tells whether a file is where a longer directory would be.</summary>
        static bool Overlaps(List<byte[]> list, int more)
        {
            foreach (byte[] e in list) foreach (int s in Mapped(e)) if (s > 0 && s < more * 10) return true;
            return false;
        }

        static string LabelOf(byte[] first)
        {
            StringBuilder s = new StringBuilder();
            for (int i = 210; i < 220; i++)
            {
                int c = i == 210 ? first[i] & 0x7F : first[i];
                if (c < 32 || c > 126) return ""; // SAMDOS and +D keep something else here
                s.Append((char)c);
            }
            return s[0] == '*' ? "" : s.ToString().Trim(); // a disk without a name
        }

        string PathOf(byte[] e, Dictionary<int, byte[]> folders)
        {
            StringBuilder s = new StringBuilder();
            for (int i = 1; i <= 10; i++) s.Append(e[i] >= 32 && e[i] < 127 ? (char)e[i] : '_');
            string path = SafeName(s.ToString().Trim());
            byte[] parent;
            HashSet<int> seen = new HashSet<int>();
            for (int n = e[254]; n != 0 && seen.Add(n) && folders.TryGetValue(n, out parent) && parent != e; n = parent[254])
                path = SafeName(Encoding.ASCII.GetString(parent, 1, 10).Trim()) + "\\" + path;
            return path;
        }

        /// <summary>Only MasterDOS writes a date.</summary>
        static DateTime? TimeOf(byte[] e)
        {
            int day = e[245], month = e[246], year = 1900 + e[247], hour = e[248], minute = e[249];
            if (year < 1985 || year > 2100 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59) return null;
            return new DateTime(year, month, day, hour, minute, 0);
        }

        /// <summary>
        /// Length of a file without the header of 9 bytes, if there is one. The entry has a place for the SAM length and
        /// one for that of the Spectrum: the right one agrees with the number of sectors. Otherwise all the sectors are kept.
        /// </summary>
        static int Length(byte[] e, out int skip)
        {
            int type = TypeOf(e), room = Count(e) * DataBytes;
            skip = 0;
            if (type == Snapshot48) return Math.Min(room, 49152);
            if (type == Snapshot128) return room;
            skip = HeaderBytes;
            int sam = e[239] * 16384 + ((e[240] | e[241] << 8) & 0x3FFF), spectrum = (e[212] | e[213] << 8) + (type == OpenType ? e[210] * 65536 : 0);
            foreach (int n in type >= 16 ? new int[] { sam } : new int[] { spectrum, sam })
                if (n + HeaderBytes <= room && n + HeaderBytes > room - 2 * DataBytes) return n;
            skip = 0;
            return room;
        }

        /// <summary>Sectors of a file. SAMDOS itself declares one less than it has.</summary>
        static int Count(byte[] e)
        {
            int n = e[11] << 8 | e[12];
            return Mapped(e).Count == n + 1 ? n + 1 : n;
        }

        /// <summary>Sectors of a file from its map, counted from the first one after the directory.</summary>
        static List<int> Mapped(byte[] e)
        {
            List<int> l = new List<int>();
            for (int i = 0; i < DataSectors; i++) if ((e[15 + i / 8] >> i % 8 & 1) != 0) l.Add(i);
            return l;
        }

        /// <summary>Track as the disk writes it: bit 7 is the side.</summary>
        static int TrackOf(int sector) { int t = sector / 10 + FirstTrack; return t < 80 ? t : t - 80 | 0x80; }

        byte[] Sector(int track, int record, bool needed, out bool ok)
        {
            int cylinder = track & 0x7F, head = track >> 7;
            return disk.Read(cylinder, head, record, ((cylinder * 2 + head) * 10 + record - 1) * SectorBytes, SectorBytes, needed, out ok);
        }

        public override byte[] ReadFile(DiskFile f)
        {
            f.Damaged = false; f.Problem = "";
            byte[] e = entries[f];
            int count = Count(e), skip, bad = 0, got = 0, size = Length(e, out skip);
            List<int> mapped = Mapped(e);
            bool ok;
            if (disk.Located != null || disk.Live)
            {
                // The map gives all the places at once, without following the sectors.
                foreach (int s in mapped) Sector(TrackOf(s), s % 10 + 1, false, out ok);
                if (disk.Located != null) return new byte[0];
            }
            byte[] all = new byte[count * DataBytes];
            HashSet<int> seen = new HashSet<int>();
            for (int track = e[13], record = e[14]; got < count; got++)
            {
                if ((track & 0x7F) > 79 || record < 1 || record > 10 || !seen.Add(track << 8 | record)) break;
                byte[] b = Sector(track, record, true, out ok);
                if (b != null) Array.Copy(b, 0, all, got * DataBytes, DataBytes);
                if (ok) { track = b[510]; record = b[511]; continue; }
                // The place of the next sector is lost: the map has them in order, as they are nearly always used.
                bad++;
                int now = ((track & 0x7F) + (track >> 7) * 80 - FirstTrack) * 10 + record - 1, next = mapped.Find(delegate(int s) { return s > now; });
                track = next == 0 ? 0 : TrackOf(next); record = next == 0 ? 0 : next % 10 + 1;
            }
            int length = Math.Max(0, Math.Min(size, got * DataBytes - skip));
            byte[] r = new byte[length];
            Array.Copy(all, skip, r, 0, length);
            if (bad > 0) f.Problem = bad + " damaged sectors";
            if (length < size) f.Problem += (bad > 0 ? ", " : "") + "incomplete";
            f.Damaged = f.Problem != "";
            return r;
        }
    }
}
