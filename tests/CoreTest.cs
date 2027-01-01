// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using KryoFluxGui;

/// <summary>Command line access to the core, see README.md.</summary>
static class CoreTest
{
    static int Main(string[] a)
    {
        switch (a[0])
        {
            case "list":
                foreach (KeyValuePair<int, string> f in DiskConvert.FindTracks(a[1]))
                {
                    TrackAnalysis t = Mfm.Analyse(FluxStream.Load(f.Value));
                    List<string> l = new List<string>();
                    using (MD5 md5 = MD5.Create())
                        foreach (Sector s in t.Sectors)
                            if (s.HeaderOk) l.Add(string.Format("{0}/{1}/{2}/{3}:{4}", s.C, s.H, s.R, s.N, s.DataOk ? BitConverter.ToString(md5.ComputeHash(s.Data), 0, 4) : "BAD"));
                    Console.WriteLine("{0}.{1} {2}", f.Key / 2, f.Key % 2, string.Join(" ", l.ToArray()));
                }
                return 0;
            case "toimg":
                int missing;
                List<string> folders = new List<string>(a); folders.RemoveRange(0, 2);
                Console.WriteLine(DiskConvert.StreamsToImg(folders, a[1], out missing));
                return missing == 0 ? 0 : 2;
            case "toadf":
                List<string> dumps = new List<string>(a); dumps.RemoveRange(0, 2);
                Console.WriteLine(DiskConvert.StreamsToAdf(dumps, a[1], out missing));
                return missing == 0 ? 0 : 2;
            case "tohfe":
                Console.WriteLine(DiskConvert.StreamsToHfe(a[1], a[2]));
                return 0;
            case "tohfe3":
                Console.WriteLine(DiskConvert.StreamsToHfe(a[1], a[2], true));
                return 0;
            case "toapd":
                Console.WriteLine(Apd.FromStreams(a[2], a[1]));
                return 0;
            case "toraw":
                DiskConvert.SaveStreams(a[1].ToLowerInvariant().EndsWith(".apd") ? Apd.Load(a[1]) : a[1].ToLowerInvariant().EndsWith(".hfe") ? DiskConvert.LoadHfe(a[1]) : DiskConvert.LoadImg(a[1]), a[2], int.Parse(a[3]), int.Parse(a[4]));
                return 0;
            case "trim":
                int data, removed = DiskConvert.TrimmedSectors(a[1], out data);
                Console.WriteLine("sectors removed: {0}, with data: {1}", removed, data);
                DiskConvert.Trim(a[1], a[2]);
                return 0;
            case "detect":
                FormatDetector r = FormatDetector.Detect(a[1]);
                Console.WriteLine("{0} | {1} | {2} | step {3} last {4}", r.Preset, r.Text, r.Note, r.TrackStep, r.LastTrack);
                return r.Preset != "" ? 0 : 1;
            case "files":
            case "extract":
                Volume v = Volume.Open(DiskSource.Open(a[1]));
                Console.WriteLine("{0}K, label \"{1}\", {2} files, {3} folders, {4} bytes free, damaged folders {5}, table {6}", v.KBytes, v.Label, v.Files.Count, v.Folders.Count, v.FreeBytes, v.DamagedFolders, v.TableDamaged ? "damaged" : "ok");
                if (a[0] == "extract") v.Extract(Volume.Targets(v.Files, a[2]));
                foreach (DiskFile f in v.Files) Console.WriteLine("{0,10} {1:yyyy-MM-dd HH:mm:ss} {2} {3}", f.Size, f.Time, f.Path, f.Problem);
                return 0;
            case "compare":
                int n;
                List<string> d = DiskConvert.CompareStreams(a[1], a[2], 0, 83, -1, out n);
                Console.WriteLine("compared {0}, different {1} {2}", n, d.Count, string.Join(" ", d.ToArray()));
                return d.Count == 0 ? 0 : 1;
        }
        return 9;
    }
}
