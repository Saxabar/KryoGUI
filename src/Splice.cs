using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace KryoFluxGui
{
    /// <summary>
    /// The place where the end of a written track meets its start. DTC writes a dump from index to index, but an Amiga and a Mac
    /// ignore the index, so a sector can be across it and would be broken there. The same pulses are saved with the index moved
    /// to the middle of the widest gap between two sectors.
    /// </summary>
    static class Splice
    {
        /// <summary>
        /// Writes to a new folder a copy of the dump with the indexes moved where they have to be, only among the tracks to write
        /// (side 0 or 1, any other number for both). False when nothing has to be moved: no folder is made then. The report is
        /// for the log, empty when the dump is not of an Amiga or Mac disk.
        /// </summary>
        public static bool Move(string folder, string output, int start, int end, int side, out string report)
        {
            SortedDictionary<int, string> files = DiskConvert.FindTracks(folder);
            List<int> keys = new List<int>();
            foreach (int k in files.Keys) if (k / 2 >= start && k / 2 <= end && (side != 0 && side != 1 || k % 2 == side)) keys.Add(k);
            report = "";
            // The first tracks tell the system: the other dumps do not have to wait for the analysis of all the tracks.
            bool known = false;
            for (int i = 0; i < keys.Count && i < 8 && !known; i++)
            {
                TrackAnalysis a = Mfm.Analyse(FluxStream.Load(files[keys[i]]));
                known = a.Amiga || a.Mac;
            }
            if (!known) return false;

            SortedDictionary<int, byte[]> moved = new SortedDictionary<int, byte[]>();
            SortedDictionary<int, bool> stuck = new SortedDictionary<int, bool>(), unknown = new SortedDictionary<int, bool>();
            ParallelOptions few = new ParallelOptions();
            few.MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1));
            try
            {
                Parallel.ForEach(keys, few, delegate(int k)
                {
                    FluxStream s = FluxStream.Load(files[k]);
                    TrackAnalysis a = Mfm.Analyse(s);
                    if (a.Sectors.Count == 0)
                    {
                        if (s.Flux.Length > 0 && !FormatDetector.IsUnformatted(s)) lock (moved) unknown[k] = true;
                        return;
                    }
                    if (!a.Amiga && !a.Mac || !Across(s.IndexTime, a)) return;
                    double[] index = Indexes(s, a);
                    byte[] file = index == null ? null : FluxStream.Build(s.Flux, index);
                    lock (moved) { if (file == null) stuck[k] = true; else moved[k] = file; }
                });
            }
            catch (AggregateException e) { throw e.GetBaseException(); }

            StringBuilder r = new StringBuilder();
            r.AppendLine(moved.Count == 0 ? "Track start: no track has to be moved."
                : "Track start moved to a gap, because a sector was across the index: " + moved.Count + " tracks (" + Names(moved.Keys) + ").");
            if (stuck.Count > 0) r.AppendLine("Warning: a sector is across the index, but no gap was found. Written as they are: " + Names(stuck.Keys) + ".");
            if (unknown.Count > 0) r.AppendLine("Warning: tracks without known sectors, written as they are from index to index, may not work: " + Names(unknown.Keys) + ".");
            report = r.ToString().TrimEnd();
            if (moved.Count == 0) return false;
            Directory.CreateDirectory(output);
            foreach (KeyValuePair<int, string> f in files)
            {
                string to = Path.Combine(output, string.Format("track{0:00}.{1}.raw", f.Key / 2, f.Key % 2));
                if (moved.ContainsKey(f.Key)) File.WriteAllBytes(to, moved[f.Key]); else File.Copy(f.Value, to);
            }
            return true;
        }

        /// <summary>Track numbers as ranges, for each side.</summary>
        static string Names(ICollection<int> keys)
        {
            StringBuilder s = new StringBuilder();
            for (int side = 0; side < 2; side++)
            {
                int from = -1, last = -2;
                bool first = true;
                foreach (int k in keys)
                {
                    if (k % 2 != side) continue;
                    if (k / 2 != last + 1)
                    {
                        if (last > from && from >= 0) s.Append("-" + last);
                        if (first) s.Append((s.Length > 0 ? "; " : "") + "side " + side + ": "); else s.Append(", ");
                        s.Append(from = k / 2);
                        first = false;
                    }
                    last = k / 2;
                }
                if (last > from && from >= 0) s.Append("-" + last);
            }
            return s.ToString();
        }

        /// <summary>The room around a sector that must stay whole: the sync marks are before its start.</summary>
        static double Margin(TrackAnalysis a) { return 24 * a.CellUs * FluxStream.TicksPerUs; }

        static bool Across(double[] index, TrackAnalysis a)
        {
            double margin = Margin(a);
            foreach (Sector q in a.Sectors)
                foreach (double x in index) if (x > q.Start - 2 * margin && x < q.End + margin) return true;
            return false;
        }

        /// <summary>The new index positions, null when there is no gap to use.</summary>
        static double[] Indexes(FluxStream s, TrackAnalysis a)
        {
            if (s.IndexTime.Length < 2) return null;
            double margin = Margin(a), turn = (s.IndexTime[s.IndexTime.Length - 1] - s.IndexTime[0]) / (s.IndexTime.Length - 1), total = 0;
            foreach (int f in s.Flux) total += f;
            List<KeyValuePair<double, double>> gaps = new List<KeyValuePair<double, double>>(); // width and middle
            for (int i = 0; i + 1 < a.Sectors.Count; i++)
            {
                double from = a.Sectors[i].End + margin, to = a.Sectors[i + 1].Start - 2 * margin;
                if (a.Sectors[i].Data != null && to > from) gaps.Add(new KeyValuePair<double, double>(to - from, (from + to) / 2));
            }
            List<KeyValuePair<double, double>> widest = new List<KeyValuePair<double, double>>(gaps);
            widest.Sort(delegate(KeyValuePair<double, double> x, KeyValuePair<double, double> y) { return x.Key != y.Key ? y.Key.CompareTo(x.Key) : x.Value.CompareTo(y.Value); });
            foreach (KeyValuePair<double, double> w in widest)
            {
                // The gap can be in any revolution: what counts is how far it is after an index.
                double shift = (w.Value - s.IndexTime[0]) % turn;
                if (shift < 0) shift += turn;
                List<double> l = new List<double>();
                foreach (double x in s.IndexTime)
                {
                    double at = x + shift, best = at, near = turn / 100;
                    foreach (KeyValuePair<double, double> g in gaps)
                        if (Math.Abs(g.Value - at) < near) { near = Math.Abs(g.Value - at); best = g.Value; }
                    if (best < total) l.Add(best);
                }
                // A sector missed in one revolution leaves a false gap: the others show it.
                if (l.Count >= 2 && !Across(l.ToArray(), a)) return l.ToArray();
            }
            return null;
        }
    }
}
