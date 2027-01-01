// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;

namespace KryoFluxGui
{
    /// <summary>SCP files, the dumps of SuperCard Pro that Greaseweazle and other boards create too: they become the stream files of a RAW dump.</summary>
    static class Scp
    {
        const int TableAt = 0x10, Entries = 168, TableEnd = TableAt + Entries * 4, TrackHeader = 4, TurnBytes = 12, LastCylinder = 83;
        const int IndexCued = 1, Extended = 0x40;
        const double UnitUs = 0.025;

        public static bool Is(byte[] b) { return b.Length > TableAt && b[0] == 'S' && b[1] == 'C' && b[2] == 'P'; }

        /// <summary>The stream files, by cylinder * 2 + side.</summary>
        public static SortedDictionary<int, byte[]> Streams(byte[] b)
        {
            if (!Is(b)) throw new InvalidDataException("This is not an SCP file.");
            int type = b[4], turns = b[5], flags = b[8], width = b[9], heads = b[10];
            if ((flags & Extended) != 0 || type >= 0xE0) throw new NotSupportedException("This SCP file is not of a floppy disk.");
            if (width != 0 && width != 16) throw new NotSupportedException("This SCP file has pulses of " + width + " bits, which are not supported.");
            if (turns == 0) throw new InvalidDataException("This SCP file is damaged: its header makes no sense.");
            double ticks = UnitUs * (b[11] + 1) * FluxStream.TicksPerUs;
            SortedDictionary<int, byte[]> found = new SortedDictionary<int, byte[]>();
            int end = Math.Min(TableEnd, b.Length); // some programs write a shorter table
            int[] sides = new int[2];
            for (int t = 0; t < Entries && TableAt + t * 4 + 4 <= end; t++)
            {
                uint at = BitConverter.ToUInt32(b, TableAt + t * 4);
                if (at == 0) continue;
                if (at < TableEnd) end = Math.Min(end, (int)at);
                byte[] s = Track(b, at, t, turns, (flags & IndexCued) != 0, ticks);
                if (s == null) continue;
                found[t] = s; sides[t % 2]++;
            }
            if (found.Count == 0) throw new InvalidDataException("This SCP file has no tracks.");
            // In some files of one side, and in those of the C64 with half tracks, the tracks are one after another.
            if (heads == 0 && type == 0 && sides[1] > 0 && sides[0] == sides[1] + 1 && sides[0] < 42) heads = 1;
            if ((heads == 1 || heads == 2) && sides[0] > 0 && sides[1] > 0)
            {
                SortedDictionary<int, byte[]> one = new SortedDictionary<int, byte[]>();
                foreach (KeyValuePair<int, byte[]> t in found) one[t.Key * 2 + heads - 1] = t.Value;
                found = one;
            }
            foreach (int key in new List<int>(found.Keys)) if (key / 2 > LastCylinder) found.Remove(key);
            return found;
        }

        /// <summary>Null for a track without data.</summary>
        static byte[] Track(byte[] b, uint at, int number, int turns, bool cued, double ticks)
        {
            string damaged = string.Format("This SCP file is damaged at track {0}.", number);
            if (at + TrackHeader + (long)turns * TurnBytes > b.Length || b[at] != 'T' || b[at + 1] != 'R' || b[at + 2] != 'K' || b[at + 3] != number) throw new InvalidDataException(damaged);
            List<int> flux = new List<int>();
            List<double> index = new List<double>();
            double time = 0, start = 0; long done = 0;
            int pending = 0, used = 0;
            index.Add(0);
            for (int i = 0; i < turns; i++)
            {
                int h = (int)at + TrackHeader + i * TurnBytes;
                uint length = BitConverter.ToUInt32(b, h), count = BitConverter.ToUInt32(b, h + 4);
                if (length == 0 || count == 0) continue;
                // Without the index the first turn begins anywhere.
                if (!cued && turns > 1 && i == 0) continue;
                long from = (long)at + BitConverter.ToUInt32(b, h + 8);
                if (from + count * 2L > b.Length) throw new InvalidDataException(damaged);
                for (uint k = 0; k < count; k++, from += 2)
                {
                    int v = b[from] << 8 | b[from + 1];
                    if (v == 0) { pending += 65536; if (pending > 1 << 29) throw new InvalidDataException(damaged); continue; }
                    time += (v + pending) * ticks; pending = 0;
                    flux.Add((int)Math.Max(1, Math.Round(time) - done)); done += flux[flux.Count - 1];
                }
                start += length * ticks; used++;
                index.Add(start);
            }
            if (used == 0 || flux.Count < 2) return null;
            if (used == 1) { Close(flux, index); done = 0; foreach (int f in flux) done += f; }
            // The last index has to come before the last pulse.
            while (done <= index[index.Count - 1] + 1) { int rest = (int)Math.Min(60000, index[index.Count - 1] + 300 - done); flux.Add(rest); done += rest; }
            return FluxStream.Build(flux.ToArray(), index.ToArray());
        }

        /// <summary>A single turn goes on with its own beginning, and begins with its own end: a sector can be across the index.</summary>
        static void Close(List<int> flux, List<double> index)
        {
            double turn = index[1];
            int n = flux.Count, first = n;
            double before = 0, sum = 0;
            foreach (int f in flux) sum += f;
            while (first > 1 && before < turn / 10) before += flux[--first];
            List<int> start = flux.GetRange(first, n - first), again = new List<int>();
            double after = 0;
            for (int i = 0; i < n && after < turn / 10; i++) { again.Add(flux[i]); after += flux[i]; }
            // What is missing between the last pulse and the index belongs to the next one.
            int gap = (int)Math.Round(turn - sum);
            if (gap > 0) { again[0] += gap; flux[0] += gap; }
            flux.InsertRange(0, start);
            flux.AddRange(again);
            index[0] = before + Math.Max(0, gap); index[1] = index[0] + turn;
        }
    }
}
