// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;

namespace KryoFluxGui
{
    /// <summary>Recognises the format of a disk from the stream files of its first tracks.</summary>
    public sealed class FormatDetector
    {
        public string Preset = "";      // built-in read preset, empty when none fits
        public string Text = "";        // what was found
        public string Note = "";        // doubts, or changes made to the preset
        public string TrackStep = "";   // overrides the preset when not empty
        public int LastTrack = -1;      // overrides the preset when not negative

        /// <summary>The format normally has a file system known to the Files page.</summary>
        public bool HasFiles
        {
            get
            {
                foreach (string p in new string[] { "PC", "MSX", "Atari", "Sharp", "Acorn", "Amiga", "Macintosh", "Apple II 3.5", "BBC", "SAM", "Akai", "Ensoniq" }) if (Preset.StartsWith(p)) return true;
                return listed;
            }
        }

        bool listed;                    // no preset, but its files can be read, if the directory is where it should be

        /// <summary>First and last tracks that a detection can use.</summary>
        public const int FirstTrack = 0, FinalTrack = 5;

        bool sure;                      // more tracks would not change the result
        bool needsStep;                 // only the distance of the tracks is missing
        public int Step = 1;            // 2 for a 40-track disk in an 80-track drive

        /// <summary>
        /// Tracks to read before the result can be trusted, null when it already can. Track 0 is enough for most disks,
        /// track 2 tells the distance of the tracks and track 4 holds the system of SAM disks. read: the tracks this
        /// result comes from.
        /// </summary>
        public int[] Missing(ICollection<int> read)
        {
            if (sure || read.Contains(FinalTrack)) return null;
            return needsStep && !read.Contains(2) ? new int[] { 2, 2 } : new int[] { FinalTrack - 1, FinalTrack };
        }

        public static FormatDetector Detect(string folder) { return Detect(FirstStreams(folder)); }

        static IEnumerable<KeyValuePair<int, FluxStream>> FirstStreams(string folder)
        {
            foreach (KeyValuePair<int, string> f in DiskConvert.FindTracks(folder))
                if (f.Key / 2 <= FinalTrack) yield return new KeyValuePair<int, FluxStream>(f.Key, FluxStream.Load(f.Value));
        }

        public static FormatDetector Detect(IEnumerable<KeyValuePair<int, FluxStream>> tracks)
        {
            Dictionary<int, TrackAnalysis> ibm = new Dictionary<int, TrackAnalysis>(), fm = new Dictionary<int, TrackAnalysis>();
            bool prodos = false;
            int amiga = 0, amigaHd = 0, c64 = 0, mac = 0, macSides = 1, flux = 0, empty = 0;
            foreach (KeyValuePair<int, FluxStream> f in tracks)
            {
                FluxStream s = f.Value;
                if (s.Flux.Length > 1000) flux++;
                TrackAnalysis a = Mfm.Analyse(s);
                int n = a.Amiga ? a.Best().Count : 0;
                if (a.Mac && a.GoodCount > 0)
                {
                    mac++; if (f.Key % 2 == 1) macSides = 2;
                    if (f.Key == 0) foreach (Sector b in a.Best().Values) prodos |= b.R == 2 && b.DataOk && AppleII.IsProDos(b.Data, 0);
                }
                else if (a.Fm && a.GoodCount > 0) fm[f.Key] = a;
                else if (!a.Amiga && !a.Mac && !a.Fm && a.GoodCount > 0) ibm[f.Key] = a;
                else if (n >= 6) { amiga++; if (n > 11) amigaHd++; }
                else if (CountC64(s) >= 10) c64++;
                else if (s.Flux.Length > 1000 && IsUnformatted(s)) empty++;
            }
            if (fm.Count > ibm.Count && fm.Count >= amiga && fm.Count >= c64 && fm.Count >= mac) return DetectFm(fm);
            if (ibm.Count > 0 && ibm.Count >= amiga && ibm.Count >= c64 && ibm.Count >= mac) return DetectIbm(ibm);
            FormatDetector r = new FormatDetector();
            r.sure = mac + amiga + c64 > 0;
            if (mac > 0 && mac >= amiga && mac >= c64)
            {
                r.Preset = prodos ? AppleII.Preset : macSides == 2 ? "Macintosh 800K" : "Macintosh 400K";
                r.Text = r.Preset + " (GCR)";
            }
            else if (amiga > 0 && amiga >= c64)
            {
                r.Text = amigaHd > 0 ? "Amiga, high density" : "Amiga 880K";
                r.Preset = "Amiga ADF";
            }
            else if (c64 > 0)
            {
                r.Text = "Commodore 64 / 1541";
                r.Preset = "Commodore 64 D64";
                r.Note = "For a protected disk use the G64 preset.";
            }
            else if (flux > 0 && empty == flux)
            {
                r.Text = "Unformatted or erased disk: the first tracks hold only noise.";
                r.Note = "If it should contain data, check its surface and the drive head.";
            }
            else r.Text = flux == 0 ? "Nothing could be read." : "Unknown format or damaged first tracks.";
            return r;
        }

