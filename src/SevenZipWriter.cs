// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace KryoFluxGui
{
    /// <summary>
    /// LZMA2 compressor. The data are divided into blocks that do not depend on each other, so all the processors work.
    /// </summary>
    public sealed class LzmaEncoder
    {
        const int BlockBytes = 1 << 22, HashBits = 16, Depth = 24, MaxMatch = 273, LiteralBits = 4, MaxPacked = 1 << 16, MaxUnpacked = 1 << 21;
        public const byte DictionaryCode = 20; // 4 MB

        static readonly int[] Prices = MakePrices(); // of a bit from its probability, in 1/16 of bit

        static int[] MakePrices()
        {
            int[] p = new int[128];
            for (int i = 0; i < 128; i++) p[i] = (int)Math.Round(-Math.Log((i + 0.5) / 128, 2) * 16);
            return p;
        }

        sealed class Lengths
        {
            public readonly ushort[] Choice = Probs(2), Low = Probs(8), Middle = Probs(8), High = Probs(256);
        }

        static ushort[] Probs(int n) { ushort[] p = new ushort[n]; for (int i = 0; i < n; i++) p[i] = 1024; return p; }

        readonly byte[] input;
        readonly int start, end; // of the block
        readonly int[] head = new int[1 << HashBits], chain;
        readonly MemoryStream output = new MemoryStream();

        // Range coder.
        readonly byte[] chunk = new byte[MaxPacked + 64];
        int count;
        ulong low; uint range; byte cache; int pending;

        // State of the coder.
        ushort[] isMatch, isRep, isRepG0, isRepG1, isRepG2, isRepLong, literals, slots, special, align;
        Lengths matchLengths, repLengths;
        int state;
        readonly int[] reps = new int[4];

        LzmaEncoder(byte[] input, int start, int end)
        {
            this.input = input; this.start = start; this.end = end;
            chain = new int[end - start];
            for (int i = 0; i < head.Length; i++) head[i] = -1;
        }

        public static byte[] Encode(byte[] data)
        {
            int blocks = (data.Length + BlockBytes - 1) / BlockBytes;
            byte[][] parts = new byte[blocks][];
            ParallelOptions o = new ParallelOptions(); o.MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount);
            Parallel.For(0, blocks, o, delegate(int i) { parts[i] = new LzmaEncoder(data, i * BlockBytes, Math.Min(data.Length, (i + 1) * BlockBytes)).Run(); });
            MemoryStream all = new MemoryStream();
            foreach (byte[] p in parts) all.Write(p, 0, p.Length);
            all.WriteByte(0);
            return all.ToArray();
        }

        void ResetState()
        {
            isMatch = Probs(12); isRep = Probs(12); isRepG0 = Probs(12); isRepG1 = Probs(12); isRepG2 = Probs(12); isRepLong = Probs(12);
            literals = Probs(0x300 << LiteralBits); slots = Probs(4 * 64); special = Probs(128); align = Probs(16);
            matchLengths = new Lengths(); repLengths = new Lengths();
            state = 0;
            Array.Clear(reps, 0, 4);
        }

        byte[] Run()
        {
            bool reset = true, properties = true;
            for (int at = start; at < end; )
            {
                if (reset) ResetState();
                int from = at;
                low = 0; range = 0xFFFFFFFF; cache = 0; pending = 1; count = 0;
                while (at < end && at - from < MaxUnpacked - Window - MaxMatch && count + pending < MaxPacked - 4096) at = Step(at);
                for (int i = 0; i < 5; i++) ShiftLow();
                int size = at - from;
                if (count < size)
                {
                    output.WriteByte((byte)((properties ? from == start ? 0xE0 : 0xC0 : reset ? 0xA0 : 0x80) | size - 1 >> 16));
                    output.WriteByte((byte)(size - 1 >> 8)); output.WriteByte((byte)(size - 1));
                    output.WriteByte((byte)(count - 1 >> 8)); output.WriteByte((byte)(count - 1));
                    if (properties) output.WriteByte(LiteralBits);
                    output.Write(chunk, 0, count);
                    properties = reset = false;
                    continue;
                }
                // It cannot be made smaller.
                for (int i = from; i < at; i += MaxPacked)
                {
                    int n = Math.Min(MaxPacked, at - i);
                    output.WriteByte((byte)(i == start ? 1 : 2));
                    output.WriteByte((byte)(n - 1 >> 8)); output.WriteByte((byte)(n - 1));
                    output.Write(input, i, n);
                }
                reset = true;
            }
            return output.ToArray();
        }

        // ------------------------------------------------------------ choice

        static int Price(int probability, int bit) { return Prices[(bit == 0 ? probability : 2048 - probability) >> 4]; }

        static int TreePrice(ushort[] p, int at, int bits, int value)
        {
            int m = 1, sum = 0;
            for (int i = bits - 1; i >= 0; i--) { int b = value >> i & 1; sum += Price(p[at + m], b); m = m << 1 | b; }
            return sum;
        }

        static int LengthPrice(Lengths l, int n)
        {
            n -= 2;
            if (n < 8) return Price(l.Choice[0], 0) + TreePrice(l.Low, 0, 3, n);
            int p = Price(l.Choice[0], 1);
            return n < 16 ? p + Price(l.Choice[1], 0) + TreePrice(l.Middle, 0, 3, n - 8) : p + Price(l.Choice[1], 1) + TreePrice(l.High, 0, 8, n - 16);
        }

        static int Slot(int distance)
        {
            if (distance < 4) return distance;
            int bits = 31;
            while (distance >> bits == 0) bits--;
            return bits << 1 | distance >> bits - 1 & 1;
        }

        int Match(int a, int b, int limit)
        {
            int n = 0;
            while (n < limit && input[a + n] == input[b + n]) n++;
            return n;
        }

        int Hash(int at) { return (int)((uint)(input[at] | input[at + 1] << 8 | input[at + 2] << 16) * 2654435761u >> 32 - HashBits); }

        void Insert(int at)
        {
            if (at + 1 >= end) return;
            pairs[input[at] | input[at + 1] << 8] = at + 1;
            if (at + 2 >= end) return;
            int h = Hash(at);
            chain[at - start] = head[h]; head[h] = at;
        }

        // The cheapest way to every position of a window, found from the first to the last.
        sealed class Node
        {
            public int Price, From, Kind, Distance, State; // Kind: -2 one byte at the last distance, -1 a byte, 0-3 the last distances, 4 a new one
            public readonly int[] Reps = new int[4];
        }

        const int Window = 1024, Long = 64;
        readonly Node[] nodes = MakeNodes();
        readonly int[] lengthPrices = new int[MaxMatch + 1], repPrices = new int[MaxMatch + 1], slotPrices = new int[4 * 64], path = new int[Window + 1];
        readonly int[] pairs = new int[1 << 16];

        static Node[] MakeNodes() { Node[] n = new Node[Window + 1]; for (int i = 0; i <= Window; i++) n[i] = new Node(); return n; }

        void Try(int to, int price, int from, int kind, int distance)
        {
            Node n = nodes[to];
            if (price >= n.Price) return;
            n.Price = price; n.From = from; n.Kind = kind; n.Distance = distance;
        }

        /// <summary>State and last distances after the step that arrives here.</summary>
        void Settle(Node n)
        {
            Node f = nodes[n.From];
            int s = f.State;
            if (n.Kind < 0 || n.Kind == 0) Array.Copy(f.Reps, n.Reps, 4);
            else
            {
                n.Reps[0] = n.Distance;
                for (int i = 1; i < 4; i++) n.Reps[i] = f.Reps[i <= n.Kind ? i - 1 : i];
            }
            n.State = n.Kind == -1 ? (s < 4 ? 0 : s < 10 ? s - 3 : s - 6) : n.Kind == -2 ? (s < 7 ? 9 : 11) : n.Kind == 4 ? (s < 7 ? 7 : 10) : s < 7 ? 8 : 11;
        }

        /// <summary>Encodes the next bytes in the cheapest way and returns the new position.</summary>
        int Step(int at)
        {
            int window = Math.Min(Window, end - at), stop = window, longKind = 0, longLength = 0, longDistance = 0;
            for (int n = 2; n <= MaxMatch; n++) { lengthPrices[n] = LengthPrice(matchLengths, n); repPrices[n] = LengthPrice(repLengths, n); }
            for (int i = 0; i < 4; i++) for (int k = 0; k < 64; k++) slotPrices[i * 64 + k] = TreePrice(slots, i * 64, 6, k) + (k < 4 ? 0 : ((k >> 1) - 1) * 16);
            for (int i = 1; i <= window; i++) nodes[i].Price = int.MaxValue;
            nodes[0].Price = 0; nodes[0].State = state; Array.Copy(reps, nodes[0].Reps, 4);
            for (int i = 0; i < window; i++)
            {
                Node n = nodes[i];
                if (i > 0) Settle(n);
                int here = at + i, limit = window - i, whole = Math.Min(MaxMatch, end - here), s = n.State, match = n.Price + Price(isMatch[s], 1), rep = match + Price(isRep[s], 1);
                int back = here - n.Reps[0] - 1;
                Try(i + 1, n.Price + Price(isMatch[s], 0) + LiteralPrice(here, s >= 7 ? input[back] : -1), i, -1, 0);
                if (back >= start && input[back] == input[here]) Try(i + 1, rep + Price(isRepG0[s], 0) + Price(isRepLong[s], 0), i, -2, n.Reps[0]);
                for (int k = 0; k < 4 && whole >= 2; k++)
                {
                    int from = here - n.Reps[k] - 1;
                    if (from < start || input[from] != input[here]) continue;
                    int length = Match(from, here, whole);
                    if (length < 2) continue;
                    if (length >= Long) { stop = i; longKind = k; longLength = length; longDistance = n.Reps[k]; break; }
                    int p = rep + (k == 0 ? Price(isRepG0[s], 0) + Price(isRepLong[s], 1)
                        : Price(isRepG0[s], 1) + (k == 1 ? Price(isRepG1[s], 0) : Price(isRepG1[s], 1) + Price(isRepG2[s], k - 2)));
                    for (int l = Math.Min(length, limit); l >= 2; l--) Try(i + l, p + repPrices[l], i, k, n.Reps[k]);
                }
                if (longLength > 0) break;
                match += Price(isRep[s], 0);
                int longest = 1;
                if (whole >= 2)
                {
                    int c = pairs[input[here] | input[here + 1] << 8] - 1;
                    if (c >= start)
                    {
                        longest = 2;
                        int d = here - c - 1;
                        if (limit >= 2) Try(i + 2, match + lengthPrices[2] + slotPrices[Slot(d)], i, 4, d);
                    }
                }
                if (whole >= 3 && longest == 2)
                    for (int c = head[Hash(here)], tries = Depth; c >= start && tries > 0 && longest < whole; c = chain[c - start], tries--)
                    {
                        if (input[c + longest] != input[here + longest]) continue;
                        int length = Match(c, here, whole);
                        if (length <= longest) continue;
                        int d = here - c - 1, slot = Slot(d);
                        if (length >= Long) { stop = i; longKind = 4; longLength = length; longDistance = d; break; }
                        for (int l = longest + 1; l <= length && l <= limit; l++) Try(i + l, match + lengthPrices[l] + slotPrices[Math.Min(l - 2, 3) * 64 + slot], i, 4, d);
                        longest = length;
                    }
                if (longLength > 0) break;
                Insert(here);
            }
            int steps = 0;
            for (int i = stop; i > 0; i = nodes[i].From) path[steps++] = i;
            while (steps > 0)
            {
                Node n = nodes[path[--steps]];
                Put(at + n.From, n.Kind, path[steps] - n.From, n.Distance);
            }
            at += stop;
            if (longLength > 0)
            {
                Put(at, longKind, longLength, longDistance);
                for (int i = 0; i < longLength; i++) Insert(at + i);
                at += longLength;
            }
            return at;
        }

        int LiteralPrice(int at, int other)
        {
            int value = input[at], table = 0x300 * ((at > start ? input[at - 1] : 0) >> 8 - LiteralBits), m = 1, price = 0;
            for (int i = 7; i >= 0; i--)
            {
                int b = value >> i & 1, o = other >> i & 1;
                price += Price(literals[table + m + (other >= 0 ? 1 + o << 8 : 0)], b);
                if (o != b) other = -1;
                m = m << 1 | b;
            }
            return price;
        }

        /// <summary>Encodes a byte or a match.</summary>
        void Put(int at, int kind, int length, int distance)
        {
            if (kind == -1) { Literal(at); return; }
            Bit(isMatch, state, 1);
            if (kind == 4)
            {
                Bit(isRep, state, 0);
                Length(matchLengths, length);
                int slot = Slot(distance);
                Tree(slots, Math.Min(length - 2, 3) * 64, 6, slot);
                if (slot >= 4)
                {
                    int bits = (slot >> 1) - 1, rest = distance - ((2 | slot & 1) << bits);
                    if (slot < 14) Reverse(special, ((2 | slot & 1) << bits) - slot, bits, rest);
                    else { Direct(rest >> 4, bits - 4); Reverse(align, 0, 4, rest & 15); }
                }
                reps[3] = reps[2]; reps[2] = reps[1]; reps[1] = reps[0]; reps[0] = distance;
                state = state < 7 ? 7 : 10;
                return;
            }
            Bit(isRep, state, 1);
            Bit(isRepG0, state, kind <= 0 ? 0 : 1);
            if (kind <= 0) Bit(isRepLong, state, kind == 0 ? 1 : 0);
            else { Bit(isRepG1, state, kind == 1 ? 0 : 1); if (kind > 1) Bit(isRepG2, state, kind - 2); }
            for (int i = kind; i > 0; i--) reps[i] = reps[i - 1];
            reps[0] = distance;
            if (kind >= 0) Length(repLengths, length);
            state = kind == -2 ? (state < 7 ? 9 : 11) : state < 7 ? 8 : 11;
        }

        void Literal(int at)
        {
            int value = input[at], table = 0x300 * ((at > start ? input[at - 1] : 0) >> 8 - LiteralBits), m = 1, other = state >= 7 ? input[at - reps[0] - 1] : -1;
            Bit(isMatch, state, 0);
            for (int i = 7; i >= 0; i--)
            {
                int b = value >> i & 1, o = other >> i & 1;
                Bit(literals, table + m + (other >= 0 ? 1 + o << 8 : 0), b);
                if (o != b) other = -1;
                m = m << 1 | b;
            }
            state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
        }

        // ------------------------------------------------------------ range coder

        void Bit(ushort[] p, int i, int bit)
        {
            uint bound = (range >> 11) * p[i];
            if (bit == 0) { range = bound; p[i] += (ushort)(2048 - p[i] >> 5); }
            else { low += bound; range -= bound; p[i] -= (ushort)(p[i] >> 5); }
            if (range < 1 << 24) { range <<= 8; ShiftLow(); }
        }

        void Direct(int value, int bits)
        {
            for (int i = bits - 1; i >= 0; i--)
            {
                range >>= 1;
                if ((value >> i & 1) != 0) low += range;
                if (range < 1 << 24) { range <<= 8; ShiftLow(); }
            }
        }

        void Tree(ushort[] p, int at, int bits, int value)
        {
            for (int i = bits - 1, m = 1; i >= 0; i--) { int b = value >> i & 1; Bit(p, at + m, b); m = m << 1 | b; }
        }

        void Reverse(ushort[] p, int at, int bits, int value)
        {
            for (int i = 0, m = 1; i < bits; i++) { int b = value >> i & 1; Bit(p, at + m, b); m = m << 1 | b; }
        }

        void Length(Lengths l, int n)
        {
            n -= 2;
            if (n < 8) { Bit(l.Choice, 0, 0); Tree(l.Low, 0, 3, n); return; }
            Bit(l.Choice, 0, 1);
            if (n < 16) { Bit(l.Choice, 1, 0); Tree(l.Middle, 0, 3, n - 8); }
            else { Bit(l.Choice, 1, 1); Tree(l.High, 0, 8, n - 16); }
        }

        void ShiftLow()
        {
            if (low < 0xFF000000 || low > 0xFFFFFFFF)
            {
                byte carry = (byte)(low >> 32);
                for (byte b = cache; pending > 0; pending--, b = 0xFF) chunk[count++] = (byte)(b + carry);
                cache = (byte)(low >> 24);
            }
            pending++;
            low = (low & 0xFFFFFF) << 8;
        }
    }

    /// <summary>Makes 7z archives, compressed as one block.</summary>
    public static class SevenZipWriter
    {
        /// <summary>Puts a folder with everything in it into a new archive, under its own name.</summary>
        public static void Pack(string folder, string archive)
        {
            string root = Path.GetFileName(folder);
            List<string> names = new List<string>(), files = new List<string>();
            List<DateTime> times = new List<DateTime>();
            List<bool> folders = new List<bool>();
            MemoryStream data = new MemoryStream();
            List<int> sizes = new List<int>(); List<uint> sums = new List<uint>();
            names.Add(root); folders.Add(true); times.Add(Directory.GetLastWriteTimeUtc(folder));
            string[] below = Directory.GetDirectories(folder, "*", SearchOption.AllDirectories), all = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
            Array.Sort(below, StringComparer.OrdinalIgnoreCase); Array.Sort(all, StringComparer.OrdinalIgnoreCase);
            foreach (string d in below) { names.Add(root + d.Substring(folder.Length).Replace('\\', '/')); folders.Add(true); times.Add(Directory.GetLastWriteTimeUtc(d)); }
            foreach (string f in all)
            {
                byte[] b = File.ReadAllBytes(f);
                names.Add(root + f.Substring(folder.Length).Replace('\\', '/')); folders.Add(false); times.Add(File.GetLastWriteTimeUtc(f));
                sizes.Add(b.Length); sums.Add(Archive.Crc32(b, 0, b.Length));
                data.Write(b, 0, b.Length);
            }
            byte[] packed = LzmaEncoder.Encode(data.ToArray()), header = Header(packed.Length, (int)data.Length, names, folders, times, sizes, sums);
            byte[] first = new byte[32];
            new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4 }.CopyTo(first, 0);
            BitConverter.GetBytes((long)packed.Length).CopyTo(first, 12);
            BitConverter.GetBytes((long)header.Length).CopyTo(first, 20);
            BitConverter.GetBytes(Archive.Crc32(header, 0, header.Length)).CopyTo(first, 28);
            BitConverter.GetBytes(Archive.Crc32(first, 12, 20)).CopyTo(first, 8);
            using (FileStream s = new FileStream(archive, FileMode.Create, FileAccess.Write))
            {
                s.Write(first, 0, 32); s.Write(packed, 0, packed.Length); s.Write(header, 0, header.Length);
            }
        }

        static byte[] Header(int packed, int unpacked, List<string> names, List<bool> folders, List<DateTime> times, List<int> sizes, List<uint> sums)
        {
            MemoryStream h = new MemoryStream();
            List<int> full = sizes.FindAll(delegate(int s) { return s > 0; });
            Put(h, 1);
            if (full.Count > 0)
            {
                Put(h, 4);
                Put(h, 6); Number(h, 0); Number(h, 1); Put(h, 9); Number(h, packed); Put(h, 0);
                Put(h, 7, 11); Number(h, 1); Put(h, 0, 1, 0x21, 0x21, 1, LzmaEncoder.DictionaryCode, 12); Number(h, unpacked); Put(h, 0);
                Put(h, 8, 13); Number(h, full.Count);
                if (full.Count > 1) { Put(h, 9); for (int i = 0; i < full.Count - 1; i++) Number(h, full[i]); }
                Put(h, 10, 1);
                for (int i = 0; i < sizes.Count; i++) if (sizes[i] > 0) h.Write(BitConverter.GetBytes(sums[i]), 0, 4);
                Put(h, 0, 0);
            }
            Put(h, 5); Number(h, names.Count);
            List<bool> empty = new List<bool>(), emptyFiles = new List<bool>();
            for (int i = 0, f = 0; i < names.Count; i++)
            {
                bool e = folders[i] || sizes[f] == 0;
                if (!folders[i]) f++;
                empty.Add(e);
                if (e) emptyFiles.Add(!folders[i]);
            }
            Property(h, 14, Bits(empty));
            if (emptyFiles.Contains(true)) Property(h, 15, Bits(emptyFiles));
            MemoryStream p = new MemoryStream();
            p.WriteByte(0);
            foreach (string n in names) { byte[] b = Encoding.Unicode.GetBytes(n + "\0"); p.Write(b, 0, b.Length); }
            Property(h, 17, p.ToArray());
            p = new MemoryStream(); Put(p, 1, 0);
            foreach (DateTime t in times) p.Write(BitConverter.GetBytes(t.ToFileTimeUtc()), 0, 8);
            Property(h, 20, p.ToArray());
            p = new MemoryStream(); Put(p, 1, 0);
            foreach (bool d in folders) p.Write(BitConverter.GetBytes(d ? 0x10 : 0x20), 0, 4);
            Property(h, 21, p.ToArray());
            Put(h, 0, 0);
            return h.ToArray();
        }

        static void Put(Stream s, params byte[] b) { s.Write(b, 0, b.Length); }

        static void Property(Stream s, byte id, byte[] b) { s.WriteByte(id); Number(s, b.Length); s.Write(b, 0, b.Length); }

        static byte[] Bits(List<bool> l)
        {
            byte[] b = new byte[(l.Count + 7) / 8];
            for (int i = 0; i < l.Count; i++) if (l[i]) b[i / 8] |= (byte)(0x80 >> i % 8);
            return b;
        }

        /// <summary>The first byte tells with its high bits how many others follow.</summary>
        static void Number(Stream s, int v)
        {
            int extra = 0;
            while (extra < 4 && v >> 7 + 7 * extra != 0) extra++;
            s.WriteByte((byte)(0xFF00 >> extra | (extra < 4 ? v >> 8 * extra : 0)));
            for (int i = 0; i < extra; i++) s.WriteByte((byte)(v >> 8 * i));
        }

        /// <summary>Reads the archive again and compares it with the folder. False when anything differs.</summary>
        public static bool Matches(string folder, string archive)
        {
            Dictionary<string, byte[]> inside = Archive.ReadAll(File.ReadAllBytes(archive));
            string root = Path.GetFileName(folder);
            foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            {
                byte[] a = File.ReadAllBytes(f), b;
                if (a.Length == 0) continue; // only the name is stored
                if (!inside.TryGetValue(root + f.Substring(folder.Length).Replace('\\', '/'), out b) || a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            }
            return true;
        }
    }
}
