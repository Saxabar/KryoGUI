// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// DSK images of Amstrad CPC, PCW and Spectrum +3 disks, both the first version and the extended one: every track has the list of its
    /// sectors, with the state that the disk controller gave for each of them.
    /// </summary>
    static class Cpcemu
    {
        const int Block = 256, TracksAt = 0x30, TableAt = 0x34, List = 0x18, Most = 29;
        const int EndOfTrack = 6250; // bytes of a double density track

        public static bool Is(byte[] b)
        {
            return b.Length > Block && (Begins(b, 0, "MV - CPC") || Begins(b, 0, "EXTENDED")) && b[TracksAt] > 0 && b[TracksAt + 1] >= 1 && b[TracksAt + 1] <= 2;
        }

        static bool Begins(byte[] b, int at, string s)
        {
            return at + s.Length <= b.Length && Encoding.ASCII.GetString(b, at, s.Length) == s;
        }

        public static D88 Parse(byte[] b)
        {
            bool extended = b[0] == 'E';
            int cylinders = b[TracksAt], heads = b[TracksAt + 1], at = Block;
            if (cylinders > 86) throw new InvalidDataException("This DSK image is damaged: its header makes no sense.");
            D88 d = new D88();
            d.Kind = "DSK"; d.Media = 0x10;
            for (int t = 0; t < cylinders * heads; t++)
            {
                int size = extended ? b[TableAt + t] * 256 : BitConverter.ToUInt16(b, TableAt - 2);
                if (size == 0) continue; // an unformatted track
                if (!Begins(b, at, "Track-Info") || at + Block > b.Length || b[at + 0x15] > Most)
                    throw new InvalidDataException(string.Format("This DSK image is damaged at track {0}.{1}.", t / heads, t % heads));
                int count = b[at + 0x15], from = at + Block, key = t / heads * 2 + t % heads;
                if (extended && b[at + 0x12] == 2) d.Media = 0x20;
                if (extended && b[at + 0x13] == 1) d.Single.Add(key);
                List<Sector> l = new List<Sector>();
                for (int i = 0; i < count; i++)
                {
                    int h = at + List + i * 8, kept = extended ? BitConverter.ToUInt16(b, h + 6) : Math.Min(128 << (b[at + 0x14] & 7), 0x1800);
                    l.Add(Read(b, h, from, kept, d));
                    from += kept;
                }
                if (l.Count > 0) { Fit(l, d.Single.Contains(key)); d.Tracks[key] = l; }
                at += size;
            }
            return d;
        }

        static Sector Read(byte[] b, int h, int from, int kept, D88 d)
        {
            Sector s = new Sector();
            s.C = b[h]; s.H = b[h + 1]; s.R = b[h + 2]; s.N = b[h + 3]; s.Revolution = 1;
            int st1 = b[h + 4], st2 = b[h + 5], length = 128 << (s.N & 7);
            bool badData = (st2 & 0x20) != 0;
            s.HeaderOk = (st1 & 0x20) == 0 || badData;
            s.Deleted = (st2 & 0x40) != 0;
            if (((st1 | st2) & 1) != 0) return s; // no data after the header
            s.Data = new byte[length];
            int have = Math.Max(0, Math.Min(Math.Min(kept, length), b.Length - from));
            Array.Copy(b, Math.Min(from, b.Length), s.Data, 0, have);
            s.DataOk = s.HeaderOk && !badData;
            if (have < length)
            {
                // Sectors larger than the track are kept only in part, always with a wrong checksum.
                if (s.DataOk || have < kept) d.Broken++;
                s.DataOk = false; s.OnTrack = Math.Max(1, have);
            }
            else if (!s.DataOk && kept >= length * 2 && kept % length == 0) d.Weak++; // more readings, all different
            return s;
        }

        /// <summary>
        /// The data of a sector larger than its place holds also the headers of those after it, and the gaps: on the disk it stops where they begin.
        /// </summary>
        static void Fit(List<Sector> l, bool fm)
        {
            for (int i = 0; i < l.Count; i++)
            {
                Sector s = l[i];
                if (s.Data == null || s.DataOk || !s.HeaderOk) continue;
                int length = s.OnTrack > 0 ? s.OnTrack : s.Data.Length;
                for (int p = 15; i + 1 < l.Count && p + 5 <= length; p++)
                {
                    Sector n = l[i + 1];
                    if (s.Data[p] != 0xFE || s.Data[p - 1] != 0xA1 && !fm || s.Data[p + 1] != n.C || s.Data[p + 2] != n.H || s.Data[p + 3] != n.R || s.Data[p + 4] != n.N) continue;
                    s.OnTrack = p - 15; // without the sync, which is written again
                    while (s.OnTrack > 1 && s.Data[s.OnTrack - 1] == s.Data[p - 16]) s.OnTrack--; // nor the gap
                    if (s.OnTrack < 1) s.OnTrack = 1;
                    break;
                }
            }
            int most = fm ? EndOfTrack / 2 : EndOfTrack, over = Mfm.TrackBytes(l, fm) - most;
            for (int i = l.Count - 1; i >= 0 && over > 0; i--)
            {
                Sector s = l[i];
                if (s.Data == null || s.DataOk || s.N < 6) continue;
                int length = s.OnTrack > 0 ? s.OnTrack : s.Data.Length;
                s.OnTrack = Math.Max(1, length - over);
                over -= length - s.OnTrack;
            }
        }
    }
}
