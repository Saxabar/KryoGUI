// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>A sound of a sampler, to be saved as a WAV file of 16 bits.</summary>
    public sealed class Sound
    {
        public string Name = "";
        public byte[] Data;             // 16 bits with a sign, low byte first
        public int Rate, Root = 60;     // Hz, and the MIDI note that plays it as it is
        public int LoopStart, LoopEnd;  // the second one is just after the loop; no loop when they are the same
        public bool BackAndForth;

        public byte[] Wave()
        {
            int count = Data.Length / 2, from = Math.Max(0, LoopStart), to = Math.Min(count, LoopEnd);
            bool loop = to > from;
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            int sampler = 36 + (loop ? 24 : 0);
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(4 + 8 + 16 + 8 + Data.Length + 8 + sampler); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(Data.Length); w.Write(Data);
            // The note and the loop, for the programs that know them.
            w.Write(Encoding.ASCII.GetBytes("smpl")); w.Write(sampler);
            w.Write(0); w.Write(0); w.Write(1000000000 / Rate); w.Write(Root); w.Write(0); w.Write(0); w.Write(0); w.Write(loop ? 1 : 0); w.Write(0);
            if (loop) { w.Write(0); w.Write(BackAndForth ? 1 : 0); w.Write(from); w.Write(to - 1); w.Write(0); w.Write(0); }
            return ms.ToArray();
        }
    }

    /// <summary>The samples in the files of the Akai and Ensoniq samplers.</summary>
    static class Samples
    {
        static int Little(byte[] b, int at, int bytes) { int n = 0; for (int i = bytes - 1; i >= 0; i--) n = n << 8 | b[at + i]; return n; }

        static InvalidDataException Bad(string why) { return new InvalidDataException(why); }

        /// <summary>A file of the S1000 (header of 150 bytes) or of the S3000 (192): the sound is already as in a WAV.</summary>
        public static Sound Akai1000(byte[] b, int header)
        {
            if (b.Length < header || b[0] != 3) throw Bad("it has no sample header");
            Sound s = new Sound();
            int count = Little(b, 26, 4);
            if (count <= 0 || count > (b.Length - header) / 2) throw Bad("it is shorter than its header tells");
            s.Data = new byte[count * 2];
            Array.Copy(b, header, s.Data, 0, s.Data.Length);
            s.Rate = Little(b, 138, 2);
            if (s.Rate == 0) s.Rate = b[1] == 0 ? 22050 : 44100;
            if (b[2] < 128) s.Root = b[2];
            int loop = 38 + b[17] * 12;
            if (b[16] > 0 && b[17] < 8 && b[19] < 2 && Little(b, loop + 10, 2) != 0)
            {
                s.LoopEnd = Little(b, loop, 4);
                s.LoopStart = s.LoopEnd - Little(b, loop + 6, 4);
            }
            return s;
        }

        /// <summary>
        /// A file of the S900 or S950, with 12 bits. Two halves follow each other: the first has two bytes for each sample, and the low half of the
        /// first byte belongs to the sample of the second half, whose high bytes come at the end.
        /// </summary>
        public static Sound Akai900(byte[] b, bool compressed)
        {
            const int Header = 60;
            if (b.Length < Header) throw Bad("it has no sample header");
            int count = Little(b, 16, 4);
            if (count <= 0 || count > 1 << 22) throw Bad("its length makes no sense");
            int half = (count + 1) / 2;
            Sound s = new Sound();
            s.Data = new byte[half * 4];
            if (compressed) Expand(b, Header, s.Data);
            else
            {
                if (b.Length - Header < half * 3) throw Bad("it is shorter than its header tells");
                for (int i = 0; i < half; i++)
                {
                    int low = b[Header + i * 2];
                    s.Data[i * 2] = (byte)(low & 0xF0); s.Data[i * 2 + 1] = b[Header + i * 2 + 1];
                    s.Data[(half + i) * 2] = (byte)(low << 4); s.Data[(half + i) * 2 + 1] = b[Header + half * 2 + i];
                }
            }
            s.Rate = Little(b, 20, 2);
            if (s.Rate == 0) throw Bad("its sample rate makes no sense");
            int note = Little(b, 22, 2) / 16;
            if (note > 0 && note < 128) s.Root = note;
            if (b[26] == 'L' || b[26] == 'A')
            {
                s.LoopEnd = Little(b, 28, 4); s.LoopStart = s.LoopEnd - Little(b, 36, 4);
                s.BackAndForth = b[26] == 'A';
            }
            return s;
        }

        /// <summary>
        /// The compression of the S950 keeps how much the slope changes. Groups of a 4 bit code: below 4, a run with the same slope, of 10 samples
        /// for 0; from 4 on, 10 signs and 10 changes of 16 minus the code bits each.
        /// </summary>
        static void Expand(byte[] b, int start, byte[] to)
        {
            int bit = start * 8, end = b.Length * 8, value = 0, slope = 0, n = 0;
            while (n < to.Length)
            {
                if (bit + 4 > end) throw Bad("its compressed data ends too early");
                int code = Bits(b, ref bit, 4), count = code == 0 || code >= 4 ? 10 : code, size = code < 4 ? 0 : 16 - code;
                if (size > 0 && bit + 10 * (1 + size) > end) throw Bad("its compressed data ends too early");
                int signs = size > 0 ? Bits(b, ref bit, 10) : 0;
                for (int i = 0; i < count; i++)
                {
                    if (size > 0) { int change = Bits(b, ref bit, size); slope += (signs >> (9 - i) & 1) != 0 ? -change : change; }
                    value += slope;
                    if (n < to.Length) { to[n++] = (byte)(value << 4); to[n++] = (byte)(value >> 4); }
                }
            }
        }

        static int Bits(byte[] b, ref int at, int count)
        {
            int v = 0;
            for (; count > 0; count--, at++) v = v << 1 | b[at >> 3] >> (7 - (at & 7)) & 1;
            return v;
        }

        /// <summary>
        /// The sounds of an Ensoniq instrument, which starts at a position of the file. Its numbers use only a part of each word. A table
        /// gives the place of up to 127 wavesamples; one can play the data of another.
        /// </summary>
        public static List<Sound> Ensoniq(byte[] b, int start)
        {
            const int Table = 132, Header = 0x120;
            List<Sound> l = new List<Sound>();
            if (b.Length < start + Table + 128 * 4) throw Bad("it is too short for an instrument");
            int[] at = new int[128], size = new int[128];
            for (int i = 1; i < 128; i++)
            {
                int p = start + Table + i * 4, place = (b[p + 3] >> 4) << 20 | b[p] << 12 | b[p + 2] << 4 | b[p + 3] & 15;
                if (place == 0) continue;
                if (place > b.Length - start - Header) throw Bad("a part of it is missing: it can be on another disk");
                place += start;
                int bytes = (b[place + 2] << 4 | b[place + 3] >> 4) << 12 | b[place] << 4 | b[place + 1] >> 4;
                if (bytes == 0) break;
                at[i] = place; size[i] = bytes;
            }
            for (int i = 1; i < 128; i++)
            {
                if (at[i] == 0) continue;
                int p = at[i], from = b[p + 34] == 0 ? i : b[p + 34];
                if (from > 127 || at[from] == 0) throw Bad("the data of wavesample " + i + " cannot be found");
                int end = Place(b, p + 248), data = at[from] + Header;
                if (end == 0) continue;
                if (end > (size[from] - Header) / 2 || end > (b.Length - data) / 2) throw Bad("the data of wavesample " + i + " is not complete: a part can be on another disk");
                Sound s = new Sound();
                StringBuilder name = new StringBuilder();
                for (int k = 0; k < 12; k++) { char c = (char)b[p + 10 + k * 2]; name.Append(c >= 32 && c < 127 ? c : ' '); }
                s.Name = i.ToString("00") + " " + name.ToString().Trim();
                s.Data = new byte[end * 2];
                for (int k = 0; k < s.Data.Length; k += 2) { s.Data[k] = b[data + k + 1]; s.Data[k + 1] = b[data + k]; }
                int rate = b[p + 272];
                s.Rate = rate == 0 ? 48000 : rate == 1 ? 44100 : (int)Math.Round(625000.0 / rate);
                if (b[p + 170] < 128) s.Root = b[p + 170];
                int mode = b[p + 238];
                if (mode >= 2 && mode <= 4) { s.LoopStart = Place(b, p + 256); s.LoopEnd = Place(b, p + 264); s.BackAndForth = mode == 3; }
                l.Add(s);
            }
            return l;
        }

        /// <summary>A position in samples, in the high bytes of four words; the last bits are a fraction.</summary>
        static int Place(byte[] b, int at) { return (int)(((uint)b[at] << 24 | (uint)b[at + 2] << 16 | (uint)b[at + 4] << 8 | b[at + 6]) >> 9); }
    }
}
