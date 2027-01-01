// Copyright (c) 2026 Giuseppe Papa

using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// UDI images of the ZX Spectrum: all the bytes of every track, from index to index, and a bit for each one that tells the sync
    /// marks. They keep custom formats, but not weak bits or changes of speed.
    /// </summary>
    static class Udi
    {
        const int HeaderBytes = 16;

        public static bool Is(string path) { return Path.GetExtension(path).ToLowerInvariant() == ".udi"; }

        public static CellDisk Load(string path) { return Parse(File.ReadAllBytes(path)); }

        static InvalidDataException Bad(int key) { return new InvalidDataException(string.Format("This UDI image is damaged or cut at track {0}.{1}.", key / 2, key % 2)); }

        public static CellDisk Parse(byte[] b)
        {
            string id = b.Length < HeaderBytes ? "" : Encoding.ASCII.GetString(b, 0, 4);
            if (id == "udi!") throw new NotSupportedException("Compressed UDI images are not supported.");
            if (id != "UDI!") throw new InvalidDataException("This is not a UDI image.");
            if (b[9] > 85 || b[10] > 1) throw new InvalidDataException("This UDI image is damaged.");
            int heads = b[10] + 1;
            uint skip = BitConverter.ToUInt32(b, 12);
            if (skip > b.Length - HeaderBytes) throw new InvalidDataException("This UDI image is damaged.");
            CellDisk d = new CellDisk(b[9] + 1, heads);
            int p = HeaderBytes + (int)skip;
            for (int c = 0; c < d.Cylinders; c++)
                for (int h = 0; h < heads; h++)
                {
                    int key = c * 2 + h;
                    if (p + 3 > b.Length) throw Bad(key);
                    int type = b[p], length = BitConverter.ToUInt16(b, p + 1), size = length + (length + 7) / 8;
                    byte[] body = b;
                    int at = p + 3;
                    if (type == 0xF0)
                    {
                        // Packed: the length of the data less one, the real type, the length of the track.
                        int packed = length + 1;
                        if (p + 6 > b.Length || packed < 6 || packed > b.Length - p - 6) throw Bad(key);
                        type = b[p + 3]; length = BitConverter.ToUInt16(b, p + 4); size = length + (length + 7) / 8;
                        if (type <= 1) body = Unpack(b, p + 8, packed - 2, size);
                        if (body == null) throw Bad(key);
                        at = 0; p += 6 + packed;
                    }
                    else p = at + size;
                    if (type > 1) throw new NotSupportedException(string.Format("Track {0}.{1} of this UDI image has a type that is not supported: {2:X2}.", c, h, type));
                    if (at + size > body.Length) throw Bad(key);
                    d.Tracks[c, h] = Build(body, at, length, type == 1);
                }
            return d;
        }

        static byte[] Unpack(byte[] b, int at, int count, int size)
        {
            byte[] r = new byte[size];
            try
            {
                using (DeflateStream s = new DeflateStream(new MemoryStream(b, at, count), CompressionMode.Decompress))
                    for (int n = 0; n < size; )
                    {
                        int k = s.Read(r, n, size - n);
                        if (k == 0) return null;
                        n += k;
                    }
            }
            catch (InvalidDataException) { return null; }
            return r;
        }

        static CellTrack Build(byte[] b, int at, int length, bool fm)
        {
            CellTrack t = new CellTrack();
            t.Cells = new byte[length * 16];
            bool last = length > 0 && (b[at + length - 1] & 1) != 0;
            for (int i = 0; i < length; i++)
            {
                int v = b[at + i], clock = 0;
                bool mark = (b[at + length + i / 8] >> (i % 8) & 1) != 0;
                if (fm) clock = !mark ? 0xFF : v == 0xFC ? 0xD7 : 0xC7;
                else
                {
                    for (int k = 7; k >= 0; k--) { bool bit = (v >> k & 1) != 0; if (!last && !bit) clock |= 1 << k; last = bit; }
                    // A sync mark has a pulse less than the same byte in the data.
                    if (mark) clock &= v == 0xA1 ? ~0x04 : v == 0xC2 ? ~0x08 : 0xFF;
                }
                for (int k = 0; k < 8; k++)
                {
                    t.Cells[i * 16 + k * 2] = (byte)(clock >> (7 - k) & 1);
                    t.Cells[i * 16 + k * 2 + 1] = (byte)(v >> (7 - k) & 1);
                }
            }
            // The length tells the density. A revolution lasts 200 ms, and the cells fill it unless the track is far too short or long.
            bool high = length > (fm ? 4700 : 9400);
            t.CellUs = NominalCell(t, fm, high);
            double real = length == 0 ? 0 : 200000.0 / t.Cells.Length;
            if (Math.Abs(real / t.CellUs - 1) < 0.07) t.CellUs = real;
            return t;
        }

        static double NominalCell(CellTrack t, bool fm, bool high) { return (fm ? 4 : 2) / (high ? 2.0 : 1); }

        /// <summary>The same time for the cells of all the tracks, for the images that do not keep the length of each one.</summary>
        internal static void OneRate(CellDisk d)
        {
            foreach (CellTrack t in d.Tracks) if (t != null) t.CellUs = t.CellUs < 1.4 ? 1 : t.CellUs < 2.8 ? 2 : 4;
        }
    }
}