        static void Vote(Dictionary<int, int> votes, int value)
        {
            int n;
            votes.TryGetValue(value, out n);
            votes[value] = n + 1;
        }

        static int Winner(Dictionary<int, int> votes)
        {
            int best = 0, count = 0;
            foreach (KeyValuePair<int, int> v in votes) if (v.Value > count) { best = v.Key; count = v.Value; }
            return best;
        }

        /// <summary>Single density disks: only those of the BBC with DFS are known.</summary>
        static FormatDetector DetectFm(Dictionary<int, TrackAnalysis> tracks)
        {
            FormatDetector r = new FormatDetector();
            Dictionary<int, int> counts = new Dictionary<int, int>(), sizes = new Dictionary<int, int>();
            bool both = false, stepKnown = false;
            r.Step = DiskConvert.DetectStep(tracks);
            foreach (KeyValuePair<int, TrackAnalysis> t in tracks)
            {
                both |= t.Key % 2 == 1;
                if (t.Key / 2 % r.Step != 0) continue;
                Dictionary<int, Sector> best = t.Value.Best();
                Vote(counts, best.Count);
                foreach (Sector s in best.Values)
                {
                    Vote(sizes, s.N);
                    if (t.Key >= 4 && t.Key % 4 == 0 && (s.C == t.Key / 2 || s.C == t.Key / 4)) stepKnown = true;
                }
            }
            string seen = string.Format("{0} sectors of {1} bytes, single density, {2}", Winner(counts), 128 << (Winner(sizes) & 7), both ? "two sides" : "one side");
            TrackAnalysis first, second;
            tracks.TryGetValue(0, out first); tracks.TryGetValue(1, out second);
            int sides = DfsVolume.Sides(first, second), total = Math.Max(DfsVolume.Total(first), sides == 2 ? DfsVolume.Total(second) : 0);
            if (sides == 0 && CpmVolume.IsPossible(first)) { r.listed = true; r.Text = (Winner(sizes) == 0 ? "CP/M disk in the standard 8\" format, or another disk" : "CP/M disk of an Osborne 1, or of another computer") + " with the same sectors (" + seen + ")"; return r; }
            if (sides == 0) { r.Text = "Unknown single density format (" + seen + ")"; return r; }
            bool eighty = total > 400;
            r.sure = eighty || total > 0 && stepKnown;
            r.needsStep = total > 0 && !r.sure;
            r.Preset = DfsPreset(sides, eighty);
            r.Text = r.Preset + " (" + seen + ")";
            if (total == 0) r.Note = "The number of tracks is a guess, because the catalogue is damaged. ";
            if (!eighty && r.Step == 1 && stepKnown) { r.TrackStep = "1"; r.Note += "The disk has 40 tracks, read without double steps. "; }
            if (sides == 1 && both) r.Note += "The other side is formatted too, but the preset does not save it in the image.";
            return r;
        }

        internal static string DfsPreset(int sides, bool eighty)
        {
            return sides == 1 ? eighty ? "BBC DFS 200K, 80 tracks" : "BBC DFS 100K" : eighty ? "BBC DFS 400K, 80 tracks, two sides" : "BBC DFS 200K, two sides";
        }

