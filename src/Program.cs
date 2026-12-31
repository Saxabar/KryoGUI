// Copyright (c) 2026 Giuseppe Papa

using System;
using System.IO;
using System.Windows.Forms;

namespace KryoFluxGui
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { TempFiles.DeleteAbandoned(); });
            string folder = AppDomain.CurrentDomain.BaseDirectory, file = Path.Combine(folder, "KryoGUI.ini"), old = Path.Combine(folder, "kryoflux-gui.ini");
            // Up to version 0.6 the program had another name.
            try { if (!File.Exists(file) && File.Exists(old)) File.Copy(old, file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Settings s = new Settings(file);
            Application.Run(new MainForm(s));
        }
    }
}
