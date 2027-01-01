using System;
using System.IO;

namespace KryoFluxGui
{
    /// <summary>
    /// The usual compression of StuffIt 5: sorted blocks (Burrows-Wheeler), the most recent bytes first, and an arithmetic coder whose
    /// frequencies follow the data. Runs of four equal bytes are followed by a count, and a CRC-32 comes at the end.
    /// </summary>
    sealed class Arsenic
    {
        /// <summary>The frequencies of a group of values.</summary>
        sealed class Model
        {
            public readonly int First, Step, Limit;
            public readonly int[] Count;
            public int Total;

            public Model(int first, int last, int step, int limit) { First = first; Step = step; Limit = limit; Count = new int[last - first + 1]; Reset(); }

            public void Reset()
            {
                for (int i = 0; i < Count.Length; i++) Count[i] = Step;
                Total = Step * Count.Length;
            }

            public void Add(int i)
            {
                Count[i] += Step; Total += Step;
                if (Total <= Limit) return;
                Total = 0;
                for (int k = 0; k < Count.Length; k++) Total += Count[k] = Count[k] + 1 >> 1;
            }
        }

        const int Half = 1 << 24, End = 10;
        readonly byte[] b;
        int p, range = Half * 2, code; // p is in bits
        readonly Model header = new Model(0, 1, 1, 256), selector = new Model(0, End, 8, 1024);
        readonly Model[] groups = { new Model(2, 3, 8, 1024), new Model(4, 7, 4, 1024), new Model(8, 15, 4, 1024), new Model(16, 31, 4, 1024),
            new Model(32, 63, 2, 1024), new Model(64, 127, 2, 1024), new Model(128, 255, 1, 1024) };

        public Arsenic(byte[] b)
        {
            this.b = b;
            for (int i = 0; i < 26; i++) code = code << 1 | Bit();
        }

        int Bit()
        {
            if (p >= b.Length * 8 + 64) throw new InvalidDataException("The compressed data ends too early");
            int v = p < b.Length * 8 ? b[p >> 3] >> 7 - (p & 7) & 1 : 0;
            p++;
            return v;
        }

        int Next(Model m)
        {
            int unit = range / m.Total, wanted = code / unit, below = 0, i = 0;
            while (i < m.Count.Length - 1 && below + m.Count[i] <= wanted) below += m.Count[i++];
            code -= unit * below;
            range = below + m.Count[i] == m.Total ? range - unit * below : m.Count[i] * unit;
            while (range <= Half) { range <<= 1; code = code << 1 | Bit(); }
            m.Add(i);
            return m.First + i;
        }

        int Number(int bits)
        {
            int v = 0;
            for (int i = 0; i < bits; i++) v |= Next(header) << i;
            return v;
        }

        public byte[] Decode(int size)
        {
            if (Number(8) != 'A' || Number(8) != 's') throw new InvalidDataException("Damaged StuffIt data");
            int bits = Number(4) + 9;
            byte[] block = new byte[1 << bits], recent = new byte[256], o = new byte[size];
            int[] next = new int[1 << bits];
            int n = 0, last = 0, equal = 0;
            uint crc = 0;
            bool ended = Next(header) != 0;
            while (!ended)
            {
                if (Next(header) != 0) throw new NotSupportedException("Unsupported variant of the StuffIt compression: extract the image first.");
                int at = Number(bits), count = Read(block, recent);
                if (Next(header) != 0) { crc = (uint)Number(32); ended = true; }
                if (count == 0) continue;
                if (at >= count) throw new InvalidDataException("Damaged StuffIt data");
                // Undoes the sorting: every byte leads to the one after it.
                int[] place = new int[256];
                for (int i = 0; i < count; i++) place[block[i]]++;
                for (int v = 0, sum = 0; v < 256; v++) { int c = place[v]; place[v] = sum; sum += c; }
                for (int i = 0; i < count; i++) next[place[block[i]]++] = i;
                for (int i = 0; i < count; i++)
                {
                    at = next[at];
                    int v = block[at], times = 1;
                    if (equal == 4) { times = v; v = last; equal = 0; }
                    else if (v == last) equal++;
                    else { last = v; equal = 1; }
                    if (times > size - n) throw new InvalidDataException("Damaged StuffIt data");
                    while (times-- > 0) o[n++] = (byte)v;
                }
            }
            if (n != size || Archive.Crc32(o, 0, n) != crc) throw new InvalidDataException("Wrong checksum: the archive is damaged.");
            return o;
        }

        /// <summary>The sorted bytes of a block. The values 0 and 1 are the digits of a number of times the most recent byte is repeated.</summary>
        int Read(byte[] block, byte[] recent)
        {
            for (int i = 0; i < 256; i++) recent[i] = (byte)i;
            int n = 0;
            for (int s = Next(selector); s != End; )
            {
                if (s < 2)
                {
                    int times = 0;
                    for (int digit = 1; s < 2; digit *= 2, s = Next(selector))
                    {
                        times += digit * (s + 1);
                        if (times > block.Length - n) throw new InvalidDataException("Damaged StuffIt data");
                    }
                    while (times-- > 0) block[n++] = recent[0];
                    continue;
                }
                int k = s == 2 ? 1 : Next(groups[s - 3]);
                byte v = recent[k];
                Array.Copy(recent, 0, recent, 1, k);
                recent[0] = v;
                if (n == block.Length) throw new InvalidDataException("Damaged StuffIt data");
                block[n++] = v;
                s = Next(selector);
            }
            selector.Reset();
            foreach (Model m in groups) m.Reset();
            return n;
        }
    }
}