        static FormatDetector DetectIbm(Dictionary<int, TrackAnalysis> tracks)
        {
            Dictionary<int, int> counts = new Dictionary<int, int>(), sizes = new Dictionary<int, int>();
            int hd = 0, step = DiskConvert.DetectStep(tracks), side1 = 0, first = 255, swapped = 0, acorn = 0, extra = 0;
            byte[] boot = null, fat = null, dos = null, boot98 = null, map = null, dirE = null;
            foreach (KeyValuePair<int, TrackAnalysis> t in tracks)
            {
                if (t.Key / 2 % step != 0) continue;
                Dictionary<int, Sector> best = t.Value.Best();
                Vote(counts, best.Count);
                if (t.Value.ArchimedesSectors > 0) { acorn++; if (best.Count > t.Value.ArchimedesSectors) extra++; }
                foreach (Sector s in best.Values)
                {
                    Vote(sizes, s.N);
                    first = Math.Min(first, s.R);
                    if (s.H != t.Key % 2) swapped++; else swapped--;
                    if (t.Key == 0 && s.N == 2 && s.DataOk) { if (s.R == 1) boot = s.Data; if (s.R == 2) fat = s.Data; }
                    if (t.Key == 0 && s.N == 1 && s.R == 0 && s.DataOk) map = s.Data;
                    if (t.Key == 0 && s.N == 3 && s.R == 1 && s.DataOk) boot98 = s.Data;
                    if (t.Key == 0 && s.N == 3 && s.R == 2 && s.DataOk) dirE = s.Data;
                    if (t.Key == 8 && (s.N == 2 || s.N == 3) && s.R == 1 && s.DataOk) dos = s.Data;
                }
                if (t.Value.CellUs < 1.33) hd++; else hd--;
                if (t.Key % 2 == 1) side1++;
            }
            int sectors = Winner(counts), n = Winner(sizes), heads = side1 > 0 ? 2 : 1;
            FormatDetector r = new FormatDetector();
            r.Step = step;
            bool uniform = sizes.Count == 1, stepKnown = false;
            foreach (KeyValuePair<int, TrackAnalysis> t in tracks)
                foreach (Sector s in t.Value.Best().Values) if (t.Key >= 4 && t.Key % 4 == 0 && (s.C == t.Key / 2 || s.C == t.Key / 4)) stepKnown = true;
            string seen = string.Format("{0} sectors of {1} bytes, {2} density, {3}", sectors, 128 << (n & 7), hd > 0 ? "high" : "double", heads == 2 ? "two sides" : "one side");

            // Some originals keep a standard SAM directory and store the rest with other sector sizes.
            if (sizes.Count > 1 && hd <= 0 && tracks.ContainsKey(0) && tracks[0].Best().Count == 10 && IsSam(boot, dos) && (IsSamBoot(dos) || (boot[0] & 0x3F) != 0))
            {
                r.Preset = "Unknown disk"; r.Text = "SAM Coupe, custom format (sectors of different sizes)";
                r.Note = "Probably an original disk: an MGT image cannot hold it, so read it as RAW.";
                return r;
            }
            TrackAnalysis zero;
            tracks.TryGetValue(0, out zero);
            if (hd <= 0 && IsTrDos(zero))
            {
                r.listed = true;
                r.sure = uniform && stepKnown;
                r.Text = "Spectrum TR-DOS (" + seen + ")";
                if (uniform && sectors == 16 && heads == 2 && step == 1) r.Preset = TrDosVolume.Preset;
                else if (!uniform || sectors != 16) r.Note = "Some tracks have other sectors: it is a protected or special disk, which a TRD image cannot hold.";
                return r;
            }
            int akai = AkaiVolume.Blocks(zero), ensoniq = akai > 0 ? 0 : EnsoniqVolume.Blocks(zero);
            if (akai + ensoniq > 0)
            {
                r.sure = uniform;
                r.Preset = akai > 0 ? AkaiVolume.Preset(akai) : EnsoniqVolume.Preset(ensoniq);
                r.Text = r.Preset + " (" + seen + ")";
                return r;
            }
            if (n == 3 && sectors == 8 && hd > 0)
            {
                // The disks are identical, only the processor of the boot code tells them apart.
                int code = boot98 != null ? boot98[0] : 0;
                r.sure = uniform && boot98 != null;
                if (code == 0xEB || code == 0xE9) { r.Preset = "PC-98 1.2M"; r.Text = "PC-98 1.2M (" + seen + ")"; }
                else if (boot98 != null && boot98[0] == 'I' && boot98[1] == 'P' && boot98[2] == 'L' && boot98[3] == '4')
                {
                    r.Preset = "FM Towns 1.2M"; r.Text = "FM Towns 1.2M (" + seen + ")";
                }
                else
                {
                    r.Preset = "Sharp X68000"; r.Text = (code == 0x60 ? "Sharp X68000 (" : "Sharp X68000 or PC-98 (") + seen + ")";
                    if (code != 0x60) r.Note = "The boot sector does not tell which one: the preset reads both.";
                }
                return r;
            }
            if (acorn * 2 > tracks.Count && heads == 2)
            {
                r.Preset = hd > 0 ? "Acorn Archimedes 1600K" : "Acorn Archimedes 800K";
                // The root directory of a D disk is at 400 and that of an E disk at 800.
                string kind = hd > 0 ? "" : IsAdfsDirectory(boot98) ? ", ADFS D" : IsAdfsDirectory(dirE) ? ", ADFS E" : "";
                r.Text = r.Preset + kind + " (" + seen + ")";
                r.sure = kind != "" || hd > 0;
                if (hd <= 0 && kind == "") r.Note = "No ADFS directory found: it may be a disk with its own file system.";
                if (extra > 0) r.Note = (r.Note + " Some tracks have extra sectors: probably a copy protection, which only the RAW files and an APD image keep.").Trim();
                return r;
            }
            if (n == 1 && sectors == 16 && hd <= 0)
            {
                if (first != 0)
                {
                    if (first == 1 && heads == 2 && step == 1) r.Preset = TrDosVolume.Preset;
                    r.Text = "Spectrum TR-DOS or another format with 16 sectors (" + seen + ")";
                    return r;
                }
                // The free space map tells the size of the disk, in sectors.
                int size256 = map == null ? 0 : map[252] | map[253] << 8 | map[254] << 16;
                bool known = size256 == 640 || size256 == 1280 || size256 == 2560;
                r.sure = uniform && known && size256 != 640;
                if (!known) size256 = step == 2 ? 640 : heads == 2 ? 2560 : 1280;
                string name = "BBC ADFS " + size256 / 4 + "K";
                r.Preset = name; r.Text = name + " (" + seen + ")";
                if (!known) r.Note = "The size is a guess, because the free space map is missing. ";
                if (step == 2) { r.TrackStep = "2"; r.LastTrack = 83; r.Note += "40-track disk in an 80-track drive. "; }
                if (heads == 2 && size256 != 2560) r.Note += "The other side is formatted too, but the preset does not save it in the image.";
                return r;
            }
            if (n == 3 && sectors == 9 && hd > 0)
            {
                bool high = false;
                foreach (TrackAnalysis t in tracks.Values) foreach (Sector s in t.Best().Values) high |= s.R > 9;
                r.listed = true;
                r.Text = "Sharp X68000 " + (high ? "2HS" : "2HDE") + ", 1440K (" + seen + ")";
                return r;
            }
            if (n == 3 && sectors == 5 && first == 1 && hd <= 0 && zero != null && IsIsDos(zero))
            {
                r.Text = "Spectrum iS-DOS (" + seen + ")";
                r.Note = "Its files cannot be listed.";
                return r;
            }
            if (n == 3 && sectors == 5 && first == 1 && hd <= 0 && (zero == null || zero.GoodCount == 0 || CpmVolume.IsPossible(zero)))
            {
                r.listed = true;
                r.Text = "CP/M disk of a Morrow, of an Osborne or of another computer with the same sectors (" + seen + ")";
                return r;
            }
            if (n != 2)
            {
                r.Text = "Unknown MFM format (" + seen + ")";
                return r;
            }

            if (sectors == 10 && hd <= 0 && heads == 2 && swapped > 0)
            {
                r.Text = "Commodore 1581 (" + seen + ", side numbers swapped)";
                return r;
            }
            if (sectors == 10 && hd <= 0 && heads == 2 && IsSam(boot, dos))
            {
                r.Preset = "SAM Coupe 800K"; r.Text = "SAM Coupe 800K (" + seen + ")";
                r.Note = "A Spectrum +D or DISCiPLE disk looks the same.";
                return r;
            }

            if (sectors == 10 && hd <= 0 && zero != null && CpmVolume.IsPossible(zero))
            {
                r.listed = true;
                r.Text = "CP/M disk of a Kaypro, or of another computer with the same sectors (" + seen + ")";
                return r;
            }

            if (sectors == 9 && hd <= 0 && (first == 0xC1 || first == 0x41))
            {
                r.listed = true;
                if (heads == 1) r.Preset = "Amstrad CPC 180K (3\" drive)";
                r.Text = "Amstrad CPC, " + (first == 0xC1 ? "data" : "system") + " format (" + seen + ")";
                return r;
            }
            int pcwSides, pcw = sectors >= 8 && sectors <= 10 && hd <= 0 ? CpmVolume.AmstradSize(boot, out pcwSides) : pcwSides = 0;
            if (pcw > 0)
            {
                r.listed = true;
                if (sectors == 9) r.Preset = pcwSides == 1 && pcw <= 42 ? "Spectrum +3 / Amstrad PCW 180K (3\" drive)" : pcwSides == 2 && pcw >= 80 ? "Amstrad PCW 720K" : "";
                r.Text = "Spectrum +3 or Amstrad PCW (" + seen + ")";
                return r;
            }

            // The boot sector describes the disk better than its first tracks can.
            int total = 0;
            if (boot != null && BitConverter.ToUInt16(boot, 11) == 512)
            {
                int bt = BitConverter.ToUInt16(boot, 19), bs = BitConverter.ToUInt16(boot, 24), bh = BitConverter.ToUInt16(boot, 26);
                if (bs >= 8 && bs <= 21 && (bh == 1 || bh == 2) && bt > 0 && bt % (bs * bh) == 0 && bt / (bs * bh) >= 40 && bt / (bs * bh) <= 84)
                {
                    total = bt; sectors = bs; heads = bh;
                }
            }
            bool guessed = total == 0;
            int cylinders = guessed ? 0 : total / (sectors * heads);
            bool described = !guessed; // by the boot sector or by the first byte of the FAT
            if (guessed)
            {
                int media = fat != null && fat[1] == 0xFF && fat[2] == 0xFF ? fat[0] : 0;
                described = media >= 0xF8;
                if (media >= 0xFC || step == 2) cylinders = 40; else cylinders = 80;
                if (media == 0xFC || media == 0xFE) heads = 1;
            }
            bool atari = boot != null && IsAtari(boot, !guessed);
            string size = SizeName(cylinders, heads, sectors);
            r.sure = uniform && (hd > 0 ? size != "" : described && (cylinders > 42 || stepKnown));
            r.needsStep = uniform && hd <= 0 && described && !r.sure;
            if (hd <= 0 && IsMsx(boot))
            {
                r.Preset = size == "PC 3.5\" 720K" ? "MSX 720K" : size == "PC 3.5\" 360K single sided" ? "MSX 360K single sided" : size == "PC 3.5\" 640K" ? "MSX 640K" : size;
                r.Text = "MSX (" + seen + ")";
                return r;
            }
            if (sectors >= 10 && sectors <= 11 && hd <= 0 || atari && hd <= 0 && cylinders > 42)
            {
                r.Preset = heads == 1 ? "Atari ST single sided" : "Atari ST"; r.Text = "Atari ST (" + seen + ")";
                if (!atari) r.Note = "It could also be a PC disk with a special format.";
                return r;
            }
            if (size == "")
            {
                r.Text = "Unknown PC-like format (" + seen + ")";
                return r;
            }
            r.Preset = size; r.Text = size + " (" + seen + ")";
            if (cylinders <= 42 && step == 1) { r.TrackStep = "1"; r.Note = "The disk has 40 tracks, read without double steps. "; }
            if (guessed) r.Note += "The boot sector has no format data: this comes from the sectors only. ";
            if (size == "PC 3.5\" 640K") r.Note += "A PC-98 640K disk, 3.5\" or 5.25\", looks the same.";
            if (hd <= 0 && cylinders > 42 && sectors == 9 && heads == 2) r.Note += "An Atari ST disk formatted for PC looks the same.";
            return r;
        }

