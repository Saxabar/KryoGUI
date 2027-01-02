// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace KryoFluxGui
{
    /// <summary>
    /// Looks in a dump for what a normal disk of its format does not have, and tells whether a sector image is enough.
    /// It finds the signs of a protection, and the name of Copylock on the Amiga and on the Atari ST, of DiscSYS and of those that write it in a sector.
    /// Damaged sectors can look like weak bits.
    /// </summary>
    public sealed class ProtectionReport
    {
        sealed class Track
        {
            public TrackAnalysis A;
            public int Cells;           // in one revolution, 0 when unknown
            public string Speed = "";   // cells of a different length in a part of the track
            public bool Unformatted, Recorded;
            public List<double> Closes = new List<double>(); // where a recording without known sectors closes, in ms after the index
            public double Turn;         // ms
            public Copylock.State Lock;
            public bool IndexInGap;     // of the Copylock track
            public int AtariLock = -1;  // number of the sector with the Copylock of the Atari ST
            public double AtariSlower;  // its time compared with the other sectors, 1 when it is the same
            public List<KeyValuePair<string, int>> Names = new List<KeyValuePair<string, int>>(); // protections written in a sector
            public bool DiscSys;
            public double Silence;      // ms without pulses between the sectors, in every revolution
            public int AcrossIndex = -1, HiddenAfter = -1; // number of a sector
            public int Hidden;          // bytes that are not those of a gap
            public bool OnlySync;       // of a C64 disk
            public string Scheme;       // protection of a C64 disk known by its marks
        }

        /// <summary>A row of the report.</summary>
        public sealed class Finding
        {
            public string Where, What;  // where is a list of tracks, or the title of the row
            public bool Named;          // the name of a protection
        }

        public readonly List<Finding> Findings = new List<Finding>();
        public string Headline = "", Advice = "";
        public string Verdict { get { return Headline + " " + Advice; } }
        public int Signs, Doubts;       // tracks

        readonly SortedDictionary<int, Track> tracks = new SortedDictionary<int, Track>();
        // Keyed by text, so that the tracks with the same finding share a line.
        readonly List<KeyValuePair<string, List<int>>> found = new List<KeyValuePair<string, List<int>>>();
        bool image, turned;
        bool compared;                  // there were sectors to compare
        int cylinders;                  // how many could be checked
        readonly List<string> names = new List<string>(); // of the protections
        readonly HashSet<int> signs = new HashSet<int>(), doubts = new HashSet<int>();

        public static ProtectionReport Analyse(string folder)
        {
            Dictionary<int, Func<FluxStream>> all = new Dictionary<int, Func<FluxStream>>();
            foreach (KeyValuePair<int, string> f in DiskConvert.FindTracks(folder)) { string file = f.Value; all[f.Key] = delegate { return FluxStream.Load(file); }; }
            if (all.Count == 0) throw new InvalidDataException("No track files in " + folder);
            return Analyse(all, false);
        }

        /// <summary>The tracks of an image that describes them. Its bits are always the same, so the weak ones look like a wrong checksum.</summary>
        internal static ProtectionReport Analyse(CellDisk d)
        {
            Dictionary<int, Func<FluxStream>> all = new Dictionary<int, Func<FluxStream>>();
            for (int i = 0; i < d.Cylinders * 2; i++)
            {
                int key = i;
                if (key % 2 < d.Heads && d.Tracks[key / 2, key % 2] != null && d.Tracks[key / 2, key % 2].Cells.Length > 0) all[key] = delegate { return ImageConvert.Stream(d, key); };
            }
            if (all.Count == 0) throw new InvalidDataException("The image has no tracks.");
            return Analyse(all, true);
        }

        static ProtectionReport Analyse(Dictionary<int, Func<FluxStream>> all, bool image)
        {
            ProtectionReport r = new ProtectionReport(); r.image = image;
            ParallelOptions o = new ParallelOptions(); o.MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2);
            try
            {
                Parallel.ForEach(all, o, delegate(KeyValuePair<int, Func<FluxStream>> f)
                {
                    Track t = Load(f.Value());
                    lock (r.tracks) r.tracks[f.Key] = t;
                });
            }
            catch (AggregateException e) { throw e.InnerException; }
            ProtectionReport second = r.TurnSide();
            r.Run();
            if (second != null) { second.Run(); r.Join(second); }
            return r;
        }

        /// <summary>
        /// The second side of a C64 disk, read without turning it, takes the place that it has when the disk is turned. With the first side in the
        /// same dump it is another disk, with its own identifier: returns the report for it, still to be made.
        /// </summary>
        ProtectionReport TurnSide()
        {
            bool first = false, second = false;
            foreach (KeyValuePair<int, Track> t in tracks) { second |= t.Value.A.Turned; first |= t.Key % 2 == 0 && t.Value.A.C64; }
            if (!second) return null;
            ProtectionReport r = first ? new ProtectionReport() : this;
            Dictionary<int, Track> all = new Dictionary<int, Track>(tracks);
            tracks.Clear();
            r.turned = true; r.image = image;
            foreach (KeyValuePair<int, Track> t in all)
                if (t.Key % 2 == 1) r.tracks[t.Key - 1 + C64.Hidden * 2] = t.Value;
                else if (first) tracks[t.Key] = t.Value;
            return first ? r : null;
        }

        /// <summary>Adds what was found on the other side.</summary>
        void Join(ProtectionReport other)
        {
            foreach (Finding f in other.Findings)
                if (!Findings.Exists(delegate(Finding x) { return x.Where == f.Where && x.What == f.What; })) Findings.Add(f);
            // What matters comes first, and the notes are the last.
            List<Finding> sorted = new List<Finding>();
            for (int pass = 0; pass < 3; pass++) foreach (Finding f in Findings) if ((f.Named ? 0 : f.Where == "Note" ? 2 : 1) == pass) sorted.Add(f);
            Findings.Clear(); Findings.AddRange(sorted);
            if (compared && other.compared)
            {
                Signs += other.Signs; Doubts += other.Doubts; cylinders = Math.Min(cylinders, other.cylinders);
                foreach (string n in other.names) if (!names.Contains(n)) names.Add(n);
                Conclude(true);
            }
            else if (!compared && Headline.StartsWith("Nothing", StringComparison.Ordinal)) { Headline = other.Headline; Advice = other.Advice; }
        }

        static Track Load(FluxStream s)
        {
            Track t = new Track();
            t.A = Mfm.Analyse(s);
            t.Recorded = s.Flux.Length > 1000;
            if (t.A.Best().Count == 0)
            {
                t.Unformatted = !t.Recorded || FormatDetector.IsUnformatted(s);
                if (!t.Unformatted && s.IndexTime.Length > 1)
                {
                    t.Lock = Copylock.Find(s, out t.IndexInGap);
                    t.Closes = Splice.Find(s);
                    t.OnlySync = C64.OnlySync(s); t.Scheme = C64.Scheme(s);
                    t.Turn = (s.IndexTime[1] - s.IndexTime[0]) / FluxStream.TicksPerUs / 1000;
                }
            }
            else
            {
                Measure(s, t); FindAtariLock(t);
                t.Names = Credits.Find(t.A); t.DiscSys = Credits.IsDiscSys(t.A);
                if (!t.A.Own) Look(s, t);
                if (t.A.C64) t.Scheme = C64.Scheme(s);
            }
            return t;
        }

        /// <summary>
        /// The Copylock of the Atari ST is a sector of 512 bytes that begins with this text, written about 5% slower than the others.
        /// Later versions may not have the text.
        /// </summary>
        static void FindAtariLock(Track t)
        {
            const string Mark = "Rob Northen Comp";
            foreach (Sector s in t.A.Best().Values)
                if (s.N == 2 && s.Data != null && Encoding.ASCII.GetString(s.Data, 0, Mark.Length) == Mark) t.AtariLock = s.R;
            if (t.AtariLock < 0) return;
            List<double> own = new List<double>(), others = new List<double>();
            foreach (Sector s in t.A.Sectors) if (s.HeaderOk && s.N == 2 && s.Data != null) (s.R == t.AtariLock ? own : others).Add(s.End - s.Start);
            own.Sort(); others.Sort();
            if (own.Count > 0 && others.Count > 0) t.AtariSlower = 1 + (own[own.Count / 2] - others[others.Count / 2]) / (512 * 16 * t.A.CellUs * FluxStream.TicksPerUs);
        }

        /// <summary>What a controller does not write by itself: a place without pulses, data between the sectors, a sector across the index.</summary>
        static void Look(FluxStream s, Track t)
        {
            const double Silent = 0.1;      // ms: normal data has a pulse at least every 0.01
            int turns = s.IndexTime.Length - 1;
            if (turns < 1) return;
            double[] longest = new double[turns];
            double at = 0;
            foreach (int f in s.Flux)
            {
                double end = at + f, ms = f / FluxStream.TicksPerUs / 1000;
                if (ms >= Silent) for (int i = 0; i < turns; i++) if (at >= s.IndexTime[i] && end <= s.IndexTime[i + 1]) longest[i] = Math.Max(longest[i], ms);
                at = end;
            }
            t.Silence = double.MaxValue;
            foreach (double l in longest) t.Silence = Math.Min(t.Silence, l);

            Dictionary<int, int> across = new Dictionary<int, int>();
            foreach (Sector x in t.A.Sectors)
                if (x.DataOk) for (int i = 1; i < turns; i++) if (x.Start < s.IndexTime[i] && x.End > s.IndexTime[i]) { int n; across.TryGetValue(x.R, out n); across[x.R] = n + 1; }
            // Near the index the same sector must cross it every time.
            foreach (KeyValuePair<int, int> n in across) if (turns > 1 && n.Value == turns - 1) t.AcrossIndex = n.Key;

            FindHidden(s, t, turns);
        }

        /// <summary>
        /// Gaps with data in them: many different bytes, the same in two revolutions. The first ones are skipped: a drive
        /// leaves about 20 of no meaning where it stops writing. The rest of a gap is one repeated byte, sometimes out of step.
        /// </summary>
        static void FindHidden(FluxStream s, Track t, int turns)
        {
            const int Window = 32, Different = 12, Skip = 32;
            TrackBytes first = TrackBytes.Read(s, t.A, 1, TrackBytes.Show.Plain), second = turns > 1 ? TrackBytes.Read(s, t.A, 2, TrackBytes.Show.Plain) : null;
            Dictionary<int, byte[]> gaps = GapsOf(first), others = second == null ? gaps : GapsOf(second);
            foreach (KeyValuePair<int, byte[]> g in gaps)
            {
                byte[] b = g.Value, o;
                if (!others.TryGetValue(g.Key, out o)) continue;
                int count = 0;
                for (int i = Skip; i + Window <= b.Length && i + Window <= o.Length; i += Window)
                {
                    HashSet<byte> seen = new HashSet<byte>(); bool same = true;
                    for (int k = i; k < i + Window; k++) { seen.Add(b[k]); same &= b[k] == o[k]; }
                    if (same && seen.Count >= Different) count += Window;
                }
                if (count > t.Hidden) { t.Hidden = count; t.HiddenAfter = g.Key; }
            }
        }

        /// <summary>The gaps after the data of good sectors, by the number of the sector. The one cut by the index is not there.</summary>
        static Dictionary<int, byte[]> GapsOf(TrackBytes t)
        {
            Dictionary<int, byte[]> d = new Dictionary<int, byte[]>();
            for (int i = 1; i + 1 < t.Parts.Count; i++)
            {
                TrackPart before = t.Parts[i - 1], p = t.Parts[i];
                if (!p.Gap || before.Gap || before.Bad || !before.Data || d.ContainsKey(before.Number)) continue;
                byte[] b = new byte[p.Count];
                Array.Copy(t.Bytes, p.Offset, b, 0, b.Length);
                d[before.Number] = b;
            }
            return d;
        }

        /// <summary>Counts the cells of a revolution and looks for a part written at another speed in two revolutions.</summary>
        static void Measure(FluxStream s, Track t)
        {
            if (s.IndexTime.Length < 2) return;
            List<byte> cells = new List<byte>(); List<double> time = new List<double>();
            if (t.A.C64) C64.ToCells(s, t.A.CellUs, cells, time); else Mfm.ToCells(s, t.A.CellUs, cells, time);
            const int Window = 1000, Shortest = 3; // about a third of a sector of 512 bytes
            const double Change = 0.035;           // the speed of a drive changes much less
            string first = null;
            for (int rev = 0; rev + 1 < s.IndexTime.Length && rev < 2; rev++)
            {
                int from = Position(time, s.IndexTime[rev]), to = Position(time, s.IndexTime[rev + 1]);
                if (rev == 0) t.Cells = to - from;
                List<double> length = new List<double>();
                for (int i = from; i + Window < to; i += Window) length.Add((time[i + Window] - time[i]) / Window);
                if (length.Count < 20) return;
                List<double> sorted = new List<double>(length); sorted.Sort();
                double middle = sorted[sorted.Count / 2];
                int run = 0, longest = 0, sign = 0;
                foreach (double l in length)
                {
                    int now = l > middle * (1 + Change) ? 1 : l < middle * (1 - Change) ? -1 : 0;
                    run = now != 0 && (run == 0 || now == Math.Sign(run)) ? run + now : now;
                    if (Math.Abs(run) > longest) { longest = Math.Abs(run); sign = Math.Sign(run); }
                }
                string found = longest < Shortest ? "" : sign > 0 ? "a part is written with longer bits" : "a part is written with shorter bits";
                if (first == null) first = found; else if (first == found) t.Speed = found;
            }
        }

        static int Position(List<double> sorted, double value)
        {
            int i = sorted.BinarySearch(value);
            return i < 0 ? ~i : i;
        }

        void Add(int key, string text, bool doubt)
        {
            (doubt ? doubts : signs).Add(key);
            foreach (KeyValuePair<string, List<int>> f in found) if (f.Key == text) { if (!f.Value.Contains(key)) f.Value.Add(key); return; }
            found.Add(new KeyValuePair<string, List<int>>(text, new List<int>(new int[] { key })));
        }

        static T Common<T>(IEnumerable<T> values)
        {
            Dictionary<T, int> votes = new Dictionary<T, int>();
            T best = default(T); int most = 0;
            foreach (T v in values)
            {
                int n;
                votes.TryGetValue(v, out n);
                votes[v] = ++n;
                if (n > most) { most = n; best = v; }
            }
            return best;
        }

        /// <summary>Numbers of the sectors of one size, in order.</summary>
        static List<int> Numbers(TrackAnalysis a, int size)
        {
            List<int> l = new List<int>();
            foreach (Sector s in a.Best().Values) if (s.N == size && !s.HeaderOnly && !l.Contains(s.R)) l.Add(s.R);
            l.Sort();
            return l;
        }

        static string Join(List<int> l)
        {
            StringBuilder b = new StringBuilder();
            for (int i = 0; i < l.Count; i++)
            {
                int from = i;
                while (i + 1 < l.Count && l[i + 1] == l[i] + 1) i++;
                if (b.Length > 0) b.Append(", ");
                b.Append(l[from]);
                if (i > from) b.Append(i == from + 1 ? ", " : "-").Append(l[i]);
            }
            return b.ToString();
        }

        static string Sectors(List<int> l) { return (l.Count == 1 ? "sector " : "sectors ") + Join(l); }

        void Run()
        {
            Dictionary<int, TrackAnalysis> good = new Dictionary<int, TrackAnalysis>();
            foreach (KeyValuePair<int, Track> t in tracks) if (t.Value.A.GoodCount > 0) good[t.Key] = t.Value.A;
            if (good.Count == 0)
            {
                bool any = false;
                foreach (Track t in tracks.Values) any |= !t.Unformatted;
                Headline = any ? "Nothing can be compared." : "The disk is unformatted or erased.";
                Advice = any ? "No track has standard PC, Amiga, Macintosh or Commodore 64 sectors. Keep the RAW files." : "There is nothing to keep.";
                foreach (KeyValuePair<int, Track> t in tracks) if (t.Value.Lock != Copylock.State.None) Report(TrackList(new List<int>(new int[] { t.Key })), LockText(t.Value), true);
                string known = AddSchemes(1);
                if (known != "") { Headline = "The disk is protected: " + known + "."; Advice = "No track has standard sectors. Keep " + (image ? "this image." : "the RAW files."); }
                return;
            }
            int step = turned ? 2 : DiskConvert.DetectStep(good), last = 0;
            bool[] sides = new bool[2];
            List<string> kinds = new List<string>();
            foreach (KeyValuePair<int, TrackAnalysis> t in good)
            {
                if (t.Key / 2 % step != 0) continue;
                last = Math.Max(last, t.Key / 2); sides[t.Key % 2] = true;
                kinds.Add(KindOf(t.Value));
            }
            string kind = Common(kinds);
            // The most common layout is the normal one: size code and numbers of the sectors.
            List<string> sets = new List<string>(); List<double> speeds = new List<double>(); List<int> lengths = new List<int>(); List<int>[] swaps = { new List<int>(), new List<int>() };
            foreach (KeyValuePair<int, TrackAnalysis> t in good)
            {
                if (t.Key / 2 % step != 0 || KindOf(t.Value) != kind) continue;
                List<int> codes = new List<int>();
                foreach (Sector s in t.Value.Best().Values) if (!s.HeaderOnly) codes.Add(s.N);
                if (codes.Count == 0) continue;
                int code = Common(codes);
                sets.Add(code + ":" + Join(Numbers(t.Value, code))); speeds.Add(t.Value.CellUs);
                foreach (Sector s in t.Value.Best().Values) swaps[t.Key % 2].Add(s.H);
                if (tracks[t.Key].Cells > 0) lengths.Add(tracks[t.Key].Cells);
            }
            string set = Common(sets); double speed = Common(speeds); int[] heads = { Common(swaps[0]), Common(swaps[1]) };
            int size = int.Parse(set.Split(':')[0]);
            set = set.Split(':')[1];
            List<int> normal = new List<int>();
            foreach (TrackAnalysis a in good.Values) if (KindOf(a) == kind && Join(Numbers(a, size)) == set) { normal = Numbers(a, size); break; }
            lengths.Sort();
            int length = lengths.Count == 0 ? 0 : lengths[lengths.Count / 2];
            bool c64 = kind == Commodore;
            List<int> ids = new List<int>();
            if (c64) foreach (TrackAnalysis a in good.Values) foreach (Sector s in a.Best().Values) ids.Add(s.Id);
            int disk = Common(ids);

            HashSet<int> wide = new HashSet<int>();
            if (c64 && step == 2) AddWide(wide);
            foreach (KeyValuePair<int, Track> t in tracks)
            {
                int c = t.Key / 2;
                if (c % step != 0 || wide.Contains(t.Key)) continue;
                TrackAnalysis a = t.Value.A;
                if (a.Best().Count == 0 || c64 && a.Fm && a.GoodCount == 0) // GCR can look like an FM header
                {
                    // Tracks after the end of the data and unused sides are often empty or hold remains of other disks.
                    if (c > last || !sides[t.Key % 2]) continue;
                    if (c64 && t.Value.OnlySync) Add(t.Key, "only a sync mark, all around: it stops the drives that read it", false);
                    else if (t.Value.Unformatted) Add(t.Key, "unformatted track", false);
                    else if (t.Value.Lock != Copylock.State.None) Add(t.Key, LockText(t.Value), false);
                    else Add(t.Key, "recorded, but without standard sectors: own format, or damaged", false);
                    continue;
                }
                if (a.Fm && kind != Single) { Add(t.Key, "single density (FM) sectors", false); continue; }
                if (KindOf(a) != kind) { Add(t.Key, KindOf(a) + " track on a " + kind + " disk", false); continue; }
                bool repeated = c >= 80 && RepeatsBefore(t.Key); // drives that cannot go further read the last track again
                if (repeated) continue;
                bool ibm = kind == "PC" || kind == Single;
                int end = ibm ? 82 : c64 ? C64.SideTracks : 80;
                if (c / step >= end && a.GoodCount > 0) Add(t.Key, "track with data after the usual end of the disk", false);
                if (ibm) Ibm(t.Key, a, normal, size, speed, heads[t.Key % 2], step);
                else if (c64) Cbm(t.Key, t.Value, disk);
                else if (a.MissingCount > 0) Add(t.Key, a.MissingCount + " sectors not found: own format, or damaged", a.GoodCount > 0);
                if (t.Value.DiscSys) { signs.Add(t.Key); Report(TrackList(new List<int>(new int[] { t.Key })), "DiscSYS protection: known by its sixteen headers", true); }
                if (ibm && t.Value.Silence >= 0.1) Add(t.Key, "a part without any signal", false);
                if (ibm && t.Value.Hidden > 0) Add(t.Key, "data hidden in the gap after a sector", false);
                if (kind == "PC" && t.Value.AcrossIndex >= 0) Add(t.Key, "a sector across the index", false);
                if (ibm && a.CellUs == speed && length > 0 && t.Value.Cells > 0 && t.Value.Cells < length * 0.97) Add(t.Key, "short track: less data than the others", false);
                if (t.Value.AtariLock >= 0) Add(t.Key, AtariLockText(t.Value), false);
                Content(t.Key, a, t.Value.AtariLock);
                if (kind != "Macintosh" && !c64 && a.CellUs == speed && length > 0 && t.Value.Cells > length * 1.025)
                    Add(t.Key, "long track: more data than a normal drive writes", false);
                if (kind != "Macintosh" && t.Value.Speed != "" && !(t.Value.AtariLock >= 0 && t.Value.AtariSlower > SlowLock)) Add(t.Key, t.Value.Speed, false);
            }
            Signs = signs.Count;
            foreach (int k in doubts) if (!signs.Contains(k)) Doubts++;
            AddNames();
            if (c64) AddSchemes(step);
            foreach (KeyValuePair<string, List<int>> f in found) if (IsName(f.Key)) Report(TrackList(f.Value), f.Key, true);
            foreach (Finding f in Findings) { string n = f.What.Substring(0, f.What.IndexOf(" protection", StringComparison.Ordinal)); if (!names.Contains(n)) names.Add(n); }
            Report("Normal tracks", c64 ? "Commodore 64, from 21 to 17 sectors of 256 bytes" : string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}, sectors {1} of {2} bytes, {3:0.00} us cells", kind == "PC" ? "MFM" : kind, set, 128 << (size & 7), speed), false);
            foreach (KeyValuePair<string, List<int>> f in found) if (!IsName(f.Key)) Report(TrackList(f.Value), f.Key, false);
            if (!c64) AddSplices(step, last, sides);
            if (c64) Report("Note", "the tracks are those of the map: " + (turned ? "on side 1, " : "") + "0 is the track " + (turned ? 5 : 1) + " of the Commodore, " + step + " is the track " + (turned ? 6 : 2) + ", and so on", false);
            if (turned) Report("Note", "side 1 is the second side, read without turning the disk: its tracks 1 to 4 cannot be reached by the head", false);
            if (image) Report("Note", "in an image the bits are always the same: a weak sector cannot be told from one with a wrong checksum", false);
            foreach (int k in signs) last = Math.Max(last, k / 2);
            cylinders = last / step + 1; compared = true;
            Conclude(c64);
        }

        void Conclude(bool c64)
        {
            string name = names.Count == 0 ? "" : ": " + string.Join(", ", names.ToArray());
            bool part = cylinders < 35;
            if (Signs > 0)
            {
                Headline = "The disk is probably protected" + name + ".";
                Advice = Count(Signs, "unusual track") + ". Keep " + (image ? "this image" : "the RAW files") + ": a sector image cannot hold everything.";
            }
            else if (Doubts > 0)
            {
                Headline = "Some sectors cannot be read" + name + ".";
                Advice = Count(Doubts, "track") + " with damage, or with the weak bits of a protection. Clean the disk and read it again: if they stay the same, keep the RAW files.";
            }
            else
            {
                Headline = names.Count > 0 ? "There is the loader of a protection" + name + "." : "No signs of protection.";
                Advice = part ? "" : names.Count > 0 ? "All the tracks are normal: a sector image is enough."
                    : c64 ? "Some protections of the Commodore 64 cannot be seen here: for an original keep " + (image ? "this image" : "the RAW files") + " too." : "A sector image is enough.";
            }
            if (part) Advice = (Advice + " Only the first " + Count(cylinders, "cylinder") + " could be checked.").Trim();
        }

        /// <summary>
        /// The fat tracks of a C64 disk: a track written as wide as two, so that it is the same where the next one should be and between them.
        /// A normal drive leaves nothing readable between two tracks. ends: where the next tracks should be.
        /// </summary>
        void AddWide(HashSet<int> ends)
        {
            foreach (int key in tracks.Keys)
            {
                if (key / 2 % 2 != 0) continue;
                int c = key / 4;
                if (!Holds(key, c) || !Holds(key + 2, c) || !Holds(key + 4, c) || Holds(key + 6, c)) continue; // more: a drive that cannot go further
                ends.Add(key + 4); signs.Add(key + 4);
                Report(TrackList(new List<int>(new int[] { key, key + 2, key + 4 })), "Fat track protection: track " + (c + 1) + " is as wide as two", true);
            }
        }

        /// <summary>The track has all the sectors of a track of the C64, counted from 0.</summary>
        bool Holds(int key, int number)
        {
            Track t;
            if (!tracks.TryGetValue(key, out t) || !t.A.C64 || t.A.GoodCount < C64.SectorsOf(number, false)) return false;
            foreach (Sector s in t.A.Best().Values) if (s.C != number) return false;
            return true;
        }

        /// <summary>Track 20 of a C64 disk. The distance of the tracks is not known when none is good: step is 1 then.</summary>
        static bool InLoader(int cylinder, int step) { return cylinder == C64.VmaxTrack * step || step == 1 && cylinder == C64.VmaxTrack * 2; }

        /// <summary>Reports the protections of the C64 known by their marks, and returns their names.</summary>
        string AddSchemes(int step)
        {
            List<string> names = new List<string>();
            foreach (string name in new string[] { C64.Vmax, "RapidLok" })
            {
                List<int> on = new List<int>();
                foreach (KeyValuePair<int, Track> t in tracks) if (t.Key / 2 % step == 0 && t.Value.Scheme == name && (name != C64.Vmax || InLoader(t.Key / 2, step))) { on.Add(t.Key); signs.Add(t.Key); }
                if (on.Count == 0) continue;
                names.Add(name);
                Report(TrackList(on), name + " protection: known by " + (name == "RapidLok" ? "the marks of its sectors" : "the bytes of its loader"), true);
            }
            Signs = signs.Count;
            return string.Join(", ", names.ToArray());
        }

        static string Count(int n, string what) { return n + " " + what + (n == 1 ? "" : "s"); }
        static bool IsName(string text) { return text.StartsWith("Copylock protection", StringComparison.Ordinal); }

        void Report(string where, string what, bool named)
        {
            Finding f = new Finding(); f.Where = where; f.What = what; f.Named = named;
            Findings.Add(f);
        }

        /// <summary>The protections that write their name on the disk.</summary>
        void AddNames()
        {
            SortedDictionary<string, List<string>> places = new SortedDictionary<string, List<string>>();
            Dictionary<string, List<int>> keys = new Dictionary<string, List<int>>();
            foreach (KeyValuePair<int, Track> t in tracks)
                foreach (KeyValuePair<string, int> n in t.Value.Names)
                {
                    if (!places.ContainsKey(n.Key)) { places[n.Key] = new List<string>(); keys[n.Key] = new List<int>(); }
                    places[n.Key].Add(string.Format("{0} of track {1}.{2}", n.Value, t.Key / 2, t.Key % 2));
                    keys[n.Key].Add(t.Key);
                }
            foreach (KeyValuePair<string, List<string>> n in places)
                Report(TrackList(keys[n.Key]), n.Key + " protection: its name is in sector " + string.Join(", ", n.Value.GetRange(0, Math.Min(3, n.Value.Count)).ToArray()) + (n.Value.Count > 3 ? "..." : ""), true);
        }

        /// <summary>
        /// Where the tracks of an own format begin and end. A RAW dump is written from index to index, so only those that close there are copied whole.
        /// </summary>
        void AddSplices(int step, int last, bool[] sides)
        {
            const double AtIndex = 1.5; // ms
            List<int> index = new List<int>(), away = new List<int>(), unknown = new List<int>();
            List<string> places = new List<string>();
            foreach (KeyValuePair<int, Track> t in tracks)
            {
                if (t.Key / 2 % step != 0 || t.Key / 2 > last || !sides[t.Key % 2] || t.Value.Unformatted || t.Value.A.Best().Count > 0 || t.Value.IndexInGap) continue;
                if (t.Value.Closes.Count != 1) { unknown.Add(t.Key); continue; }
                double at = t.Value.Closes[0];
                if (at < AtIndex || at > t.Value.Turn - AtIndex) { index.Add(t.Key); continue; }
                away.Add(t.Key);
                places.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}.{1} at {2:0.0}", t.Key / 2, t.Key % 2, at));
            }
            if (index.Count > 0) Report(TrackList(index), "the recording without known sectors closes at the index, as in the copies made from the RAW files", false);
            if (away.Count > 0) Report(TrackList(away), "the recording without known sectors closes away from the index (ms after it: " + string.Join(", ", places.GetRange(0, Math.Min(6, places.Count)).ToArray())
                + (places.Count > 6 ? "..." : "") + "). A copy made from the RAW files is cut at the index too, and may not work", false);
            if (unknown.Count > 0) Report(TrackList(unknown), "the place where the recording without known sectors closes was not found", false);
        }

        static string LockText(Track t)
        {
            return "Copylock protection (Rob Northen), " + (t.Lock == Copylock.State.Whole ? "with the sectors of different speed that it measures" + (t.IndexInGap ? ". The index is between its sectors: a copy made from the RAW files keeps them whole" : "")
                : "but without the sectors of different speed that it measures: probably a copy, which may not work");
        }

        const double SlowLock = 1.03;

        static string AtariLockText(Track t)
        {
            return "Copylock protection (Rob Northen) in sector " + t.AtariLock + ", " + (t.AtariSlower == 0 ? "with no other sector to compare its speed with"
                : t.AtariSlower > SlowLock ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "written {0:0.0}% slower than the others, as it must be", (t.AtariSlower - 1) * 100)
                : "but at the same speed as the others: probably a copy, which may not work");
        }

        const string Commodore = "Commodore 64";
        const string Single = "single density (FM)";
        static string KindOf(TrackAnalysis a) { return a.Amiga ? "Amiga" : a.Mac ? "Macintosh" : a.C64 ? Commodore : a.Fm ? Single : "PC"; }

        bool RepeatsBefore(int key)
        {
            Track before;
            if (!tracks.TryGetValue(key - 2, out before)) return false;
            foreach (Sector s in tracks[key].A.Best().Values)
                foreach (Sector p in before.A.Best().Values) if (p.Key == s.Key) return true;
            return false;
        }

        void Ibm(int key, TrackAnalysis a, List<int> normal, int size, double speed, int side, int step)
        {
            Dictionary<int, List<int>> others = new Dictionary<int, List<int>>();
            List<int> extra = new List<int>(), cylinders = new List<int>(), missing = new List<int>(normal), deleted = new List<int>();
            bool head = false;
            foreach (Sector s in a.Best().Values)
            {
                if (s.HeaderOnly) continue;
                missing.Remove(s.R);
                if (s.N != size)
                {
                    if (!others.ContainsKey(s.N)) others[s.N] = new List<int>();
                    if (!others[s.N].Contains(s.R)) others[s.N].Add(s.R);
                }
                else if (!normal.Contains(s.R) && !extra.Contains(s.R)) extra.Add(s.R);
                if (s.C != key / 2 / step && !cylinders.Contains(s.C)) cylinders.Add(s.C);
                head |= s.H != side;
                if (s.Deleted) deleted.Add(s.R);
            }
            if (a.CellUs != speed) Add(key, string.Format("different density ({0:0.00} us cells)", a.CellUs), false);
            foreach (KeyValuePair<int, List<int>> o in others)
            {
                o.Value.Sort();
                Add(key, Sectors(o.Value) + " of " + (o.Key > 7 ? "unknown size (code " + o.Key + ")" : (128 << o.Key) + " bytes"), false);
            }
            if (extra.Count > 0) { extra.Sort(); Add(key, "unusual sector numbers: " + Join(extra), false); }
            // With other sectors in their place it is a different layout, otherwise they can be damaged.
            if (missing.Count > 0) Add(key, Sectors(missing) + " not found", others.Count == 0 && extra.Count == 0);
            if (cylinders.Count > 0) { cylinders.Sort(); Add(key, "headers of another cylinder: " + Join(cylinders), false); }
            if (head) Add(key, "headers with a wrong side number", false);
            if (deleted.Count > 0) { deleted.Sort(); Add(key, Sectors(deleted) + " marked as deleted", false); }
        }

        /// <summary>What the DOS of a Commodore drive does not write.</summary>
        void Cbm(int key, Track t, int disk)
        {
            TrackAnalysis a = t.A;
            Dictionary<int, Sector> best = a.Best();
            List<int> extra = new List<int>(), other = new List<int>(), broken = new List<int>(), here = new List<int>();
            HashSet<int> tracksSeen = new HashSet<int>();
            int cylinder = 0;
            foreach (Sector s in best.Values) { cylinder = s.C; tracksSeen.Add(s.C); here.Add(s.R); }
            bool second = key % 2 == 1 && cylinder >= C64.SideTracks;
            int normal = C64.SectorsOf(cylinder, second);
            foreach (Sector s in best.Values) { if (s.R >= normal && !extra.Contains(s.R)) extra.Add(s.R); if (s.Id != disk && !other.Contains(s.R)) other.Add(s.R); }
            // The same wrong header at every revolution, not one read badly.
            Dictionary<int, int> wrong = new Dictionary<int, int>();
            foreach (Sector s in a.Sectors) if (!s.HeaderOk && !here.Contains(s.R)) { int n; wrong.TryGetValue(s.R, out n); wrong[s.R] = n + 1; }
            int turns = a.IndexTime.Length - 1;
            foreach (KeyValuePair<int, int> w in wrong) if (w.Value >= Math.Max(2, turns)) broken.Add(w.Key);
            extra.Sort(); other.Sort(); broken.Sort();
            if (tracksSeen.Count > 1) Add(key, "headers of more than one track", false);
            if (extra.Count > 0) Add(key, "more sectors than usual: " + Join(extra), false);
            if (other.Count > 0) Add(key, Sectors(other) + " with another disk identifier", false);
            if (broken.Count > 0) Add(key, Sectors(broken) + " with a wrong checksum in the header, always the same: made on purpose, or badly written", false);
            List<int> missing = new List<int>();
            for (int i = 0; i < normal; i++) if (!here.Contains(i) && !broken.Contains(i)) missing.Add(i);
            if (missing.Count > 0) Add(key, Sectors(missing) + " not found: own format, or damaged", a.GoodCount > 0);
            // The speeds of the four zones are about 7% from each other.
            double turn = 200000;
            if (t.Cells > 0 && Math.Abs(turn / t.Cells / C64.CellOf(cylinder, second) - 1) > 0.045) Add(key, "written with the density of other tracks", false);
        }

        /// <summary>Sectors that never have a good checksum, and those with a double.</summary>
        void Content(int key, TrackAnalysis a, int atariLock)
        {
            List<int> same = new List<int>(), changing = new List<int>(), empty = new List<int>(), unknown = new List<int>(), twice = new List<int>(), inside = new List<int>(), only = new List<int>();
            Sector before = null;
            foreach (Sector s in a.Sectors)
            {
                if (!s.HeaderOk) continue;
                if (before != null && before.Data != null && s.Start < before.End && !inside.Contains(s.R)) inside.Add(s.R);
                if (before == null || s.End > before.End) before = s;
            }
            foreach (Sector best in a.Best().Values)
            {
                List<byte[]> copies = new List<byte[]>();
                Dictionary<int, int> count = new Dictionary<int, int>();
                foreach (Sector s in a.Sectors)
                {
                    if (!s.HeaderOk || s.Key != best.Key) continue;
                    if (s.Data != null) copies.Add(s.Data);
                    int n;
                    count.TryGetValue(s.Revolution, out n);
                    count[s.Revolution] = n + 1;
                }
                // A header near the index can be counted twice in one revolution, but then not in the next.
                int doubled = 0, single = 0;
                foreach (KeyValuePair<int, int> n in count) if (n.Value > 1) doubled++; else if (n.Key > 0) single++;
                if (doubled > 1 && doubled >= single) twice.Add(best.R);
                if (best.DataOk || best.R == atariLock && best.N == 2) continue;
                if (best.HeaderOnly) { only.Add(best.R); continue; }
                if (copies.Count == 0) { if (a.Sectors.Count > a.Best().Count) empty.Add(best.R); continue; }
                bool equal = true;
                foreach (byte[] c in copies) for (int i = 0; i < c.Length && equal; i++) equal = c[i] == copies[0][i];
                (copies.Count < 2 ? unknown : equal ? same : changing).Add(best.R);
            }
            foreach (List<int> l in new List<int>[] { same, changing, empty, unknown, twice, inside, only }) l.Sort();
            if (inside.Count > 0) Add(key, Sectors(inside) + " beginning inside another sector", false);
            if (same.Count > 0) Add(key, Sectors(same) + " with a wrong checksum but always the same data: made on purpose, or badly written", false);
            if (changing.Count > 0) Add(key, Sectors(changing) + " with data that changes at every revolution: weak bits, or damaged", true);
            if (unknown.Count > 0) Add(key, Sectors(unknown) + " with a wrong checksum", true);
            if (empty.Count > 0) Add(key, Sectors(empty) + " with a header but no data", false);
            if (only.Count > 0) Add(key, Sectors(only) + " made of a header only, without room for data: made on purpose", false);
            if (twice.Count > 0) Add(key, Sectors(twice) + " present twice", false);
        }

        /// <summary>For example "Tracks 0-39 side 0; 12 side 1".</summary>
        string TrackList(List<int> keys)
        {
            List<int>[] side = { new List<int>(), new List<int>() };
            foreach (int k in keys) if (turned) side[1].Add(k / 2 - C64.Hidden); else side[k % 2].Add(k / 2);
            string s = keys.Count == 1 ? "Track " : "Tracks ";
            if (Join(side[0]) == Join(side[1])) return s + Join(side[0]) + " both sides";
            return s + (side[0].Count > 0 ? Join(side[0]) + " side 0" : "") + (side[0].Count > 0 && side[1].Count > 0 ? "; " : "") + (side[1].Count > 0 ? Join(side[1]) + " side 1" : "");
        }
    }
}
