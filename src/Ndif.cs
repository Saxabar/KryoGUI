// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// Images of Disk Copy 6 (NDIF). The sectors are in the data fork, in pieces that can be compressed, and the list of the
    /// pieces is the 'bcem' resource, so both forks are needed: MacBinary, BinHex, StuffIt, or the ZIP of a Mac.
    /// </summary>
    static class Ndif
    {
        static int Big(byte[] b, int at, int count)
        {
            int v = 0;
            for (int i = 0; i < count; i++) v = v << 8 | b[at + i];
            return v;
        }

        static byte[] Part(byte[] b, int at, int count)
        {
            if (at < 0 || count < 0 || count > b.Length - at) throw new InvalidDataException("This Disk Copy 6 image is damaged or incomplete.");
            byte[] r = new byte[count];
            Array.Copy(b, at, r, 0, count);
            return r;
        }

        /// <summary>The resources of a type, in the order of their numbers.</summary>
        static List<byte[]> Resources(byte[] fork, string type)
        {
            SortedDictionary<int, byte[]> found = new SortedDictionary<int, byte[]>();
            if (fork == null || fork.Length < 46) return new List<byte[]>();
            try
            {
                int data = Big(fork, 0, 4), map = Big(fork, 4, 4), types = map + Big(fork, map + 24, 2);
                for (int i = 0; i <= Big(fork, types, 2) && i < 4096; i++)
                {
                    int t = types + 2 + i * 8;
                    if (Encoding.ASCII.GetString(fork, t, 4) != type) continue;
                    for (int k = 0; k <= Big(fork, t + 4, 2); k++)
                    {
                        int r = types + Big(fork, t + 6, 2) + k * 12, at = data + Big(fork, r + 5, 3);
                        found[Big(fork, r, 2)] = Part(fork, at + 4, Big(fork, at, 4));
                    }
                }
            }
            catch (IndexOutOfRangeException) { }
            catch (ArgumentException) { }
            catch (InvalidDataException) { }
            return new List<byte[]>(found.Values);
        }

        /// <summary>The sectors of the disk, null when the file is not one of these images.</summary>
        public static byte[] Read(byte[] data, byte[] resource)
        {
            List<byte[]> maps = Resources(resource, "bcem");
            if (maps.Count == 0) return null;
            long sectors = 0;
            foreach (byte[] m in maps) if (m.Length < 128) throw new InvalidDataException("This Disk Copy 6 image is damaged."); else sectors += (uint)Big(m, 68, 4);
            if (sectors > 2880) throw new NotSupportedException("This Disk Copy 6 image is larger than a floppy.");
            byte[] disk = new byte[sectors * 512];
            int first = 0;
            foreach (byte[] m in maps)
            {
                int size = Big(m, 68, 4), start = Big(m, 76, 4), count = Big(m, 124, 4);
                if (Big(m, 84, 4) != 0) throw new NotSupportedException("Disk Copy 6 images in several parts are not supported.");
                if (Big(m, 116, 4) != 0) throw new NotSupportedException("Disk Copy 6 images with a password are not supported.");
                for (int i = 0; i < count; i++)
                {
                    int at = 128 + i * 12;
                    if (at + 12 > m.Length) throw new InvalidDataException("This Disk Copy 6 image is damaged.");
                    int from = Big(m, at, 3), kind = m[at + 3];
                    if (kind == 0xFF) break;
                    // A piece ends where the next one begins.
                    int to = at + 24 <= m.Length && i + 1 < count ? Big(m, at + 12, 3) : size, bytes = (to - from) * 512;
                    if (from > to || to > size) throw new InvalidDataException("This Disk Copy 6 image is damaged.");
                    if (kind == 0) continue;
                    byte[] r;
                    if (kind == 2) r = Part(data, start + Big(m, at + 4, 4), bytes);
                    else
                    {
                        if (kind != 0x81 && kind != 0x83)
                            throw new NotSupportedException("This Disk Copy 6 image has a compression that is not supported (" + (kind == 0x80 ? "KenCode" : kind == 0x82 ? "LZH" : kind == 0xF0 ? "StuffIt" : kind.ToString()) + "): save it as a read/write or Disk Copy 4.2 image first.");
                        byte[] packed = Part(data, start + Big(m, at + 4, 4), Big(m, at + 8, 4));
                        try { r = kind == 0x83 ? Adc(packed, bytes) : Rle(packed, bytes); }
                        catch (IndexOutOfRangeException) { throw new InvalidDataException("This Disk Copy 6 image is damaged."); }
                    }
                    r.CopyTo(disk, (first + from) * 512);
                }
                first += size;
            }
            return disk;
        }

        /// <summary>Apple Data Compression: bytes as they are, or copies of what is a little before, in two sizes.</summary>
        static byte[] Adc(byte[] b, int size)
        {
            byte[] r = new byte[size];
            int p = 0, n = 0;
            while (n < size)
            {
                int c = b[p++];
                if ((c & 0x80) != 0) { for (int i = (c & 0x7F) + 1; i > 0; i--) r[n++] = b[p++]; continue; }
                int length, back;
                if ((c & 0x40) != 0) { length = (c & 0x3F) + 4; back = b[p] << 8 | b[p + 1]; p += 2; }
                else { length = (c >> 2) + 3; back = (c & 3) << 8 | b[p++]; }
                for (; length > 0; length--, n++) r[n] = r[n - back - 1];
            }
            return r;
        }

        /// <summary>Words of 16 bits: a count and as many words, or a negative count and the word to repeat.</summary>
        static byte[] Rle(byte[] b, int size)
        {
            byte[] r = new byte[size];
            int p = 0, n = 0;
            while (n < size)
            {
                int c = (short)(b[p] << 8 | b[p + 1]);
                p += 2;
                for (int i = 0; i < Math.Abs(c); i++, n += 2)
                {
                    r[n] = b[p]; r[n + 1] = b[p + 1];
                    if (c > 0) p += 2;
                }
                if (c < 0) p += 2;
            }
            return r;
        }

        /// <summary>The resource fork that a Mac keeps in another file, such as ._name, in a ZIP.</summary>
        public static byte[] FromAppleDouble(byte[] b)
        {
            if (b.Length < 26 || Big(b, 0, 4) != 0x00051607) return null;
            for (int i = 0; i < Big(b, 24, 2) && 26 + i * 12 + 12 <= b.Length; i++)
                if (Big(b, 26 + i * 12, 4) == 2) return Part(b, Big(b, 30 + i * 12, 4), Big(b, 34 + i * 12, 4));
            return null;
        }
    }
}
