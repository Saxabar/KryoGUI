// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// IMD (ImageDisk) images, used for CP/M and other old computers: a comment, then every track with its rate, the numbers
    /// of its sectors and their data. Read into the same description of the sectors as a D88.
    /// </summary>
    public static class Imd
    {
        const byte EndOfComment = 0x1A;
        const int SizeTable = 0xFF;

        public static bool Is(byte[] b) { return b.Length > 16 && Encoding.ASCII.GetString(b, 0, 4) == "IMD "; }

        public static D88 Parse(byte[] b)
        {
            int at = Array.IndexOf(b, EndOfComment);
            if (!Is(b) || at < 0) throw new InvalidDataException("This is not an IMD image.");
            D88 d = new D88();
            d.Kind = "IMD";
            // The first line has only the version and the date.
            string text = Encoding.GetEncoding(437).GetString(b, 0, at);
            d.Name = D88.Title(text.Substring(text.IndexOf('\n') + 1));
            at++;
            int high = 0;
            Reader r = new Reader(b, at, "IMD");
            while (!r.End)
            {
                int mode = r.Byte(), c = r.Byte(), head = r.Byte(), count = r.Byte(), code = r.Byte(), h = head & 0x3F;
                r.Track = c + "." + h;
                if (mode > 5 || c > 100 || h > 1 || code > 6 && code != SizeTable) throw r.Damaged();
                byte[] numbers = r.Bytes(count), cylinders = (head & 0x80) != 0 ? r.Bytes(count) : null, heads = (head & 0x40) != 0 ? r.Bytes(count) : null;
                byte[] sizes = code == SizeTable ? r.Bytes(count * 2) : null;
                List<Sector> l = new List<Sector>();
                for (int i = 0; i < count; i++)
                {
                    int n = code;
                    if (sizes != null) for (n = 0; n < 7 && 128 << n != (sizes[i * 2] | sizes[i * 2 + 1] << 8); n++) { }
                    int kind = r.Byte();
                    if (n > 6 || kind > 8) throw r.Damaged();
                    Sector s = new Sector();
                    s.C = cylinders == null ? c : cylinders[i]; s.H = heads == null ? h : heads[i]; s.R = numbers[i]; s.N = n;
                    s.HeaderOk = true; s.Revolution = 1;
                    if (kind > 0)
                    {
                        kind--;
                        s.Data = (kind & 1) == 0 ? r.Bytes(128 << n) : D88.Filled(128 << n, (byte)r.Byte());
                        s.Deleted = (kind & 2) != 0; s.DataOk = (kind & 4) == 0;
                    }
                    l.Add(s);
                }
                if (count == 0) continue;
                int key = c * 2 + h;
                d.Tracks[key] = l;
                if (mode < 3) d.Single.Add(key); else d.Single.Remove(key);
                high += mode % 3 == 0 ? 1 : -1;
            }
            d.Media = high > 0 ? 0x20 : 0;
            return d;
        }

        /// <summary>Creates an image. Sectors with a wrong header have no place in it.</summary>
        public static byte[] Build(D88 d, string comment, out string msg)
        {
            int count = 0, damaged = 0;
            MemoryStream m = new MemoryStream();
            byte[] head = Encoding.ASCII.GetBytes("IMD 1.18: " + DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "\r\n" + Ascii(comment) + "\r\n");
            m.Write(head, 0, head.Length);
            m.WriteByte(EndOfComment);
            foreach (KeyValuePair<int, List<Sector>> t in d.Tracks)
            {
                List<Sector> l = t.Value.FindAll(delegate(Sector s) { return s.HeaderOk && s.N < 7; });
                if (l.Count == 0 || l.Count > 255) continue;
                bool cylinders = false, heads = false, sizes = false;
                if (l.Exists(delegate(Sector s) { return s.N > 7; })) throw new InvalidDataException(string.Format("Track {0}.{1} has sectors that an IMD image cannot hold.", t.Key / 2, t.Key % 2));
                foreach (Sector s in l) { cylinders |= s.C != t.Key / 2; heads |= s.H != t.Key % 2; sizes |= s.N != l[0].N; }
                m.WriteByte((byte)((d.HighDensity ? 0 : 2) + (d.Single.Contains(t.Key) ? 0 : 3)));
                m.WriteByte((byte)(t.Key / 2));
                m.WriteByte((byte)(t.Key % 2 | (cylinders ? 0x80 : 0) | (heads ? 0x40 : 0)));
                m.WriteByte((byte)l.Count);
                m.WriteByte((byte)(sizes ? SizeTable : l[0].N));
                foreach (Sector s in l) m.WriteByte((byte)s.R);
                if (cylinders) foreach (Sector s in l) m.WriteByte((byte)s.C);
                if (heads) foreach (Sector s in l) m.WriteByte((byte)s.H);
                if (sizes) foreach (Sector s in l) { m.WriteByte((byte)(128 << s.N)); m.WriteByte((byte)(128 << s.N >> 8)); }
                foreach (Sector s in l)
                {
                    count++;
                    if (!s.DataOk) damaged++;
                    if (s.Data == null) { m.WriteByte(0); continue; }
                    bool same = Array.TrueForAll(s.Data, delegate(byte x) { return x == s.Data[0]; });
                    m.WriteByte((byte)(1 + (same ? 1 : 0) + (s.Deleted ? 2 : 0) + (s.DataOk ? 0 : 4)));
                    if (same) m.WriteByte(s.Data[0]); else m.Write(s.Data, 0, s.Data.Length);
                }
            }
            msg = string.Format("IMD image created: {0} tracks, {1} sectors.", d.Tracks.Count, count);
            if (damaged > 0) msg += Environment.NewLine + string.Format("Damaged sectors, marked as such in the image: {0}", damaged);
            return m.ToArray();
        }

        static string Ascii(string s)
        {
            StringBuilder r = new StringBuilder();
            foreach (char c in s) r.Append(c >= ' ' && c < 127 ? c : '_');
            return r.ToString();
        }
    }

    /// <summary>
    /// TD0 (Teledisk) images. Those that begin with "td" are compressed: an LZSS with a window of 4096 bytes, whose codes
    /// are written with a Huffman tree that changes after every one of them.
    /// </summary>
    public static class Td0
    {
        const int HeaderBytes = 12, LastTrack = 0xFF;
        const int Repeated = 1, BadCrc = 2, Deleted = 4, NotUsed = 0x10, NoData = 0x20, NoHeader = 0x40; // flags of a sector
        const byte DosFill = 0xF6;

        public static bool Is(byte[] b)
        {
            return b.Length > HeaderBytes && (b[0] == 'T' && b[1] == 'D' || b[0] == 't' && b[1] == 'd') && Crc(b, 0, 10, 0) == BitConverter.ToUInt16(b, 10);
        }

        static ushort Crc(byte[] b, int at, int count, ushort crc)
        {
            for (int i = 0; i < count; i++)
            {
                crc ^= (ushort)(b[at + i] << 8);
                for (int k = 0; k < 8; k++) crc = (ushort)(crc << 1 ^ ((crc & 0x8000) != 0 ? 0xA097 : 0));
            }
            return crc;
        }

        public static D88 Parse(byte[] b)
        {
            if (!Is(b)) throw new InvalidDataException("This is not a TD0 image, or its header is damaged.");
            if (b[2] != 0) throw new InvalidDataException("This is not the first file of a TD0 image that was split in more parts.");
            byte[] body;
            if (b[0] == 't')
            {
                body = new Unpacker(b, HeaderBytes).Unpack();
                // The first versions had another compression.
                try { return Parse(b, body); }
                catch (InvalidDataException) { if (b[4] < 20) throw new InvalidDataException("This TD0 image is damaged, or has the compression of the first versions of Teledisk, which is not supported."); throw; }
            }
            body = new byte[b.Length - HeaderBytes];
            Array.Copy(b, HeaderBytes, body, 0, body.Length);
            return Parse(b, body);
        }

        static D88 Parse(byte[] head12, byte[] body)
        {
            int rate = head12[5] & 0x7F;
            bool allFm = (head12[5] & 0x80) != 0, comment = (head12[7] & 0x80) != 0;
            D88 d = new D88();
            d.Kind = "TD0"; d.Media = rate == 2 ? 0x20 : 0;
            Reader r = new Reader(body, 0, "TD0");
            if (comment)
            {
                r.Word();
                int length = r.Word(); r.Bytes(6);
                d.Name = D88.Title(Encoding.GetEncoding(437).GetString(r.Bytes(length)));
            }
            while (true)
            {
                int count = r.Byte();
                if (count == LastTrack) break;
                int c = r.Byte(), head = r.Byte(), h = head & 0x7F, check = r.Byte();
                r.Track = c + "." + h;
                if ((byte)Crc(new byte[] { (byte)count, (byte)c, (byte)head }, 0, 3, 0) != check || c > 100 || h > 1) throw r.Damaged();
                List<Sector> l = new List<Sector>();
                for (int i = 0; i < count; i++)
                {
                    Sector s = new Sector();
                    s.C = r.Byte(); s.H = r.Byte(); s.R = r.Byte(); s.N = r.Byte();
                    int flags = r.Byte(); check = r.Byte();
                    s.HeaderOk = true; s.Revolution = 1;
                    if ((flags & (NotUsed | NoData)) == 0)
                    {
                        if (s.N > 6) throw r.Damaged();
                        int length = r.Word();
                        if (length < 1) throw r.Damaged();
                        // Programs do not agree on the length of the repeated pieces: the checksum tells the right one.
                        byte[] coded = r.Bytes(length);
                        s.Data = Decode(coded, 128 << s.N, false);
                        if (s.Data == null || (byte)Crc(s.Data, 0, s.Data.Length, 0) != check) s.Data = Decode(coded, 128 << s.N, true);
                        bool whole = s.Data != null && (byte)Crc(s.Data, 0, s.Data.Length, 0) == check;
                        if (!whole)
                        {
                            // Only this sector is lost, because the length tells where the next one begins.
                            if (s.Data == null) s.Data = Decode(coded, 128 << s.N, false) ?? D88.Filled(128 << s.N, DosFill);
                            d.Broken++;
                        }
                        s.DataOk = whole && (flags & BadCrc) == 0; s.Deleted = (flags & Deleted) != 0;
                    }
                    else if ((flags & NotUsed) != 0 && s.N <= 6)
                    {
                        // DOS did not use this sector, so its data was left out.
                        s.Data = D88.Filled(128 << s.N, DosFill); s.DataOk = true; d.Unused++;
                    }
                    if ((flags & NoHeader) != 0) { d.Nameless++; continue; }
                    // The track was read for more than a revolution. Not every image has the flag that tells it.
                    if (l.Exists(delegate(Sector o) { return o.Key == s.Key && ((flags & Repeated) != 0 && (o.DataOk || !s.DataOk) || Same(o, s)); })) continue;
                    l.Add(s);
                }
                if (l.Count == 0) continue;
                int key = c * 2 + h;
                d.Tracks[key] = l;
                if (allFm || (head & 0x80) != 0) d.Single.Add(key); else d.Single.Remove(key);
            }
            return d;
        }

        static bool Same(Sector a, Sector b)
        {
            if (a.DataOk != b.DataOk || a.Deleted != b.Deleted || a.Data == null || b.Data == null) return a.Data == b.Data;
            for (int i = 0; i < a.Data.Length; i++) if (a.Data[i] != b.Data[i]) return false;
            return true;
        }

        /// <summary>The data of a sector: as it is, a pair of bytes repeated, or pieces of both kinds. Null when it is damaged.</summary>
        static byte[] Decode(byte[] b, int size, bool powers)
        {
            byte[] r = new byte[size];
            int o = 0, p = 1;
            if (b[0] == 0)
            {
                if (b.Length - 1 != size) return null;
                Array.Copy(b, 1, r, 0, size);
                return r;
            }
            if (b[0] > 2) return null;
            while (p < b.Length)
            {
                int length, times, from;
                if (b[0] == 1)
                {
                    if (p + 4 > b.Length) return null;
                    times = b[p] | b[p + 1] << 8; length = 2; from = p + 2;
                }
                else
                {
                    if (p + 2 > b.Length) return null;
                    bool plain = b[p] == 0;
                    length = plain ? b[p + 1] : powers ? 1 << Math.Min(b[p], (byte)16) : b[p] * 2; times = plain ? 1 : b[p + 1]; from = p + 2;
                }
                if (from + length > b.Length || o + (long)length * times > size) return null;
                for (int t = 0; t < times; t++, o += length) Array.Copy(b, from, r, o, length);
                p = from + length;
            }
            return o == size ? r : null;
        }

        sealed class Unpacker
        {
            const int Window = 4096, Longest = 60, Shortest = 3;
            const int Symbols = 256 + Longest - Shortest + 1, Nodes = Symbols * 2 - 1, Root = Nodes - 1, MostUsed = 0x8000;

            readonly byte[] input;
            int at, bits;
            // Nodes are kept in order of use. A child below Nodes is another pair, the others are symbols.
            readonly int[] used = new int[Nodes + 1], parent = new int[Nodes + Symbols], child = new int[Nodes];
            readonly int[] placeValue = new int[256], placeBits = new int[256];

            public Unpacker(byte[] b, int start)
            {
                input = b; at = start * 8; bits = b.Length * 8;
                for (int i = 0; i < Symbols; i++) { used[i] = 1; child[i] = i + Nodes; parent[i + Nodes] = i; }
                for (int i = 0, j = Symbols; j <= Root; i += 2, j++) { used[j] = used[i] + used[i + 1]; child[j] = i; parent[i] = parent[i + 1] = j; }
                used[Nodes] = 0xFFFF;
                // The six high bits of a distance have a fixed code: the nearest ones are shorter.
                int[] counts = { 1, 3, 8, 12, 24, 16 };
                int value = 0, code = 0;
                for (int k = 0; k < counts.Length; k++)
                    for (int n = 0; n < counts[k]; n++, value++)
                        for (int f = 0; f < 1 << 5 - k; f++) { placeValue[code] = value; placeBits[code++] = 3 + k; }
            }

            int Bit()
            {
                int v = at < bits ? input[at / 8] >> 7 - at % 8 & 1 : 0;
                at++;
                return v;
            }

            /// <summary>Makes all the counters half when one becomes too large, and builds the tree again.</summary>
            void Rebuild()
            {
                int j = 0;
                for (int i = 0; i < Nodes; i++) if (child[i] >= Nodes) { used[j] = (used[i] + 1) / 2; child[j++] = child[i]; }
                for (int i = 0; j < Nodes; i += 2, j++)
                {
                    int f = used[i] + used[i + 1], k = j;
                    while (used[k - 1] > f) { used[k] = used[k - 1]; child[k] = child[k - 1]; k--; }
                    used[k] = f; child[k] = i;
                }
                for (int i = 0; i < Nodes; i++) { parent[child[i]] = i; if (child[i] < Nodes) parent[child[i] + 1] = i; }
            }

            void Count(int symbol)
            {
                if (used[Root] == MostUsed) Rebuild();
                int c = parent[symbol + Nodes];
                while (true)
                {
                    int f = ++used[c];
                    if (f > used[c + 1])
                    {
                        // It goes after the others with fewer uses.
                        int l = c + 1;
                        while (f > used[l + 1]) l++;
                        used[c] = used[l]; used[l] = f;
                        int a = child[c], b = child[l];
                        child[c] = b; child[l] = a;
                        parent[a] = l; if (a < Nodes) parent[a + 1] = l;
                        parent[b] = c; if (b < Nodes) parent[b + 1] = c;
                        c = l;
                    }
                    if (c == Root) return;
                    c = parent[c];
                }
            }

            public byte[] Unpack()
            {
                MemoryStream o = new MemoryStream();
                byte[] window = new byte[Window];
                for (int i = 0; i < Window; i++) window[i] = 0x20;
                int w = Window - Longest;
                // The end is not marked: what follows the last track is ignored.
                while (at < bits)
                {
                    int n = child[Root];
                    while (n < Nodes) n = child[n + Bit()];
                    n -= Nodes;
                    Count(n);
                    if (n < 256) { o.WriteByte((byte)n); window[w] = (byte)n; w = (w + 1) % Window; }
                    else
                    {
                        int code = 0;
                        for (int i = 0; i < 8; i++) code = code << 1 | Bit();
                        int high = placeValue[code];
                        at -= 8 - placeBits[code];
                        int low = 0;
                        for (int i = 0; i < 6; i++) low = low << 1 | Bit();
                        int from = w - (high << 6 | low) - 1 + Window;
                        for (int i = 0; i < n - 256 + Shortest; i++)
                        {
                            byte v = window[(from + i) % Window];
                            o.WriteByte(v); window[w] = v; w = (w + 1) % Window;
                        }
                    }
                    if (o.Length > 32 * 1024 * 1024) throw new InvalidDataException("This file is too large to be a TD0 image.");
                }
                return o.ToArray();
            }
        }
    }

    /// <summary>Reads the parts of an image one after another, and tells where it is damaged.</summary>
    sealed class Reader
    {
        readonly byte[] b;
        readonly string kind;
        int at;
        public string Track = "";

        public Reader(byte[] data, int start, string name) { b = data; at = start; kind = name; }

        public bool End { get { return at >= b.Length; } }

        public InvalidDataException Damaged()
        {
            return new InvalidDataException(string.Format("This {0} image is damaged{1}.", kind, Track == "" ? "" : " at track " + Track));
        }

        public int Byte() { if (at >= b.Length) throw Damaged(); return b[at++]; }

        public int Word() { int v = Byte(); return v | Byte() << 8; }

        public byte[] Bytes(int count)
        {
            if (at + count > b.Length) throw Damaged();
            byte[] r = new byte[count];
            Array.Copy(b, at, r, 0, count);
            at += count;
            return r;
        }
    }

    /// <summary>
    /// FDI images of the ZX Spectrum (UKV): a header, the description of the sectors of every track, then their data. A sector
    /// has a flag for every size at which its checksum was right, so one without flags is damaged.
    /// </summary>
    static class SpectrumFdi
    {
        const int HeaderBytes = 14, TrackHeader = 7, SectorHeader = 7;

        public static bool Is(byte[] b) { return b.Length > HeaderBytes && b[0] == 'F' && b[1] == 'D' && b[2] == 'I' && b[3] <= 1; }

        public static D88 Parse(byte[] b)
        {
            int cylinders = BitConverter.ToUInt16(b, 4), heads = BitConverter.ToUInt16(b, 6), text = BitConverter.ToUInt16(b, 8), data = BitConverter.ToUInt16(b, 10);
            int at = HeaderBytes + BitConverter.ToUInt16(b, 12);
            if (cylinders < 1 || cylinders > 86 || heads < 1 || heads > 2 || data < at || data > b.Length) throw new InvalidDataException("This FDI image is damaged: its header makes no sense.");
            D88 d = new D88();
            d.Kind = "FDI"; d.Media = 0x10;
            if (text >= HeaderBytes && text < data)
            {
                int n = 0;
                while (text + n < data && b[text + n] != 0) n++;
                d.Name = D88.Title(Encoding.GetEncoding(866).GetString(b, text, n));
            }
            bool flagged = false; // the first version of the program that made them did not use the flags
            for (int t = 0; t < cylinders * heads; t++)
            {
                if (at + TrackHeader > data) throw new InvalidDataException(string.Format("This FDI image is damaged at track {0}.{1}.", t / heads, t % heads));
                long start = data + (long)BitConverter.ToUInt32(b, at);
                int count = b[at + 6];
                at += TrackHeader;
                if (at + count * SectorHeader > data) throw new InvalidDataException(string.Format("This FDI image is damaged at track {0}.{1}.", t / heads, t % heads));
                List<Sector> l = new List<Sector>();
                for (int i = 0; i < count; i++, at += SectorHeader)
                {
                    Sector s = new Sector();
                    s.C = b[at]; s.H = b[at + 1]; s.R = b[at + 2]; s.N = b[at + 3];
                    int flags = b[at + 4], code = s.N & 7;
                    s.HeaderOk = true; s.Revolution = 1;
                    s.Deleted = (flags & 0x80) != 0;
                    flagged |= (flags & 0x3F) != 0;
                    if ((flags & 0x40) == 0) // the header alone
                    {
                        long from = start + BitConverter.ToUInt16(b, at + 5);
                        s.Data = new byte[128 << code];
                        int have = (int)Math.Max(0, Math.Min(s.Data.Length, b.Length - from));
                        if (have > 0) Array.Copy(b, (int)from, s.Data, 0, have);
                        if (have < s.Data.Length) d.Broken++; else s.DataOk = code < 6 && (flags >> code & 1) != 0;
                    }
                    l.Add(s);
                }
                if (l.Count > 0) d.Tracks[t / heads * 2 + t % heads] = l;
            }
            if (!flagged && d.Broken == 0) foreach (List<Sector> l in d.Tracks.Values) foreach (Sector s in l) s.DataOk = s.Data != null;
            return d;
        }
    }
}
