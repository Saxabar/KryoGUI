// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.IO;

namespace KryoFluxGui
{
    /// <summary>
    /// Changes to the files of a sector image. They are made on a copy in memory, that Save checks before it writes it.
    /// </summary>
    public abstract class ImageEditor
    {
        protected readonly byte[] image;
        protected readonly Dictionary<string, byte[]> expected;
        protected Volume volume;

        /// <summary>Files and folders that got another name, as "old -> new".</summary>
        public readonly List<string> Renamed = new List<string>();

        protected ImageEditor(byte[] b, StringComparer names) { image = b; expected = new Dictionary<string, byte[]>(names); }

        public static ImageEditor Open(string path)
        {
            byte[] b = File.ReadAllBytes(path);
            string note;
            // Some images have a header or their sectors in another order.
            byte[] plain = D88.Is(path) || Stx.Is(path) || Udi.Is(path) ? null : ImageConvert.ReadSectors(path, out note);
            if (plain == null || plain.Length != b.Length || Array.IndexOf(new string[] { ".hfe", ".apd" }, Path.GetExtension(path).ToLowerInvariant()) >= 0)
                throw new NotSupportedException("The files can be changed only in a plain sector image: convert this one to IMG, ST, XDF or ADF in the Write page, then open the new image.");
            Volume v = Volume.Open(DiskSource.FromBytes(b));
            ImageEditor e = v is FatVolume ? new FatEditor(b) : v is AmigaVolume ? new AmigaEditor(b) : v is MacVolume ? (ImageEditor)new MacEditor(b) : null;
            if (e == null) throw new NotSupportedException("The files can be changed only on " + Systems + " disks.");
            e.Load();
            foreach (DiskFile f in e.volume.Files)
            {
                byte[] content = e.Content(f);
                if (!f.Damaged && !e.expected.ContainsKey(f.Path)) e.expected[f.Path] = content;
            }
            return e;
        }

        /// <summary>The disks whose files can be changed.</summary>
        public const string Systems = "PC, Atari ST, MSX, PC-98, FM Towns, X68000, Amiga and Macintosh";

        /// <summary>What must stay the same in a file whatever else is changed.</summary>
        protected virtual byte[] Content(DiskFile f) { return volume.ReadFile(f); }

        /// <summary>Lists the image again after a change.</summary>
        protected abstract void Load();

        /// <summary>Path of the file or folder that a new name would replace, null when it is free.</summary>
        public abstract string Existing(string folder, string name);

        /// <summary>Adds a file in a folder, "" for the main one. A file with the same name is replaced.</summary>
        public abstract void Add(string folder, string name, byte[] data, DateTime time);

        /// <summary>Makes a folder, or finds the one that is there. Returns its path.</summary>
        public abstract string AddFolder(string folder, string name, DateTime time);

        /// <summary>Deletes a file, or a folder with all it holds.</summary>
        public abstract void Delete(string path);

        public abstract void Rename(string path, string name);

        /// <summary>Changes the attributes in mask, and the date when there is one.</summary>
        public abstract void SetProperties(string path, int mask, int attributes, DateTime? time);

        /// <summary>Sets the name of the disk.</summary>
        public abstract void SetLabel(string label);

        protected static string Parent(string path) { return path.Contains("\\") ? path.Substring(0, path.LastIndexOf('\\')) : ""; }

        /// <summary>Deletes what a folder holds, before the folder itself.</summary>
        protected void Empty(string folder)
        {
            StringComparison same = StringComparison.OrdinalIgnoreCase;
            foreach (DiskFile f in new List<DiskFile>(volume.Files)) if (f.Path.StartsWith(folder + "\\", same)) Delete(f.Path);
            foreach (string f in new List<string>(volume.Folders)) if (f.StartsWith(folder + "\\", same) && volume.Folders.Contains(f)) Delete(f);
        }

        /// <summary>After a file or a folder got another path, moves what is expected there.</summary>
        protected void Moved(string path, string now, bool folder)
        {
            Dictionary<string, byte[]> moved = new Dictionary<string, byte[]>();
            foreach (string k in new List<string>(expected.Keys))
                if (string.Equals(k, path, StringComparison.OrdinalIgnoreCase) || folder && k.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    moved[now + k.Substring(path.Length)] = expected[k];
                    expected.Remove(k);
                }
            foreach (KeyValuePair<string, byte[]> m in moved) expected[m.Key] = m.Value;
        }

        /// <summary>Checks that every file has the content it should have, then writes the image.</summary>
        public void Save(string output)
        {
            Dictionary<string, byte[]> found = new Dictionary<string, byte[]>(expected.Comparer);
            foreach (DiskFile f in volume.Files) if (!found.ContainsKey(f.Path)) found[f.Path] = Content(f);
            foreach (KeyValuePair<string, byte[]> e in expected)
            {
                byte[] b;
                bool same = found.TryGetValue(e.Key, out b) && b.Length == e.Value.Length;
                for (int i = 0; same && i < b.Length; i++) same = b[i] == e.Value[i];
                if (!same) throw new InvalidDataException("The change would damage " + e.Key + ": nothing was saved.");
            }
            Write(output, image);
        }

        /// <summary>Writes a file so that the old one stays whole until the new one is complete.</summary>
        public static void Write(string output, byte[] image)
        {
            string temporary = output + ".new";
            File.WriteAllBytes(temporary, image);
            try { if (File.Exists(output)) File.Replace(temporary, output, null); else File.Move(temporary, output); }
            catch { File.Delete(temporary); throw; }
        }
    }
}
