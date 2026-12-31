// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>A disk format that can be created empty: an image with its file system and no files.</summary>
    public sealed class DiskFormat
    {
        public string Name;
        public string Extension;    // .img is converted to streams, .adf is written by DTC as it is
        public bool FiveInch, HighDensity;
        public int Cylinders;

        int heads, sectors, perCluster, rootEntries, media, fatSectors;
        int amigaType = -1;
        bool atari, sam, towns, proDos, japan;
        int sectorBytes = 512;
        int macHeads;

        /// <summary>The image is one of a Macintosh, whose sectors are not those of a PC.</summary>
        public bool Mac { get { return macHeads > 0; } }

        public override string ToString() { return Name; }

        static DiskFormat Fat(string name, bool five, int cylinders, int heads, int sectors, int perCluster, int rootEntries, int media, int fatSectors)
        {
            DiskFormat f = new DiskFormat();
            f.Name = name; f.Extension = ".img"; f.FiveInch = five; f.HighDensity = sectors > 9; f.Cylinders = cylinders;
            f.heads = heads; f.sectors = sectors; f.perCluster = perCluster; f.rootEntries = rootEntries; f.media = media; f.fatSectors = fatSectors;
            return f;
        }

        /// <summary>Disks of the NEC PC-98, which are used in 5.25" 1.2M drives and in 3.5" ones.</summary>
        static DiskFormat Japan(string name, int cylinders, int sectors, int sectorBytes, int perCluster, int rootEntries, int media, int fatSectors)
        {
            DiskFormat f = Fat(name, false, cylinders, 2, sectors, perCluster, rootEntries, media, fatSectors);
            f.japan = true; f.sectorBytes = sectorBytes; f.HighDensity = sectors > 9 || sectorBytes == 1024;
            return f;
        }

        static DiskFormat Amiga(string name, int type)
        {
            DiskFormat f = new DiskFormat();
            f.Name = name; f.Extension = ".adf"; f.Cylinders = 80; f.amigaType = type;
            return f;
        }

        public static List<DiskFormat> All()
        {
            List<DiskFormat> l = new List<DiskFormat>();
            l.Add(Fat("PC 3.5\" 720K", false, 80, 2, 9, 2, 112, 0xF9, 3));
            l.Add(Fat("PC 3.5\" 1.44M", false, 80, 2, 18, 1, 224, 0xF0, 9));
            l.Add(Fat("PC 5.25\" 360K", true, 40, 2, 9, 2, 112, 0xFD, 2));
            l.Add(Fat("PC 5.25\" 1.2M", true, 80, 2, 15, 1, 224, 0xF9, 7));
            l.Add(Fat("PC 5.25\" 320K", true, 40, 2, 8, 2, 112, 0xFF, 1));
            l.Add(Fat("PC 5.25\" 180K", true, 40, 1, 9, 1, 64, 0xFC, 2));
            l.Add(Fat("PC 5.25\" 160K", true, 40, 1, 8, 1, 64, 0xFE, 1));
            l.Add(Fat("PC 3.5\" 360K single sided", false, 80, 1, 9, 2, 112, 0xF8, 2));
            DiskFormat st = Fat("Atari ST 720K", false, 80, 2, 9, 2, 112, 0xF9, 3); st.atari = true; l.Add(st);
            DiskFormat st1 = Fat("Atari ST 360K single sided", false, 80, 1, 9, 2, 112, 0xF8, 2); st1.atari = true; l.Add(st1);
            DiskFormat mgt = new DiskFormat();
            mgt.Name = "SAM Coupe 800K"; mgt.Extension = ".img"; mgt.Cylinders = 80; mgt.sam = true;
            l.Add(mgt);
            l.Add(Japan("PC-98 1.2M", 77, 8, 1024, 1, 192, 0xFE, 2));
            l.Add(Japan("PC-98 1.2M, 15 sectors", 80, 15, 512, 1, 224, 0xF9, 7));
            l.Add(Japan("PC-98 640K", 80, 8, 512, 2, 112, 0xFB, 2));
            l.Add(Japan("PC-98 720K", 80, 9, 512, 2, 112, 0xF9, 3));
            DiskFormat fm = Japan("FM Towns 1.2M", 77, 8, 1024, 1, 192, 0xFE, 2); fm.towns = true; l.Add(fm);
            foreach (int heads in new int[] { 2, 1 })
            {
                DiskFormat mac = new DiskFormat();
                mac.Name = heads == 2 ? "Macintosh 800K HFS" : "Macintosh 400K MFS"; mac.Extension = ".img"; mac.Cylinders = 80; mac.macHeads = heads;
                l.Add(mac);
            }
            DiskFormat hfs = new DiskFormat();
            hfs.Name = "Macintosh 1.44M HFS"; hfs.Extension = ".img"; hfs.Cylinders = 80; hfs.HighDensity = true;
            l.Add(hfs);
            DiskFormat apple = new DiskFormat();
            apple.Name = "Apple ProDOS 800K"; apple.Extension = ".po"; apple.Cylinders = 80; apple.proDos = true;
            l.Add(apple);
            l.Add(Amiga("Amiga 880K OFS", 0));
            l.Add(Amiga("Amiga 880K FFS", 1));
            return l;
        }

        /// <summary>Checks that a drive (index of the Write page list) can hold this format.</summary>
        public void CheckDrive(int kind)
        {
            if (japan ? kind == 2 : FiveInch != (kind != 0)) throw new ArgumentException(Name + " needs a " + (japan ? "3.5\" or a 5.25\" 1.2M" : FiveInch ? "5.25\"" : "3.5\"") + " drive: check the Drive type.");
            if (kind == 2 && (HighDensity || Cylinders > 42)) throw new ArgumentException(Name + " needs a 1.2M drive: check the Drive type.");
        }

        /// <summary>Last physical track used on the given drive.</summary>
        public int LastTrack(int kind) { return kind == 1 && Cylinders <= 42 ? (Cylinders - 1) * 2 : Cylinders - 1; }

        public byte[] Create(DateTime now, int serial)
        {
            // 80 cylinders, 2 sides, 10 sectors. The directory is on tracks 0-3 of side 0: a zero entry is free.
            if (sam) return new byte[819200];
            if (proDos) return CreateProDos(now);
            if (macHeads == 1) return CreateMfs(now);
            return amigaType >= 0 ? CreateAmiga(now) : sectors > 0 ? CreateFat(serial) : CreateHfs(now, macHeads == 2 ? 1600 : 2880);
        }

        static void Put(byte[] b, int at, int value, int bytes)
        {
            for (int i = 0; i < bytes; i++) b[at + i] = (byte)(value >> 8 * i);
        }

        byte[] CreateFat(int serial)
        {
            int total = Cylinders * heads * sectors, rootSectors = rootEntries * 32 / sectorBytes;
            byte[] b = new byte[total * sectorBytes];
            for (int i = (1 + 2 * fatSectors + rootSectors) * sectorBytes; i < b.Length; i++) b[i] = 0xF6;

            new byte[] { 0xEB, 0x3C, 0x90 }.CopyTo(b, 0);
            Encoding.ASCII.GetBytes(japan ? "NEC  5.0" : "MSDOS5.0").CopyTo(b, 3);
            Put(b, 11, sectorBytes, 2); Put(b, 13, perCluster, 1); Put(b, 14, 1, 2); Put(b, 16, 2, 1);
            Put(b, 17, rootEntries, 2); Put(b, 19, total, 2); Put(b, 21, media, 1); Put(b, 22, fatSectors, 2);
            Put(b, 24, sectors, 2); Put(b, 26, heads, 2);
            Put(b, 38, 0x29, 1); Put(b, 39, serial, 4);
            Encoding.ASCII.GetBytes("NO NAME    FAT12   ").CopyTo(b, 43);
            if (towns)
            {
                // The computer starts from the fifth byte: the code there goes back to it, that looks for another disk.
                new byte[] { (byte)'I', (byte)'P', (byte)'L', (byte)'4', 0xEB, 0x53, 0, 0x20, 0x20, 0x20, 0x20 }.CopyTo(b, 0);
                b[0x59] = 0xCB;
            }
            // The BIOS of a PC-98 is another one: its disks only stop there.
            if (japan && !towns) new byte[] { 0xEB, 0xFE }.CopyTo(b, 0x3E);
            // Prints the message, waits for a key and boots again.
            if (!japan) new byte[] { 0x31, 0xC0, 0x8E, 0xD8, 0xFC, 0xBE, 0x5C, 0x7C, 0xAC, 0x08, 0xC0, 0x74, 0x09, 0xB4, 0x0E, 0xBB, 0x07, 0x00,
                0xCD, 0x10, 0xEB, 0xF2, 0x31, 0xC0, 0xCD, 0x16, 0xCD, 0x19, 0xEB, 0xFE }.CopyTo(b, 0x3E);
            if (!japan) Encoding.ASCII.GetBytes("Not a system disk. Replace it and press a key.\r\n\0").CopyTo(b, 0x5C);
            if (sectorBytes == 512) { b[510] = 0x55; b[511] = 0xAA; }
            if (atari)
            {
                // TOS recognises a changed disk by the serial number at offset 8.
                // A big-endian word sum of 0x1234 would mark the sector as executable.
                int sum;
                do
                {
                    Put(b, 8, serial++, 3);
                    sum = 0;
                    for (int i = 0; i < 512; i += 2) sum += b[i] << 8 | b[i + 1];
                } while ((sum & 0xFFFF) == 0x1234);
            }
            for (int f = 0; f < 2; f++) Put(b, (1 + f * fatSectors) * sectorBytes, 0xFFFF00 | media, 3);
            return b;
        }

        static void PutWord(byte[] b, int at, int value) { b[at] = (byte)(value >> 8); b[at + 1] = (byte)value; }

        static uint MacDate(DateTime now) { return (uint)(now - new DateTime(1904, 1, 1)).TotalSeconds; }

        static void PutName(byte[] b, int at, string name)
        {
            b[at] = (byte)name.Length;
            Encoding.ASCII.GetBytes(name).CopyTo(b, at + 1);
        }

        /// <summary>The first file system of the Macintosh, on disks with one side.</summary>
        static byte[] CreateMfs(DateTime now)
        {
            const int Blocks = 391;
            byte[] b = new byte[409600];
            const int V = 1024;
            PutWord(b, V, 0xD2D7);
            PutBig(b, V + 2, MacDate(now));         // created
            PutBig(b, V + 6, MacDate(now));         // last backup, the same on original disks
            PutWord(b, V + 14, 4);                  // directory
            PutWord(b, V + 16, 12);
            PutWord(b, V + 18, Blocks);
            PutBig(b, V + 20, 1024);
            PutBig(b, V + 24, 8192);
            PutWord(b, V + 28, 16);                 // first allocation block
            PutBig(b, V + 30, 1);                   // next file number
            PutWord(b, V + 34, Blocks);             // free blocks
            PutName(b, V + 36, "Empty");
            Array.Copy(b, V, b, b.Length - 1024, 512);
            return b;
        }

        /// <summary>Header of a B-tree of HFS, which has one leaf or nothing.</summary>
        static void PutTree(byte[] b, int at, int nodes, int keyBytes, int records)
        {
            int leaf = records > 0 ? 1 : 0;
            b[at + 8] = 1; b[at + 11] = 3;
            PutWord(b, at + 14, leaf);
            PutBig(b, at + 16, (uint)leaf); PutBig(b, at + 20, (uint)records); PutBig(b, at + 24, (uint)leaf); PutBig(b, at + 28, (uint)leaf);
            PutWord(b, at + 32, 512); PutWord(b, at + 34, keyBytes);
            PutBig(b, at + 36, (uint)nodes); PutBig(b, at + 40, (uint)(nodes - 1 - leaf));
            b[at + 0xF8] = (byte)(leaf == 1 ? 0xC0 : 0x80);
            PutWord(b, at + 504, 0x1F8); PutWord(b, at + 506, 0xF8); PutWord(b, at + 508, 0x78); PutWord(b, at + 510, 14);
        }

        static byte[] CreateHfs(DateTime now, int sectors)
        {
            const int V = 1024, Map = 3 * 512, First = 4, Block = 512;
            const string Name = "Empty";
            int blocks = sectors - 6, tree = blocks / 128;
            byte[] b = new byte[sectors * 512];
            uint date = MacDate(now);
            PutWord(b, V, 0x4244);
            PutBig(b, V + 2, date); PutBig(b, V + 6, date);
            PutWord(b, V + 10, 0x100);              // correctly closed
            PutWord(b, V + 14, 3);                  // map of the blocks
            PutWord(b, V + 18, blocks);
            PutBig(b, V + 20, Block);
            PutBig(b, V + 24, Block * 4);
            PutWord(b, V + 28, First);
            PutBig(b, V + 30, 16);                  // next file number
            PutWord(b, V + 34, blocks - 2 * tree);
            PutName(b, V + 36, Name);
            PutBig(b, V + 74, (uint)(tree * Block)); PutBig(b, V + 78, (uint)(tree * Block));
            PutBig(b, V + 130, (uint)(tree * Block)); PutWord(b, V + 136, tree);
            PutBig(b, V + 146, (uint)(tree * Block)); PutWord(b, V + 150, tree); PutWord(b, V + 152, tree);
            for (int i = 0; i < 2 * tree; i++) b[Map + i / 8] |= (byte)(0x80 >> i % 8);

            PutTree(b, First * 512, tree, 7, 0);
            int catalog = First * 512 + tree * Block, leaf = catalog + 512;
            PutTree(b, catalog, tree, 37, 2);
            b[leaf + 8] = 0xFF; b[leaf + 9] = 1; b[leaf + 11] = 2;
            // The main folder, then the record that gives its name.
            int at = 14;
            b[leaf + at] = (byte)(6 + Name.Length);
            PutBig(b, leaf + at + 2, 1);
            PutName(b, leaf + at + 6, Name);
            int second = at + (7 + Name.Length + 1) / 2 * 2;
            b[leaf + second] = 1;
            PutBig(b, leaf + second + 6, 2);
            PutBig(b, leaf + second + 10, date); PutBig(b, leaf + second + 14, date);
            second += 70;
            b[leaf + second] = 7;
            PutBig(b, leaf + second + 2, 2);
            b[leaf + second + 8] = 3;
            PutBig(b, leaf + second + 18, 1);
            PutName(b, leaf + second + 22, Name);
            PutWord(b, leaf + 506, second + 54); PutWord(b, leaf + 508, second); PutWord(b, leaf + 510, at);
            Array.Copy(b, V, b, b.Length - 1024, 512);
            return b;
        }

        static byte[] CreateProDos(DateTime now)
        {
            const int Blocks = 1600, Folder = 1024, Bitmap = 6;
            byte[] b = new byte[Blocks * 512];
            for (int i = 2; i < 6; i++)             // the main folder has four blocks
            {
                Put(b, i * 512, i == 2 ? 0 : i - 1, 2);
                Put(b, i * 512 + 2, i == 5 ? 0 : i + 1, 2);
            }
            b[Folder + 4] = 0xF5;
            Encoding.ASCII.GetBytes("EMPTY").CopyTo(b, Folder + 5);
            Put(b, Folder + 0x1C, now.Year % 100 << 9 | now.Month << 5 | now.Day, 2);
            Put(b, Folder + 0x1E, now.Hour << 8 | now.Minute, 2);
            b[Folder + 0x20] = 5;
            b[Folder + 0x22] = 0xE3; b[Folder + 0x23] = 0x27; b[Folder + 0x24] = 13;
            Put(b, Folder + 0x27, Bitmap, 2);
            Put(b, Folder + 0x29, Blocks, 2);
            for (int i = Bitmap + 1; i < Blocks; i++) b[Bitmap * 512 + i / 8] |= (byte)(0x80 >> i % 8);
            return b;
        }

        static void PutBig(byte[] b, int at, uint value)
        {
            for (int i = 0; i < 4; i++) b[at + i] = (byte)(value >> 24 - 8 * i);
        }

        /// <summary>Sets the checksum that makes the sum of all the big-endian longs of a block zero.</summary>
        static void AmigaChecksum(byte[] b, int block, int at)
        {
            uint sum = 0;
            for (int i = 0; i < 512; i += 4) sum += (uint)(b[block + i] << 24 | b[block + i + 1] << 16 | b[block + i + 2] << 8 | b[block + i + 3]);
            PutBig(b, block + at, (uint)-(int)sum);
        }

        byte[] CreateAmiga(DateTime now)
        {
            const int Blocks = 1760, Root = 880 * 512, Bitmap = 881 * 512;
            byte[] b = new byte[Blocks * 512];
            Encoding.ASCII.GetBytes("DOS").CopyTo(b, 0);
            b[3] = (byte)amigaType;

            PutBig(b, Root, 2);                     // header block
            PutBig(b, Root + 12, 72);               // hash table size
            PutBig(b, Root + 312, 0xFFFFFFFF);      // bitmap valid
            PutBig(b, Root + 316, 881);
            TimeSpan t = now - new DateTime(1978, 1, 1);
            foreach (int at in new int[] { 420, 472, 484 })
            {
                PutBig(b, Root + at, (uint)t.Days);
                PutBig(b, Root + at + 4, (uint)(t.Hours * 60 + t.Minutes));
                PutBig(b, Root + at + 8, (uint)(t.Seconds * 50));
            }
            b[Root + 432] = 5;
            Encoding.ASCII.GetBytes("Empty").CopyTo(b, Root + 433);
            PutBig(b, Root + 508, 1);               // root directory
            AmigaChecksum(b, Root, 20);

            uint[] free = new uint[55];             // one bit for each block after the boot blocks
            for (int k = 2; k < Blocks; k++) if (k != 880 && k != 881) free[(k - 2) / 32] |= 1u << (k - 2) % 32;
            for (int i = 0; i < free.Length; i++) PutBig(b, Bitmap + 4 + i * 4, free[i]);
            AmigaChecksum(b, Bitmap, 0);
            return b;
        }
    }
}