        /// <summary>
        /// A SAM disk begins with its directory. A bootable one also has "BOOT" in the first sector of track 4,
        /// where bit 7 and bit 5 of each letter are ignored.
        /// </summary>
        internal static bool IsSam(byte[] directory, byte[] dos)
        {
            if (IsSamBoot(dos)) return true;
            if (directory == null || directory[0] == 0 && BitConverter.ToUInt16(directory, 11) == 512) return false; // the boot sector of a PC-like disk
            for (int e = 0; e < 512; e += 256)
            {
                int type = directory[e] & 0x3F;
                if (type == 0) continue; // free or erased entry
                int track = directory[e + 13], sector = directory[e + 14];
                bool folder = type == 21; // it has no sectors
                if (type > 31 || !folder && ((track & 0x7F) > 79 || track < 4 || sector < 1 || sector > 10)) return false;
                for (int i = 1; i <= 10; i++) if (directory[e + i] < 32 || directory[e + i] > 127) return false;
            }
            return true;
        }

        /// <summary>The ninth sector of a TR-DOS disk describes it.</summary>
        internal static bool IsTrDos(TrackAnalysis first)
        {
            if (first == null || first.Amiga || first.Mac || first.Fm) return false;
            foreach (Sector s in first.Best().Values) if (s.N == 1 && s.R == 9 && s.DataOk && TrDosVolume.IsInfo(s.Data, 0)) return true;
            return false;
        }

