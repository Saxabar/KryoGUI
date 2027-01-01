// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;

namespace KryoFluxGui
{
    /// <summary>
    /// The Copylock track of Amiga disks (Rob Northen): eleven sectors, each with its own sync word, at the same distance. One is written with shorter bits
    /// and one with longer bits: the protection measures the time they take, which a normal copy loses.
    /// </summary>
    static class Copylock
    {
        public enum State { None, Whole, NoTiming }

        static readonly ushort[] Syncs = { 0x8A91, 0x8A44, 0x8A45, 0x8A51, 0x8912, 0x8911, 0x8914, 0x8915, 0x8944, 0x8945, 0x8951 };
        const int Distance = 8992, Tolerance = 64; // cells from a sync word to the next
        const int Short = 4, Long = 6;
        const double Enough = 0.1;                 // sum of the four changes of speed: the originals have about 0.2, a copy without them 0

        /// <summary>indexInGap: the index is after the last sector and before the first, so a copy from index to index keeps them whole.</summary>
        public static State Find(FluxStream s, out bool indexInGap)
        {
            indexInGap = false;
            int turns = s.IndexTime.Length - 1;
            if (turns < 1) return State.None;
            List<byte> cells = new List<byte>(); List<double> time = new List<double>();
            Mfm.ToCells(s, 2.0, cells, time);
            List<int>[] places = new List<int>[Syncs.Length];
            for (int i = 0; i < places.Length; i++) places[i] = new List<int>();
            ushort last = 0;
            for (int i = 0; i < cells.Count; i++)
            {
                last = (ushort)(last << 1 | cells[i]);
                int n = i < 15 ? -1 : Array.IndexOf(Syncs, last);
                if (n >= 0) places[n].Add(i);
            }
            int whole = 0, timed = 0;
            bool gap = true;
            foreach (int first in places[0])
            {
                int[] at = new int[Syncs.Length];
                at[0] = first;
                int n = 1;
                for (; n < at.Length; n++)
                {
                    at[n] = places[n].Find(delegate(int p) { return Math.Abs(p - at[n - 1] - Distance) <= Tolerance; });
                    if (at[n] == 0) break;
                }
                if (n < at.Length) continue;
                whole++;
                if (Steps(time, at) > Enough) timed++;
                int end = Math.Min(time.Count - 1, at[at.Length - 1] + Distance);
                foreach (double index in s.IndexTime) gap &= index <= time[Math.Max(0, first - 16)] || index >= time[end];
            }
            // The capture can begin and end in the middle of the sectors.
            if (whole == 0 || whole < turns - 1) return State.None;
            indexInGap = gap;
            return timed * 2 > whole ? State.Whole : State.NoTiming;
        }

        /// <summary>
        /// How much the length of the bits changes where the two sectors begin and end. It changes there at once, while the wobble of a drive is slow.
        /// </summary>
        static double Steps(List<double> time, int[] at)
        {
            return Step(time, at[Short + 1]) - Step(time, at[Short]) + Step(time, at[Long]) - Step(time, at[Long + 1]);
        }

        static double Step(List<double> time, int at)
        {
            const int Skip = 600, Window = 1500; // the change is not exactly at the sync word
            return (time[at + Skip + Window] - time[at + Skip]) / (time[at - Skip] - time[at - Skip - Window]) - 1;
        }
    }
}
