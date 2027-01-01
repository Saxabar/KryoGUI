// Copyright (c) 2026 Giuseppe Papa

using System;
using System.IO;
using System.Media;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>The sounds at the end of an operation. They are calculated, not recordings.</summary>
    static class Boing
    {
        const int Rate = 22050;
        static readonly SoundPlayer[] players = new SoundPlayer[2]; // kept: the sound plays in the background

        public static void Play(bool good)
        {
            int k = good ? 1 : 0;
            try
            {
                if (players[k] == null) { SoundPlayer p = new SoundPlayer(new MemoryStream(good ? Good() : Problem())); p.Load(); players[k] = p; }
                players[k].Play();
            }
            catch (InvalidOperationException) { } // no sound is not a reason to disturb a finished job
            catch (TimeoutException) { }
        }

        /// <summary>A thud, then a metallic tone that falls and wobbles while it fades, like the Amiga copy programs.</summary>
        internal static byte[] Problem()
        {
            double[] d = new double[Rate * 11 / 10];
            double phase = 0, thud = 0;
            for (int i = 0; i < d.Length; i++)
            {
                double t = (double)i / Rate;
                phase += 2 * Math.PI * (150 + 130 * Math.Exp(-t * 7)) * (1 + 0.05 * Math.Exp(-t * 2) * Math.Sin(2 * Math.PI * 13 * t)) / Rate;
                thud += 2 * Math.PI * (55 + 90 * Math.Exp(-t * 40)) / Rate;
                double tone = Math.Sin(phase + 2.2 * Math.Exp(-t * 5) * Math.Sin(phase * 1.41)) * Math.Exp(-t * 3.6) + 0.35 * Math.Sin(phase * 2.76) * Math.Exp(-t * 7);
                d[i] = 0.42 * tone + 0.32 * Math.Sin(thud) * Math.Exp(-t * 14);
            }
            return Wave(d);
        }

        /// <summary>Two soft notes going up, G and C, the second one longer.</summary>
        internal static byte[] Good()
        {
            double[] d = new double[Rate * 12 / 10];
            Note(d, 0, 392.0, 6);
            Note(d, 0.16, 523.25, 3.8);
            return Wave(d);
        }

        static void Note(double[] d, double start, double hz, double fade)
        {
            double phase = 0;
            for (int i = (int)(start * Rate); i < d.Length; i++)
            {
                double t = (double)i / Rate - start;
                phase += 2 * Math.PI * hz * (1 - 0.06 * Math.Exp(-t * 45)) / Rate; // slides up into the note
                double v = Math.Sin(phase) + 0.22 * Math.Sin(2 * phase) * Math.Exp(-t * 5) + 0.1 * Math.Sin(4 * phase) * Math.Exp(-t * 14);
                d[i] += 0.36 * v * Math.Exp(-t * fade) * Math.Min(1, t * 120);
            }
        }

        /// <summary>A WAV file, 16 bit mono.</summary>
        static byte[] Wave(double[] d)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + d.Length * 2); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(d.Length * 2);
            for (int i = 0; i < d.Length; i++)
            {
                double v = d[i] * Math.Min(1, i / 55.0) * Math.Min(1, (d.Length - 1 - i) / 400.0); // no clicks at the two ends
                w.Write((short)(Math.Max(-1, Math.Min(1, v)) * 30000));
            }
            return ms.ToArray();
        }
    }
}