        /// <summary>5 sectors with the numbers 1, 2, 3, 4 and 9.</summary>
        static bool IsIsDos(TrackAnalysis first)
        {
            int found = 0;
            foreach (Sector s in first.Best().Values) if (s.N == 3) found |= 1 << s.R;
            return found == 0x21E;
        }

        static bool IsSamBoot(byte[] dos)
        {
            if (dos == null) return false;
            for (int i = 0; i < 4; i++) if ((dos[256 + i] & 0x5F) != "BOOT"[i]) return false;
            return true;
        }

        static bool IsAdfsDirectory(byte[] d)
        {
            if (d == null) return false;
            string id = System.Text.Encoding.ASCII.GetString(d, 1, 4);
            return id == "Hugo" || id == "Nick";
        }

        /// <summary>Name of the read preset for a PC geometry, empty when there is none.</summary>
        static string SizeName(int cylinders, int heads, int sectors)
        {
            if (cylinders <= 42)
            {
                if (heads == 2) return sectors == 9 ? "PC 5.25\" 360K" : sectors == 8 ? "PC 5.25\" 320K" : "";
                return sectors == 9 ? "PC 5.25\" 180K" : sectors == 8 ? "PC 5.25\" 160K" : "";
            }
            if (heads == 1) return sectors == 9 ? "PC 3.5\" 360K single sided" : "";
            switch (sectors)
            {
                case 8: return "PC 3.5\" 640K";
                case 9: return "PC 3.5\" 720K";
                case 15: return "PC 5.25\" 1.2M";
                case 18: return "PC 3.5\" 1.44M";
                case 21: return "PC 3.5\" 1.68M";
                default: return "";
            }
        }

