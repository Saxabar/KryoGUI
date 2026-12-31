// Copyright (c) 2026 Giuseppe Papa

using System;
using System.IO;

namespace KryoFluxGui
{
    /// <summary>
    /// Temporary dumps and images. Each run of the program has its own folder, deleted when the program closes. A file kept
    /// open tells the other copies of the program that the folder is in use.
    /// </summary>
    public static class TempFiles
    {
        const string LockName = "in-use";

        public static readonly string Root = Path.Combine(Path.GetTempPath(), "KryoGUI");
        static string session;
        static FileStream mark;

        /// <summary>Path for a new folder, which is not created.</summary>
        public static string NewFolder(string name)
        {
            if (session == null)
            {
                string s = Path.Combine(Root, "session-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(s);
                mark = new FileStream(Path.Combine(s, LockName), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                session = s;
            }
            return Path.Combine(session, name + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        }

        /// <summary>Deletes the folder of this run.</summary>
        public static void Release()
        {
            if (session == null) return;
            string s = session;
            session = null;
            mark.Close();
            Delete(s);
        }

        /// <summary>Deletes what was left by runs that did not end properly. Anything else in the folder stays.</summary>
        public static void DeleteAbandoned()
        {
            try
            {
                if (!Directory.Exists(Root)) return;
                foreach (string s in Directory.GetDirectories(Root, "session-*"))
                {
                    string file = Path.Combine(s, LockName);
                    if (!File.Exists(file)) continue; // another copy may be creating it
                    try { using (new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.None)) { } }
                    catch (IOException) { continue; } // in use
                    Delete(s);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static void Delete(string folder)
        {
            // The lock file goes last: a folder that cannot be deleted completely is tried again at the next start.
            try
            {
                foreach (string d in Directory.GetDirectories(folder)) Directory.Delete(d, true);
                Directory.Delete(folder, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
