// Copyright (c) 2026 Giuseppe Papa

using System;
using System.IO;

namespace KryoFluxGui
{
    /// <summary>LZMA and LZMA2 decoder, for 7z archives. The whole output is kept in memory and is its own dictionary.</summary>
    public sealed class Lzma
    {
        /// <summary>Decoder of match lengths.</summary>
        sealed class Lengths
        {
            readonly ushort[] choice = Probs(2), low = Probs(16 << 3), mid = Probs(16 << 3), high = Probs(256);

            public int Decode(Lzma d, int posState)
            {
                if (d.Bit(choice, 0) == 0) return d.Tree(low, posState << 3, 3);
                if (d.Bit(choice, 1) == 0) return 8 + d.Tree(mid, posState << 3, 3);
                return 16 + d.Tree(high, 0, 8);
            }
        }

        readonly byte[] input, output;
        readonly int end;
        int at, position, start; // start: where the dictionary begins
        uint range, code;
        int lc, lp, pb, state, rep0, rep1, rep2, rep3;
        ushort[] isMatch, isRep, isRep0, isRep0Long, isRep1, isRep2, slots, special, align, literals;
        Lengths matchLengths, repLengths;

        Lzma(byte[] input, int offset, int count, int size) { this.input = input; at = offset; end = offset + count; output = new byte[size]; }

        static ushort[] Probs(int n)
        {
            ushort[] p = new ushort[n];
            for (int i = 0; i < n; i++) p[i] = 1024;
            return p;
        }

        /// <summary>properties: the 5 bytes of the 7z coder.</summary>
        public static byte[] Decode(byte[] input, int offset, int count, byte[] properties, int size)
        {
            if (properties.Length < 5) throw new InvalidDataException("Wrong LZMA properties");
            Lzma d = new Lzma(input, offset, count, size);
            d.SetProperties(properties[0]);
            d.ResetState();
            d.StartRange();
            d.Run(size);
            return d.output;
        }

        public static byte[] Decode2(byte[] input, int offset, int count, int size)
        {
            Lzma d = new Lzma(input, offset, count, size);
            while (true)
            {
                int control = d.Next();
                if (control == 0) break;
                if (control < 0x80)
                {
                    if (control > 2) throw new InvalidDataException("Damaged LZMA2 data");
                    if (control == 1) d.start = d.position;
                    int n = (d.Next() << 8 | d.Next()) + 1;
                    if (n > d.end - d.at || n > size - d.position) throw new InvalidDataException("Damaged LZMA2 data");
                    Array.Copy(input, d.at, d.output, d.position, n);
                    d.at += n; d.position += n;
                    continue;
                }
                int unpacked = ((control & 0x1F) << 16 | d.Next() << 8 | d.Next()) + 1, packed = (d.Next() << 8 | d.Next()) + 1, reset = control >> 5 & 3;
                if (reset == 3) d.start = d.position;
                if (reset >= 2) d.SetProperties(d.Next());
                if (d.isMatch == null && reset == 0) throw new InvalidDataException("Damaged LZMA2 data");
                if (reset >= 1) d.ResetState();
                int next = d.at + packed;
                d.StartRange();
                d.Run(d.position + unpacked);
                d.at = next;
            }
            if (d.position != size) throw new InvalidDataException("Incomplete LZMA2 data");
            return d.output;
        }

        int Next()
        {
            if (at >= end) throw new InvalidDataException("The compressed data ends too early");
            return input[at++];
        }

        void SetProperties(int v)
        {
            if (v >= 225) throw new InvalidDataException("Wrong LZMA properties");
            lc = v % 9; v /= 9; lp = v % 5; pb = v / 5;
        }

        void ResetState()
        {
            state = rep0 = rep1 = rep2 = rep3 = 0;
            isMatch = Probs(12 << 4); isRep = Probs(12); isRep0 = Probs(12); isRep0Long = Probs(12 << 4); isRep1 = Probs(12); isRep2 = Probs(12);
            slots = Probs(4 << 6); special = Probs(128); align = Probs(16); literals = Probs(0x300 << lc + lp);
            matchLengths = new Lengths(); repLengths = new Lengths();
        }

        void StartRange()
        {
            Next();
            range = 0xFFFFFFFF; code = 0;
            for (int i = 0; i < 4; i++) code = code << 8 | (uint)Next();
        }