        /// <summary>
        /// MSX disks have the structure of PC ones, but their boot sector holds Z80 code: it begins at 1E with "ret nc",
        /// or it calls the disk system at F37D after "ld c,function": the call alone also appears by chance in the boot
        /// code of IBM DOS 3.2. MSX-DOS 2 disks have a volume identifier.
        /// </summary>
        static bool IsMsx(byte[] boot)
        {
            if (boot == null || boot[0] != 0xEB && boot[0] != 0xE9) return false;
            if (boot[0x1E] == 0xD0) return true;
            if (boot[1] == 0xFE && System.Text.Encoding.ASCII.GetString(boot, 0x20, 6) == "VOL_ID") return true;
            for (int i = 0x1E; i + 4 < boot.Length; i++) if (boot[i] == 0x0E && boot[i + 2] == 0xCD && boot[i + 3] == 0x7D && boot[i + 4] == 0xF3) return true;
            return false;
        }

        static bool IsAtari(byte[] boot, bool hasGeometry)
        {
            int sum = 0;
            for (int i = 0; i < 512; i += 2) sum += boot[i] << 8 | boot[i + 1];
            if ((sum & 0xFFFF) == 0x1234) return true; // executable by TOS
            bool pc = boot[0] == 0xEB || boot[0] == 0xE9 || boot[510] == 0x55 && boot[511] == 0xAA;
            return hasGeometry && !pc;
        }

