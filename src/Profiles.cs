// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>Settings for one kind of disk. Empty values leave the choice to DTC.</summary>
    public sealed class Profile
    {
        public string Name = "";

        // Reading
        public string ImageType = "";   // DTC -i value of the extra image, empty for stream files only
        public string Extension = "";
        public string SectorSize = "";  // -z
        public string SectorCount = ""; // -n
        public string TrackStep = "";   // -k
        public string Rpm = "";         // -v
        public string Side = "";        // -g
        public string ImageEnd = "";    // -oe
        public int Start = 0, End = 83, Revolutions = 5, Density = 0;
        public int Drive = -1;          // -1: keep the current choice
        public string Extra = "";

        // Writing
        public int DriveKind = -1;      // index of the Drive type list, -1: chosen by the program
        public int WriteDensity, WriteStart, WriteEnd = 81;
        public int WriteSide = -1;      // -1: automatic
        public bool Verify = true, Compare = true;
        public string Format = "";      // name of the format for "Format disk", empty for the first one

        public string Base = "";        // for a saved preset, the built-in one it comes from
        int[] kinds = { 0 };            // drive types that suit a built-in preset, the most common first
        string[] formats = new string[0];

        public override string ToString() { return Name; }

        public Profile Clone() { return (Profile)MemberwiseClone(); }

        Profile BuiltInBase { get { return Base == "" ? this : BuiltIn().Find(delegate(Profile p) { return p.Name == Base; }) ?? this; } }

        /// <summary>Drive types that suit this disk, the most common first.</summary>
        public int[] Kinds { get { return BuiltInBase.kinds; } }

        /// <summary>Formats that "Format disk" can write for this disk.</summary>
        public List<DiskFormat> Formats
        {
            get { string[] names = BuiltInBase.formats; return DiskFormat.All().FindAll(delegate(DiskFormat f) { return Array.IndexOf(names, f.Name) >= 0; }); }
        }

        /// <summary>Last track to write with a drive type.</summary>
        public int LastWritten(int kind) { return kind == DriveKind ? WriteEnd : kind == 2 ? 39 : BuiltInBase.WriteEnd; }

        static Profile Make(string name, string type, string ext, string z, string n, string k, string v)
        {
            Profile p = new Profile();
            p.Name = name; p.ImageType = type; p.Extension = ext;
            p.SectorSize = z; p.SectorCount = n; p.TrackStep = k; p.Rpm = v;
            if (k == "2") p.kinds = new int[] { 1, 2 };
            return p;
        }

        Profile OneSide() { Side = "0"; return this; }
        Profile Last(int track) { End = track; return this; }
        Profile ImageLast(int track) { ImageEnd = track.ToString(); return this; } // DTC adds empty tracks to short disks
        Profile In(params int[] driveKinds) { kinds = driveKinds; return this; }
        Profile Can(params string[] formatNames) { formats = formatNames; return this; }

        /// <summary>
        /// 40-track disks are read with a track step of 2, for the usual 80-track drive: Analyze corrects it for the disks
        /// it recognises.
        /// </summary>
        public static List<Profile> BuiltIn()
        {
            List<Profile> l = new List<Profile>();
            l.Add(Make("Unknown disk", "", "", "", "", "", ""));
            l.Add(Make("PC 3.5\" 720K", "4", ".img", "2", "+9", "1", "300").Can("PC 3.5\" 720K"));
            l.Add(Make("PC 3.5\" 1.44M", "4", ".img", "2", "+18", "1", "300").Can("PC 3.5\" 1.44M"));
            l.Add(Make("PC 3.5\" 1.68M", "4", ".img", "2", "+21", "1", "300"));
            l.Add(Make("PC 3.5\" 800K", "4", ".img", "2", "+10", "1", "300"));
            l.Add(Make("PC 3.5\" 640K", "4", ".img", "2", "+8", "1", "300").In(0, 1));
            l.Add(Make("PC 3.5\" 360K single sided", "4", ".img", "2", "+9", "1", "300").OneSide().Can("PC 3.5\" 360K single sided"));
            l.Add(Make("PC 5.25\" 360K", "4", ".img", "2", "+9", "2", "300").Can("PC 5.25\" 360K"));
            l.Add(Make("PC 5.25\" 1.2M", "4", ".img", "2", "+15", "1", "360").In(1).Can("PC 5.25\" 1.2M"));
            l.Add(Make("PC 5.25\" 720K (80 tracks)", "4", ".img", "2", "+9", "1", "300").In(1));
            l.Add(Make("PC 5.25\" 320K", "4", ".img", "2", "+8", "2", "300").Can("PC 5.25\" 320K"));
            l.Add(Make("PC 5.25\" 180K", "4", ".img", "2", "+9", "2", "300").OneSide().Can("PC 5.25\" 180K"));
            l.Add(Make("PC 5.25\" 160K", "4", ".img", "2", "+8", "2", "300").OneSide().Can("PC 5.25\" 160K"));

            l.Add(Make("Amiga ADF", "5", ".adf", "", "", "", "").Can("Amiga 880K OFS", "Amiga 880K FFS"));
            l.Add(Make("Amiga ADF (FFS)", "5", ".adf", "", "", "", "").Can("Amiga 880K FFS"));
            l.Add(Make("Amiga DiskSpare", "12", ".adf", "", "", "", ""));

            // DTC takes the geometry from the disk.
            Profile m8 = Make("Macintosh 800K", "9", ".img", "", "", "", "").Last(79).Can("Macintosh 800K HFS"); m8.WriteEnd = 79; l.Add(m8);
            Profile m4 = Make("Macintosh 400K", "9", ".img", "", "", "", "").OneSide().Last(79).Can("Macintosh 400K MFS"); m4.WriteEnd = 79; l.Add(m4);
            l.Add(Make("Macintosh 1.44M", "4", ".img", "2", "+18", "1", "300").Can("Macintosh 1.44M HFS"));
            l.Add(Make(AppleII.Preset, "9", ".po", "", "", "", "").Last(79).Can("Apple ProDOS 800K"));
            l.Add(Make("Apple II DOS 3.3 DSK", "8a", ".dsk", "", "", "2", "").OneSide());
            l.Add(Make("Apple II DOS 3.3+ sector image", "8", ".img", "", "", "2", "").OneSide());
            l.Add(Make("Apple II DOS 3.2", "7", ".img", "", "", "2", "").OneSide());

            l.Add(Make("Atari ST", "4", ".st", "2", "0", "1", "300").Can("Atari ST 720K"));
            l.Add(Make("Atari ST single sided", "4", ".st", "2", "0", "1", "300").OneSide().Can("Atari ST 360K single sided"));
            l.Add(Make("Atari ST 1.44M", "4", ".st", "2", "+18", "1", "300"));
            l.Add(Make("Atari 8-bit, single density (FM)", "3a", ".xfd", "", "", "2", "").OneSide());
            l.Add(Make("Atari 8-bit, enhanced or double density (MFM)", "4a", ".xfd", "", "", "2", "").OneSide());

            l.Add(Make("MSX 720K", "4", ".dsk", "2", "+9", "1", "300").Can("PC 3.5\" 720K"));
            l.Add(Make("MSX 360K single sided", "4", ".dsk", "2", "+9", "1", "300").OneSide().Can("PC 3.5\" 360K single sided"));
            l.Add(Make("MSX 640K", "4", ".dsk", "2", "+8", "1", "300"));
            l.Add(Make("MSX 320K single sided", "4", ".dsk", "2", "+8", "1", "300").OneSide());

            l.Add(Make("SAM Coupe 800K", "4", ".mgt", "2", "+10", "1", "300").Can("SAM Coupe 800K"));
            l.Add(Make("Spectrum +D / DISCiPLE 800K", "4", ".mgt", "2", "+10", "1", "300").Can("SAM Coupe 800K"));
            l.Add(Make("Spectrum TR-DOS 640K", "4", ".trd", "1", "+16", "1", "300").In(0, 1));
            l.Add(Make("Spectrum Opus Discovery 180K", "4", ".opd", "1", "+18", "2", "300").OneSide());
            // 3" drives have 40 tracks and are connected as they are.
            l.Add(Make("Spectrum +3 / Amstrad PCW 180K (3\" drive)", "4", ".img", "2", "+9", "1", "300").OneSide().Last(41).ImageLast(39).In(2));
            l.Add(Make("Amstrad CPC 180K (3\" drive)", "4", ".img", "2", "+9", "1", "300").OneSide().Last(41).ImageLast(39).In(2));
            l.Add(Make("Amstrad PCW 720K", "4", ".img", "2", "+9", "1", "300"));

            l.Add(Make("Commodore 64 D64", "6", ".d64", "", "", "2", "").OneSide().In(1));
            l.Add(Make("Commodore 64 D64 with error map", "6a", ".d64", "", "", "2", "").OneSide().In(1));
            l.Add(Make("Commodore 64 D64, extended", "24", ".d64", "", "", "2", "").OneSide().In(1));
            l.Add(Make("Commodore 64 G64", "22", ".g64", "", "", "2", "").OneSide().In(1));
            l.Add(Make("Commodore 64 G64 (mastering)", "22a", ".g64", "", "", "2", "").OneSide().In(1));
            string[] loaders = { "15", "MicroProse", "16", "RapidLok", "17", "Datasoft", "18", "Vorpal", "19", "V-MAX!", "20", "Teque", "21", "TDP", "23", "Big Five", "25", "OziSoft" };
            for (int i = 0; i < loaders.Length; i += 2) l.Add(Make("Commodore 64 sectors, " + loaders[i + 1], loaders[i], ".img", "", "", "2", "").OneSide().In(1));

            l.Add(Make("Sharp X68000", "4", ".xdf", "3", "0", "", "360").ImageLast(76).In(1, 0));
            l.Add(Make("Sharp X68000 1.44M", "4", ".xdf", "2", "+18", "1", "300"));
            l.Add(Make("PC-98 1.2M", "4", ".hdm", "3", "+8", "1", "360").ImageLast(76).In(1, 0).Can("PC-98 1.2M"));
            l.Add(Make("FM Towns 1.2M", "4", ".hdm", "3", "+8", "1", "360").ImageLast(76).In(0, 1).Can("FM Towns 1.2M"));
            l.Add(Make("PC-98 1.2M, 15 sectors", "4", ".img", "2", "+15", "1", "360").In(1, 0).Can("PC-98 1.2M, 15 sectors"));
            l.Add(Make("PC-98 640K", "4", ".img", "2", "+8", "1", "300").In(1, 0).Can("PC-98 640K"));
            l.Add(Make("PC-98 720K", "4", ".img", "2", "+9", "1", "300").In(1, 0).Can("PC-98 720K"));
            l.Add(Make("PC-88 / Sharp X1 / FM-7 320K", "4", ".2d", "1", "+16", "2", "300"));

            l.Add(Make("BBC ADFS 160K", "4", ".ads", "1", "16", "1", "").OneSide().Last(39).ImageLast(39).In(1, 2));
            // 80 tracks: BBC Master Compact and Olivetti Prodest PC 128S.
            l.Add(Make("BBC ADFS 320K", "4", ".adm", "1", "16", "1", "300").OneSide().Last(79).In(0, 1));
            l.Add(Make("BBC ADFS 640K", "4", ".adl", "1", "16", "1", "300").Last(79).In(0, 1));
            l.Add(Make("BBC DFS 100K", "3", ".ssd", "1", "+10", "2", "300").OneSide());
            l.Add(Make("BBC DFS 200K, 80 tracks", "3", ".ssd", "1", "+10", "1", "300").OneSide().Last(79).In(1));
            l.Add(Make("BBC DFS 200K, two sides", "3", ".dsd", "1", "+10", "2", "300"));
            l.Add(Make("BBC DFS 400K, 80 tracks, two sides", "3", ".dsd", "1", "+10", "1", "300").Last(79).In(1));
            // Archimedes and Risc PC: ADFS D and E are 800K, F is 1600K.
            l.Add(Make("Acorn Archimedes 800K", "4", ".adf", "3", "5", "1", "300").Last(79));
            l.Add(Make("Acorn Archimedes 1600K", "4", ".adf", "3", "10", "1", "300").Last(79));

            l.Add(Make("Akai S900 / S1000 800K", "4", ".img", "3", "+5", "1", "300").Last(79));
            l.Add(Make("Akai S950 / S1000 1.6M", "4", ".img", "3", "+10", "1", "300").Last(79));
            l.Add(Make("Ensoniq EPS / ASR 800K", "4", ".img", "2", "+10", "1", "300").Last(79));
            l.Add(Make("Ensoniq ASR 1.6M", "4", ".img", "2", "+20", "1", "300").Last(79));
            l.Add(Make("E-mu Emulator", "10", ".img", "", "", "2", "").OneSide());
            l.Add(Make("E-mu Emulator II", "11", ".img", "", "", "1", ""));

            l.Add(Make("Sinclair QL 720K", "4", ".img", "2", "+9", "1", "300"));
            l.Add(Make("Thomson 320K, one side", "4", ".fd", "1", "+16", "1", "300").OneSide().Last(79));
            l.Add(Make("TRS-80 CoCo 160K", "4", ".dsk", "1", "+18", "2", "300").OneSide().Last(69).ImageLast(68));
            l.Add(Make("TRS-80 Model 4 / Dragon 180K", "4", ".dsk", "1", "+18", "2", "300").OneSide().Last(79));
            l.Add(Make("TI-99/4A 90K", "3", ".dsk", "1", "+9", "2", "300").OneSide().Last(79));
            l.Add(Make("Kaypro II / Tatung Einstein 200K", "4", ".img", "2", "+10", "2", "300").OneSide().Last(79));
            l.Add(Make("Osborne 1 200K", "4", ".img", "3", "+5", "2", "300").OneSide().Last(79));
            l.Add(Make("Osborne 1 100K (FM)", "3", ".img", "1", "+10", "2", "300").OneSide().Last(79));
            l.Add(Make("Elektronika BK-0010 800K", "4", ".bkd", "2", "+10", "1", "300").In(1, 0));
            l.Add(Make("DEC RX50 400K", "4", ".img", "2", "+10", "1", "300").OneSide().Last(79).In(1));
            l.Add(Make("DEC RX01 8\"", "13", ".img", "", "", "", "").OneSide().Last(76).In(1));
            l.Add(Make("DEC RX02 8\"", "14", ".img", "", "", "", "").OneSide().Last(76).In(1));
            // From an example of the KryoFlux manual.
            l.Add(Make("8\" FM, 128 bytes, one side", "3", ".img", "0", "", "", "360").OneSide().Last(76).ImageLast(76).In(1));
            return l;
        }

        string Serialize()
        {
            return string.Join("|", new string[] { ImageType, Extension, SectorSize, SectorCount, TrackStep, Rpm, Side, ImageEnd,
                Start.ToString(), End.ToString(), Revolutions.ToString(), Density.ToString(), Extra.Replace("|", " "), Drive.ToString(),
                Base, DriveKind.ToString(), WriteDensity.ToString(), WriteStart.ToString(), WriteEnd.ToString(), WriteSide.ToString(), Verify ? "1" : "0", Compare ? "1" : "0", Format });
        }

        static Profile Deserialize(string name, string v)
        {
            string[] f = v.Split('|');
            if (f.Length < 13) return null;
            Profile p = Make(name, f[0], f[1], f[2], f[3], f[4], f[5]);
            p.Side = f[6]; p.ImageEnd = f[7]; p.Extra = f[12];
            if (!int.TryParse(f[8], out p.Start) || !int.TryParse(f[9], out p.End) || !int.TryParse(f[10], out p.Revolutions) || !int.TryParse(f[11], out p.Density)) return null;
            if (f.Length < 14 || !int.TryParse(f[13], out p.Drive)) p.Drive = -1;
            if (f.Length < 23) return p; // saved by an earlier version
            if (!int.TryParse(f[15], out p.DriveKind) || !int.TryParse(f[16], out p.WriteDensity) || !int.TryParse(f[17], out p.WriteStart)
                || !int.TryParse(f[18], out p.WriteEnd) || !int.TryParse(f[19], out p.WriteSide)) return null;
            p.Base = f[14] == "PC-98 / FM Towns 1.2M" ? "PC-98 1.2M" : f[14]; p.Verify = f[20] != "0"; p.Compare = f[21] != "0"; p.Format = f[22];
            return p;
        }

        public static void Save(Settings s, IEnumerable<Profile> user)
        {
            s.RemovePrefix("profile.");
            foreach (Profile p in user) s["profile." + p.Name.Replace("=", "-")] = p.Serialize();
        }

        public static List<Profile> Load(Settings s)
        {
            List<Profile> l = new List<Profile>();
            foreach (KeyValuePair<string, string> k in s.WithPrefix("profile."))
            {
                Profile p = Deserialize(k.Key.Substring(8), k.Value);
                if (p != null) l.Add(p);
            }
            AddOldWritePresets(s, l);
            return l;
        }

        /// <summary>
        /// Write presets had a list of their own: each one becomes a preset like the others. The drive to write to is left
        /// out, because it is now always chosen by hand. The settings file is copied first.
        /// </summary>
        static void AddOldWritePresets(Settings s, List<Profile> l)
        {
            List<KeyValuePair<string, string>> old = s.WithPrefix("writepreset.");
            if (old.Count == 0) return;
            s.Backup();
            List<Profile> builtIn = BuiltIn();
            foreach (KeyValuePair<string, string> k in old)
            {
                string[] f = k.Value.Split('|');
                int kind, density, start, end, side;
                if (f.Length < 8 || !int.TryParse(f[0], out kind) || !int.TryParse(f[1], out density) || !int.TryParse(f[2], out start)
                    || !int.TryParse(f[3], out end) || !int.TryParse(f[4], out side)) continue;
                string format = f.Length > 8 ? f[8] : "";
                Profile from = builtIn.Find(delegate(Profile b) { return format != "" && Array.IndexOf(b.formats, format) >= 0; }) ?? builtIn[0], p = from.Clone();
                p.Name = k.Key.Substring(12);
                while (l.Exists(delegate(Profile x) { return string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase); })
                    || builtIn.Exists(delegate(Profile x) { return string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase); })) p.Name += " (write)";
                p.Base = from.Name; p.DriveKind = kind; p.WriteDensity = density; p.WriteStart = start; p.WriteEnd = end; p.WriteSide = side;
                p.Verify = f[6] != "0"; p.Compare = f[7] != "0"; p.Format = format;
                l.Add(p);
            }
            s.RemovePrefix("writepreset.");
            Save(s, l);
        }
    }

    /// <summary>key=value file kept next to the program, so that the program stays portable.</summary>
    public sealed class Settings
    {
        readonly string path;
        readonly SortedDictionary<string, string> values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public Settings(string path)
        {
            this.path = path;
            if (!File.Exists(path)) return;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i > 0 && line[0] != ';') values[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
        }

        public string this[string key]
        {
            get { string v; return values.TryGetValue(key, out v) ? v : ""; }
            set { values[key] = value; }
        }

        public List<KeyValuePair<string, string>> WithPrefix(string prefix)
        {
            List<KeyValuePair<string, string>> l = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, string> k in values) if (k.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) l.Add(k);
            return l;
        }

        public void RemovePrefix(string prefix)
        {
            foreach (KeyValuePair<string, string> k in WithPrefix(prefix)) values.Remove(k.Key);
        }

        /// <summary>Copies the file as it is, unless there is already a copy.</summary>
        public void Backup()
        {
            string copy = path + ".bak";
            if (File.Exists(path) && !File.Exists(copy)) File.Copy(path, copy);
        }

        public void Save()
        {
            StringBuilder b = new StringBuilder();
            foreach (KeyValuePair<string, string> k in values) b.Append(k.Key).Append('=').AppendLine(k.Value);
            File.WriteAllText(path, b.ToString(), Encoding.UTF8);
        }
    }
}
