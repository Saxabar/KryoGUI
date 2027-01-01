// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace KryoFluxGui
{
    public enum TrackState { None, Active, Captured, Good, Unstable, Bad, Unformatted, Written, Verified }

    /// <summary>What a DTC output line says about one track.</summary>
    public sealed class TrackEvent
    {
        public int Track, Side;
        public TrackState State;
        public string Text;
    }

    public static class Dtc
    {
        static readonly Regex Line = new Regex(@"^(\d\d)\.([01])\s*:\s*(.*)$");
        static readonly Regex WriteSwitch = new Regex(@"(^|\s)""?-(w|m|f|c)", RegexOptions.IgnoreCase);

        /// <summary>A command for the log: the files keep only their name.</summary>
        public static string WithoutFolders(string arguments)
        {
            return Regex.Replace(arguments, "(?<=^| )(?:(\"-f)[^\"]*\\\\|(-f)[^ \"]*\\\\)", "$1$2");
        }

        public static string Quote(string a)
        {
            return a.IndexOf(' ') >= 0 ? "\"" + a + "\"" : a;
        }

        static void Opt(StringBuilder b, string name, string value)
        {
            if (!string.IsNullOrEmpty(value)) b.Append(" -").Append(name).Append(value);
        }

        /// <summary>Options typed by the user must not turn a read into a write or change files and device.</summary>
        public static bool ExtraIsSafe(string extra) { return !WriteSwitch.IsMatch(extra ?? ""); }

        /// <summary>
        /// Reads a disk to stream files, plus the image described by the profile when imagePath is set.
        /// Only one side when side is 0 or 1.
        /// </summary>
        public static string ReadCommand(Profile p, string trackPrefix, string imagePath, int drive, int side = 2)
        {
            if (!ExtraIsSafe(p.Extra)) throw new ArgumentException("The extra options cannot contain -w, -m, -f or -c");
            StringBuilder b = new StringBuilder("-l15 ");
            b.Append(Quote("-f" + trackPrefix));
            // DTC ignores -g for the stream files when it comes after -i0.
            if (side == 0 || side == 1) b.Append(" -g").Append(side);
            b.Append(" -i0");
            if (p.ImageType != "" && imagePath != null) Image(b, p, imagePath);
            b.AppendFormat(" -r{0} -d{1} -dd{2} -s{3} -e{4} -p", p.Revolutions, drive, p.Density, p.Start, p.End);
            if (!string.IsNullOrEmpty(p.Extra)) b.Append(' ').Append(p.Extra.Trim());
            return b.ToString();
        }

        static void Image(StringBuilder b, Profile p, string imagePath)
        {
            // Options before -i belong to that image.
            b.Append(' ').Append(Quote("-f" + imagePath));
            Opt(b, "z", p.SectorSize); Opt(b, "n", p.SectorCount); Opt(b, "k", p.TrackStep);
            Opt(b, "v", p.Rpm); Opt(b, "g", p.Side); Opt(b, "oe", p.ImageEnd);
            Opt(b, "i", p.ImageType);
        }

        /// <summary>Creates the image described by the profile from existing stream files: -m1 selects files as the device.</summary>
        public static string ImageCommand(Profile p, string trackPrefix, string imagePath)
        {
            if (!ExtraIsSafe(p.Extra)) throw new ArgumentException("The extra options cannot contain -w, -m, -f or -c");
            StringBuilder b = new StringBuilder("-m1 ");
            b.Append(Quote("-f" + trackPrefix)).Append(" -i0");
            Image(b, p, imagePath);
            b.AppendFormat(" -s{0} -e{1} -l15", p.Start, p.End);
            if (!string.IsNullOrEmpty(p.Extra)) b.Append(' ').Append(p.Extra.Trim());
            return b.ToString();
        }

        /// <summary>sourceType: DTC -wi value (0 auto, 1 IPF, 2 ADF, 3 G64, 4 stream).</summary>
        public static string WriteCommand(string source, int sourceType, int drive, int density, int start, int end, int side, bool verify)
        {
            return string.Format("{0} -w -wi{1} -d{2} -dd{3} -s{4} -e{5}{6} -wv{7} -l63", Quote("-f" + source), sourceType, drive, density, start, end,
                side < 0 ? "" : " -g" + side, verify ? 1 : 0);
        }

        /// <summary>
        /// The analysis-only run documented in the KryoFlux manual: -m1 selects image files as device,
        /// so the board is never used and DTC stops when the actual writing would begin.
        /// </summary>
        public static string SimulateCommand(string dummyStream, string source, int sourceType, int start, int end, int side)
        {
            return string.Format("-w -m1 {0} -i {1} -wi{2} -s{3} -e{4}{5} -l63", Quote("-f" + dummyStream), Quote("-f" + source), sourceType, start, end, side < 0 ? "" : " -g" + side);
        }

        /// <summary>mode: 2 moves the head to find the last track, no disk needed; 3 measures the speed of the disk in the drive.</summary>
        public static string CalibrationCommand(int mode, int drive) { return string.Format("-d{0} -c{1}", drive, mode); }

        /// <summary>Reads "CM: maxtrack=82" and "CM: rpm=300.012, avg=300.005". False for any other line.</summary>
        public static bool ParseCalibration(string line, out int maxTrack, out double rpm)
        {
            maxTrack = -1; rpm = 0;
            Match m = Regex.Match(line, @"CM: maxtrack=(-?\d+)");
            if (m.Success) { maxTrack = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); return true; }
            m = Regex.Match(line, @"CM: rpm=(\d+(\.\d+)?)");
            if (m.Success) rpm = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return m.Success;
        }

        public static TrackEvent Parse(string line)
        {
            Match m = Line.Match(line);
            if (!m.Success) return null;
            TrackEvent e = new TrackEvent();
            e.Track = int.Parse(m.Groups[1].Value); e.Side = int.Parse(m.Groups[2].Value);
            string t = e.Text = m.Groups[3].Value.Trim();
            string low = t.ToLowerInvariant();
            bool ok = Regex.IsMatch(t, @":\s*OK\b");
            if (low.StartsWith("writing")) e.State = TrackState.Active;
            else if (low.StartsWith("verify:")) e.State = ok ? TrackState.Verified : low.Contains("<not verified>") || low.Contains("<unformatted>") ? TrackState.Written : TrackState.Bad;
            else if (low.StartsWith("frev:") || low.StartsWith("base:") || low.StartsWith("band:")) e.State = TrackState.Captured;
            else if (low.Contains("<unformatted>")) e.State = TrackState.Unformatted;
            else if (ok) e.State = low.Contains(", mis:") || low.Contains(", bad:") ? TrackState.Bad : TrackState.Good;
            else if (low.Contains("<error>") || low.Contains("<mismatch>") || low.Contains("<invalid>") || low.Contains("failed") || low.Contains("bad sector") || low.Contains("problem") || low.Contains("reported")) e.State = TrackState.Bad;
            else if (low.Contains("<unknown>")) e.State = TrackState.Captured;
            else e.State = TrackState.None;
            return e;
        }

        /// <summary>DTC.exe near the program or in the usual release layout, empty when not found.</summary>
        public static string Find(string folder)
        {
            string bits = IntPtr.Size == 8 || Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") != null ? "x64" : "x86";
            foreach (string c in new string[] { "DTC.exe", bits + "\\DTC.exe", "dtc\\" + bits + "\\DTC.exe", "dtc\\DTC.exe" })
                if (File.Exists(Path.Combine(folder, c))) return Path.Combine(folder, c);
            return "";
        }
    }

    /// <summary>Runs one DTC process. Events come from worker threads.</summary>
    public sealed class DtcRunner
    {
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool AttachConsole(int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool FreeConsole();
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GenerateConsoleCtrlEvent(int ev, int group);

        Process process;
        public event Action<string> LineReceived;
        public event Action<int> Exited;

        public void Start(string exe, string arguments)
        {
            Process p = new Process();
            p.StartInfo.FileName = exe;
            p.StartInfo.Arguments = arguments;
            p.StartInfo.WorkingDirectory = Path.GetDirectoryName(exe); // firmware and CAPSImg.dll live there
            p.StartInfo.UseShellExecute = false;
            p.StartInfo.CreateNoWindow = true;
            p.StartInfo.RedirectStandardOutput = true;
            p.StartInfo.RedirectStandardError = true;
            DataReceivedEventHandler h = delegate(object s, DataReceivedEventArgs e) { if (e.Data != null && LineReceived != null) LineReceived(e.Data); };
            p.OutputDataReceived += h;
            p.ErrorDataReceived += h;
            // DTC would inherit an "ignore Ctrl+C" state from this process and could not be stopped.
            SetConsoleCtrlHandler(IntPtr.Zero, false);
            p.Start();
            process = p;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                p.WaitForExit(); // also waits for the last output line
                int code = p.ExitCode;
                p.Dispose();
                process = null;
                if (Exited != null) Exited(code);
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>
        /// Sends Ctrl+C, the only way to let DTC park the head and stop the motor.
        /// Killing the process would leave the board running.
        /// </summary>
        public bool RequestStop()
        {
            Process p = process;
            if (p == null) return false;
            try
            {
                if (!AttachConsole(p.Id)) return false;
                SetConsoleCtrlHandler(IntPtr.Zero, true);
                bool sent = GenerateConsoleCtrlEvent(0, 0);
                System.Threading.Thread.Sleep(200); // let the event reach this process while it is ignored
                FreeConsole();
                SetConsoleCtrlHandler(IntPtr.Zero, false);
                return sent;
            }
            catch (InvalidOperationException) { return false; }
        }

        public void Kill()
        {
            Process p = process;
            try { if (p != null) p.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
        }
    }
}