        /// <summary>
        /// A surface without data gives random pulses with long silences, different at every revolution.
        /// Any recorded format, even an unknown one, repeats itself.
        /// </summary>
        public static bool IsUnformatted(FluxStream s)
        {
            if (s.IndexTime.Length < 3) return false;
            List<double> pulses = new List<double>();
            double t = 0, silence = 0;
            foreach (int f in s.Flux) { t += f; pulses.Add(t); if (f > 20 * FluxStream.TicksPerUs) silence += f; }
            if (silence < t / 4) return false;
            double us = FluxStream.TicksPerUs, repeated = 0;
            int windows = 0;
            // 2 ms windows, compared with the next revolution around the same place.
            for (double at = 10000; at < 150000; at += 28000)
            {
                double from = s.IndexTime[0] + at * us;
                int first = Position(pulses, from), last = Position(pulses, from + 2000 * us);
                if (last - first < 20) continue;
                double best = 0;
                for (double shift = -60; shift <= 60; shift += 0.25)
                {
                    double move = s.IndexTime[1] - s.IndexTime[0] + shift * us;
                    int hits = 0;
                    for (int i = first; i < last; i++)
                    {
                        int k = Position(pulses, pulses[i] + move - us / 4);
                        if (k < pulses.Count && pulses[k] <= pulses[i] + move + us / 4) hits++;
                    }
                    best = Math.Max(best, (double)hits / (last - first));
                }
                repeated += best; windows++;
            }
            return windows == 0 || repeated / windows < 0.25;
        }

        static int Position(List<double> sorted, double value)
        {
            int i = sorted.BinarySearch(value);
            return i < 0 ? ~i : i;
        }

        static readonly int[] Gcr = { 0x0A, 0x0B, 0x12, 0x13, 0x0E, 0x0F, 0x16, 0x17, 0x09, 0x19, 0x1A, 0x1B, 0x0D, 0x1D, 0x1E, 0x15 };

        /// <summary>Different 1541 sector headers with a valid checksum, on the outer tracks (3.25 us at 300 rpm).</summary>
        static int CountC64(FluxStream s)
        {
            int best = 0;
            foreach (double cell in new double[] { 3.25, 3.25 * 300 / 360 })
            {
                List<byte> cells = new List<byte>(); List<double> time = new List<double>();
                Mfm.ToCells(s, cell, cells, time);
                HashSet<int> found = new HashSet<int>();
                int ones = 0;
                for (int i = 0; i + 60 < cells.Count; i++)
                {
                    if (cells[i] != 0) { ones++; continue; }
                    if (ones >= 10)
                    {
                        int[] b = new int[6]; bool ok = true;
                        for (int k = 0; k < 12 && ok; k++)
                        {
                            int v = Array.IndexOf(Gcr, (int)Mfm.Bits(cells, i + k * 5, 5));
                            ok = v >= 0;
                            b[k / 2] = b[k / 2] << 4 | v;
                        }
                        if (ok && b[0] == 8 && b[1] == (b[2] ^ b[3] ^ b[4] ^ b[5]) && b[2] < 21) found.Add(b[3] << 8 | b[2]);
                    }
                    ones = 0;
                }
                best = Math.Max(best, found.Count);
            }
            return best;
        }
    }
}