        void Normalize()
        {
            if (range < 1 << 24) { range <<= 8; code = code << 8 | (uint)Next(); }
        }

        int Bit(ushort[] p, int i)
        {
            Normalize();
            uint bound = (range >> 11) * p[i];
            if (code < bound) { range = bound; p[i] += (ushort)(2048 - p[i] >> 5); return 0; }
            range -= bound; code -= bound; p[i] -= (ushort)(p[i] >> 5);
            return 1;
        }

        int Tree(ushort[] p, int offset, int bits)
        {
            int m = 1;
            for (int i = 0; i < bits; i++) m = m << 1 | Bit(p, offset + m);
            return m - (1 << bits);
        }

        int ReverseTree(ushort[] p, int offset, int bits)
        {
            int m = 1, v = 0;
            for (int i = 0; i < bits; i++) { int b = Bit(p, offset + m); m = m << 1 | b; v |= b << i; }
            return v;
        }

        int Direct(int bits)
        {
            int v = 0;
            for (; bits > 0; bits--)
            {
                Normalize();
                range >>= 1;
                if (code >= range) { code -= range; v = v << 1 | 1; } else v <<= 1;
            }
            return v;
        }

        /// <summary>Decodes until the output reaches limit.</summary>
        void Run(int limit)
        {
            if (limit > output.Length) throw new InvalidDataException("Damaged LZMA data");
            while (position < limit)
            {
                int posState = position - start & (1 << pb) - 1, length;
                if (Bit(isMatch, (state << 4) + posState) == 0) { Literal(); continue; }
                if (Bit(isRep, state) == 0)
                {
                    rep3 = rep2; rep2 = rep1; rep1 = rep0;
                    length = 2 + matchLengths.Decode(this, posState);
                    state = state < 7 ? 7 : 10;
                    int slot = Tree(slots, Math.Min(length - 2, 3) << 6, 6);
                    if (slot < 4) rep0 = slot;
                    else
                    {
                        int bits = (slot >> 1) - 1;
                        rep0 = (2 | slot & 1) << bits;
                        if (slot < 14) rep0 += ReverseTree(special, rep0 - slot, bits);
                        else { rep0 += Direct(bits - 4) << 4; rep0 += ReverseTree(align, 0, 4); }
                    }
                    if (rep0 == -1) throw new InvalidDataException("The compressed data ends too early");
                }
                else
                {
                    if (Bit(isRep0, state) == 0)
                    {
                        if (Bit(isRep0Long, (state << 4) + posState) == 0)
                        {
                            state = state < 7 ? 9 : 11;
                            Copy(1, limit);
                            continue;
                        }
                    }
                    else
                    {
                        int distance;
                        if (Bit(isRep1, state) == 0) distance = rep1;
                        else
                        {
                            if (Bit(isRep2, state) == 0) distance = rep2; else { distance = rep3; rep3 = rep2; }
                            rep2 = rep1;
                        }
                        rep1 = rep0; rep0 = distance;
                    }
                    length = 2 + repLengths.Decode(this, posState);
                    state = state < 7 ? 8 : 11;
                }
                Copy(length, limit);
            }
        }

        void Copy(int length, int limit)
        {
            if (rep0 < 0 || rep0 >= position - start || length > limit - position) throw new InvalidDataException("Damaged LZMA data");
            for (; length > 0; length--, position++) output[position] = output[position - rep0 - 1];
        }

        void Literal()
        {
            int here = position - start, previous = here > 0 ? output[position - 1] : 0;
            int p = 0x300 * (((here & (1 << lp) - 1) << lc) + (previous >> 8 - lc)), m = 1;
            if (state >= 7)
            {
                if (rep0 < 0 || rep0 >= here) throw new InvalidDataException("Damaged LZMA data");
                int match = output[position - rep0 - 1];
                while (m < 0x100)
                {
                    int expected = match >> 7 & 1; match <<= 1;
                    int b = Bit(literals, p + (1 + expected << 8) + m);
                    m = m << 1 | b;
                    if (b != expected) break;
                }
            }
            while (m < 0x100) m = m << 1 | Bit(literals, p + m);
            output[position++] = (byte)m;
            state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
        }
    }
}
