// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>Flux transitions and index pulses of one KryoFlux stream file (trackNN.S.raw).</summary>
    public sealed class FluxStream
    {
        public const double SampleClock = 24027428.5714285;
        public const double TicksPerUs = SampleClock / 1e6;

        public int[] Flux;          // intervals, in sample clock ticks
        public double[] IndexTime;  // index pulses, in ticks from the start of the capture

        /// <summary>The pulses are in the opposite order of the reading: see C64.Hidden.</summary>
        public bool Turned;

        /// <summary>Reverses the time: the last pulse becomes the first one.</summary>
        public void Turn()
        {
            double all = 0;
            foreach (int f in Flux) all += f;
            Array.Reverse(Flux); Array.Reverse(IndexTime);
            for (int i = 0; i < IndexTime.Length; i++) IndexTime[i] = all - IndexTime[i];
            Turned = !Turned;
        }

        public static FluxStream Load(string path)
        {
            return Parse(File.ReadAllBytes(path));
        }

        public static FluxStream Parse(byte[] b)
        {
            List<int> flux = new List<int>(b.Length);
            List<int> fluxPos = new List<int>(b.Length);
            List<long> index = new List<long>();
            int i = 0, pos = 0, overflow = 0;
            while (i < b.Length)
            {
                int op = b[i];
                if (op == 0x0D)
                {
                    if (i + 4 > b.Length || b[i + 1] == 0x0D) break;
                    int size = b[i + 2] | b[i + 3] << 8;
                    if (i + 4 + size > b.Length) break;
                    if (b[i + 1] == 2 && size >= 12) index.Add(BitConverter.ToUInt32(b, i + 4));
                    i += 4 + size;
                    continue;
                }
                int len, val = -1;
                if (op <= 7) len = 2;
                else if (op == 8 || op == 0x0B) len = 1;
                else if (op == 9) len = 2;
                else if (op == 0x0A || op == 0x0C) len = 3;
                else len = 1;
                if (i + len > b.Length) break;
                if (op <= 7) val = op << 8 | b[i + 1];
                else if (op == 0x0B) overflow += 65536;
                else if (op == 0x0C) val = b[i + 1] << 8 | b[i + 2];
                else if (op >= 0x0E) val = op;
                if (val >= 0)
                {
                    flux.Add(val + overflow);
                    fluxPos.Add(pos);
                    overflow = 0;
                }
                i += len;
                pos += len;
            }

            FluxStream s = new FluxStream();
            s.Flux = flux.ToArray();
            double[] end = new double[s.Flux.Length];
            double t = 0;
            for (int k = 0; k < end.Length; k++) { t += s.Flux[k]; end[k] = t; }
            List<double> times = new List<double>();
            foreach (long ix in index)
            {
                int k = fluxPos.BinarySearch((int)ix);
                if (k < 0) k = ~k;
                if (end.Length > 0) times.Add(end[Math.Min(k, end.Length - 1)]);
            }
            s.IndexTime = times.ToArray();
            return s;
        }

        /// <summary>Average time of one revolution in ms, 0 when unknown.</summary>
        public double RevolutionMs
        {
            get
            {
                if (IndexTime.Length < 2) return 0;
                return (IndexTime[IndexTime.Length - 1] - IndexTime[0]) / (IndexTime.Length - 1) / TicksPerUs / 1000;
            }
        }

        /// <summary>Builds a stream file that repeats one revolution of bit cells, aligned to the index.</summary>
        public static byte[] Build(byte[] cells, double cellUs, int revolutions, float[] widths = null)
        {
            MemoryStream ms = new MemoryStream();
            int streamPos = 0;
            Oob(ms, 4, Encoding.ASCII.GetBytes(Info));

            double cell = cellUs * TicksPerUs;
            double revTicks = cells.Length * cell;
            // Lead-in: the last part of a revolution, so that the first index falls inside valid flux.
            int lead = Math.Min(cells.Length / 20, cells.Length);
            double now = -lead * cell, last = now;
            if (widths != null)
            {
                double turn = 0, before = 0;
                for (int i = 0; i < widths.Length; i++) { turn += widths[i]; if (i >= cells.Length - lead) before += widths[i]; }
                revTicks = turn * cell; now = last = -before * cell;
            }
            double leadTicks = -now, passed = now;
            double nextIndex = 0;
            int indexLeft = revolutions + 1;
            long lastTick = (long)Math.Round(last);
            long total = (long)lead + (long)revolutions * cells.Length + lead;
            int p = cells.Length - lead;
            for (long n = 0; n < total; n++)
            {
                double width = widths == null ? cell : widths[p] * cell;
                passed += width;
                double at = widths == null ? now + (n + 1) * cell : passed;
                if (cells[p] != 0)
                {
                    // Weak pulses are halfway, and move a little at every revolution.
                    if (cells[p] == CellTrack.WeakPulse) at -= width * WeakPlace[n / cells.Length % WeakPlace.Length];
                    long tick = (long)Math.Round(at);
                    while (indexLeft > 0 && at > nextIndex)
                    {
                        long ixTick = (long)Math.Round(nextIndex);
                        Index(ms, streamPos, ixTick - lastTick, ixTick + (long)leadTicks);
                        nextIndex += revTicks;
                        indexLeft--;
                    }
                    streamPos += WriteFlux(ms, tick - lastTick);
                    lastTick = tick;
                }
                if (++p == cells.Length) p = 0;
            }
            return End(ms, streamPos);
        }

        /// <summary>A stream file with the same pulses and other index positions, in ticks and in ascending order.</summary>
        public static byte[] Build(int[] flux, double[] indexTime)
        {
            MemoryStream ms = new MemoryStream();
            int streamPos = 0, next = 0;
            Oob(ms, 4, Encoding.ASCII.GetBytes(Info));
            long now = 0;
            foreach (int f in flux)
            {
                while (next < indexTime.Length && indexTime[next] <= now + f) Index(ms, streamPos, (long)indexTime[next] - now, (long)indexTime[next++]);
                streamPos += WriteFlux(ms, f);
                now += f;
            }
            return End(ms, streamPos);
        }

        const string Info = "name=KryoFlux DiskSystem, version=3.00s, hwid=1, hwrv=1, sck=24027428.5714285, ick=3003428.5714285625\0";

        static void Index(Stream s, int streamPos, long afterPulse, long time)
        {
            byte[] d = new byte[12];
            BitConverter.GetBytes((uint)streamPos).CopyTo(d, 0);
            BitConverter.GetBytes((uint)Math.Max(0, afterPulse)).CopyTo(d, 4);
            BitConverter.GetBytes((uint)(time / 8 + 1000)).CopyTo(d, 8);
            Oob(s, 2, d);
        }

        static byte[] End(MemoryStream ms, int streamPos)
        {
            byte[] e = new byte[8];
            BitConverter.GetBytes((uint)streamPos).CopyTo(e, 0);
            Oob(ms, 1, e);
            Oob(ms, 3, e);
            ms.Write(new byte[] { 0x0D, 0x0D, 0x0D, 0x0D }, 0, 4);
            return ms.ToArray();
        }

        static readonly double[] WeakPlace = { 0.5, 0.4, 0.6 };

        static int WriteFlux(Stream s, long v)
        {
            int n = 0;
            while (v >= 65536) { s.WriteByte(0x0B); v -= 65536; n++; }
            if (v >= 0x0E && v <= 0xFF) { s.WriteByte((byte)v); return n + 1; }
            if (v < 0x800) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); return n + 2; }
            s.WriteByte(0x0C); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v);
            return n + 3;
        }

        static void Oob(Stream s, byte type, byte[] data)
        {
            s.WriteByte(0x0D); s.WriteByte(type);
            s.WriteByte((byte)data.Length); s.WriteByte((byte)(data.Length >> 8));
            s.Write(data, 0, data.Length);
        }
    }
}
