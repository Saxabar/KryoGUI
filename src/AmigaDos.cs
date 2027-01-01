// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>AmigaDOS file system, OFS and FFS, of 880K and 1760K floppies.</summary>
    public sealed class AmigaVolume : Volume
    {
        const int BlockBytes = 512, HashEntries = 72;

        readonly DiskSource disk;
        readonly int perTrack, blocks;
        readonly int type = -1;    // last byte of the "DOS" mark, -1 when the boot block has none: bit 0 is FFS
        readonly HashSet<int> visited = new HashSet<int>();

        internal readonly Dictionary<string, int> Headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // blocks of files and folders, by path
        internal bool HasLinks;
        internal int Blocks { get { return blocks; } }
        internal int Type { get { return type; } }
        internal bool Old { get { return (type & 1) == 0; } } // OFS

        static readonly int[] bits = { 8, 4, 2, 1, 16, 32, 64, 128 };
        static readonly string[] bitNames = { "Readable (r)", "Writable (w)", "Executable (e)", "Deletable (d)", "Archived (a)", "Pure (p)", "Script (s)", "Hold (h)" };
        public override int LabelLength { get { return 30; } }
        public override int[] AttributeBits { get { return bits; } }
        public override string[] AttributeNames { get { return bitNames; } }

        /// <summary>As the List command of AmigaDOS shows them.</summary>
        public override string AttributeText(int a)
        {
            if (a < 0) return "";
            char[] t = "hsparwed".ToCharArray();
            for (int i = 0; i < 8; i++) if ((a >> 7 - i & 1) == 0) t[i] = '-';
            return new string(t);
        }

        /// <summary>The disk has a 1 for what is not allowed in the last four.</summary>
        static int Attributes(byte[] b) { return b[323] ^ 15; }

        /// <summary>Two names can become the same in Windows.</summary>
        string Unique(string path)
        {
            string s = path;
            for (int i = 2; Headers.ContainsKey(s); i++) s = path + " (" + i + ")";
            return s;
        }

        public override int KBytes { get { return blocks / 2; } }
        public override int CodePage { get { return 28591; } }

        /// <summary>Lists a disk with 11 or 22 sectors on a track.</summary>
        public AmigaVolume(DiskSource d, int sectors)
        {
            disk = d; perTrack = sectors; blocks = sectors * 160;
            bool ok, rootOk;
            byte[] boot = Sector(0, false, out ok), root = Sector(blocks / 2, true, out rootOk);
            if (boot != null && boot[0] == 'D' && boot[1] == 'O' && boot[2] == 'S' && boot[3] < 8) type = boot[3];
            if (!rootOk) throw new InvalidDataException("The root block of this Amiga disk cannot be read.");
            if (Long(root, 0) != 2 || Long(root, 508) != 1 || !SumOk(root))
                throw new InvalidDataException("No AmigaDOS file system found on this Amiga disk: it may have its own.");
            if (type >= 6) throw new InvalidDataException("AmigaDOS disks with long file names are not supported.");
            Label = Name(root);
            CountFree(Long(root, 316));
            ReadFolder("", root, 0);
        }

        static int Long(byte[] b, int i) { return b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]; }

        /// <summary>The longs of every block but the FFS data ones add up to zero.</summary>
        static bool SumOk(byte[] b)
        {
            int sum = 0;
            for (int i = 0; i < BlockBytes; i += 4) sum = unchecked(sum + Long(b, i));
            return sum == 0;
        }

        static string Name(byte[] b) { return Encoding.GetEncoding(28591).GetString(b, 433, Math.Min((int)b[432], 30)); }

        static DateTime? Date(byte[] b, int i)
        {
            try { return new DateTime(1978, 1, 1).AddDays(Long(b, i)).AddMinutes(Long(b, i + 4)).AddSeconds(Long(b, i + 8) / 50); }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        byte[] Sector(int n, bool needed, out bool ok)
        {
            return disk.Read(n / (perTrack * 2), n / perTrack % 2, n % perTrack, n * BlockBytes, BlockBytes, needed, out ok);
        }

        /// <summary>A block of the structure, null when it is damaged or outside the disk.</summary>
        byte[] Block(int n, int kind)
        {
            if (n < 2 || n >= blocks) return null;
            bool ok;
            byte[] b = Sector(n, true, out ok);
            Dictionary<int, SortedDictionary<int, KeyValuePair<int, int>>> located = disk.Located;
            if (located != null)
            {
                // The blocks of a file are listed here, so this one is needed anyway.
                disk.Located = null;
                try { b = Sector(n, false, out ok); } finally { disk.Located = located; }
            }
            return ok && Long(b, 0) == kind && SumOk(b) ? b : null;
        }

        void CountFree(int bitmap)
        {
            bool ok;
            byte[] b = bitmap < 2 || bitmap >= blocks ? null : Sector(bitmap, true, out ok);
            if (b == null || !SumOk(b)) return;
            for (int k = 0; k < blocks - 2; k++) if ((Long(b, 4 + k / 32 * 4) >> k % 32 & 1) != 0) FreeBytes += type >= 0 && (type & 1) == 0 ? 488 : 512;
        }

        void ReadFolder(string path, byte[] folder, int depth)
        {
            bool damaged = depth > 32;
            for (int i = 0; i < HashEntries && !damaged; i++)
                // The names with the same hash are in a chain.
                for (int n = Long(folder, 24 + i * 4); n != 0; )
                {
                    byte[] b = visited.Add(n) ? Block(n, 2) : null;
                    if (b == null) { DamagedFolders++; break; }
                    AddEntry(path, n, b, depth);
                    n = Long(b, 496);
                }
            if (damaged) DamagedFolders++;
        }

        void AddEntry(string path, int n, byte[] b, int depth)
        {
            string full = Unique(path + SafeName(Name(b)));
            int kind = Long(b, 508);
            HasLinks |= kind != 2 && kind != -3;
            Headers[full] = n;
            if (kind == 2)
            {
                FolderInfo[full] = new KeyValuePair<DateTime?, int>(Date(b, 420), Attributes(b));
                Folders.Add(full);
                ReadFolder(full + "\\", b, depth + 1);
            }
            else if (kind == -3 || kind == -4)
            {
                DiskFile f = new DiskFile();
                f.Path = full; f.Cluster = n; f.Time = Date(b, 420); f.Attributes = Attributes(b);
                if (kind == -4) // hard link: the content belongs to another file
                {
                    f.Cluster = Long(b, 468);
                    b = Block(f.Cluster, 2);
                    if (b == null) { DamagedFolders++; return; }
                }
                f.Size = (uint)Long(b, 324);
                Files.Add(f);
            }
        }

        public override byte[] ReadFile(DiskFile f)
        {
            f.Damaged = false; f.Problem = "";
            if (f.Size == 0) return new byte[0];
            bool broken = f.Size > blocks * (long)BlockBytes;
            byte[] r = new byte[broken ? 0 : f.Size], header = broken ? null : Block(f.Cluster, 2);
            HashSet<int> used = new HashSet<int>();
            int done = 0, bad = 0;
            while (header != null && done < r.Length)
            {
                for (int i = 0; i < HashEntries && done < r.Length; i++)
                {
                    int n = Long(header, 308 - i * 4);
                    if (n < 2 || n >= blocks) { broken = true; break; }
                    bool ok;
                    byte[] b = Sector(n, true, out ok);
                    // In OFS every data block has a header of 24 bytes.
                    bool old = type >= 0 ? (type & 1) == 0 : b != null && Long(b, 0) == 8 && Long(b, 4) == f.Cluster && SumOk(b);
                    if (old && ok && b != null && (Long(b, 0) != 8 || Long(b, 4) != f.Cluster || !SumOk(b))) ok = false;
                    int count = Math.Min(old ? 488 : 512, r.Length - done);
                    if (!ok) bad++;
                    if (b != null) Array.Copy(b, old ? 24 : 0, r, done, count);
                    done += count;
                }
                if (broken || done == r.Length) break;
                int next = Long(header, 504); // list of the next 72 blocks
                header = used.Add(next) ? Block(next, 16) : null;
            }
            if (done < f.Size) broken = true;
            if (done < r.Length) Array.Resize(ref r, done);
            if (bad > 0) f.Problem = bad + " damaged sectors";
            if (broken) f.Problem += (bad > 0 ? ", " : "") + "incomplete";
            f.Damaged = f.Problem != "";
            return r;
        }
    }
}
