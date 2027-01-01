// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;

namespace KryoFluxGui
{
    /// <summary>
    /// MSA images of Atari ST disks: a header of 10 bytes with the geometry, then every track with its length before it. A track shorter
    /// than its sectors is packed: a byte E5, the value to repeat and how many times.
    /// </summary>
    public static class Msa
    {
        const int HeaderBytes = 10, Packed = 0xE5, ShortestRun = 5;

        static int Word(byte[] b, int i) { return b[i] << 8 | b[i + 1]; }

        static bool HeaderOk(byte[] b)
        {
            return b.Length > HeaderBytes && Word(b, 0) == 0x0E0F && Word(b, 2) >= 1 && Word(b, 2) <= 21 && Word(b, 4) <= 1 && Word(b, 6) <= Word(b, 8) && Word(b, 8) < 84;
        }

        /// <summary>The content tells, whatever the extension: the lengths of the tracks must lead to the end of the file.</summary>
        public static bool Is(byte[] b)
        {
            if (!HeaderOk(b)) return false;
            int at = HeaderBytes;
            for (int t = (Word(b, 8) - Word(b, 6) + 1) * (Word(b, 4) + 1); t > 0; t--)
            {
                if (at + 2 > b.Length) return false;
                at += 2 + Word(b, at);
            }
            return at <= b.Length && b.Length - at < 512;
        }

        public static bool Is(string path)
        {
            if (Path.GetExtension(path).ToLowerInvariant() == ".msa") return true;
            FileInfo f = new FileInfo(path);
            return f.Exists && f.Length < 4 * 1024 * 1024 && Is(File.ReadAllBytes(path));
        }

        public static Geometry GeometryOf(byte[] b)
        {
            if (!HeaderOk(b)) throw new InvalidDataException("This is not an MSA image, or it is damaged.");
            return Geometry.Sectors512(Word(b, 8) + 1, Word(b, 4) + 1, Word(b, 2));
        }

        /// <summary>The sectors. The tracks before the first one of a partial image are left empty.</summary>
        public static byte[] Read(byte[] b, out string note)
        {
            Geometry g = GeometryOf(b);
            int track = g.Sectors * 512, first = Word(b, 6), at = HeaderBytes;
            note = first > 0 ? string.Format(" The image begins at cylinder {0}: those before it are empty.", first) : "";
            byte[] r = new byte[g.Cylinders * g.Heads * track];
            for (int t = first * g.Heads; t < g.Cylinders * g.Heads; t++)
            {
                int length = at + 2 <= b.Length ? Word(b, at) : 0, end = at + 2 + length, to = t * track, stop = to + track;
                if (length == 0 || length > track || end > b.Length) throw new InvalidDataException("This MSA image is cut or damaged.");
                at += 2;
                if (length == track) { Array.Copy(b, at, r, to, track); at = end; continue; }
                while (at < end && to < stop)
                {
                    if (b[at] != Packed) { r[to++] = b[at++]; continue; }
                    int n = at + 4 <= end ? Word(b, at + 2) : 0;
                    if (n == 0 || to + n > stop) throw new InvalidDataException("This MSA image is cut or damaged.");
                    while (n-- > 0) r[to++] = b[at + 1];
                    at += 4;
                }
                if (at != end || to != stop) throw new InvalidDataException("This MSA image is cut or damaged.");
            }
            return r;
        }

        public static byte[] Build(byte[] sectors, Geometry g)
        {
            if (g == null || g.SectorBytes != 512 || g.FirstSector != 1 || g.Cylinders * g.Heads * g.Sectors * 512 != sectors.Length)
                throw new NotSupportedException("Only a disk with sectors of 512 bytes can become an MSA image.");
            List<byte> o = new List<byte>(sectors.Length / 2);
            foreach (int w in new int[] { 0x0E0F, g.Sectors, g.Heads - 1, 0, g.Cylinders - 1 }) Add(o, w);
            int track = g.Sectors * 512;
            for (int from = 0; from < sectors.Length; from += track)
            {
                List<byte> p = new List<byte>(track);
                for (int i = from; i < from + track && p.Count < track; )
                {
                    int n = 1;
                    while (i + n < from + track && sectors[i + n] == sectors[i]) n++;
                    if (n >= ShortestRun || sectors[i] == Packed) { p.Add(Packed); p.Add(sectors[i]); Add(p, n); }
                    else for (int k = 0; k < n; k++) p.Add(sectors[i]);
                    i += n;
                }
                bool smaller = p.Count < track;
                Add(o, smaller ? p.Count : track);
                if (smaller) o.AddRange(p); else for (int i = 0; i < track; i++) o.Add(sectors[from + i]);
            }
            return o.ToArray();
        }

        static void Add(List<byte> o, int word) { o.Add((byte)(word >> 8)); o.Add((byte)word); }
    }
}
