using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace KryoFluxGui
{
    /// <summary>
    /// Opens the disk images with this program from Windows, for the current user only. A type that already belongs to another program
    /// is not taken from it: there the program is only added to the "Open with" menu.
    /// </summary>
    public sealed class Associations
    {
        const string Type = "KryoGUI.DiskImage";
        readonly string classes, choices, program;

        /// <summary>The root is another one only in the tests.</summary>
        public Associations(string program, string root = "Software")
        {
            this.program = program;
            classes = root + "\\Classes\\";
            choices = root + "\\Microsoft\\Windows\\CurrentVersion\\Explorer\\FileExts\\";
        }

        string Command { get { return "\"" + program + "\" \"%1\""; } }

        /// <summary>False also when the program has been moved since.</summary>
        public bool Exist { get { return string.Equals(Read(Registry.CurrentUser, classes + Type + "\\shell\\open\\command", ""), Command, StringComparison.OrdinalIgnoreCase); } }

        /// <summary>Returns the types that stay with another program.</summary>
        public List<string> Add()
        {
            Write(classes + Type, "", "Disk image");
            Write(classes + Type + "\\DefaultIcon", "", "\"" + program + "\",0");
            Write(classes + Type + "\\shell\\open\\command", "", Command);
            List<string> others = new List<string>();
            foreach (string ext in Archive.OpenTypes)
            {
                Write(classes + ext + "\\OpenWithProgids", Type, "");
                if (HasOwner(ext)) others.Add(ext);
                else Write(classes + ext, "", Type);
            }
            Changed();
            return others;
        }

        public void Remove()
        {
            foreach (string ext in Archive.OpenTypes)
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(classes + ext, true))
                {
                    if (k == null) continue;
                    if (k.GetValue("") as string == Type) k.DeleteValue("", false);
                    using (RegistryKey w = k.OpenSubKey("OpenWithProgids", true)) if (w != null) w.DeleteValue(Type, false);
                    if (IsEmpty(k, "OpenWithProgids")) k.DeleteSubKey("OpenWithProgids", false);
                }
                if (IsEmpty(Registry.CurrentUser, classes + ext)) Registry.CurrentUser.DeleteSubKey(classes + ext, false);
            }
            Registry.CurrentUser.DeleteSubKeyTree(classes + Type, false);
            Changed();
        }

        bool HasOwner(string ext)
        {
            string chosen = Read(Registry.CurrentUser, choices + ext + "\\UserChoice", "ProgId");
            if (chosen != "") return chosen != Type;
            foreach (string owner in new string[] { Read(Registry.CurrentUser, classes + ext, ""), Read(Registry.ClassesRoot, ext, "") })
                if (owner != "" && owner != Type)
                    using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(owner + "\\shell")) if (k != null) return true; // not the remains of a removed program
            return false;
        }

        static bool IsEmpty(RegistryKey parent, string name)
        {
            using (RegistryKey k = parent.OpenSubKey(name)) return k != null && k.SubKeyCount == 0 && k.ValueCount == 0;
        }

        static string Read(RegistryKey parent, string key, string name)
        {
            using (RegistryKey k = parent.OpenSubKey(key)) return k == null ? "" : k.GetValue(name) as string ?? "";
        }

        static void Write(string key, string name, string value)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key)) k.SetValue(name, value);
        }

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

        /// <summary>Tells Explorer to show the new icons.</summary>
        static void Changed() { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); }
    }
}
