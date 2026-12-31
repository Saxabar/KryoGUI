// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace KryoFluxGui
{
    /// <summary>
    /// Archimedes Protected Disk images: one revolution of every track as bit cells, compressed with gzip.
    /// The header has 12 bytes for each of 166 tracks (cylinder * 2 + side): the length in cells of the single, double
    /// and quad density data. The data follows in the same order, first cell in the highest bit.
    /// </summary>
    public static class Apd
    {
        const int HeaderBytes = 2000, Tracks = 166;
        static readonly byte[] Signature = { (byte)'A', (byte)'P', (byte)'D', (byte)'X', (byte)'0', (byte)'0', (byte)'0', (byte)'1' };
        static readonly double[] CellUs = { 4, 2, 1 };

        public static CellDisk Load(string path)
        {
            byte[] b = Unpack(path);
            if (b.Length < HeaderBytes) throw new InvalidDataException("This is not an APD image.");
            for (int i = 0; i < Signature.Length; i++) if (b[i] != Signature[i]) throw new InvalidDataException("This is not an APD image.");
            // Data is aligned to 2 bytes, but kryo2apd aligns it to 1: the size of the file tells which.
            long bytes = HeaderBytes, pairs = HeaderBytes;
            int last = -1;
            for (int t = 0; t < Tracks; t++)
                for (int k = 0; k < 3; k++)
                {
                    uint n = Length(b, t, k);
                    if (n > 1000000) throw new InvalidDataException("The header of this APD image is damaged.");
                    bytes += (n + 7) / 8; pairs += (n + 15) / 16 * 2;
                    if (n > 0) last = t;
                }
            if (last < 0) throw new InvalidDataException("This APD image is empty.");
            int unit = b.Length == bytes ? 8 : 16;
            CellDisk d = new CellDisk(last / 2 + 1, 2);
            long at = HeaderBytes;
            for (int t = 0; t <= last; t++)
                for (int k = 0; k < 3; k++)
                {
                    int n = (int)Length(b, t, k);
                    long start = at;
                    at += (n + unit - 1) / unit * (unit / 8);
                    // The same track can be stored in more densities: the double one also holds every pulse of the single one.
                    CellTrack old = d.Tracks[t / 2, t % 2];
                    if (n == 0 || k == 2 && old != null) continue;
                    // Some images lack the last byte.
                    if (start + (n + 7) / 8 > b.Length + 2) throw new InvalidDataException(string.Format("This APD image is cut at track {0}.{1}.", t / 2, t % 2));
                    CellTrack c = new CellTrack();
                    c.CellUs = CellUs[k]; c.Cells = new byte[n];
                    for (int i = 0; i < n && start + i / 8 < b.Length; i++) c.Cells[i] = (byte)(b[start + i / 8] >> 7 - i % 8 & 1);
                    d.Tracks[t / 2, t % 2] = c;
                }
            return d;
        }

        static uint Length(byte[] b, int track, int density) { return BitConverter.ToUInt32(b, 8 + track * 12 + density * 4); }

        static byte[] Unpack(string path)
        {
            byte[] raw = File.ReadAllBytes(path);
            if (raw.Length < 2 || raw[0] != 0x1F || raw[1] != 0x8B) return raw;
            using (GZipStream z = new GZipStream(new MemoryStream(raw), CompressionMode.Decompress))
            {
                MemoryStream m = new MemoryStream();
                byte[] block = new byte[65536];
                int n;
                while ((n = z.Read(block, 0, block.Length)) > 0)
                {
                    m.Write(block, 0, n);
                    if (m.Length > 32 * 1024 * 1024) throw new InvalidDataException("This file is too large to be an APD image.");
                }
                return m.ToArray();
            }
        }

        /// <summary>Stores the best revolution of every track of a dump. Tracks that hold only noise are left out.</summary>
        public static string FromStreams(string folder, string output)
        {
            SortedDictionary<int, string> files = DiskConvert.FindTracks(folder);
            if (files.Count == 0) throw new InvalidDataException("No stream files in " + folder);
            return FromTracks(Load(files), output);
        }

        static IEnumerable<KeyValuePair<int, FluxStream>> Load(SortedDictionary<int, string> files)
        {
            foreach (KeyValuePair<int, string> f in files) yield return new KeyValuePair<int, FluxStream>(f.Key, FluxStream.Load(f.Value));
        }

        internal static string FromTracks(IEnumerable<KeyValuePair<int, FluxStream>> tracks, string output)
        {
            byte[][] data = new byte[Tracks * 3][];
            int stored = 0, noise = 0, single = 0, lost = 0;
            List<string> incomplete = new List<string>();
            foreach (KeyValuePair<int, FluxStream> f in tracks)
            {
                if (f.Key >= Tracks) continue;
                FluxStream s = f.Value;
                TrackAnalysis a = Mfm.Analyse(s);
                if (a.Amiga) throw new InvalidDataException("This is an Amiga disk: APD images are for Archimedes disks.");
                if (s.Flux.Length < 1000) { noise++; continue; }
                int[] fm = Mfm.FmSectors(s);
                bool hasFm = Array.Exists(fm, delegate(int n) { return n > 0; });
                if (a.Sectors.Count == 0 && !hasFm && FormatDetector.IsUnformatted(s)) { noise++; continue; }
                int best = Mfm.BestRevolution(s, a, fm);
                if (best == 0) { incomplete.Add(string.Format("{0}.{1}", f.Key / 2, f.Key % 2)); continue; }
                lost += a.Best().Count - a.BadCount - Mfm.GoodIn(a, best);
                data[f.Key * 3 + (a.MfmCellUs < 1.33 ? 2 : 1)] = Mfm.Revolution(s, a.MfmCellUs, best, true);
                if (hasFm) { data[f.Key * 3] = Mfm.Revolution(s, a.MfmCellUs * 2, best, true); single++; }
                stored++;
            }
            if (incomplete.Count > 0) throw new InvalidDataException("These tracks have no complete revolution: " + string.Join(", ", incomplete.ToArray()));
            if (stored == 0) throw new InvalidDataException("This dump holds no recorded tracks.");
            byte[] header = new byte[HeaderBytes];
            Signature.CopyTo(header, 0);
            for (int i = 0; i < data.Length; i++) if (data[i] != null) BitConverter.GetBytes(data[i].Length).CopyTo(header, 8 + i * 4);
            using (GZipStream z = new GZipStream(File.Create(output), CompressionMode.Compress))
            {
                z.Write(header, 0, header.Length);
                foreach (byte[] cells in data)
                {
                    if (cells == null) continue;
                    byte[] b = new byte[(cells.Length + 15) / 16 * 2];
                    for (int i = 0; i < cells.Length; i++) b[i / 8] |= (byte)(cells[i] << 7 - i % 8);
                    z.Write(b, 0, b.Length);
                }
            }
            string m = string.Format("APD created: {0} tracks", stored);
            if (single > 0) m += string.Format(", {0} with single density sectors", single);
            if (noise > 0) m += string.Format(", {0} unformatted tracks left out", noise);
            m += ".";
            if (lost > 0) m += string.Format(" Warning: {0} sectors are damaged in the chosen revolution.", lost);
            return m;
        }
    }
}
