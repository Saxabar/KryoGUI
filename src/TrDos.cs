// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// TR-DOS disks of the ZX Spectrum (Beta 128): 16 sectors of 256 bytes on a track, the catalogue in the first 8 and the description
    /// of the disk in the ninth. The files are never split. They are extracted as Hobeta ones, with a header that keeps their type.
    /// </summary>
    public sealed class TrDosVolume : Volume
    {
        public const string Preset = "Spectrum TR-DOS 640K";
        const int SectorBytes = 256, PerTrack = 16, TrackBytes = PerTrack * SectorBytes, EntryBytes = 16, HobetaBytes = 17, InfoSector = 8;

        readonly DiskSource disk;
        readonly int cylinders = 80, heads = 2;
        readonly Dictionary<DiskFile, byte[]> entries = new Dictionary<DiskFile, byte[]>();

        public override int KBytes { get { return cylinders * heads * TrackBytes / 1024; } }
        public override int CodePage { get { return 866; } }
        public override string Kind { get { return "TR-DOS"; } }

        public TrDosVolume(DiskSource d)
        {
            disk = d;
            bool ok;
            byte[] info = Sector(InfoSector, true, out ok);
            if (ok)
            {
                Shape(info, 0, out cylinders, out heads);
                FreeBytes = (info[0xE5] | info[0xE6] << 8) * SectorBytes;
                Label = Encoding.GetEncoding(CodePage).GetString(info, 0xF5, 8).Trim('\0', ' ');
            }
            else TableDamaged = true;
            for (int n = 0; n < InfoSector; n++)
            {
                byte[] b = Sector(n, true, out ok);
                if (!ok) { DamagedFolders = 1; continue; }
                for (int at = 0; at < SectorBytes; at += EntryBytes)
                {
                    if (b[at] == 0) return; // never used: there is nothing after it
                    if (b[at] == 1) continue; // erased
                    byte[] e = new byte[EntryBytes];
                    Array.Copy(b, at, e, 0, EntryBytes);
                    DiskFile f = new DiskFile();
                    string name = Encoding.GetEncoding(CodePage).GetString(e, 0, 9);
                    f.Path = SafeName(name.Substring(0, 8).TrimEnd() + ".$" + name[8]);
                    f.Size = HobetaBytes + e[13] * SectorBytes;
                    Files.Add(f); entries[f] = e;
                }
            }
        }

        /// <summary>Tells the ninth sector of a TR-DOS disk.</summary>
        internal static bool IsInfo(byte[] b, int at)
        {
            return b != null && b.Length >= at + SectorBytes && b[at] == 0 && b[at + 0xE7] == 0x10 && b[at + 0xE3] >= 0x16 && b[at + 0xE3] <= 0x19;
        }

        static void Shape(byte[] info, int at, out int cylinders, out int heads)
        {
            int type = info[at + 0xE3];
            cylinders = type == 0x17 || type == 0x19 ? 40 : 80; heads = type >= 0x18 ? 1 : 2;
        }

        /// <summary>Tells a TRD image, which often ends after the last file.</summary>
        internal static bool IsImage(byte[] b) { return b.Length <= 86 * 2 * TrackBytes && IsInfo(b, InfoSector * SectorBytes); }

        /// <summary>The same for a file. Some disks have their own loader and no description, but the name tells.</summary>
        internal static bool IsImage(string path, byte[] b)
        {
            return IsImage(b) || IsScl(b) || b.Length >= SectorBytes && b.Length <= 86 * 2 * TrackBytes && Path.GetExtension(path).ToLowerInvariant() == ".trd";
        }

        /// <summary>Tells an SCL file: only the files of a disk, after their entries of the catalogue.</summary>
        internal static bool IsScl(byte[] b) { return b.Length > SclHeader && Encoding.ASCII.GetString(b, 0, 8) == "SINCLAIR"; }

        const int SclHeader = 9, SclEntry = 14;

        /// <summary>The 640K disk with the files of an SCL, in the same order, as TR-DOS would have written them.</summary>
        internal static byte[] FromScl(byte[] b, out string note)
        {
            int count = b[8], data = SclHeader + count * SclEntry, sectors = 0, at = PerTrack;
            note = "";
            if (count > InfoSector * SectorBytes / EntryBytes) throw new InvalidDataException("This SCL image is damaged: a disk cannot hold so many files.");
            if (b.Length < data) throw new InvalidDataException("This SCL image is cut or damaged.");
            for (int i = 0; i < count; i++) sectors += b[SclHeader + i * SclEntry + 13];
            int end = data + sectors * SectorBytes, total = 80 * 2 * PerTrack;
            if (b.Length < end) throw new InvalidDataException("This SCL image is cut or damaged.");
            if (sectors > total - PerTrack) throw new InvalidDataException("The files of this SCL image do not fit on a 640K disk.");
            uint sum = 0;
            for (int i = 0; i < end; i++) sum += b[i];
            if (b.Length < end + 4 || BitConverter.ToUInt32(b, end) != sum) note = " Its checksum is wrong: some files can be damaged.";
            byte[] image = new byte[total * SectorBytes];
            int info = InfoSector * SectorBytes, erased = 0;
            for (int i = 0; i < count; i++)
            {
                int e = i * EntryBytes;
                Array.Copy(b, SclHeader + i * SclEntry, image, e, SclEntry);
                image[e + 14] = (byte)(at % PerTrack); image[e + 15] = (byte)(at / PerTrack);
                at += image[e + 13];
                if (image[e] == 1) erased++;
            }
            Array.Copy(b, data, image, TrackBytes, sectors * SectorBytes);
            image[info + 0xE1] = (byte)(at % PerTrack); image[info + 0xE2] = (byte)(at / PerTrack);
            image[info + 0xE3] = 0x16; image[info + 0xE4] = (byte)count;
            image[info + 0xE5] = (byte)(total - at); image[info + 0xE6] = (byte)(total - at >> 8);
            image[info + 0xE7] = 0x10; image[info + 0xF4] = (byte)erased;
            for (int i = 0; i < 9; i++) image[info + 0xEA + i] = 0x20;
            for (int i = 0; i < 8; i++) image[info + 0xF5 + i] = 0x20;
            return image;
        }

        /// <summary>The preset is empty for the disks of other sizes.</summary>
        internal static string Describe(byte[] image, out string preset)
        {
            int c, h;
            if (IsScl(image))
            {
                string note;
                FromScl(image, out note);
                preset = Preset;
                return "Spectrum TR-DOS files, SCL image: they are put on a 640K disk." + note;
            }
            if (!IsImage(image)) { preset = Preset; return "Spectrum disk with its own format, TRD image."; }
            Shape(image, InfoSector * SectorBytes, out c, out h);
            preset = c == 80 && h == 2 ? Preset : "";
            return string.Format("Spectrum TR-DOS {0}K image.", c * h * TrackBytes / 1024);
        }

        internal static CellDisk LoadImage(byte[] b)
        {
            int cylinders = 80, heads = 2;
            string note;
            if (IsScl(b)) b = FromScl(b, out note);
            if (IsImage(b)) Shape(b, InfoSector * SectorBytes, out cylinders, out heads);
            int last = (b.Length + heads * TrackBytes - 1) / (heads * TrackBytes);
            CellDisk d = new CellDisk(Math.Max(cylinders, last), heads);
            Array.Resize(ref b, d.Cylinders * heads * TrackBytes);
            for (int t = 0; t < d.Cylinders * heads; t++)
            {
                List<Sector> l = new List<Sector>();
                for (int i = 0; i < PerTrack; i++)
                {
                    Sector s = new Sector();
                    int record = i / 2 + i % 2 * 8; // 1, 9, 2, 10... as TR-DOS itself does
                    s.C = t / heads; s.R = record + 1; s.N = 1; // the side is always 0
                    s.HeaderOk = s.DataOk = true;
                    s.Data = new byte[SectorBytes];
                    Array.Copy(b, t * TrackBytes + record * SectorBytes, s.Data, 0, SectorBytes);
                    l.Add(s);
                }
                int lost;
                CellTrack c = new CellTrack();
                c.CellUs = 2;
                c.Cells = Mfm.EncodeSectors(l, false, 6250, out lost);
                d.Tracks[t / heads, t % heads] = c;
            }
            return d;
        }

        /// <summary>Makes a TRD image. A disk with other sectors is refused, because they would be lost.</summary>
        internal static byte[] BuildImage(Dictionary<int, TrackAnalysis> tracks, out string msg)
        {
            int cylinders = 80, heads = 2, step = DiskConvert.DetectStep(tracks), missing = 0;
            TrackAnalysis first;
            if (tracks.TryGetValue(0, out first) && first != null)
                foreach (Sector s in first.Best().Values) if (s.N == 1 && s.R == InfoSector + 1 && s.DataOk && IsInfo(s.Data, 0)) Shape(s.Data, 0, out cylinders, out heads);
            byte[] image = new byte[cylinders * heads * TrackBytes];
            for (int t = 0; t < cylinders * heads; t++)
            {
                TrackAnalysis a;
                int found = 0;
                if (tracks.TryGetValue(t / heads * step * 2 + t % heads, out a) && a != null)
                    foreach (Sector s in a.Best().Values)
                    {
                        if (s.N != 1 || s.R < 1 || s.R > PerTrack || s.C != t / heads)
                            throw new InvalidDataException(string.Format("Track {0}.{1} has sectors that a TRD image cannot hold: probably a protected disk or one of another system.", t / heads, t % heads));
                        if (s.Data != null) Array.Copy(s.Data, 0, image, t * TrackBytes + (s.R - 1) * SectorBytes, SectorBytes);
                        if (s.DataOk) found++;
                    }
                missing += PerTrack - found;
            }
            msg = string.Format("TRD image created: {0} cylinders, {1} side(s).", cylinders, heads);
            if (missing > 0) msg += Environment.NewLine + string.Format("Missing or damaged sectors: {0}", missing);
            return image;
        }

        byte[] Sector(int n, bool needed, out bool ok)
        {
            int track = n / PerTrack;
            return disk.Read(track / heads, track % heads, n % PerTrack + 1, n * SectorBytes, SectorBytes, needed, out ok);
        }

        /// <summary>The file after a Hobeta header: its entry of the catalogue, the number of sectors and a checksum.</summary>
        public override byte[] ReadFile(DiskFile f)
        {
            byte[] e = entries[f], r = new byte[f.Size];
            int sum = 105, bad = 0, start = e[15] * PerTrack + e[14];
            Array.Copy(e, r, 13);
            r[14] = e[13];
            for (int i = 0; i < 15; i++) sum += r[i] * 257;
            r[15] = (byte)sum; r[16] = (byte)(sum >> 8);
            for (int i = 0; i < e[13]; i++)
            {
                bool ok;
                byte[] s = Sector(start + i, true, out ok);
                if (s != null) s.CopyTo(r, HobetaBytes + i * SectorBytes);
                if (!ok) bad++;
            }
            f.Problem = bad == 0 ? "" : bad + (disk.IsImage ? " sectors missing in the image" : " damaged sectors");
            f.Damaged = bad > 0;
            return r;
        }

        public override byte[] TextPart(DiskFile f, byte[] content)
        {
            byte[] e = entries[f];
            int size = content.Length - HobetaBytes, length = e[11] | e[12] << 8;
            if ((length + SectorBytes - 1) / SectorBytes == e[13]) size = Math.Min(size, length); // some have another number there
            byte[] r = new byte[Math.Max(0, size)];
            Array.Copy(content, HobetaBytes, r, 0, r.Length);
            return r;
        }
    }
}
