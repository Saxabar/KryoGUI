using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace KryoFluxGui
{
    /// <summary>
    /// DUF images of protected X68000 disks, as used by XM6 Pro-68k. The .duf file holds the sectors of the disk without
    /// the protected track 4.1; a second file holds the cells of that track, and its name is made from the SHA-1 of the
    /// .duf file. Worked out from two known pairs of files, which this code reproduces exactly.
    /// </summary>
    public static class Duf
    {
        const int Cylinders = 77, SectorsPerTrack = 8, SectorBytes = 1024, ProtectedKey = 4 * 2 + 1;
        const int CellCount = 20540 * 8;   // length of the second file
        const int CellsBefore = 992;       // cells before the sync of sector 9
        const string Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

        /// <summary>Creates output and, next to it, the file with the protected track.</summary>
        public static string FromStreams(IList<string> folders, string output)
        {
            SortedDictionary<int, string> main = DiskConvert.FindTracks(folders[0]);
            byte[] track = main.ContainsKey(ProtectedKey) ? ProtectedTrack(FluxStream.Load(main[ProtectedKey])) : null;
            if (track == null) throw new InvalidDataException("This disk does not have the X68000 protection on track 4.1 that DUF images are for. Choose the sector image instead.");
            byte[] image = new byte[(Cylinders * 2 - 1) * SectorsPerTrack * SectorBytes];
            bool[] have = new bool[Cylinders * 2 * SectorsPerTrack];
            foreach (string folder in folders)
                foreach (KeyValuePair<int, string> f in DiskConvert.FindTracks(folder))
                {
                    if (f.Key == ProtectedKey || f.Key >= Cylinders * 2) continue;
                    foreach (Sector x in Mfm.Analyse(FluxStream.Load(f.Value)).Sectors)
                    {
                        if (!x.HeaderOk || !x.DataOk || x.N != 3 || x.R < 1 || x.R > SectorsPerTrack || x.C != f.Key / 2 || x.H != f.Key % 2) continue;
                        int n = f.Key * SectorsPerTrack + x.R - 1;
                        if (have[n]) continue;
                        have[n] = true;
                        Array.Copy(x.Data, 0, image, (f.Key > ProtectedKey ? n - SectorsPerTrack : n) * SectorBytes, SectorBytes);
                    }
                }
            List<string> missing = new List<string>();
            for (int n = 0; n < have.Length; n++)
                if (!have[n] && n / SectorsPerTrack != ProtectedKey) missing.Add(string.Format("{0}.{1}/{2}", n / 16, n / 8 % 2, n % 8 + 1));
            // The name of the second file depends on every byte: an incomplete image would be useless.
            if (missing.Count > 0) throw new InvalidDataException("Damaged or missing sectors, no DUF created: " + string.Join(", ", missing.ToArray()));
            bool certain; string name = TrackFileName(image, out certain);
            File.WriteAllBytes(output, image);
            File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(output), name), track);
            return "DUF created. For XM6 Pro-68k copy the file " + name + " to its Data folder."
                + (certain ? "" : " Warning: the _ in this name is a guess, the emulator may expect another character.");
        }

        /// <summary>The SHA-1 in base 64. The character for 62 never appears in the known names, so it is not certain.</summary>
        public static string TrackFileName(byte[] image, out bool certain)
        {
            byte[] hash;
            using (SHA1 sha = SHA1.Create()) hash = sha.ComputeHash(image);
            char[] name = new char[27];
            certain = true;
            for (int k = 0; k < name.Length; k++)
            {
                int v = 0;
                for (int b = k * 6; b < k * 6 + 6; b++) v = v << 1 | (b < 160 ? hash[b / 8] >> 7 - b % 8 & 1 : 0);
                if (v == 62) certain = false;
                name[k] = v < 62 ? Digits[v] : v == 62 ? '_' : '$';
            }
            return new string(name);
        }

        /// <summary>The cells of the protected track, null when it is not one. At least two revolutions must agree.</summary>
        static byte[] ProtectedTrack(FluxStream s)
        {
            TrackAnalysis a = Mfm.Analyse(s);
            bool nine = false;
            foreach (Sector x in a.Sectors)
            {
                if (x.HeaderOk && x.DataOk) return null;
                if (x.HeaderOk && x.C == 4 && x.H == 1 && x.R == 9 && x.N == 2) nine = true;
            }
            if (!nine) return null;
            List<string> seen = new List<string>();
            for (int rev = 1; rev < s.IndexTime.Length; rev++)
            {
                byte[] cells = Mfm.Revolution(s, a.CellUs, rev, true);
                int start = cells == null || cells.Length < CellCount ? -1 : FindSector9(cells);
                if (start < 0) continue;
                byte[] b = new byte[CellCount / 8];
                for (int i = 0; i < CellCount; i++) b[i / 8] |= (byte)(cells[(start - CellsBefore + i + cells.Length) % cells.Length] << 7 - i % 8);
                string key = Convert.ToBase64String(b);
                if (seen.Contains(key)) return b;
                seen.Add(key);
            }
            throw new InvalidDataException("The protected track 4.1 is not the same in any two revolutions: read the disk again.");
        }

        /// <summary>First cell of the sync before the header 4/1/9/2, -1 when there is none.</summary>
        static int FindSector9(byte[] cells)
        {
            byte[] want = { 0xA1, 0xA1, 0xA1, 0xFE, 4, 1, 9, 2 };
            for (int i = 0; i < cells.Length; i++)
            {
                bool same = true;
                for (int k = 0; same && k < want.Length * 8; k++)
                    same = cells[(i + k * 2 + 1) % cells.Length] == (want[k / 8] >> 7 - k % 8 & 1);
                if (same) return i;
            }
            return -1;
        }
    }
}
