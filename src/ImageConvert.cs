// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace KryoFluxGui
{
    /// <summary>
    /// X68000 DIM images: a 256-byte header, then the sectors as in an XDF. Byte 0 is the type of disk, bytes 1-170
    /// tell which tracks are stored. The disks with 9 sectors on a track number them in an odd way, so that the computer does
    /// not take them for normal ones: only the very first sector is where the others have it.
    /// </summary>
    public static class Dim
    {
        const int HeaderBytes = 256, Flags = 170, SignatureAt = 0xAB;
        const string Signature = "DIFC HEADER  ";
        const int Type2hs = 1, Type2hde = 3, NineSectors = 9;

        /// <summary>Type, bytes per track, cylinders.</summary>
        static readonly int[][] Types = { new int[] { 0, 8 * 1024, 77 }, new int[] { 2, 15 * 512, 80 }, new int[] { 9, 18 * 512, 80 } };

        /// <summary>The sectors of a DIM file as a plain sector image. The note is empty when there is nothing to report.</summary>
        public static byte[] Read(byte[] b, out string note)
        {
            if (b.Length < HeaderBytes || Encoding.ASCII.GetString(b, SignatureAt, 11) != Signature.Substring(0, 11)) throw new InvalidDataException("This is not an X68000 DIM image.");
            int[] type = Array.Find(Types, delegate(int[] t) { return t[0] == b[0]; });
            if (type == null) throw new InvalidDataException(string.Format("This DIM image has a format that is not supported (type {0}): only 1.2M and 1.44M disks are.", b[0]));
            int size = type[1], tracks = type[2] * 2, present = 0, last = -1;
            for (int t = 0; t < Flags; t++) if (b[1 + t] != 0) { present++; last = t; }
            // Tracks that are not flagged can be left out of the file or stored anyway: its size tells which.
            bool packed = b.Length - HeaderBytes < (last + 1) * size;
            if (present == 0 || b.Length - HeaderBytes < present * size) throw new InvalidDataException("This DIM image is cut or damaged.");
            byte[] image = new byte[tracks * size];
            for (int i = 0; i < image.Length; i++) image[i] = 0xE5;
            int at = HeaderBytes, empty = 0, extra = 0;
            for (int t = 0; t < Flags; t++)
            {
                bool stored = (b[1 + t] != 0 || !packed) && at + size <= b.Length;
                if (!stored) { if (t < tracks) empty++; continue; }
                if (t < tracks) Array.Copy(b, at, image, t * size, size); else if (!DiskConvert.Uniform(b, at, size)) extra++;
                at += size;
            }
            note = empty == 0 ? "" : string.Format(" {0} tracks are not in the DIM image: they were filled with E5.", empty);
            if (extra > 0) note += string.Format(" Warning: {0} tracks with data after the last cylinder were left out.", extra);
            return image;
        }

        /// <summary>Tells an image with 9 sectors of 1024 bytes on a track, which cannot become a plain one.</summary>
        internal static bool IsNine(byte[] b, long length)
        {
            // An old converter gave the 2HS disks the type of the 1.2M ones with 15 sectors, which are shorter.
            bool wrong = b[0] == Types[1][0] && length == HeaderBytes + 160 * NineSectors * 1024;
            return length > HeaderBytes && (b[0] == Type2hs || b[0] == Type2hde || wrong) && Encoding.ASCII.GetString(b, SignatureAt, 11) == Signature.Substring(0, 11);
        }

        /// <summary>The sectors of a 2HS disk have the numbers from 10 to 18, those of a 2HDE one the sides 128 and 129.</summary>
        internal static D88 ReadNine(byte[] b)
        {
            const int size = NineSectors * 1024;
            D88 d = new D88();
            d.Kind = "DIM"; d.Media = 0x20;
            int present = 0, last = -1, at = HeaderBytes;
            for (int t = 0; t < Flags; t++) if (b[1 + t] != 0) { present++; last = t; }
            bool packed = b.Length - HeaderBytes < (last + 1) * size;
            if (present == 0 || b.Length - HeaderBytes < present * size) throw new InvalidDataException("This DIM image is cut or damaged.");
            for (int t = 0; t <= last; t++)
            {
                if (b[1 + t] == 0) { if (!packed) at += size; continue; }
                List<Sector> l = new List<Sector>();
                for (int i = 0; i < NineSectors; i++)
                {
                    bool plain = t == 0 && i == 0;
                    Sector s = new Sector();
                    s.C = t / 2; s.H = t % 2 + (b[0] == Type2hde && !plain ? 0x80 : 0);
                    s.R = i + 1 + (b[0] != Type2hde && !plain ? NineSectors : 0); s.N = 3;
                    s.HeaderOk = s.DataOk = true; s.Revolution = 1;
                    s.Data = new byte[1024];
                    Array.Copy(b, at + i * 1024, s.Data, 0, 1024);
                    l.Add(s);
                }
                d.Tracks[t] = l;
                at += size;
            }
            return d;
        }

        public static byte[] Build(byte[] image)
        {
            int[] type = Array.Find(Types, delegate(int[] t) { return t[1] * t[2] * 2 == image.Length; });
            if (type == null) throw new InvalidDataException("DIM images are for 1.2M disks (X68000 or PC) and 1.44M disks only.");
            byte[] b = new byte[HeaderBytes + image.Length];
            b[0] = (byte)type[0];
            for (int t = 0; t < type[2] * 2; t++) b[1 + t] = 1;
            Encoding.ASCII.GetBytes(Signature).CopyTo(b, SignatureAt);
            b[0xFE] = 0x16;
            image.CopyTo(b, HeaderBytes);
            return b;
        }
    }

    /// <summary>Conversions between image files. The source is never changed.</summary>
    public static class ImageConvert
    {
        static string Ext(string path) { return Path.GetExtension(path).ToLowerInvariant(); }
        /// <summary>The last cylinder with sectors, in the images that list them, 0 for the others.</summary>
        internal static int LastCylinder(string path)
        {
            int last = 0;
            if (D88.Is(path)) foreach (int key in D88.Load(path).Tracks.Keys) last = Math.Max(last, key / 2);
            else if (!HasCells(path) && (Ext(path) == ".st" || Msa.Is(path)))
            {
                byte[] b; string note;
                Geometry g = DiskConvert.PlainGeometry(path, out b, out note);
                if (g != null) last = g.Cylinders - 1;
            }
            return last;
        }

        static bool HasCells(string path) { return Ext(path) == ".hfe" || Ext(path) == ".apd" || D88.Is(path) || Stx.Is(path) || Udi.Is(path) || C64.IsG64(path); }

        /// <summary>Any image as the cells of its tracks, ready to be written or saved in another format.</summary>
        public static CellDisk Load(string path) { return Load(path, false); }

        /// <summary>mac: an 800K image is for a Macintosh, even when nothing in it says so.</summary>
        public static CellDisk Load(string path, bool mac)
        {
            string note;
            if (mac && !HasCells(path) && AppleII.Sectors(path, File.ReadAllBytes(path), out note) == null) return Mac.Load(File.ReadAllBytes(path));
            if (D88.Is(path)) return D88.LoadCells(path);
            if (Stx.Is(path)) return Stx.Load(path).ToCells();
            if (Udi.Is(path)) return Udi.Load(path);
            if (C64.IsG64(path)) return C64.LoadG64(File.ReadAllBytes(path));
            return Ext(path) == ".apd" ? Apd.Load(path) : Ext(path) == ".hfe" ? DiskConvert.LoadHfe(path) : DiskConvert.LoadImg(path);
        }

        /// <summary>Tells a BBC ADFS image, which can have the same extension as an Amiga one.</summary>
        public static bool IsBbcAdfs(string path) { return !HasCells(path) && new FileInfo(path).Length <= 655360 && DiskSource.IsBbcAdfsImage(File.ReadAllBytes(path)); }

        /// <summary>Preset of a BBC image, empty when this is something else.</summary>
        internal static string BbcName(string path, byte[] b)
        {
            if (TrDosVolume.IsImage(path, b)) return "";
            if (DiskSource.IsBbcAdfsImage(b))
            {
                Geometry g = DiskConvert.BbcGeometry(b);
                return "BBC ADFS " + g.Cylinders * g.Heads * 4 + "K";
            }
            int sides = DfsVolume.Sides(b, path);
            if (sides == 0) return "";
            return FormatDetector.DfsPreset(sides, DfsVolume.GeometryOf(b, sides).Cylinders == 80);
        }

        /// <summary>SAD image of a SAM Coupe disk: a header of 22 bytes, then all the first side and all the second one.</summary>
        static bool IsSad(byte[] b)
        {
            return b.Length == 819222 && System.Text.Encoding.ASCII.GetString(b, 0, 18) == "Aley's disk backup" && b[18] == 2 && b[19] == 80 && b[20] == 10 && b[21] == 8;
        }

        static byte[] ReadSad(byte[] b, out string note)
        {
            const int track = 10 * 512;
            note = " The sides of the SAD image are put in the usual order.";
            byte[] r = new byte[819200];
            for (int t = 0; t < 160; t++) Array.Copy(b, 22 + t * track, r, (t % 80 * 2 + t / 80) * track, track);
            return r;
        }

        /// <summary>FDI image of a PC-98 disk (Anex86): a header with the geometry, then the sectors. Spectrum ones have the same name: see SpectrumFdi.</summary>
        static byte[] ReadFdi(byte[] b)
        {
            if (b.Length > 32 && BitConverter.ToInt32(b, 0) == 0)
            {
                int head = BitConverter.ToInt32(b, 8), size = BitConverter.ToInt32(b, 12);
                long geometry = 1;
                for (int i = 16; i < 32; i += 4) geometry = geometry * BitConverter.ToUInt16(b, i);
                if (head >= 32 && size > 0 && geometry == size && (long)head + size <= b.Length)
                {
                    byte[] r = new byte[size];
                    Array.Copy(b, head, r, 0, size);
                    return r;
                }
            }
            throw new InvalidDataException("This is not an FDI image of a PC-98 or of a ZX Spectrum disk, or it is damaged.");
        }

        /// <summary>A sector image without the header that some formats add.</summary>
        public static byte[] ReadSectors(string path, out string note)
        {
            note = "";
            byte[] b = File.ReadAllBytes(path);
            if (IsSad(b)) return ReadSad(b, out note);
            if (Ext(path) == ".fdi") return ReadFdi(b);
            if (Ext(path) == ".msa" || Msa.Is(b)) return Msa.Read(b, out note);
            if (AppleII.Is2mg(b)) return AppleII.Read2mg(b, out note);
            if (TrDosVolume.IsScl(b)) return TrDosVolume.FromScl(b, out note);
            return Ext(path) == ".dim" ? Dim.Read(b, out note) : Mac.IsDiskCopy(b) ? Mac.ReadDiskCopy(b, out note) : b;
        }

        /// <summary>
        /// Tells what an image file holds. The targets are those of Run that suit it, plus trim; the preset is the one to
        /// read the same disk, empty when unknown.
        /// </summary>
        public static string Identify(string path, out string[] targets, out string preset)
        {
            targets = new string[0]; preset = "";
            string ext = Ext(path), note = "";
            switch (ext)
            {
                case ".ipf": preset = "Amiga ADF"; return "IPF image: it can be written to a disk, but not converted.";
                case ".g64": preset = "Commodore 64 G64 (mastering)"; return "Commodore 64 G64 image: it can be written to a disk, but not converted.";
                case ".d64": case ".d71": return "Commodore 64 " + ext.Substring(1).ToUpperInvariant() + " image: its files can be extracted, but it can be neither written nor converted.";
                case ".duf": return "X68000 DUF image: it can be neither written nor converted.";
            }
            long size = new FileInfo(path).Length;
            if (ext == ".adf" && (size == 901120 || size == 1802240))
            {
                preset = "Amiga ADF";
                return (size == 901120 ? "Amiga 880K" : "Amiga, high density") + ": it can be written to a disk, but not converted.";
            }
            if (DiskConvert.IsLongAdf(path, size))
            {
                preset = "Amiga ADF";
                int standard = Geometry.LongAmiga(size);
                if (DiskConvert.TrimTo(path, File.ReadAllBytes(path)) > 0) targets = new string[] { "trim" };
                return (standard == 901120 ? "Amiga" : "Amiga, high density") + ", " + size / (standard / 80) + " cylinders instead of 80: it can be written to a disk as it is"
                    + (targets.Length > 0 ? ", or trimmed." : ". Its files use all the cylinders, so it cannot be trimmed.");
            }
            if (!HasCells(path))
            {
                byte[] b = File.ReadAllBytes(path);
                if (TrDosVolume.IsImage(path, b)) { targets = TrDosVolume.IsScl(b) ? new string[] { "trd", "hfe", "d88", "imd" } : new string[] { "hfe", "d88", "imd" }; return TrDosVolume.Describe(b, out preset); }
                if (Geometry.Sampler(b) != null)
                {
                    int akai = AkaiVolume.Blocks(b);
                    preset = akai > 0 ? AkaiVolume.Preset(akai) : EnsoniqVolume.Preset(EnsoniqVolume.Blocks(b));
                    targets = new string[] { "hfe", "imd" };
                    return preset + " image.";
                }
                string bbc = BbcName(path, b);
                if (bbc != "")
                {
                    preset = bbc;
                    targets = DiskConvert.TrimTo(path, b) > 0 ? new string[] { "hfe", "trim" } : new string[] { "hfe" };
                    if (!DiskSource.IsBbcAdfsImage(b)) return bbc + " image, single density" + (targets.Length > 1 ? ", longer than its disk." : ".");
                    Geometry g = DiskConvert.BbcGeometry(b);
                    int have = g.Cylinders * g.Heads * 16, total = DiskConvert.BbcSectors(b);
                    if (total > have) return bbc + " image, but it holds only the first side of a 640K disk.";
                    return bbc + " image" + (g.Cylinders == 80 && b.Length <= 163840 ? ", but it holds only the first 40 tracks." : targets.Length > 1 ? ", longer than its disk." : ".");
                }
                byte[] apple = AppleII.Sectors(path, b, out note);
                if (apple != null)
                {
                    preset = AppleII.Preset;
                    targets = AppleII.Is2mg(b) ? new string[] { "img" } : apple != b ? new string[] { "img", "2mg" } : new string[] { "2mg" };
                    return "Apple II 800K" + (AppleII.Is2mg(b) ? ", 2MG image." : apple != b ? ", DiskCopy 4.2 image." : " image.") + note
                        + (AppleII.IsProDos(apple, 1024) ? "" : " It has no ProDOS files.");
                }
                if (ReadSectors(path, out note).Length == 143360) return "Apple II 5.25\" image: its files can be listed, but it can be neither written nor converted.";
                if (Mac.IsImage(b))
                {
                    int data = ReadSectors(path, out note).Length;
                    preset = data == 409600 ? "Macintosh 400K" : "Macintosh 800K";
                    if (data != b.Length) targets = new string[] { "img" };
                    return preset + (data == b.Length ? " image" : ", DiskCopy 4.2 image") + "." + note;
                }
                if (ReadSectors(path, out note).Length == Geometry.Pc98LongBytes)
                {
                    targets = new string[] { "trim" };
                    return "PC-98 or X68000 image with 80 cylinders instead of 77: trim it before any other conversion.";
                }
            }
            List<string> full = new List<string>();
            D88 d88 = D88.Is(path) ? D88.Load(path) : null;
            Stx stx = Stx.Is(path) ? Stx.Load(path) : null;
            FormatDetector r = FormatDetector.Detect(Streams(d88 != null ? d88.ToCells(full) : stx != null ? stx.ToCells() : Load(path), FormatDetector.FinalTrack));
            if (ext == ".fdi" && d88 == null)
            {
                if (r.Preset == "Sharp X68000") { r.Preset = "PC-98 1.2M"; r.Text = r.Text.Replace("Sharp X68000 or PC-98", "PC-98 1.2M"); r.Note = ""; }
                note = " - FDI image.";
            }
            if (stx != null)
            {
                if (r.Preset.StartsWith("PC") || r.Preset.StartsWith("SAM") || r.Preset.StartsWith("MSX"))
                {
                    // The same sectors as other computers, but these images are only of Atari disks.
                    r.Preset = r.Text.Contains("one side") ? "Atari ST single sided" : "Atari ST"; r.Note = "";
                    r.Text = "Atari ST" + r.Text.Substring(Math.Max(0, r.Text.IndexOf(" (")));
                }
                note = " - STX image" + (stx.Protected.Count == 0 ? ", no protection found." : ". Protected tracks: " + Short(stx.Protected) + ".");
                if (stx.OwnTracks > 0) note += " It cannot become a sector image, because some tracks have no sectors.";
                if (stx.Failed.Count > 0) note += " Sectors that cannot be created again as they were: " + Short(stx.Failed) + ".";
            }
            if (Udi.Is(path)) note = " - UDI image.";
            bool msa = !HasCells(path) && Msa.Is(path);
            if (msa)
            {
                Geometry g = Msa.GeometryOf(File.ReadAllBytes(path));
                string own;
                ReadSectors(path, out own);
                // These images are only of Atari disks.
                r.Preset = g.Sectors > 11 ? "Atari ST 1.44M" : g.Heads == 1 ? "Atari ST single sided" : "Atari ST"; r.Note = "";
                r.Text = string.Format("Atari ST ({0} sectors of 512 bytes, {1})", g.Sectors, g.Heads == 1 ? "one side" : "two sides");
                note = string.Format(" - MSA image, {0} cylinders.", g.Cylinders) + own;
            }
            if (d88 != null)
            {
                if (d88.Tracks.Count == 0) return d88.Kind + " image of an unformatted disk: there is nothing to write or to convert.";
                // The notes of the detector when the boot sector does not describe the disk.
                bool guessed = r.Note.Contains("no format data") || r.Note.Contains("special format");
                bool japanese = d88.Kind == "D88" || d88.Kind == "FDD", old = d88.Kind == "IMD" || d88.Kind == "TD0";
                if (japanese && r.Text.StartsWith("Spectrum TR-DOS or"))
                {
                    // The same sectors as TR-DOS, but this image is of a Japanese computer.
                    r.Preset = d88.Media == 0 ? "PC-88 / Sharp X1 / FM-7 320K" : "";
                    r.Text = "PC-88, Sharp X1, FM-7 or similar, 16 sectors of 256 bytes, double density"; r.Note = "";
                }
                else if (r.Preset == "Sharp X68000" && d88.Kind == "FDD" && r.Note != "")
                {
                    r.Preset = "PC-98 1.2M"; r.Note = ""; // the format of a PC-98 emulator
                    r.Text = r.Text.Replace("Sharp X68000 or PC-98", "PC-98 1.2M");
                }
                else if (japanese && guessed && d88.Media == 0)
                {
                    // The sectors of a PC or an Atari disk, but it is of another computer.
                    r.Text = "PC-88, Sharp X1, FM-7 or similar, own format" + r.Text.Substring(r.Text.IndexOf(" (")); r.Preset = ""; r.Note = "";
                }
                else if (d88.Kind == "FDI" && !r.Text.StartsWith("Spectrum") && (guessed || !r.Preset.StartsWith("PC") && !r.Preset.StartsWith("SAM")))
                {
                    // Only disks of the Spectrum are in these images.
                    r.Text = "Spectrum disk with its own format" + r.Text.Substring(Math.Max(0, r.Text.IndexOf(" ("))); r.Preset = ""; r.Note = "";
                }
                else if (d88.Kind == "DSK" && !r.Text.StartsWith("Spectrum") && !r.Text.StartsWith("Amstrad") && (guessed || r.Preset.StartsWith("Atari") || r.Preset.StartsWith("MSX")))
                {
                    r.Preset = r.Text.Contains("(9 sectors of 512 bytes") && r.Text.Contains("one side") ? "Spectrum +3 / Amstrad PCW 180K (3\" drive)" : "";
                    r.Text = "Amstrad or Spectrum +3 disk with its own format" + r.Text.Substring(Math.Max(0, r.Text.IndexOf(" ("))); r.Note = "";
                }
                else if (old && r.Preset != "" && !r.Preset.StartsWith("Ensoniq") && (r.Preset.StartsWith("Atari") && guessed || FromZero(d88)))
                {
                    r.Text = "CP/M or another old computer" + r.Text.Substring(r.Text.IndexOf(" (")); r.Preset = ""; r.Note = "";
                }
                note = string.Format(" - {2} image, {0}{1}.", d88.MediaName, d88.Name == "" ? "" : ", \"" + d88.Name + "\"", d88.Kind);
                if (d88.Weak > 0) note += string.Format(" Weak sectors: {0}. They are written with fixed data, so the copy protection may not work.", d88.Weak);
                if (d88.Mixed > 0) note += string.Format(" Left out, because in another density than their track: {0} sectors.", d88.Mixed);
                if (d88.Nameless > 0) note += string.Format(" Left out, because they have no header: {0} sectors.", d88.Nameless);
                if (d88.Broken > 0) note += string.Format(" The file is damaged: {0} sectors are wrong.", d88.Broken);
                if (d88.Unused > 0) note += string.Format(" Free sectors whose data is not in the image: {0}.", d88.Unused);
                if (full.Count > 0) note += " Some tracks hold more data than a real one: it cannot be written, nor become an HFE.";
            }
            preset = r.Preset;
            bool acorn = r.Preset.StartsWith("Acorn"), big = r.Preset.StartsWith("Sharp") || r.Preset.StartsWith("PC-98") || r.Preset.EndsWith("1.2M") || r.Preset.EndsWith("1.44M");
            List<string> l = new List<string>();
            if (!HasCells(path))
            {
                if (!acorn) l.Add("img");
                if (big && !msa && ext != ".dim") l.Add("dim");
                if (!msa && IsAtari(r)) l.Add("msa");
                l.Add("hfe");
                if (acorn) l.Add("apd");
            }
            else
            {
                bool sectors = acorn || big;
                foreach (string p in new string[] { "PC", "MSX", "Atari", "SAM", "Akai", "Ensoniq" }) sectors |= r.Preset.StartsWith(p);
                if (sectors && !r.Preset.StartsWith("PC-88") && (stx == null || stx.OwnTracks == 0)) { l.Add("img"); if (IsAtari(r)) l.Add("msa"); }
                if (big) l.Add("dim");
                if (r.Preset.StartsWith("Amiga")) l.Add("adf");
                if (r.Preset == TrDosVolume.Preset && r.Text.StartsWith("Spectrum TR-DOS (")) l.Add("trd");
                if (r.Preset.StartsWith("BBC ADFS")) l.Add("adfs");
                if (r.Preset.StartsWith("BBC DFS")) l.Add("dfs");
                if (ext == ".apd" || ext == ".udi" || stx != null || d88 != null && full.Count == 0) l.Add("hfe"); else if (acorn) l.Add("apd");
            }
            if (stx != null) l.Add("hfe3");
            if (stx == null && (d88 == null || d88.Kind != "D88") && (r.Preset.StartsWith("PC") || r.Text.StartsWith("Sharp") || r.Text.StartsWith("Spectrum") || r.Text.StartsWith("Unknown MFM") || r.Text.StartsWith("CP/M disk"))) l.Add("d88");
            // Any disk with MFM or FM sectors.
            if (d88 != null && d88.Kind != "IMD" || stx == null && d88 == null && !r.Preset.StartsWith("Amiga")) l.Add("imd");
            targets = l.ToArray();
            return r.Text + (r.Note == "" ? "" : " - " + r.Note.Trim()) + note;
        }

        /// <summary>A disk that an Atari ST reads. Those of PCs have the same sectors, and many games have no format data to tell them apart.</summary>
        static bool IsAtari(FormatDetector r) { return r.Preset.StartsWith("Atari ST") || r.Preset == "PC 3.5\" 720K"; }

        static bool FromZero(D88 d)
        {
            int n = 0;
            foreach (List<Sector> t in d.Tracks.Values) if (t.Exists(delegate(Sector s) { return s.R == 0 && s.N == 2; })) n++;
            return n * 2 > d.Tracks.Count;
        }

        static string Short(List<string> l)
        {
            return l.Count <= 6 ? string.Join(", ", l.ToArray()) : string.Join(", ", l.GetRange(0, 5).ToArray()) + string.Format(" and {0} more", l.Count - 5);
        }

        static IEnumerable<KeyValuePair<int, FluxStream>> Streams(CellDisk d) { return Streams(d, d.Cylinders - 1); }

        static IEnumerable<KeyValuePair<int, FluxStream>> Streams(CellDisk d, int last)
        {
            for (int c = 0; c < d.Cylinders && c <= last; c++)
                for (int h = 0; h < d.Heads; h++)
                    if (d.Tracks[c, h] != null && d.Tracks[c, h].Cells.Length > 0)
                        yield return new KeyValuePair<int, FluxStream>(c * 2 + h, FluxStream.Parse(FluxStream.Build(d.Tracks[c, h].Cells, d.Tracks[c, h].CellUs, 2, d.Tracks[c, h].Widths)));
        }

        /// <summary>The flux of a track of an image, null when it has none.</summary>
        internal static FluxStream Stream(CellDisk d, int key)
        {
            CellTrack t = d != null && key >= 0 && key / 2 < d.Cylinders && key % 2 < d.Heads ? d.Tracks[key / 2, key % 2] : null;
            return t == null || t.Cells.Length == 0 ? null : FluxStream.Parse(FluxStream.Build(t.Cells, t.CellUs, 2, t.Widths));
        }

        /// <summary>A track with no pulses, or with the same byte from the beginning to the end.</summary>
        internal static bool IsEmpty(CellDisk d, int key)
        {
            CellTrack t = d != null && key / 2 < d.Cylinders && key % 2 < d.Heads ? d.Tracks[key / 2, key % 2] : null;
            if (t == null) return true;
            int pulses = 0, same = 0;
            for (int i = 0; i < t.Cells.Length; i++) { if (t.Cells[i] != 0) pulses++; if (i >= 16 && t.Cells[i] == t.Cells[i - 16]) same++; }
            return pulses < 1000 || same > t.Cells.Length * 0.97;
        }

        /// <summary>
        /// The tracks of an image that describes them, for the map, and their cells. Null for the others, which have only the data of the sectors.
        /// </summary>
        internal static Dictionary<int, TrackAnalysis> Tracks(string path, out CellDisk cells)
        {
            cells = null;
            if (!HasCells(path)) return null;
            // A track can list more sectors than its signal gives back: too many of them, or of sizes that do not exist.
            Dictionary<int, TrackAnalysis> listed = null;
            if (D88.Is(path)) { D88 d = D88.Load(path); listed = d.Analyses(); cells = d.ToCells(new List<string>()); }
            else if (Stx.Is(path)) { Stx s = Stx.Load(path); listed = s.Analyses(); cells = s.ToCells(); }
            else cells = Load(path);
            CellDisk all = cells;
            TrackAnalysis[] found = new TrackAnalysis[all.Cylinders * 2];
            ParallelOptions few = new ParallelOptions(); few.MaxDegreeOfParallelism = Math.Max(1, Math.Min(6, Environment.ProcessorCount - 1));
            Parallel.For(0, found.Length, few, delegate(int key) { FluxStream s = Stream(all, key); if (s != null) found[key] = Mfm.Analyse(s); });
            Dictionary<int, TrackAnalysis> r = new Dictionary<int, TrackAnalysis>();
            for (int key = 0; key < found.Length; key++)
            {
                TrackAnalysis own = null;
                if (listed != null && !listed.TryGetValue(key, out own)) continue; // added only to erase an old disk
                if (own != null && (found[key] == null || found[key].Best().Count < own.Best().Count)) r[key] = own;
                else if (found[key] != null) r[key] = found[key];
            }
            return r;
        }

        /// <summary>The sectors of an image. Those of a D88 are taken as they are, also when they would not fit on a disk.</summary>
        static List<Dictionary<int, TrackAnalysis>> Analyse(string path)
        {
            Dictionary<int, TrackAnalysis> a = new Dictionary<int, TrackAnalysis>();
            if (D88.Is(path)) a = D88.Load(path).Analyses();
            else if (Stx.Is(path)) a = Stx.Load(path).Analyses();
            else foreach (KeyValuePair<int, FluxStream> s in Streams(Load(path))) a[s.Key] = Mfm.Analyse(s.Value);
            List<Dictionary<int, TrackAnalysis>> l = new List<Dictionary<int, TrackAnalysis>>(); l.Add(a);
            return l;
        }

        /// <summary>target: img (any plain sector image), dim, msa (Atari ST), hfe, hfe3, apd, adf (Amiga) adfs or dfs (BBC), trd (Spectrum), d88, imd, 2mg (Apple II). Returns what to tell the user.</summary>
        public static string Run(string source, string target, string output)
        {
            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose another name: the original image is not overwritten.");
            string ext = Ext(source), msg, note = "";
            if (ext == ".raw") throw new NotSupportedException("This is a RAW dump: use the Read page.");
            if (ext == ".ipf" || ext == ".g64") throw new NotSupportedException("IPF and G64 images cannot be converted.");
            if (ext == "." + target && target != "adf") throw new ArgumentException("The source is already in this format.");
            long size = new FileInfo(source).Length;
            bool archimedes = Geometry.Archimedes(source, size) != null;
            bool bbc = !HasCells(source) && size <= 655360 && BbcName(source, File.ReadAllBytes(source)) != "";
            if (bbc && target != "hfe") throw new NotSupportedException("A BBC image can become only an HFE or a RAW dump.");
            if (ext == ".adf" && !archimedes && !bbc) throw new NotSupportedException("Amiga ADF images cannot be converted.");
            if (target == "trd" && !HasCells(source) && TrDosVolume.IsScl(File.ReadAllBytes(source)))
            {
                File.WriteAllBytes(output, ReadSectors(source, out note));
                return "TRD image created: 80 cylinders, 2 side(s)." + note;
            }
            if (!HasCells(source) && target != "hfe" && target != "d88" && target != "imd" && TrDosVolume.IsImage(source, File.ReadAllBytes(source))) throw new NotSupportedException("A TR-DOS disk cannot be stored in this format.");
            if (!HasCells(source) && !bbc)
            {
                byte[] b = File.ReadAllBytes(source), apple = AppleII.Sectors(source, b, out note);
                if (apple != null)
                {
                    if (target != "img" && target != "2mg") throw new NotSupportedException("An Apple II disk cannot be stored in this format.");
                    File.WriteAllBytes(output, target == "2mg" ? AppleII.Build2mg(apple) : apple);
                    return "Image created: Apple II 800K." + note;
                }
                if (target == "2mg") throw new NotSupportedException("Only an Apple II disk can become a 2MG image.");
                if (Mac.IsImage(b))
                {
                    if (target != "img" || !Mac.IsDiskCopy(b)) throw new NotSupportedException("A Macintosh disk cannot be stored in this format.");
                    byte[] plain = Mac.ReadDiskCopy(b, out note);
                    File.WriteAllBytes(output, plain);
                    return string.Format("Image created: Macintosh {0}K.", plain.Length / 1024) + note;
                }
            }
            if (target == "hfe" || target == "hfe3")
            {
                CellDisk d = Load(source);
                bool fm = SingleDensity(d);
                // The shorter cells of 11 sectors are only for a real drive.
                foreach (CellTrack t in d.Tracks) if (t != null && t.CellUs == 1.96) t.CellUs = 2;
                if (Udi.Is(source)) Udi.OneRate(d);
                if (Stx.Is(source))
                {
                    // The lengths of the tracks differ a little, but they were all written at the same rate.
                    foreach (CellTrack t in d.Tracks)
                        if (t != null)
                        {
                            t.CellUs = 2;
                            if (t.Widths != null || Array.IndexOf(t.Cells, CellTrack.WeakPulse) >= 0) note = target == "hfe3" ? " Weak bits and changes of speed are kept." : " Weak bits and changes of speed are lost in this HFE: version 3 keeps them.";
                        }
                }
                if (target == "hfe3") HfeV3.Save(d, OneRate(d), output, fm); else DiskConvert.SaveHfe(d, OneRate(d), output, fm);
                return string.Format("HFE created: {0} cylinders, {1} side(s).", d.Cylinders, d.Heads) + Note(source) + note;
            }
            if (target == "apd") return Apd.FromTracks(Streams(Load(source)), output) + Note(source);

            byte[] image;
            int missing;
            Geometry made = new Geometry();
            if (target == "d88")
            {
                if (D88.Is(source) && D88.Load(source).Kind == "D88") throw new ArgumentException("The source is already in this format.");
                File.WriteAllBytes(output, D88.Build(Analyse(source), Path.GetFileNameWithoutExtension(source), out msg));
                return msg + Note(source);
            }
            if (target == "imd")
            {
                string name = Path.GetFileNameWithoutExtension(source);
                D88 d = D88.Is(source) ? D88.Load(source) : D88.Parse(D88.Build(Analyse(source), name, out msg));
                File.WriteAllBytes(output, Imd.Build(d, d.Name == "" ? name : d.Name, out msg));
                return msg + Note(source);
            }
            if (target == "trd")
            {
                if (!HasCells(source)) throw new ArgumentException("Only an image that describes its sectors can become a TRD one.");
                File.WriteAllBytes(output, TrDosVolume.BuildImage(Analyse(source)[0], out msg));
                return msg;
            }
            if (target == "adf")
            {
                if (!HasCells(source)) throw new ArgumentException("Only an HFE image can hold an Amiga disk.");
                image = DiskConvert.BuildAdf(Analyse(source), out msg, out missing);
            }
            else if ((target == "adfs" || target == "dfs") && !HasCells(source)) throw new ArgumentException("Only an HFE image can become a BBC one.");
            else if (HasCells(source)) image = DiskConvert.BuildImg(Analyse(source), out msg, out missing, DiskConvert.SidesFor(output), made);
            else
            {
                Geometry g = DiskConvert.PlainGeometry(source, out image, out note);
                if (image.Length == Geometry.Pc98LongBytes) throw new InvalidDataException(DiskConvert.LongImage);
                if (g == null) throw new InvalidDataException(string.Format("Unsupported image size: {0} bytes", image.Length));
                // The extension is all that tells an 800K Archimedes image from the others.
                if (target == "img" && archimedes != (Geometry.Archimedes(output, image.Length) != null))
                    throw new ArgumentException("Only Archimedes images use the .adf extension.");
                msg = string.Format("Image created: {0} cylinders, {1} side(s), {2} sectors.", g.Cylinders, g.Heads, g.Sectors);
                made = g;
            }
            File.WriteAllBytes(output, target == "dim" ? Dim.Build(image) : target == "msa" ? Msa.Build(image, made) : image);
            return msg + note;
        }

        static string Note(string source)
        {
            string note = "";
            if (Ext(source) == ".dim" && !D88.Is(source)) ReadSectors(source, out note);
            return note;
        }

        /// <summary>Tells a disk with only single density tracks.</summary>
        static bool SingleDensity(CellDisk d)
        {
            foreach (CellTrack t in d.Tracks) if (t != null && t.Cells.Length > 0 && t.CellUs < 3) return false;
            return true;
        }

        /// <summary>An HFE has one data rate: slower tracks get empty cells in between. Returns the rate in kbit/s.</summary>
        static int OneRate(CellDisk d)
        {
            double cell = 0;
            foreach (CellTrack t in d.Tracks) if (t != null && t.Cells.Length > 0 && (cell == 0 || t.CellUs < cell)) cell = t.CellUs;
            if (cell == 0) throw new InvalidDataException("This image is empty.");
            // Single density tracks alone fit the double density rate.
            if (cell > 3) cell /= 2;
            foreach (CellTrack t in d.Tracks)
            {
                if (t == null || t.Cells.Length == 0) continue;
                int times = (int)Math.Round(t.CellUs / cell);
                if (Math.Abs(t.CellUs / cell - times) > 0.05) throw new InvalidDataException("The densities of this disk cannot be stored in one HFE.");
                if (times == 1) continue;
                byte[] cells = new byte[t.Cells.Length * times];
                for (int i = 0; i < t.Cells.Length; i++) cells[i * times] = t.Cells[i];
                t.Cells = cells; t.CellUs = cell;
            }
            return (int)Math.Round(500 / cell);
        }
    }
}
