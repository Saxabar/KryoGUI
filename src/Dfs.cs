// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// Acorn DFS file system of BBC Micro disks, in single density: 10 sectors of 256 bytes on a track, and a separate catalogue on each
    /// side. SSD images have one side, DSD ones have the tracks of the two sides in turn.
    /// </summary>
    public sealed class DfsVolume : Volume
    {
        const int SectorBytes = 256, TrackBytes = 10 * SectorBytes;

        readonly DiskSource disk;
        readonly int sides;
        readonly Dictionary<DiskFile, int> sideOf = new Dictionary<DiskFile, int>();
        int total;

        public override int KBytes { get { return total / 4; } }
        public override int CodePage { get { return 28591; } }

        public DfsVolume(DiskSource d, int sideCount)
        {
            disk = d; sides = sideCount;
            for (int side = 0; side < sides; side++)
            {
                byte[] c = Catalogue(side, 0);
                if (c == null || !IsCatalogue(c, 0)) { DamagedFolders++; continue; }
                int size = Size(c, 0), used = 2;
                string title = Encoding.ASCII.GetString(c, 0, 8) + Encoding.ASCII.GetString(c, 256, 4);
                int cut = title.IndexOf('\0');
                title = (cut < 0 ? title : title.Substring(0, cut)).Trim();
                if (title != "") Label += (Label == "" ? "" : " / ") + title;
                // Watford DFS has a second catalogue for 31 more files, marked in place of the title.
                byte[] more = Catalogue(side, 2);
                bool watford = more != null && IsCatalogue(more, 0);
                for (int i = 0; i < 8 && watford; i++) watford = more[i] == 0xAA;
                used += AddFiles(c, side, watford);
                if (watford) used += AddFiles(more, side, true); // the first catalogue has a file that covers the second one
                total += size; FreeBytes += Math.Max(0, size - used) * (long)SectorBytes;
            }
        }

        /// <summary>Sides of a DFS image, 0 when this is something else.</summary>
        public static int Sides(byte[] image, string name)
        {
            string ext = Path.GetExtension(name).ToLowerInvariant();
            bool named = ext == ".ssd" || ext == ".dsd";
            if (image.Length < 512 || !IsCatalogue(image, 0) || !named && (image[261] == 0 || Size(image, 0) % 100 != 0)) return 0;
            if (named) return ext == ".dsd" ? 2 : 1;
            return image.Length > Size(image, 0) * SectorBytes && image.Length >= TrackBytes + 512 && IsCatalogue(image, TrackBytes) ? 2 : 1;
        }

        /// <summary>Sides that hold a disk with DFS, from the first track of each one. 0 when this is something else.</summary>
        internal static int Sides(TrackAnalysis first, TrackAnalysis second)
        {
            if (first == null || !first.Fm) return 0;
            byte[] a = Catalogue(first);
            if (a == null)
            {
                // A damaged catalogue: the numbers of the sectors must be enough.
                int n = 0;
                foreach (Sector s in first.Best().Values) if (s.N == 1 && s.R < 10) n++; else return 0;
                if (n < 9) return 0;
            }
            else if (!IsCatalogue(a, 0)) return 0;
            byte[] b = second == null || !second.Fm ? null : Catalogue(second);
            return b != null && IsCatalogue(b, 0) ? 2 : 1;
        }

        /// <summary>The first two sectors of a track, null when one is missing or damaged.</summary>
        static byte[] Catalogue(TrackAnalysis t)
        {
            byte[] c = new byte[512];
            int found = 0;
            foreach (Sector s in t.Best().Values)
                if (s.N == 1 && s.R < 2 && s.DataOk) { s.Data.CopyTo(c, s.R * SectorBytes); found |= 1 << s.R; }
            return found == 3 ? c : null;
        }

        /// <summary>Sectors of one side of the disk, 0 when its catalogue cannot be read.</summary>
        internal static int Total(TrackAnalysis t)
        {
            byte[] c = t == null || !t.Fm ? null : Catalogue(t);
            return c != null && IsCatalogue(c, 0) ? Size(c, 0) : 0;
        }

        /// <summary>Tracks and sides of a DFS image, which often ends after the last file.</summary>
        internal static Geometry GeometryOf(byte[] image, int sides)
        {
            int total = Size(image, 0);
            if (sides == 2 && image.Length >= TrackBytes + 512 && IsCatalogue(image, TrackBytes)) total = Math.Max(total, Size(image, TrackBytes));
            Geometry g = new Geometry();
            g.Heads = sides; g.Cylinders = total > 400 || image.Length > 40 * sides * TrackBytes ? 80 : 40;
            g.Sectors = 10; g.SectorBytes = SectorBytes; g.FirstSector = 0; g.TrackBytes = 3125; g.CellUs = 4;
            return g;
        }

        /// <summary>Length of a whole image of this disk, 0 when its size is not a usual one.</summary>
        internal static int DiskBytes(byte[] image, int sides)
        {
            int total = Size(image, 0);
            if (sides == 2 && image.Length >= TrackBytes + 512 && IsCatalogue(image, TrackBytes)) total = Math.Max(total, Size(image, TrackBytes));
            return total == 400 || total == 800 ? total * sides * SectorBytes : 0;
        }

        static int Size(byte[] b, int at) { return (b[at + 262] & 3) << 8 | b[at + 263]; }
        static int Start(byte[] b, int i) { return (b[i + 262] & 3) << 8 | b[i + 263]; }
        static int Bytes(byte[] b, int i) { return (b[i + 262] >> 4 & 3) << 16 | b[i + 261] << 8 | b[i + 260]; }

        /// <summary>Checks the two sectors of a catalogue: the files are in order, from the last one on the disk.</summary>
        static bool IsCatalogue(byte[] b, int at)
        {
            int size = Size(b, at), before = size;
            if (b[at + 261] % 8 != 0 || size < 10) return false;
            for (int i = at + 8; i <= at + b[at + 261]; i += 8)
            {
                int start = Start(b, i);
                if (start < 2 || start + (Bytes(b, i) + 255) / 256 > before) return false;
                for (int k = 0; k < 8; k++) if ((b[i + k] & 0x7F) < 32 || (b[i + k] & 0x7F) == 127) return false;
                before = start;
            }
            return true;
        }

        byte[] Catalogue(int side, int first)
        {
            byte[] c = new byte[512];
            for (int i = 0; i < 2; i++)
            {
                bool ok;
                byte[] s = Sector(side, first + i, out ok);
                if (!ok) return null;
                s.CopyTo(c, i * SectorBytes);
            }
            return c;
        }

        byte[] Sector(int side, int n, out bool ok)
        {
            return disk.Read(n / 10, side, n % 10, (n / 10 * sides + side) * TrackBytes + n % 10 * SectorBytes, SectorBytes, true, out ok);
        }

        int AddFiles(byte[] c, int side, bool watford)
        {
            int used = 0;
            for (int i = 8; i <= c[261]; i += 8)
            {
                string name = Encoding.ASCII.GetString(c, i, 7).TrimEnd();
                int high = c[i + 262];
                DiskFile f = new DiskFile();
                f.Cluster = Start(c, i); f.Size = Bytes(c, i);
                used += (int)(f.Size + 255) / 256;
                if (watford && f.Cluster == 2 && name == "!!!!!!!") continue;
                uint load = Address(c[i + 256] | c[i + 257] << 8 | (high >> 2 & 3) << 16), exec = Address(c[i + 258] | c[i + 259] << 8 | (high >> 6 & 3) << 16);
                f.Path = (sides == 2 ? "Side " + side + "\\" : "") + SafeName((char)(c[i + 7] & 0x7F) + "." + name) + string.Format(",{0:x8}-{1:x8}", load, exec);
                Files.Add(f); sideOf[f] = side;
            }
            return used;
        }

        /// <summary>The 18 bits of an address: the two highest ones are those of an address of the BBC, not of a second processor.</summary>
        static uint Address(int a) { return (uint)(a >= 0x30000 ? a | unchecked((int)0xFFFC0000) : a); }

        public override byte[] ReadFile(DiskFile f)
        {
            byte[] r = new byte[f.Size];
            int bad = 0;
            for (int at = 0; at < r.Length; at += SectorBytes)
            {
                bool ok;
                byte[] s = Sector(sideOf[f], f.Cluster + at / SectorBytes, out ok);
                if (!ok) bad++;
                if (s != null) Array.Copy(s, 0, r, at, Math.Min(SectorBytes, r.Length - at));
            }
            // Many images end after the last file, so only a sector of a file can be missing by mistake.
            f.Problem = bad == 0 ? "" : bad + (disk.IsImage ? " sectors missing in the image" : " damaged sectors");
            f.Damaged = bad > 0;
            return r;
        }
    }
}
