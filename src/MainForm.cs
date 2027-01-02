// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>Message boxes go through here so that the tests can answer them.</summary>
    public static class Ask
    {
        public static Func<string, string, MessageBoxButtons, MessageBoxIcon, DialogResult> Show =
            delegate(string text, string title, MessageBoxButtons b, MessageBoxIcon i)
            {
                return MessageBox.Show(text, title, b, i, b == MessageBoxButtons.OK ? MessageBoxDefaultButton.Button1 : MessageBoxDefaultButton.Button2);
            };
    }

    public sealed class MainForm : Form
    {
        readonly Settings settings;
        readonly DtcRunner runner = new DtcRunner();
        readonly Queue<string> pending = new Queue<string>();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly StringBuilder log = new StringBuilder();
        readonly List<Profile> userProfiles;
        Profile applied;               // last preset chosen, kept while a new name is typed
        readonly string appFolder = AppDomain.CurrentDomain.BaseDirectory;

        // State of the running operation
        bool busy, dtcRunning, stopping;
        bool listFiles;                // whether the files are wanted after the floppy is recognised
        string purpose = "";           // why some tracks of a floppy are read, shown before their state
        int stopRequestedAt;
        Action<int> onExit;            // called on the UI thread when DTC ends
        string liveFolder;             // dump folder analysed track by track while reading
        int lastKey = -1;
        string dumpFolder = "";        // dump shown in the map
        CellDisk imageCells;           // tracks of the image shown in the map, null when there is another thing
        string checkFolder = "";       // temporary files of the last disk that was only checked
        Dictionary<int, TrackState> imageTracks; // what DTC says while it converts a dump, null at any other time
        string sourceFile = "";        // image or folder of the dump opened as the source, kept while a drive is chosen
        bool sourceIsDump;
        string openedArchive = "", archiveFolder = ""; // archive the source comes from, and where it was extracted
        internal List<string> archiveEntries = new List<string>(); // its images and the folders of its dumps
        List<double> speeds;           // rpm readings, only while the speed of the drive is being measured
        int foundTrack, speedStart;    // of the drive check
        internal TabControl details;
        internal FluxView flux, fluxWindow; // the second one is in its own window, null when closed
        internal ComboBox fluxRevolution;
        internal SectorViewer sectorWindow; // null when closed
        internal TrackViewer trackWindow;   // null when closed
        internal ReportViewer reportWindow; // null when closed
        string logPath; // log file of the operation in progress, saved when it ends
        internal CheckBox saveLog, pack7z, sound;
        internal static Action<bool> PlaySound = Boing.Play;
        string packedFolder = "", packedFile = ""; // files of the last disk read into a 7z archive, in a temporary folder, and the archive
        Form diskWindow;
        bool outputFailed;
        string writeWord = "written";  // "written" or "formatted", for the final messages

        internal TextBox dtcPath, readFolder, readName, extra;
        internal ComboBox sourceBox, entryBox, presetBox, checkedDrive, imageType, sectorSize, sectorCount, trackStep, rpm, sideBox, readDensity, writeDrive, writeDensity, writeSide, driveKind, readTarget;
        internal NumericUpDown startTrack, endTrack, revolutions, rereadRevs, writeStart, writeEnd;
        internal CheckBox verify, compareAfter;
        internal Button readButton, analyzeButton, protectionButton, checkButton, rereadButton, stopButton, simulateButton, writeButton, formatButton, extractButton, extractAllButton, addButton, deleteButton;
        internal TextBox logBox;
        internal TrackMap map;
        internal TabControl tabs;
        internal FileListView fileList;
        internal TextBox labelBox;
        internal Button newImageButton, listButton, saveImageButton, saveListButton;
        internal Label filesInfo, readNote, sourceFormat, imageNote, driveNote;
        DiskSource filesDisk;          // disk shown in the Files page
        Volume volume;
        Dictionary<int, SortedDictionary<int, KeyValuePair<int, int>>> located = new Dictionary<int, SortedDictionary<int, KeyValuePair<int, int>>>(); // sectors of the selected files
        bool locating;                 // a change of the selection is waiting to be shown
        int filesDrive;
        ListView sectors;
        Label status;
        readonly List<Control> lockable = new List<Control>();
        readonly List<Control> driveOnly = new List<Control>(); // of no use while the source is a file
        readonly List<Control> readOnly = new List<Control>();  // of no use while the source is an image
        readonly List<Control> diskOnly = new List<Control>();  // of no use while the destination is a dump
        readonly List<Control> imageOnly = new List<Control>(); // settings of the image that DTC creates
        string wantedTarget = "image"; // destination chosen by the user: it comes back when a preset allows it again
        bool fillingTargets;
        internal DiskFormat PresetFormat; // what "Format disk" writes, null when it cannot with this preset
        int lastDrive;                 // drive to read from, also while the source is a file
        int settledSource;             // source to go back to when no file is opened

        public MainForm(Settings settings)
        {
            this.settings = settings;
            userProfiles = Profile.Load(settings);
            using (Stream icon = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico")) if (icon != null) Icon = new Icon(icon);
            Text = "KryoGUI " + typeof(MainForm).Assembly.GetName().Version.ToString(2);
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(1080, 790);
            MinimumSize = new Size(1010, 640);
            StartPosition = FormStartPosition.CenterScreen;
            BuildLayout();
            LoadSettings();
            runner.LineReceived += delegate(string l) { lock (pending) pending.Enqueue(l); };
            runner.Exited += delegate(int code)
            {
                try { BeginInvoke((MethodInvoker)delegate { DtcExited(code); }); } catch (InvalidOperationException) { }
            };
            timer.Interval = 80;
            AllowDrop = true;
            DragOver += delegate(object s, DragEventArgs e) { e.Effect = CanOpen(e); };
            DragDrop += delegate(object s, DragEventArgs e) { OpenDropped(e); };
            timer.Tick += delegate { Drain(); CheckStop(); if (!busy) SaveLog(); };
            timer.Start();
            SetBusy(false);
        }

        // ---------------------------------------------------------------- layout

        void BuildLayout()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill; root.ColumnCount = 2; root.RowCount = 3; root.Padding = new Padding(6);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 496)); root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            // The pages get their share of a larger window, never less than they need.
            root.SizeChanged += delegate { root.ColumnStyles[0].Width = Math.Max(496, root.Width * 38 / 100); };
            Controls.Add(root);

            TableLayoutPanel top = Grid();
            top.Dock = DockStyle.Fill;
            SourceRows(top);
            root.Controls.Add(top, 0, 0); root.SetColumnSpan(top, 2);

            tabs = new TabControl(); tabs.Dock = DockStyle.Fill;
            tabs.TabPages.Add(ReadPage()); tabs.TabPages.Add(WritePage()); tabs.TabPages.Add(FilesPage()); tabs.TabPages.Add(SettingsPage());
            tabs.SelectedIndexChanged += delegate { if (tabs.SelectedIndex != 2 && !busy && LabelPending) ApplyLabel(); };
            root.Controls.Add(tabs, 0, 1);

            TableLayoutPanel right = new TableLayoutPanel();
            right.Dock = DockStyle.Fill; right.ColumnCount = 1; right.RowCount = 3;
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 44)); right.RowStyles.Add(new RowStyle(SizeType.Percent, 34)); right.RowStyles.Add(new RowStyle(SizeType.Percent, 22));
            map = new TrackMap(); map.Dock = DockStyle.Fill; map.SelectionChanged += ShowTrack;
            right.Controls.Add(map, 0, 0);
            map.ContextMenuStrip = TrackMenu();
            sectors = new ListView(); sectors.Dock = DockStyle.Fill; sectors.View = View.Details; sectors.FullRowSelect = true;
            string[] cols = { "Cylinder", "Side", "Sector", "Byte", "Status", "Good revolutions" };
            int[] widths = { 70, 55, 65, 60, 130, 110 };
            for (int i = 0; i < cols.Length; i++) sectors.Columns.Add(cols[i], widths[i]);
            sectors.MultiSelect = false;
            sectors.DoubleClick += delegate { OpenSector(); };
            sectors.SelectedIndexChanged += delegate { if (sectorWindow != null) OpenSector(); }; // the open window follows
            ContextMenuStrip sectorMenu = new ContextMenuStrip();
            sectorMenu.Items.Add("Open as hexadecimal", null, delegate { OpenSector(); });
            sectorMenu.Opening += delegate(object o, System.ComponentModel.CancelEventArgs e) { e.Cancel = !HasData(); };
            sectors.ContextMenuStrip = sectorMenu;
            details = new TabControl(); details.Dock = DockStyle.Fill;
            TabPage list = new TabPage("Sectors"), graph = new TabPage("Flux graph"), disk = new TabPage("Disk map");
            list.Controls.Add(sectors);
            flux = new FluxView(); flux.Dock = DockStyle.Fill;
            FlowLayoutPanel tools = new FlowLayoutPanel(); tools.Dock = DockStyle.Top; tools.AutoSize = true; tools.WrapContents = false;
            fluxRevolution = new ComboBox(); fluxRevolution.DropDownStyle = ComboBoxStyle.DropDownList; fluxRevolution.Width = 130;
            fluxRevolution.Items.Add("All revolutions"); fluxRevolution.SelectedIndex = 0;
            fluxRevolution.SelectedIndexChanged += delegate { if (fluxRevolution.SelectedIndex < 0) return; flux.Revolution = fluxRevolution.SelectedIndex; if (fluxWindow != null) fluxWindow.Revolution = fluxRevolution.SelectedIndex; };
            Button enlarge = MakeButton("Enlarge", delegate { EnlargeFlux(); });
            new ToolTip().SetToolTip(flux, "Each point is the time between two pulses. A good track has thin separate bands.\r\nWheel: zoom. Drag: move. Double click: whole revolution.");
            fluxRevolution.Anchor = AnchorStyles.Left; enlarge.Margin = new Padding(3, 1, 3, 1);
            Button bytes = MakeButton("Track bytes", delegate { OpenTrack(map.Selected); });
            bytes.Margin = enlarge.Margin;
            new ToolTip().SetToolTip(bytes, "All the bytes of the track, with its headers, sync marks and gaps");
            tools.Controls.Add(fluxRevolution); tools.Controls.Add(enlarge); tools.Controls.Add(bytes);
            graph.Controls.Add(flux); graph.Controls.Add(tools);
            DiskView circles = new DiskView(map); circles.Dock = DockStyle.Fill;
            FlowLayoutPanel diskTools = new FlowLayoutPanel(); diskTools.Dock = DockStyle.Right; diskTools.AutoSize = true; diskTools.FlowDirection = FlowDirection.TopDown; diskTools.WrapContents = false; diskTools.BackColor = SystemColors.Window;
            diskTools.Controls.Add(MakeButton("Enlarge", delegate { EnlargeDisk(); }));
            diskTools.Controls.Add(MakeButton("Save PNG...", delegate { SaveDiskMap(); }));
            disk.Controls.Add(circles); disk.Controls.Add(diskTools);
            details.TabPages.Add(list); details.TabPages.Add(graph); details.TabPages.Add(disk);
            details.SelectedIndexChanged += delegate { ShowFlux(map.Selected); };
            right.Controls.Add(details, 0, 1);
            logBox = new TextBox(); logBox.Dock = DockStyle.Fill; logBox.Multiline = true; logBox.ReadOnly = true; logBox.ScrollBars = ScrollBars.Both; logBox.WordWrap = false;
            logBox.Font = new Font(FontFamily.GenericMonospace, 8.25f); logBox.MaxLength = 0;
            right.Controls.Add(logBox, 0, 2);
            root.Controls.Add(right, 1, 1);

            TableLayoutPanel bottom = new TableLayoutPanel();
            bottom.Dock = DockStyle.Fill; bottom.AutoSize = true; bottom.ColumnCount = 5; bottom.RowCount = 1;
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            status = new Label(); status.Dock = DockStyle.Fill; status.TextAlign = ContentAlignment.MiddleLeft; status.AutoEllipsis = true;
            stopButton = MakeButton("Stop", delegate { Stop(); });
            Label copyright = new Label(); copyright.AutoSize = true; copyright.Anchor = AnchorStyles.Right; copyright.ForeColor = SystemColors.GrayText;
            copyright.Text = ((System.Reflection.AssemblyCopyrightAttribute)Attribute.GetCustomAttribute(typeof(MainForm).Assembly, typeof(System.Reflection.AssemblyCopyrightAttribute))).Copyright;
            saveLog = new CheckBox(); saveLog.Text = "Save log"; saveLog.AutoSize = true; saveLog.Checked = true; saveLog.Anchor = AnchorStyles.Left;
            new ToolTip().SetToolTip(saveLog, "Saves the log of every disk read or written, in the same folder as its data.\r\nIt can be changed until the operation ends.");
            sound = new CheckBox(); sound.Text = "Sound"; sound.AutoSize = true; sound.Checked = true; sound.Anchor = AnchorStyles.Left;
            new ToolTip().SetToolTip(sound, "Plays a sound when a disk has been read, written or formatted: two notes when all is well, a low boing when there are problems.");
            sound.Click += delegate { Ring(true); }; // lets the user hear it
            bottom.Controls.Add(status, 0, 0); bottom.Controls.Add(sound, 1, 0); bottom.Controls.Add(saveLog, 2, 0); bottom.Controls.Add(copyright, 3, 0); bottom.Controls.Add(stopButton, 4, 0);
            root.Controls.Add(bottom, 0, 2); root.SetColumnSpan(bottom, 2);
        }

        static TableLayoutPanel Grid()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.AutoSize = true; t.Dock = DockStyle.Top; t.ColumnCount = 3;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            return t;
        }

        static void Row(TableLayoutPanel t, string label, Control c, Control extra)
        {
            int r = t.RowCount++;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Label l = new Label(); l.Text = label; l.AutoSize = true; l.Anchor = AnchorStyles.Left; l.Margin = new Padding(3, 4, 6, 4);
            if (label != "") t.Controls.Add(l, 0, r); // an empty label would keep the room of a hidden control
            c.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            t.Controls.Add(c, 1, r);
            if (extra != null) t.Controls.Add(extra, 2, r); else t.SetColumnSpan(c, 2);
        }

        /// <summary>Adds a long text that follows the width of the page.</summary>
        static void NoteRow(TableLayoutPanel t, Label note)
        {
            Row(t, "", note, null);
            t.SizeChanged += delegate { note.MaximumSize = new Size(Math.Max(360, t.Width - 60), 0); };
        }

        TextBox PathRow(TableLayoutPanel t, string label, EventHandler browse)
        {
            TextBox b = new TextBox();
            Button k = MakeButton("...", browse); k.AutoSize = false; k.Padding = Padding.Empty; k.Width = 32; k.Height = b.Height + 2;
            Row(t, label, b, k);
            lockable.Add(b); lockable.Add(k);
            return b;
        }

        static Button MakeButton(string text, EventHandler click)
        {
            Button b = new Button(); b.Text = text; b.AutoSize = true; b.Padding = new Padding(6, 1, 6, 1); b.Click += click;
            return b;
        }

        ComboBox Combo(TableLayoutPanel t, string label, params string[] items)
        {
            ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Items.AddRange(items); if (items.Length > 0) c.SelectedIndex = 0;
            Row(t, label, c, null); lockable.Add(c);
            return c;
        }

        ComboBox Editable(TableLayoutPanel t, string label, params string[] items)
        {
            ComboBox c = new EditBox();
            c.Items.AddRange(items); c.Text = "";
            Row(t, label, c, null); lockable.Add(c);
            return c;
        }

        /// <summary>A narrow list, for two settings on the same row.</summary>
        ComboBox Small(ComboBoxStyle style, params string[] items)
        {
            ComboBox c = style == ComboBoxStyle.DropDown ? new EditBox() : new ComboBox(); c.DropDownStyle = style; c.Width = 64;
            c.Items.AddRange(items); c.SelectedIndex = 0; lockable.Add(c);
            return c;
        }

        NumericUpDown Number(int min, int max, int value)
        {
            NumericUpDown n = new NumericUpDown(); n.Minimum = min; n.Maximum = max; n.Value = value; n.Width = 60;
            lockable.Add(n);
            return n;
        }

        static FlowLayoutPanel Flow(params Control[] c)
        {
            FlowLayoutPanel f = new FlowLayoutPanel(); f.AutoSize = true; f.Margin = new Padding(0); f.Controls.AddRange(c);
            return f;
        }

        static Label Text2(string s)
        {
            Label l = new Label(); l.Text = s; l.AutoSize = true; l.Margin = new Padding(3, 6, 3, 0);
            return l;
        }

        static TabPage Page(string title, TableLayoutPanel t)
        {
            TabPage p = new TabPage(title); p.Padding = new Padding(4); p.AutoScroll = true; p.UseVisualStyleBackColor = true;
            p.Controls.Add(t);
            return p;
        }

        /// <summary>The list of the presets, and the buttons that save and delete one.</summary>
        ComboBox PresetControls(out FlowLayoutPanel buttons)
        {
            ComboBox box = new EditBox(); box.MaxDropDownItems = 30;
            Button add = MakeButton("+", delegate { SavePreset(); }), remove = MakeButton("-", delegate { DeletePreset(); });
            ToolTip tip = new ToolTip();
            tip.SetToolTip(add, "Save these settings as a preset, with the name typed in the box");
            tip.SetToolTip(remove, "Delete this saved preset");
            foreach (Button b in new Button[] { add, remove }) { b.AutoSize = false; b.Padding = Padding.Empty; b.Width = 28; b.Height = 24; b.Margin = new Padding(2, 3, 0, 3); lockable.Add(b); }
            buttons = Flow(add, remove); buttons.WrapContents = false;
            lockable.Add(box);
            return box;
        }

        static readonly string[] Drives = { "0 (A:)", "1 (B:)" };
        const int FileItem = 2; // after the drives: the opened file in the Source list, the RAW dump in the Destination list

        bool FromDrive { get { return sourceBox.SelectedIndex != FileItem; } }
        bool FromDump { get { return !FromDrive && sourceIsDump; } }
        bool FromImage { get { return !FromDrive && !sourceIsDump; } }

        /// <summary>Target of the destination of the Read page, empty when there is none.</summary>
        string ReadTarget { get { return readTarget.SelectedItem == null ? "" : ((Conversion)readTarget.SelectedItem).Target; } }

        /// <summary>The drive to read from, also while the source is a file.</summary>
        int DriveIndex { get { return lastDrive; } }

        /// <summary>What all the pages work on: source, analysis and preset.</summary>
        void SourceRows(TableLayoutPanel t)
        {
            sourceBox = new ComboBox(); sourceBox.DropDownStyle = ComboBoxStyle.DropDownList;
            sourceBox.Items.AddRange(new object[] { "Drive " + Drives[0], "Drive " + Drives[1], "Open a RAW dump or an image..." }); sourceBox.SelectedIndex = 0;
            Button browse = MakeButton("...", delegate { OpenFile(); }); browse.AutoSize = false; browse.Padding = Padding.Empty; browse.Width = 32; browse.Height = sourceBox.Height + 2;
            new ToolTip().SetToolTip(browse, "Opens a RAW dump, a disk image or an archive with some of them");
            analyzeButton = MakeButton("Analyze", delegate { if (FromDrive) StartAnalysis(false); else Reopen(); }); analyzeButton.Margin = new Padding(3, 1, 3, 1);
            new ToolTip().SetToolTip(analyzeButton, "Recognises the disk and chooses the preset. The files of an image or a dump are listed in the Files page;\r\nthose of a floppy when asked there.");
            FlowLayoutPanel buttons = Flow(browse, analyzeButton); buttons.WrapContents = false;
            FlowLayoutPanel presetButtons;
            presetBox = PresetControls(out presetButtons);
            // One row for both: the source, with its path, has a little more room.
            TableLayoutPanel line = new TableLayoutPanel(); line.AutoSize = true; line.Margin = Padding.Empty; line.ColumnCount = 5; line.RowCount = 1;
            Label preset = new Label(); preset.Text = "Preset"; preset.AutoSize = true; preset.Anchor = AnchorStyles.Left; preset.Margin = new Padding(12, 4, 6, 4);
            Control[] parts = { sourceBox, buttons, preset, presetBox, presetButtons };
            for (int i = 0; i < parts.Length; i++)
            {
                bool wide = parts[i] is ComboBox;
                line.ColumnStyles.Add(wide ? new ColumnStyle(SizeType.Percent, parts[i] == sourceBox ? 56 : 44) : new ColumnStyle(SizeType.AutoSize));
                if (wide) parts[i].Anchor = AnchorStyles.Left | AnchorStyles.Right;
                line.Controls.Add(parts[i], i, 0);
            }
            Row(t, "Source", line, null);
            ToolTip whole = new ToolTip(); // a long path does not fit
            sourceBox.MouseEnter += delegate { whole.SetToolTip(sourceBox, TextRenderer.MeasureText(sourceBox.Text, sourceBox.Font).Width > sourceBox.Width - 24 ? sourceBox.Text : ""); };
            foreach (Control c in new Control[] { sourceBox, browse, analyzeButton }) lockable.Add(c);
            // A file becomes the source only when it has been opened.
            sourceBox.SelectionChangeCommitted += delegate
            {
                if (sourceBox.SelectedIndex != FileItem || settledSource == FileItem) return;
                BeginInvoke((MethodInvoker)delegate { sourceBox.SelectedIndex = settledSource; if (sourceFile == "") OpenFile(); else Reopen(); });
            };
            sourceBox.SelectedIndexChanged += delegate { SourceChanged(); };
            entryBox = new ComboBox(); entryBox.DropDownStyle = ComboBoxStyle.DropDownList; entryBox.Visible = false;
            Row(t, "", entryBox, null); lockable.Add(entryBox);
            entryBox.SelectionChangeCommitted += delegate { OpenEntry(archiveEntries[entryBox.SelectedIndex]); };
            presetBox.SelectedIndexChanged += delegate { ApplyProfile(presetBox.SelectedItem as Profile); };
            sourceFormat = new Label(); sourceFormat.AutoSize = false; sourceFormat.Height = Font.Height + 2; sourceFormat.AutoEllipsis = true; sourceFormat.ForeColor = SystemColors.GrayText;
            Row(t, "", sourceFormat, null);
        }

        TabPage ReadPage()
        {
            TableLayoutPanel t = Grid();
            readTarget = Combo(t, "Destination");
            readNote = new Label(); readNote.AutoSize = true; readNote.MaximumSize = new Size(360, 0); readNote.ForeColor = SystemColors.GrayText;
            NoteRow(t, readNote);
            readFolder = PathRow(t, "Folder", delegate { PickFolder(readFolder); });
            pack7z = new CheckBox(); pack7z.Text = "7z"; pack7z.AutoSize = true; pack7z.Anchor = AnchorStyles.Left;
            new ToolTip().SetToolTip(pack7z, "Puts what is chosen as the destination in <disk name>.7z, with the log when it is saved.\r\nTracks cannot be imported or read again while it is on.");
            pack7z.CheckedChanged += delegate { SetBusy(busy); };
            readName = new TextBox(); Row(t, "Disk name", readName, pack7z); lockable.Add(readName); lockable.Add(pack7z);
            startTrack = Number(0, 83, 0); endTrack = Number(0, 83, 83);
            revolutions = Number(1, 50, 5);
            Row(t, "Tracks", Flow(startTrack, Text2("-"), endTrack, Text2("Rev."), revolutions), null);
            imageType = Editable(t, "Image (-i)", "", "3", "3a", "4", "4a", "5", "6", "6a", "7", "8", "8a", "9", "10", "11", "12", "13", "14", "15", "16", "17", "18", "19", "20", "21", "22", "22a", "23", "24", "25");
            sectorSize = Small(ComboBoxStyle.DropDown, "", "0", "1", "2", "3");
            sectorCount = Small(ComboBoxStyle.DropDown, "", "0", "+8", "+9", "+15", "+18");
            Row(t, "Sector size (-z)", Flow(sectorSize, Text2("Sectors (-n)"), sectorCount), null);
            trackStep = Small(ComboBoxStyle.DropDownList, "", "1", "2");
            sideBox = Small(ComboBoxStyle.DropDownList, "Automatic", "0", "1", "0 + 1");
            sideBox.Width = TextRenderer.MeasureText("Automatic", sideBox.Font).Width + 30;
            Row(t, "Track step (-k)", Flow(trackStep, Text2("Sides"), sideBox), null);
            rpm = Editable(t, "System RPM (-v)", "", "300", "360");
            readDensity = Combo(t, "Density line (-dd)", "0 (L)", "1 (H)");
            extra = new TextBox(); Row(t, "Extra options", extra, null); lockable.Add(extra);
            readButton = MakeButton("Read disk", delegate { if (FromDrive) StartRead(); else StartImage(); });
            protectionButton = MakeButton("Protections", delegate { ReportProtections(); });
            new ToolTip().SetToolTip(protectionButton, "Looks for signs of copy protection in the dump just read or opened, and tells whether an image is enough");
            Row(t, "", Flow(readButton, protectionButton), null);
            rereadRevs = Number(2, 50, 10);
            rereadButton = MakeButton("Re-read doubtful tracks", delegate { StartReread(map.Doubtful(), false); });
            Row(t, "", Flow(rereadButton, rereadRevs, Text2("rev.")), null);
            lockable.Add(readButton); lockable.Add(rereadButton);
            imageOnly.AddRange(new Control[] { sectorSize, sectorCount, trackStep, rpm });
            driveOnly.AddRange(new Control[] { revolutions, readDensity, rereadButton, rereadRevs });
            readOnly.AddRange(new Control[] { readFolder, readName, pack7z, startTrack, endTrack, sideBox, imageType, extra });
            readTarget.SelectedIndexChanged += delegate { if (fillingTargets) return; wantedTarget = ReadTarget; SetBusy(busy); };
            imageType.TextChanged += delegate { FillTargets(); };
            return Page("Read", t);
        }

        TabPage WritePage()
        {
            TableLayoutPanel t = Grid();
            writeDrive = Combo(t, "Destination", "Drive " + Drives[0], "Drive " + Drives[1]); writeDrive.SelectedIndex = -1; // always chosen by the user
            imageNote = new Label(); imageNote.AutoSize = true; imageNote.MaximumSize = new Size(360, 0); imageNote.ForeColor = SystemColors.GrayText; imageNote.Visible = false;
            NoteRow(t, imageNote);
            writeDrive.SelectedIndexChanged += delegate { ChooseKind(); SetBusy(busy); };
            driveKind = Combo(t, "Drive type", "3.5\" (300 rpm)", "5.25\" 1.2M (80 tracks, 360 rpm)", "5.25\" 360K (40 tracks, 300 rpm)");
            driveKind.SelectedIndexChanged += delegate { SetWrittenTracks(); };
            driveKind.SelectionChangeCommitted += delegate
            {
                if (writeDrive.SelectedIndex >= 0 && writeDrive.SelectedIndex < FileItem) settings["kind" + writeDrive.SelectedIndex] = driveKind.SelectedIndex.ToString();
            };
            writeDensity = Combo(t, "Density line (-dd)", "0 (L)", "1 (H)");
            writeStart = Number(0, 83, 0); writeEnd = Number(0, 83, 81);
            Row(t, "Tracks", Flow(writeStart, Text2("-"), writeEnd), null);
            writeSide = Combo(t, "Sides", "Automatic", "0", "1", "0 + 1");
            verify = new CheckBox(); verify.Text = "Verify while writing (DTC)"; verify.AutoSize = true; verify.Checked = true;
            compareAfter = new CheckBox(); compareAfter.Text = "Read back and compare sectors"; compareAfter.AutoSize = true; compareAfter.Checked = true;
            Row(t, "", verify, null); Row(t, "", compareAfter, null);
            lockable.Add(verify); lockable.Add(compareAfter);
            simulateButton = MakeButton("Simulate", delegate { StartWrite(true); });
            writeButton = MakeButton("Write disk...", delegate { StartWrite(false); });
            formatButton = MakeButton("Format disk...", delegate { StartFormat(false); });
            Row(t, "", Flow(simulateButton, writeButton, formatButton), null);
            lockable.Add(simulateButton); lockable.Add(writeButton); lockable.Add(formatButton);
            diskOnly.AddRange(new Control[] { writeDensity, writeStart, writeEnd, writeSide, verify, compareAfter, simulateButton, formatButton });
            Label note = new Label(); note.AutoSize = true; note.MaximumSize = new Size(360, 0); note.ForeColor = SystemColors.GrayText;
            note.Text = "IPF, ADF, G64 and RAW are written by DTC as they are. IMG, HFE and the others are first converted to RAW. In the RAW dumps of Mac disks the start of the tracks is moved between two sectors, so that none is broken.\r\n\r\nSimulate analyses the image without using the drive.\r\n\r\nFormat disk writes an empty disk in the format of the preset, only on the tracks and sides chosen above. Right click a track of the map to choose it. It is available only for the presets that have one.";
            NoteRow(t, note);
            return Page("Write", t);
        }

        /// <summary>What a conversion is called, its target and what it does.</summary>
        sealed class Conversion
        {
            public readonly string Name, Target, Note;
            public Conversion(string name, string target, string note) { Name = name; Target = target; Note = note; }
            public override string ToString() { return Name; }
        }

        static readonly Conversion
            ToRaw = new Conversion("RAW dump", "raw", "Only the RAW files, which keep everything the drive has read. They can become an image at any time."),
            ToHfe = new Conversion("HFE", "hfe", "For floppy emulators. Keeps the best revolution of every track, so most protections of PC-type disks survive, but not weak bits."),
            ToHfe3 = new Conversion("HFE v3 (weak bits)", "hfe3", "For Gotek and HxC emulators that read HFE version 3. Like HFE, but the sectors that change at every revolution stay weak: the emulator changes them too. Use HFE for the other disks."),
            ToApd = new Conversion("APD (Archimedes)", "apd", "For Archimedes emulators. Keeps the best revolution of every track, single density included, so most protections survive, but not weak bits."),
            ToD88 = new Conversion("D88", "d88", "For the emulators of Japanese computers. Keeps the number, the density and the wrong checksums of every sector, so odd formats survive, but not the most complex protections."),
            ToImd = new Conversion("IMD (ImageDisk)", "imd", "For CP/M and other old computers, single density included. Keeps the number, the size and the state of every sector, so odd formats survive, but not the most complex protections."),
            To2mg = new Conversion("2MG (Apple II, IIgs)", "2mg", "For the emulators of the Apple IIgs: the same sectors as a PO image, after a header."),
            ToMsa = new Conversion("MSA (Atari ST)", "msa", "For Atari ST emulators: the same sectors as an ST image, in a smaller file. A copy protection is lost."),
            ToStx = new Conversion("STX (protected Atari ST)", "stx", "For Atari ST emulators that read Pasti images. Keeps the place, the speed, the weak bits and the wrong checksums of the sectors, and all the bytes of the tracks, so most protections survive. Read at least 3 revolutions, or the weak bits are not found."),
            ToDuf = new Conversion("DUF (protected X68000)", "duf", "For XM6 Pro-68k, only for disks with the protection on track 4.1, such as Alien Syndrome. Creates the .duf image and a second file with that track: copy the second one to the Data folder of the emulator."),
            CheckOnly = new Conversion("Check only (nothing saved)", "check", "Reads the tracks and shows which are good, unstable or damaged, and the files. Nothing is saved: the files just read are deleted when another disk is checked or the program ends.");

        /// <summary>What can be made of a disk with this image type (DTC -i) and extension.</summary>
        static List<Conversion> TargetsFor(string type, string extension, bool fromDrive)
        {
            List<Conversion> l = new List<Conversion>();
            if (fromDrive) l.Add(ToRaw);
            if (type == "") return l;
            string name = extension.TrimStart('.').ToUpperInvariant();
            if (type == "5" || type == "12") name += " (Amiga)"; else if (type == "9") name += extension == ".po" ? " (Apple II)" : " (Macintosh)"; else if (type == "4" && extension == ".adf") name += " (Archimedes)";
            l.Add(new Conversion(name + " image", "image", type.StartsWith("22") ? "Keeps the data of every track as it is, for protected disks." : "Holds only the data of the sectors: a copy protection is lost."));
            if (type == "9" && extension == ".po") l.Add(To2mg);
            if (type != "4" && type != "3") return l;
            if (extension == ".st") { l.Add(ToMsa); l.Add(ToStx); }
            l.Add(ToHfe);
            l.Add(ToHfe3);
            if (extension == ".adf") l.Add(ToApd);
            if (type == "3" || type == "4") l.Add(ToImd);
            if (type == "4" && Array.IndexOf(new string[] { ".xdf", ".hdm", ".2d", ".img" }, extension) >= 0) l.Add(ToD88);
            if (extension == ".xdf") l.Add(ToDuf);
            return l;
        }

        /// <summary>Lists the destinations that suit the preset and the source, and keeps the chosen one when possible.</summary>
        void FillTargets()
        {
            string type = imageType.Text.Trim();
            fillingTargets = true;
            readTarget.Items.Clear();
            List<Conversion> all = FromImage ? new List<Conversion>() : TargetsFor(type, ImageExtension(type), FromDrive);
            if (FromDrive) all.Add(CheckOnly);
            foreach (Conversion c in all)
            {
                readTarget.Items.Add(c);
                if (c.Target == wantedTarget) readTarget.SelectedItem = c;
            }
            if (readTarget.SelectedIndex < 0 && readTarget.Items.Count > 0) readTarget.SelectedIndex = 0;
            fillingTargets = false;
            SetBusy(busy);
        }

        /// <summary>The conversions of the Write page, from one image file to another.</summary>
        static readonly Conversion[] ImageConversions =
        {
            new Conversion("RAW dump", "raw", "An IMG, DIM, D88, FDD, FDI, IMD, TD0, STX, MSA, HFE or APD image becomes a folder of RAW files, for the chosen drive type. No disk is written."),
            new Conversion("To sector image (XDF, IMG...)", "img", "From DIM, D88, FDD, FDI, IMD, TD0, STX, MSA, 2MG, HFE, APD or another sector image to XDF, HDM, IMG, ST, MGT, DSK, PO or Archimedes ADF. A copy protection is lost."),
            new Conversion("To MSA (Atari ST)", "msa", "For Atari ST emulators, from an ST image, an STX or an HFE of a normal disk: the same sectors in a smaller file. A copy protection is lost."),
            new Conversion("To DIM (X68000)", "dim", "For X68000 emulators, from 1.2M and 1.44M disks. Holds only the sectors, like XDF: a copy protection is lost."),
            new Conversion("To HFE", "hfe", "For floppy emulators, from a sector image, DIM, D88, FDD, FDI, IMD, TD0 or APD."),
            new Conversion("To HFE v3 (weak bits)", "hfe3", "For Gotek and HxC emulators that read HFE version 3, from an STX. Keeps the weak bits and the changes of speed."),
            new Conversion("To D88", "d88", "For the emulators of Japanese computers, from a sector image, DIM, FDD, FDI, IMD, TD0 or HFE. Every sector keeps its number and its state."),
            new Conversion("To IMD (ImageDisk)", "imd", "For CP/M and other old computers, from any image with MFM or FM sectors. Every sector keeps its number, its size and its state."),
            new Conversion("To 2MG (Apple II, IIgs)", "2mg", "For the emulators of the Apple IIgs, from an 800K PO or DiskCopy image."),
            new Conversion("To APD (Archimedes)", "apd", "For Archimedes emulators, from an Archimedes ADF or an HFE."),
            new Conversion("To ADF (Amiga)", "adf", "From an HFE of an AmigaDOS disk. A copy protection is lost."),
            new Conversion("To BBC ADFS image", "adfs", "From an HFE of a BBC disk to ADS (160K), ADM (320K) or ADL (640K). A copy protection is lost."),
            new Conversion("To BBC DFS image", "dfs", "From an HFE of a single density BBC disk to SSD (one side) or DSD (two sides). A copy protection is lost."),
            new Conversion("To TRD (Spectrum)", "trd", "For Spectrum emulators, from an SCL, or from an FDI, HFE, D88 or IMD of a normal TR-DOS disk. A copy protection is lost."),
            new Conversion("Trim", "trim", "Saves a copy without what is after the end of the disk: the last 3 cylinders of an 80-cylinder PC-98 or X68000 image, those after the 80th of an Amiga ADF, or the tracks that a BBC disk does not have.")
        };

        // ---------------------------------------------------------------- files

        TabPage SettingsPage()
        {
            TableLayoutPanel t = Grid();
            dtcPath = PathRow(t, "DTC.exe", delegate { PickFile(dtcPath, "DTC.exe|DTC.exe|*.exe|*.exe"); });
            // It has its own drive: the source can be a file.
            checkedDrive = Combo(t, "Drive", "Drive " + Drives[0], "Drive " + Drives[1]);
            checkedDrive.SelectedIndexChanged += delegate { ShowDriveLimit(); };
            checkButton = MakeButton("Check drive", delegate { CheckDrive(); });
            Row(t, "", Flow(checkButton), null); lockable.Add(checkButton);
            driveNote = new Label(); driveNote.AutoSize = true; NoteRow(t, driveNote);
            Label note = new Label(); note.AutoSize = true; note.ForeColor = SystemColors.GrayText;
            note.Text = "Check drive finds the last track the drive can reach and measures its speed with any formatted disk. Nothing is written.\r\n\r\nRepeat it after changing a drive.";
            NoteRow(t, note);
            associateButton = MakeButton("", delegate { Associate(); });
            Row(t, "Disk images", Flow(associateButton), null);
            Label types = new Label(); types.AutoSize = true; types.ForeColor = SystemColors.GrayText;
            types.Text = "Opens disk images, RAW and SCP files, SIT and HQX archives with KryoGUI from Windows. ZIP, 7z and RAR are left alone. A type that belongs to another program stays there, and KryoGUI is added to its Open with menu.";
            NoteRow(t, types);
            ShowAssociations();
            Row(t, "KryoGUI", Link("https://github.com/Saxabar/KryoGUI"), null);
            Row(t, "DTC", Link("https://www.kryoflux.com/?page=download"), null);
            return Page("Settings", t);
        }

        internal Associations associations = new Associations(Application.ExecutablePath);
        internal Button associateButton;

        void ShowAssociations() { associateButton.Text = associations.Exist ? "Remove association" : "Associate disk images"; }

        void Associate()
        {
            Guard(delegate
            {
                if (associations.Exist) { associations.Remove(); SetStatus("Disk images are no longer associated with KryoGUI."); }
                else
                {
                    List<string> others = associations.Add();
                    int taken = Archive.OpenTypes.Length - others.Count;
                    SetStatus(taken + " types of files now open with KryoGUI." + (others.Count == 0 ? "" : " In Open with, because they belong to another program: " + string.Join(" ", others.ToArray())));
                }
            });
            ShowAssociations();
        }

        /// <summary>An address that is opened in the browser of the user.</summary>
        LinkLabel Link(string address)
        {
            LinkLabel l = new LinkLabel(); l.Text = address; l.AutoSize = true;
            l.LinkClicked += delegate
            {
                try { System.Diagnostics.Process.Start(address); }
                catch (System.ComponentModel.Win32Exception e) { Fail(e); }
            };
            return l;
        }

        void ShowDriveLimit()
        {
            string last = settings["maxtrack" + checkedDrive.SelectedIndex];
            driveNote.Text = last == "" ? "Not checked yet: the tracks are not limited." : "Last track: " + last + ". The drive is never sent further.";
        }

        /// <summary>The buttons of the Files page: a row of commands, the label below, and three large ones at their right.</summary>
        TableLayoutPanel FileButtons()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.AutoSize = true; t.Dock = DockStyle.Top; t.ColumnCount = 8; t.RowCount = 2; t.Padding = new Padding(0, 0, 0, 3);
            foreach (int width in new int[] { 88, 62, 83, 51, 62 }) t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
            for (int i = 0; i < 3; i++) t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            TableLayoutPanel name = new TableLayoutPanel();
            name.AutoSize = true; name.Dock = DockStyle.Fill; name.Margin = new Padding(0, 3, 0, 2); name.ColumnCount = 2;
            name.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); name.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            name.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Label text = new Label(); text.Text = "Label"; text.AutoSize = true; text.Anchor = AnchorStyles.Left; text.Margin = new Padding(0, 0, 2, 0);
            labelBox.Anchor = AnchorStyles.Left | AnchorStyles.Right; labelBox.Margin = new Padding(0, 0, 4, 0);
            name.Controls.Add(text, 0, 0); name.Controls.Add(labelBox, 1, 0);
            Button[] commands = { newImageButton, extractButton, extractAllButton, addButton, deleteButton }, pictures = { listButton, saveImageButton, saveListButton };
            for (int i = 0; i < commands.Length; i++) t.Controls.Add(commands[i], i, 0);
            t.Controls.Add(name, 0, 1); t.SetColumnSpan(name, commands.Length);
            for (int i = 0; i < pictures.Length; i++) { t.Controls.Add(pictures[i], commands.Length + i, 0); t.SetRowSpan(pictures[i], 2); }
            foreach (Control c in t.Controls)
            {
                Button k = c as Button;
                if (k == null) continue;
                k.AutoSizeMode = AutoSizeMode.GrowAndShrink; k.Padding = new Padding(0, 1, 0, 1); k.Dock = DockStyle.Fill; k.Margin = new Padding(0, 2, 4, 2);
            }
            saveListButton.Margin = new Padding(0, 2, 0, 2);
            foreach (Button k in pictures) k.Padding = new Padding(1);
            return t;
        }

        TabPage FilesPage()
        {
            extractButton = MakeButton("Extract...", delegate { ExtractFiles(false); });
            new ToolTip().SetToolTip(extractButton, "Extracts the selected files");
            extractAllButton = MakeButton("Extract all...", delegate { ExtractFiles(true); });
            addButton = MakeButton("Add...", delegate { AddFiles(); });
            deleteButton = MakeButton("Delete...", delegate { DeleteFiles(); });
            filesInfo = new Label(); filesInfo.AutoSize = true; filesInfo.ForeColor = SystemColors.GrayText;
            filesInfo.Dock = DockStyle.Bottom; filesInfo.Padding = new Padding(0, 5, 0, 2);
            labelBox = new TextBox();
            labelBox.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) e.SuppressKeyPress = true; };
            labelBox.TextChanged += delegate { if (saveImageButton != null) saveImageButton.Enabled = !busy && (workFile != "" || LabelPending); };
            new ToolTip().SetToolTip(labelBox, "The name of the disk. A new one is written when the image is saved.");
            newImageButton = MakeButton("New image...", delegate { NewImage(); });
            listButton = MakeButton("", delegate { StartAnalysis(true); }); listButton.Image = PageIcons.ListFiles();
            new ToolTip().SetToolTip(listButton, "Reads the list of the files from the floppy");
            saveImageButton = MakeButton("", delegate { Guard(delegate { if (SaveImage()) OpenImage(savedAs); }); });
            using (Icon small = new Icon(Icon, 32, 32)) saveImageButton.Image = small.ToBitmap();
            new ToolTip().SetToolTip(saveImageButton, "Saves the changes made to the image");
            saveListButton = MakeButton("", delegate { SaveList(); }); saveListButton.Image = PageIcons.SaveList();
            new ToolTip().SetToolTip(saveListButton, "Saves the list of the files as a text");
            TableLayoutPanel t = FileButtons();
            lockable.Add(labelBox); lockable.Add(listButton); lockable.Add(newImageButton); lockable.Add(saveImageButton); lockable.Add(saveListButton);
            lockable.Add(extractButton); lockable.Add(extractAllButton); lockable.Add(addButton); lockable.Add(deleteButton);
            fileList = new FileListView();
            // The event comes once for each file, also when many are selected together.
            fileList.SelectedIndexChanged += delegate { if (!locating) { locating = true; BeginInvoke((MethodInvoker)LocateFiles); } };
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripItem text = menu.Items.Add("Open as text", null, delegate { OpenListed(false); }), hex = menu.Items.Add("Open as hexadecimal", null, delegate { OpenListed(true); });
            menu.Items.Add(new ToolStripSeparator());
            ToolStripItem extract = menu.Items.Add("Extract selected...", null, delegate { ExtractFiles(false); }), sounds = menu.Items.Add("Extract samples as WAV...", null, delegate { ExtractSounds(); });
            menu.Items.Add(new ToolStripSeparator());
            ToolStripItem add = menu.Items.Add("Add files...", null, delegate { AddFiles(); }), folder = menu.Items.Add("New folder...", null, delegate { NewFolder(); });
            ToolStripItem rename = menu.Items.Add("Rename...", null, delegate { RenameFile(); }), delete = menu.Items.Add("Delete...", null, delegate { DeleteFiles(); });
            ToolStripItem properties = menu.Items.Add("Date and attributes...", null, delegate { ChangeProperties(); });
            menu.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                int chosen = fileList.SelectedItems.Count;
                e.Cancel = busy || chosen == 0 && !CanEdit;
                text.Enabled = hex.Enabled = chosen == 1 && fileList.SelectedItems[0].Tag is DiskFile;
                extract.Enabled = chosen > 0;
                sounds.Visible = volume is AkaiVolume || volume is EnsoniqVolume;
                sounds.Enabled = chosen > 0 && Listed(false).Exists(volume.HasSounds);
                add.Enabled = folder.Enabled = CanEdit;
                add.Text = SelectedFolder == "" ? "Add files..." : "Add files to " + SelectedFolder + "...";
                folder.Text = SelectedFolder == "" ? "New folder..." : "New folder in " + SelectedFolder + "...";
                rename.Enabled = CanEdit && chosen == 1; delete.Enabled = properties.Enabled = CanEdit && chosen > 0;
            };
            fileList.ContextMenuStrip = menu;
            fileList.AllowDrop = true;
            fileList.DragOver += delegate(object s, DragEventArgs e) { e.Effect = !TakesFiles ? CanOpen(e) : !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            fileList.DragDrop += delegate(object s, DragEventArgs e)
            {
                if (!TakesFiles) { OpenDropped(e); return; }
                Point at = fileList.PointToClient(new Point(e.X, e.Y));
                ListViewItem over = fileList.GetItemAt(at.X, at.Y);
                string[] dropped = e.Data.GetData(DataFormats.FileDrop) as string[], into = new string[] { over == null ? "" : over.Tag as string ?? "" };
                // The program the files come from waits until this event ends.
                if (dropped != null) BeginInvoke((MethodInvoker)delegate { AddPaths(dropped, into[0]); });
            };
            TabPage p = Page("Files", t);
            p.Controls.Add(filesInfo); p.Controls.Add(fileList); fileList.BringToFront();
            p.SizeChanged += delegate { filesInfo.MaximumSize = new Size(Math.Max(100, p.DisplayRectangle.Width), 0); };
            return p;
        }

        /// <summary>Files dragged on the list go in the image only when it can be changed: otherwise they are opened.</summary>
        bool TakesFiles { get { return CanEdit && filesDisk != null && filesDisk.Bytes != null && filesDisk.Bytes.Length == new FileInfo(sourceFile).Length; } }

        /// <summary>The image, dump or archive dragged on the window, null when there is none or too many. The files of a RAW dump can come all together.</summary>
        static string Dropped(DragEventArgs e)
        {
            string[] paths = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
            if (paths == null || paths.Length == 0) return null;
            foreach (string p in paths)
                if (paths.Length > 1 && (!p.EndsWith(".raw", StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(p) != Path.GetDirectoryName(paths[0]))) return null;
            return paths[0];
        }

        DragDropEffects CanOpen(DragEventArgs e) { return !busy && Dropped(e) != null ? DragDropEffects.Copy : DragDropEffects.None; }

        void OpenDropped(DragEventArgs e)
        {
            string path = Dropped(e);
            // The program the file comes from waits until this event ends.
            if (path != null) BeginInvoke((MethodInvoker)delegate { if (!busy) { Activate(); Guard(delegate { OpenSource(path); }); } });
        }

        internal Func<string, string> AskFolder = delegate(string start) { return FolderPicker.Ask(Form.ActiveForm, "Folder for the extracted files", start); };
        string extractFolder = ""; // the last one used

        /// <summary>Opens the disk held by an image or a dump. Many originals have no standard file system: problem tells why.</summary>
        static Volume OpenVolume(string path, out DiskSource disk, out string problem) { return OpenVolume(path, null, out disk, out problem); }

        static Volume OpenVolume(string path, Dictionary<string, TrackAnalysis> known, out DiskSource disk, out string problem)
        {
            disk = null; problem = "";
            try { disk = DiskSource.Open(path); if (known != null) disk.Known = known; Volume v = Volume.Open(disk); v.FindChecksums(disk); return v; }
            catch (Exception e) { if (!IsExpected(e)) throw; problem = e.Message; return null; }
        }

        /// <summary>Shows in the Files page what OpenVolume found.</summary>
        void ShowVolume(DiskSource disk, Volume v, string problem)
        {
            fileList.Items.Clear(); labelBox.Text = ""; volume = v; filesDisk = v == null ? null : disk; LocateFiles();
            if (v == null) { filesInfo.Text = problem; return; }
            ShowFiles();
        }

        /// <summary>Fills the Files page after an analysis, using the tracks it has already read.</summary>
        void ListAnalyzed(string folder, ICollection<int> read, int step)
        {
            filesDisk = DiskSource.FromDrive(folder, "Floppy in drive " + Drives[filesDrive]);
            filesDisk.Step = step;
            filesDisk.Added(folder, read, false);
            Volume v = null;
            WithTracks(delegate { v = Volume.Open(filesDisk); }, delegate
            {
                volume = v;
                ShowFiles();
                SetBusy(false); // now there is a list to save
                SetStatus("Files listed.");
            }, delegate(Exception e)
            {
                // The format is known anyway: many originals have no standard file system.
                filesInfo.Text = e.Message;
                Log("Files not listed: " + e.Message);
                SetStatus("Floppy analyzed.");
            });
        }

        void ShowFolder(string path)
        {
            KeyValuePair<DateTime?, int> info = volume.FolderInfo[path];
            fileList.AddRow(path, path + "\\", "folder", info.Key, volume.AttributeText(info.Value), "");
        }

        /// <summary>The files of the list, or the selected ones with those of the selected folders.</summary>
        List<DiskFile> Listed(bool all)
        {
            List<DiskFile> l = new List<DiskFile>();
            List<string> folders = new List<string>();
            if (!all) foreach (ListViewItem i in fileList.SelectedItems) if (i.Tag is string) folders.Add((string)i.Tag + "\\");
            foreach (ListViewItem i in fileList.Items)
            {
                DiskFile f = i.Tag as DiskFile;
                if (f != null && (all || i.Selected || folders.Exists(delegate(string p) { return f.Path.StartsWith(p, StringComparison.OrdinalIgnoreCase); }))) l.Add(f);
            }
            return l;
        }

        void ClearFiles() { filesDisk = null; volume = null; fileList.Items.Clear(); labelBox.Text = ""; LocateFiles(); filesInfo.Text = ""; }

        void ShowFiles()
        {
            fileList.BeginUpdate();
            List<string> folders = new List<string>(volume.FolderInfo.Keys);
            folders.Sort(StringComparer.OrdinalIgnoreCase);
            int next = 0;
            foreach (DiskFile f in volume.Files)
            {
                for (; next < folders.Count && string.Compare(folders[next] + "\\", f.Path, StringComparison.OrdinalIgnoreCase) < 0; next++) ShowFolder(folders[next]);
                fileList.AddRow(f, f.Path, f.Size.ToString("N0"), f.Time, volume.AttributeText(f.Attributes), f.Checksum);
                if (f.Damaged) fileList.Items[fileList.Items.Count - 1].ForeColor = f.OutOfReach ? Color.DarkGoldenrod : Color.Firebrick;
            }
            while (next < folders.Count) ShowFolder(folders[next++]);
            fileList.EndUpdate(); fileList.FitName();
            shownLabel = volume.Label;
            if (volume.LabelLength > 0) labelBox.MaxLength = volume.LabelLength;
            labelBox.Text = volume.Label;
            shownLabel = labelBox.Text; // without what a text box cannot show
            string s = string.Format("{0}, {1:N0} bytes free.", volume.Files.Count == 1 ? "1 file" : volume.Files.Count + " files", volume.FreeBytes);
            if (volume.DamagedFolders > 0) s += " Some folders are damaged: files may be missing from the list.";
            if (volume.TableDamaged) s += " The file table is damaged: some files may be incomplete.";
            filesInfo.Text = s;
            Log(DiskTitle + ", " + s);
        }

        string DiskTitle { get { return volume.KBytes + "K " + (volume.Kind == "" ? "" : volume.Kind + " ") + "disk" + (volume.Label == "" ? "" : " \"" + volume.Label + "\""); } }

        /// <summary>
        /// Runs work, which decodes sectors. When the disk is in the drive, reads the tracks that work asked for and
        /// runs it again; tracks with errors in a needed sector are read once more with more revolutions.
        /// </summary>
        void WithTracks(MethodInvoker work, MethodInvoker done) { WithTracks(work, done, Fail); }

        void WithTracks(MethodInvoker work, MethodInvoker done, Action<Exception> failed)
        {
            Background(delegate
            {
                if (filesDisk != null) { filesDisk.Wanted.Clear(); filesDisk.Doubtful.Clear(); }
                work();
            }, delegate(Exception e)
            {
                bool again = filesDisk != null && filesDisk.Wanted.Count == 0;
                List<int> cylinders = filesDisk == null || !filesDisk.Live ? new List<int>() : new List<int>(again ? filesDisk.Doubtful : filesDisk.Wanted);
                if (filesDisk != null && filesDisk.Live)
                    foreach (KeyValuePair<int, TrackAnalysis> t in filesDisk.Decoded)
                        if (t.Value != null) { map.Set(t.Key, TrackState.Captured); map.SetAnalysis(t.Key, t.Value); }
                if (cylinders.Count == 0)
                {
                    if (filesDisk != null && filesDisk.Live) dumpFolder = ""; // the temporary dump is not worth a re-read
                    if (e != null) { SetBusy(false); failed(e); return; }
                    SetBusy(false);
                    done();
                    return;
                }
                SetBusy(false);
                // Short gaps are read too: it takes less than starting DTC again.
                List<int[]> ranges = new List<int[]>();
                foreach (int c in cylinders)
                    if (ranges.Count > 0 && c <= ranges[ranges.Count - 1][1] + 3) ranges[ranges.Count - 1][1] = c; else ranges.Add(new int[] { c, c });
                // Only some tracks are read, often from the middle of the disk, where Amiga ones keep their directory.
                string parts = string.Join(", ", ranges.ConvertAll(delegate(int[] r) { return r[0] == r[1] ? r[0].ToString("00") : string.Format("{0:00}-{1:00}", r[0], r[1]); }).ToArray());
                Log((again ? "Reading again damaged tracks that hold files: " : volume == null ? "Reading the tracks that hold the list of the files: " : "Reading the tracks that hold the files: ") + parts);
                purpose = again ? "Damaged tracks again - " : volume == null ? "List of the files - " : "Files - ";
                string folder = NewSubfolder(filesDisk.Folder, again ? "reread" : "read");
                Directory.CreateDirectory(folder);
                ReadRanges(folder, ranges, 0, again ? (int)rereadRevs.Value : 2, delegate
                {
                    // Every cylinder of the ranges counts as read, those between the wanted ones included.
                    List<int> read = new List<int>();
                    foreach (int[] r in ranges) for (int c = r[0]; c <= r[1]; c++) read.Add(c);
                    filesDisk.Added(folder, read, again);
                    WithTracks(work, done, failed);
                });
            });
        }

        /// <summary>Reads cylinders of the disk being listed. next runs only when DTC could work.</summary>
        void ReadRanges(string folder, List<int[]> ranges, int i, int revs, MethodInvoker next)
        {
            if (i == ranges.Count) { purpose = ""; next(); return; }
            Guard(delegate
            {
                Profile p = new Profile();
                int before = Directory.GetFiles(folder, "*.raw").Length;
                dumpFolder = folder;
                p.Start = ranges[i][0]; p.End = Reachable(filesDrive, ranges[i][1]); p.Revolutions = revs;
                if (p.Start > p.End) { ReadRanges(folder, ranges, i + 1, revs, next); return; }
                p.Density = readDensity.SelectedIndex;
                RunDtc(Dtc.ReadCommand(p, Path.Combine(folder, "track"), null, filesDrive), folder, delegate
                {
                    if (stopping) { purpose = ""; SetStatus("Stopped."); return; }
                    if (Directory.GetFiles(folder, "*.raw").Length == before) { purpose = ""; if (!outputFailed) SetStatus("Nothing could be read."); return; }
                    ReadRanges(folder, ranges, i + 1, revs, next);
                });
            });
        }

        /// <summary>Shows in the map and in the list of the sectors where the selected files are.</summary>
        void LocateFiles()
        {
            locating = false;
            List<DiskFile> chosen = Listed(false);
            if (chosen.Count == 0 && located.Count == 0 || chosen.Count > 0 && (busy || volume == null)) return;
            located = chosen.Count == 0 ? new Dictionary<int, SortedDictionary<int, KeyValuePair<int, int>>>() : volume.Locate(filesDisk, chosen);
            map.Marked = located.Keys;
            ListSectors(map.Selected);
            if (chosen.Count == 0) return;
            int count = 0;
            List<int> keys = new List<int>(located.Keys); keys.Sort();
            foreach (SortedDictionary<int, KeyValuePair<int, int>> l in located.Values) count += l.Count;
            string s = (chosen.Count == 1 ? chosen[0].Path : chosen.Count + " files") + ": ";
            if (count == 0) { SetStatus(s + "no sectors."); return; }
            s += string.Format("{0} on {1}: ", count == 1 ? "1 sector" : count + " sectors", keys.Count == 1 ? "track" : keys.Count + " tracks");
            for (int i = 0; i < keys.Count && i < 12; i++) s += (i > 0 ? ", " : "") + string.Format("{0:00}.{1}", keys[i] / 2, keys[i] % 2);
            SetStatus(s + (keys.Count > 12 ? "..." : "."));
        }

        void OpenListed(bool hex)
        {
            Guard(delegate
            {
                if (volume == null || fileList.SelectedItems.Count != 1 || !(fileList.SelectedItems[0].Tag is DiskFile)) throw new ArgumentException("Select the file to open.");
                DiskFile f = (DiskFile)fileList.SelectedItems[0].Tag;
                Volume v = volume; byte[] b = null;
                ReadListed(delegate { b = v.ReadFile(f); }, delegate
                {
                    foreach (ListViewItem i in fileList.Items) if (i.Tag == f) i.ForeColor = f.OutOfReach ? Color.DarkGoldenrod : f.Damaged ? Color.Firebrick : fileList.ForeColor;
                    SetStatus(f.Path + ": " + (f.Damaged ? f.Problem : "opened") + ".");
                    FileViewer w = new FileViewer(f.Path, b, v.TextPart(f, b), v.CodePage, f.Problem, hex, logBox.Font);
                    w.Icon = Icon;
                    ShowCentered(w);
                });
            });
        }

        void ExtractFiles(bool all)
        {
            Guard(delegate
            {
                if (volume == null) throw new ArgumentException("List the files of a disk first.");
                List<DiskFile> chosen = Listed(all);
                if (chosen.Count == 0) throw new ArgumentException(all ? "This disk has no files." : "Select the files to extract.");
                string target = AskFolder(extractFolder != "" ? extractFolder : readFolder.Text);
                if (target == null) return;
                extractFolder = target;
                Dictionary<DiskFile, string> targets = Volume.Targets(chosen, target);
                int existing = 0; string first = null;
                foreach (string t in targets.Values) if (File.Exists(t)) { existing++; if (first == null) first = t; }
                if (existing > 0 && Ask.Show(string.Format("Files that already exist in this folder: {0}, for example:\r\n\r\n{1}\r\n\r\nReplace them?", existing, first),
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                Volume v = volume;
                ReadListed(delegate { foreach (DiskFile f in chosen) v.ReadFile(f); }, delegate { SaveFiles(v, targets, target); });
            });
        }

        /// <summary>The samples of the selected files, or of the files in the selected folders.</summary>
        void ExtractSounds()
        {
            Guard(delegate
            {
                Volume v = volume;
                List<DiskFile> chosen = v == null ? new List<DiskFile>() : Listed(false).FindAll(v.HasSounds);
                if (chosen.Count == 0) throw new ArgumentException("Select the files with the samples.");
                string target = AskFolder(extractFolder != "" ? extractFolder : readFolder.Text);
                if (target == null) return;
                extractFolder = target;
                ReadListed(delegate { foreach (DiskFile f in chosen) v.ReadFile(f); }, delegate
                {
                    int saved = 0;
                    List<string> problems = new List<string>();
                    Background(delegate { saved = v.ExtractSounds(chosen, target, problems); }, delegate(Exception e)
                    {
                        if (e != null) { Fail(e); return; }
                        SetBusy(false);
                        string m = string.Format("{0} saved to {1}.", saved == 1 ? "1 WAV file" : saved + " WAV files", target);
                        foreach (string s in problems) Log(s);
                        Log(m); SetStatus(m);
                        if (problems.Count > 0) Ask.Show(m + "\r\n\r\n" + string.Join("\r\n", problems.GetRange(0, Math.Min(15, problems.Count)).ToArray()) + (problems.Count > 15 ? "\r\n..." : ""), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    });
                });
            });
        }

        // ---- Changes to the files of an image ----

        // Changes are made to a temporary copy, which is the source until the user saves it.
        string workFile = "", workName = "";    // that copy, empty when everything is saved, and the image it stands for
        string savedAs = "";                    // where the user has saved last: the same image goes there again without asking
        string editNote = "";                   // what to tell when the changed image is open

        bool CanEdit { get { return FromImage && volume != null && volume.LabelLength > 0; } }

        /// <summary>The only folder selected in the list, "" for the main one.</summary>
        string SelectedFolder { get { return fileList.SelectedItems.Count == 1 ? fileList.SelectedItems[0].Tag as string ?? "" : ""; } }

        internal Func<string, string[]> AskFiles = delegate(string title)
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = title; d.Multiselect = true; d.Filter = "All files|*.*";
                return d.ShowDialog(Form.ActiveForm) == DialogResult.OK ? d.FileNames : null;
            }
        };

        internal Func<string, string, string> AskName = delegate(string title, string now)
        {
            using (Form d = new Form())
            {
                TextBox name = new TextBox(); name.Text = now; name.SetBounds(12, 14, 300, 23);
                Button ok = new Button(), cancel = new Button();
                ok.Text = "OK"; ok.DialogResult = DialogResult.OK; ok.SetBounds(146, 48, 80, 26);
                cancel.Text = "Cancel"; cancel.DialogResult = DialogResult.Cancel; cancel.SetBounds(232, 48, 80, 26);
                d.Controls.AddRange(new Control[] { name, ok, cancel });
                d.Text = title; d.AcceptButton = ok; d.CancelButton = cancel; d.ClientSize = new Size(324, 86);
                d.FormBorderStyle = FormBorderStyle.FixedDialog; d.MaximizeBox = d.MinimizeBox = d.ShowInTaskbar = false; d.StartPosition = FormStartPosition.CenterParent;
                return d.ShowDialog(Form.ActiveForm) == DialogResult.OK && name.Text.Trim() != "" ? name.Text.Trim() : null;
            }
        };

        /// <summary>Changes the source image, in its temporary copy. A new label goes with any change.</summary>
        void Edit(Action<ImageEditor> change, string note)
        {
            if (!CanEdit) throw new ArgumentException("Open a plain image of one of these disks first: " + ImageEditor.Systems + ".");
            string source = sourceFile, work = source == workFile ? source : Path.Combine(TempFiles.NewFolder("edit"), Path.GetFileName(source));
            string label = LabelPending ? labelBox.Text.Trim() : null;
            SetStatus("Changing the image...");
            List<string> renamed = null;
            Background(delegate
            {
                ImageEditor e = ImageEditor.Open(source);
                change(e);
                if (label != null) e.SetLabel(label);
                Directory.CreateDirectory(Path.GetDirectoryName(work));
                e.Save(work);
                renamed = e.Renamed;
            }, delegate(Exception e)
            {
                if (e != null) { Fail(e); return; }
                SetBusy(false);
                if (source != work) workName = Path.Combine(OutputFolder(source), Path.GetFileName(source));
                workFile = work;
                foreach (string r in renamed) Log("Name changed for this disk: " + r);
                editNote = note + " Not saved yet." + (renamed.Count > 0 ? string.Format(" Names changed for this disk: {0}, see the log.", renamed.Count) : "");
                OpenImage(work);
            });
        }

        /// <summary>Saves the changed image. The first time the user chooses where. Returns false when the user gives up.</summary>
        bool SaveImage()
        {
            if (workFile == "" && !LabelPending) throw new ArgumentException("There are no changes to save.");
            string from = workFile != "" ? workFile : sourceFile, name = workFile != "" ? workName : Path.Combine(OutputFolder(sourceFile), Path.GetFileName(sourceFile));
            if (LabelPending)
            {
                ImageEditor e = ImageEditor.Open(from);
                e.SetLabel(labelBox.Text.Trim());
                from = Path.Combine(TempFiles.NewFolder("label"), Path.GetFileName(from));
                Directory.CreateDirectory(Path.GetDirectoryName(from));
                e.Save(from);
            }
            string output = savedAs;
            if (output == "" || !string.Equals(output, name, StringComparison.OrdinalIgnoreCase))
            {
                string ext = Path.GetExtension(name), own = (ext == "" ? "Image" : ext.TrimStart('.').ToUpperInvariant()) + "|*" + (ext == "" ? ".*" : ext);
                // The name of an original is not proposed: the user has to choose it.
                output = AskSave(ext == ".st" ? own + "|IMG|*.img" : own, Path.Combine(Path.GetDirectoryName(name), Path.GetFileNameWithoutExtension(name) + (File.Exists(name) ? " edited" : "") + ext));
                if (output == null) return false;
            }
            ImageEditor.Write(output, File.ReadAllBytes(from));
            savedAs = output;
            if (workFile != "") workName = output;
            editNote = "Image saved: " + output;
            return true;
        }

        /// <summary>Before the changed image is left: asks whether to save it. Returns false when the user wants to stay.</summary>
        bool LeaveImage()
        {
            if (workFile == "" && !LabelPending) return true;
            DialogResult r = Ask.Show("Save the changes to " + Path.GetFileName(workFile != "" ? workName : sourceFile) + "?", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) return r == DialogResult.No;
            bool saved = false;
            Guard(delegate { saved = SaveImage(); if (saved) { Log(editNote); editNote = ""; } });
            return saved;
        }

        void AddFiles()
        {
            Guard(delegate
            {
                string folder = SelectedFolder;
                string[] files = AskFiles(folder == "" ? "Files to add to the disk" : "Files to add to " + folder);
                if (files != null) AddPaths(files, folder);
            });
        }

        /// <summary>Adds files, and folders with all they hold.</summary>
        internal void AddPaths(string[] paths, string folder)
        {
            Guard(delegate
            {
                if (!CanEdit) throw new ArgumentException("Open a plain image of one of these disks first: " + ImageEditor.Systems + ".");
                // Whole paths of Windows, each with its folder from the one that was chosen.
                List<KeyValuePair<string, string>> files = new List<KeyValuePair<string, string>>();
                List<string> folders = new List<string>();
                Dictionary<string, DateTime> dates = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                long size = 0, room = (long)volume.KBytes * 1024;
                foreach (string p in paths)
                {
                    if (!Directory.Exists(p)) { files.Add(new KeyValuePair<string, string>(p, "")); size += new FileInfo(p).Length; continue; }
                    Stack<string> left = new Stack<string>(); left.Push(p.TrimEnd('\\'));
                    string root = Path.GetDirectoryName(p.TrimEnd('\\'));
                    if (root == null) throw new ArgumentException("A whole drive cannot be added.");
                    while (left.Count > 0 && size <= room)
                    {
                        string d = left.Pop(), inside = d.Substring(root.Length).TrimStart('\\');
                        folders.Add(inside); dates[inside] = Directory.GetLastWriteTime(d);
                        foreach (string f in Directory.GetFiles(d)) { files.Add(new KeyValuePair<string, string>(f, inside)); size += new FileInfo(f).Length; }
                        foreach (string f in Directory.GetDirectories(d)) left.Push(f);
                        if (folders.Count > 2000) throw new IOException("There are too many folders for a floppy.");
                    }
                }
                if (size > room) throw new IOException(string.Format("These files are larger than the whole disk, which holds {0}K.", volume.KBytes));
                ImageEditor now = ImageEditor.Open(sourceFile);
                List<string> there = new List<string>();
                foreach (KeyValuePair<string, string> f in files)
                {
                    // Only names that the disk already has: the other folders are still to be made.
                    string into = folder;
                    foreach (string part in f.Value.Split('\\')) if (part != "" && into != null) into = now.Existing(into, part);
                    string old = into == null ? null : now.Existing(into, Path.GetFileName(f.Key));
                    if (old != null) there.Add(old);
                }
                if (there.Count > 0 && Ask.Show(string.Format("Files that are already on the disk: {0}, for example:\r\n\r\n{1}\r\n\r\nReplace them?", there.Count, there[0]),
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                Edit(delegate(ImageEditor e)
                {
                    Dictionary<string, string> made = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    made[""] = folder;
                    foreach (string d in folders) made[d] = e.AddFolder(made[Path.GetDirectoryName(d)], Path.GetFileName(d), dates[d]);
                    foreach (KeyValuePair<string, string> f in files) e.Add(made[f.Value], Path.GetFileName(f.Key), File.ReadAllBytes(f.Key), File.GetLastWriteTime(f.Key));
                }, (files.Count == 1 ? "1 file" : files.Count + " files") + (folders.Count > 0 ? " and " + (folders.Count == 1 ? "1 folder" : folders.Count + " folders") : "") + " added.");
            });
        }

        void NewFolder()
        {
            Guard(delegate
            {
                string into = SelectedFolder, name = AskName("New folder", "");
                if (name == null) return;
                if (ImageEditor.Open(sourceFile).Existing(into, name) != null) throw new IOException("This name is already used: " + name);
                Edit(delegate(ImageEditor e) { e.AddFolder(into, name, DateTime.Now); }, "Folder created.");
            });
        }

        void RenameFile()
        {
            Guard(delegate
            {
                if (fileList.SelectedItems.Count != 1) throw new ArgumentException("Select the file to rename.");
                object tag = fileList.SelectedItems[0].Tag;
                string path = tag as string ?? ((DiskFile)tag).Path, name = AskName("Rename " + path, path.Substring(path.LastIndexOf('\\') + 1));
                if (name != null) Edit(delegate(ImageEditor e) { e.Rename(path, name); }, path + " renamed.");
            });
        }

        string shownLabel = "";

        /// <summary>Whether the label typed by the user is not yet that of the image.</summary>
        bool LabelPending { get { return CanEdit && labelBox.Text.Trim() != shownLabel.Trim(); } }

        /// <summary>Puts the label just typed in the image, before this is used elsewhere.</summary>
        void ApplyLabel() { Guard(delegate { Edit(delegate { }, "Label changed."); }); }

        /// <summary>Creates the image of an empty disk in the format of the preset.</summary>
        void NewImage()
        {
            Guard(delegate
            {
                DiskFormat f = PresetFormat;
                if (f == null) throw new ArgumentException("Choose a preset with a disk format.");
                if (!LeaveImage()) return;
                string ext = f.Name.StartsWith("Atari") ? ".st" : f.Extension, work = Path.Combine(TempFiles.NewFolder("edit"), "New disk" + ext);
                string folder = sourceFile == "" || sourceIsDump ? readFolder.Text : OutputFolder(sourceFile);
                Directory.CreateDirectory(Path.GetDirectoryName(work));
                File.WriteAllBytes(work, f.Create(DateTime.Now, Environment.TickCount));
                workFile = work; workName = NewName(folder, "New disk", ext); savedAs = "";
                editNote = "Empty " + f.Name + " image created. Not saved yet.";
                OpenImage(work);
            });
        }

        /// <summary>A name that no file has yet.</summary>
        static string NewName(string folder, string name, string ext)
        {
            string path = Path.Combine(folder, name + ext);
            for (int n = 2; File.Exists(path); n++) path = Path.Combine(folder, name + " " + n + ext);
            return path;
        }

        /// <summary>Saves the list of the files as a text, with all the columns.</summary>
        void SaveList()
        {
            Guard(delegate
            {
                if (volume == null) throw new ArgumentException("List the files of a disk first.");
                string near = sourceFile == "" || FromDrive ? Path.Combine(readFolder.Text, "disk") : sourceIsDump ? sourceFile : Path.Combine(OutputFolder(sourceFile), Path.GetFileNameWithoutExtension(sourceFile == workFile ? workName : sourceFile));
                if (IsTemporary(near)) near = Path.Combine(readFolder.Text, Path.GetFileName(near));
                string output = AskSave("Text|*.txt", near + ".txt");
                if (output == null) return;
                int longest = 20;
                foreach (ListViewItem i in fileList.Items) longest = Math.Max(longest, i.Text.Length);
                List<string> l = new List<string>(new string[] { filesDisk.Name, DiskTitle + ", " + filesInfo.Text });
                l.Add(""); l.Add("Name".PadRight(longest) + "Size".PadLeft(12) + "  " + "Date".PadRight(16) + "  Attributes  CRC32");
                foreach (ListViewItem i in fileList.Items)
                {
                    string[] all = (string[])i.SubItems[0].Tag;
                    l.Add((all[0].PadRight(longest) + all[1].PadLeft(12) + "  " + all[2].PadRight(16) + "  " + all[3].PadRight(10) + "  " + all[4]).TrimEnd());
                }
                File.WriteAllLines(output, l.ToArray(), System.Text.Encoding.UTF8);
                SetStatus("List saved: " + output);
            });
        }

        void ChangeProperties()
        {
            Guard(delegate
            {
                List<string> paths = new List<string>();
                int all = 0xFF, any = 0; DateTime? time = null;
                foreach (ListViewItem i in fileList.SelectedItems)
                {
                    DiskFile f = i.Tag as DiskFile;
                    KeyValuePair<DateTime?, int> now = f != null ? new KeyValuePair<DateTime?, int>(f.Time, f.Attributes) : volume.FolderInfo[(string)i.Tag];
                    paths.Add(f != null ? f.Path : (string)i.Tag);
                    all &= now.Value; any |= now.Value;
                    if (time == null) time = now.Key;
                }
                if (paths.Count == 0) throw new ArgumentException("Select the files to change.");
                PropertiesForm.Change c = AskProperties(paths.Count == 1 ? paths[0] : paths.Count + " items", volume.AttributeBits, volume.AttributeNames, all, any, time);
                if (c == null || c.Mask == 0 && c.Time == null) return;
                Edit(delegate(ImageEditor e) { foreach (string p in paths) e.SetProperties(p, c.Mask, c.Attributes, c.Time); }, (paths.Count == 1 ? paths[0] : paths.Count + " items") + " changed.");
            });
        }

        internal Func<string, int[], string[], int, int, DateTime?, PropertiesForm.Change> AskProperties = PropertiesForm.Ask;

        void DeleteFiles()
        {
            Guard(delegate
            {
                List<string> chosen = new List<string>();
                foreach (ListViewItem i in fileList.SelectedItems) chosen.Add(i.Tag as string ?? ((DiskFile)i.Tag).Path);
                if (chosen.Count == 0) throw new ArgumentException("Select the files to delete.");
                // What is in a folder goes with it.
                List<string> folders = chosen.FindAll(delegate(string p) { return volume.Folders.Contains(p); });
                chosen.RemoveAll(delegate(string p) { return folders.Exists(delegate(string d) { return p.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase); }); });
                int count = Listed(false).Count;
                if (Ask.Show(string.Format("Delete from the image: {0}{1}?", chosen.Count == 1 ? chosen[0] : chosen.Count + " items", folders.Count > 0 ? ", with all the files in the folders (" + count + ")" : ""),
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                Edit(delegate(ImageEditor e) { foreach (string p in chosen) e.Delete(p); }, (count == 1 ? "1 file" : count + " files") + " deleted.");
            });
        }

        /// <summary>Runs read, which reads files of the listed disk, and then done.</summary>
        void ReadListed(MethodInvoker read, MethodInvoker done)
        {
            Guard(delegate
            {
                MethodInvoker start = delegate { WithTracks(read, done); };
                SetStatus("Reading the files...");
                if (!filesDisk.Live) { start(); return; }
                // Only when tracks are still to be read: the disk in the drive must be the one that was listed.
                DiskSource disk = filesDisk;
                Background(delegate { disk.Wanted.Clear(); disk.Doubtful.Clear(); read(); }, delegate(Exception e)
                {
                    if (e != null) { Fail(e); return; }
                    SetBusy(false);
                    if (disk.Wanted.Count == 0 && disk.Doubtful.Count == 0) { start(); return; }
                    map.Clear(); sectors.Items.Clear();
                    string check = NewSubfolder(disk.Folder, "check");
                    Directory.CreateDirectory(check);
                    List<int[]> first = new List<int[]>(); first.Add(new int[] { 0, 0 });
                    ReadRanges(check, first, 0, 2, delegate
                    {
                        bool same = false;
                        Background(delegate { same = disk.SameDisk(check); }, delegate(Exception x)
                        {
                            if (x != null) { Fail(x); return; }
                            SetBusy(false);
                            if (same) { start(); return; }
                            Fail(new InvalidDataException("The disk in the drive is not the one that was listed. Insert it again, or analyze the new one."));
                        });
                    });
                });
            });
        }

        void SaveFiles(Volume v, Dictionary<DiskFile, string> targets, string folder)
        {
            Background(delegate { v.Extract(targets); }, delegate(Exception e)
            {
                if (e != null) { Fail(e); return; }
                SetBusy(false);
                List<string> bad = new List<string>();
                int unreachable = 0;
                foreach (ListViewItem i in fileList.Items)
                {
                    DiskFile f = i.Tag as DiskFile;
                    if (f == null || !targets.ContainsKey(f)) continue;
                    i.ForeColor = f.OutOfReach ? Color.DarkGoldenrod : f.Damaged ? Color.Firebrick : fileList.ForeColor;
                    if (f.OutOfReach) unreachable++;
                    if (f.Damaged) { bad.Add(f.Path + ": " + f.Problem); Log(f.Path + ": " + f.Problem); }
                }
                string m = string.Format("{0} extracted to {1}.", targets.Count == 1 ? "1 file" : targets.Count + " files", folder);
                if (bad.Count > 0) m += string.Format(" {0} of them are {1}.", bad.Count, unreachable == bad.Count ? "incomplete" : unreachable > 0 ? "damaged or incomplete" : "damaged");
                Log(m); SetStatus(m);
                if (bad.Count > 0) Ask.Show(m + "\r\n\r\n" + string.Join("\r\n", bad.GetRange(0, Math.Min(15, bad.Count)).ToArray()) + (bad.Count > 15 ? "\r\n..." : ""), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            });
        }

        // ---------------------------------------------------------------- settings and profiles

        void LoadSettings()
        {
            dtcPath.Text = File.Exists(settings["dtc"]) ? settings["dtc"] : Dtc.Find(appFolder);
            if (!File.Exists(dtcPath.Text)) tabs.SelectedIndex = tabs.TabCount - 1; // nothing works without it
            ShowDriveLimit();
            readFolder.Text = settings["folder"] != "" ? settings["folder"] : Path.Combine(appFolder, "images");
            if (Array.IndexOf(new string[] { "raw", "hfe", "hfe3", "apd", "d88", "imd", "duf" }, settings["destination"]) >= 0) wantedTarget = settings["destination"];
            saveLog.Checked = settings["savelog"] != "0"; sound.Checked = settings["sound"] != "0"; pack7z.Checked = settings["pack"] == "1";
            fileList.Arrange(settings["columns"]);
            FillPresets(settings["profile"] == "RAW only (any disk)" ? "Unknown disk" : settings["profile"] == "PC-98 / FM Towns 1.2M" ? "PC-98 1.2M" : settings["profile"]);
            int k;
            if (int.TryParse(settings["drive"], out k) && k >= 0 && k < 2) sourceBox.SelectedIndex = k;
            // After the preset, which has its own values.
            if (int.TryParse(settings["revolutions"], out k)) revolutions.Value = Limit(k, 1, 50);
            if (int.TryParse(settings["rereadrevs"], out k)) rereadRevs.Value = Limit(k, 2, 50);
            if (settings["verify"] != "") verify.Checked = settings["verify"] == "1";
            if (settings["compare"] != "") compareAfter.Checked = settings["compare"] == "1";
            int w, h;
            if (int.TryParse(settings["width"], out w) && int.TryParse(settings["height"], out h))
            {
                Rectangle area = Screen.PrimaryScreen.WorkingArea;
                Size = new Size(Math.Min(w, area.Width), Math.Min(h, area.Height)); // never below MinimumSize
            }
            if (settings["maximized"] == "1") WindowState = FormWindowState.Maximized;
            writeDrive.SelectedIndex = -1; // never preselected when the program starts
            SetBusy(false);
        }

        void StoreSettings()
        {
            settings["dtc"] = dtcPath.Text; settings["folder"] = readFolder.Text;
            settings["drive"] = DriveIndex.ToString();
            if (wantedTarget != "check") settings["destination"] = wantedTarget; // the next time a disk is expected to be saved
            settings["savelog"] = saveLog.Checked ? "1" : "0"; settings["sound"] = sound.Checked ? "1" : "0"; settings["pack"] = pack7z.Checked ? "1" : "0";
            settings["profile"] = presetBox.Text; settings["columns"] = fileList.Arrangement;
            settings["revolutions"] = revolutions.Value.ToString(); settings["rereadrevs"] = rereadRevs.Value.ToString();
            settings["verify"] = verify.Checked ? "1" : "0"; settings["compare"] = compareAfter.Checked ? "1" : "0";
            Size size = WindowState == FormWindowState.Normal ? Size : RestoreBounds.Size;
            settings["width"] = size.Width.ToString(); settings["height"] = size.Height.ToString();
            settings["maximized"] = WindowState == FormWindowState.Maximized ? "1" : "0";
            Profile.Save(settings, userProfiles);
            try { settings.Save(); }
            catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException)) throw; Log("Settings not saved: " + e.Message); }
        }

        static int Limit(int v, int min, int max) { return Math.Max(min, Math.Min(max, v)); }

        static void Fill(ComboBox box, IEnumerable<object> items, string select)
        {
            box.Items.Clear();
            foreach (object o in items) box.Items.Add(o);
            int i = box.FindStringExact(select);
            box.SelectedIndex = i >= 0 ? i : 0;
        }

        void FillPresets(string select)
        {
            // In alphabetical order, the saved ones too, after "Unknown disk".
            List<Profile> all = Profile.BuiltIn();
            Profile unknown = all[0];
            all.RemoveAt(0);
            all.AddRange(userProfiles);
            all.Sort(delegate(Profile x, Profile y) { return string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase); });
            List<object> l = new List<object>();
            l.Add(unknown);
            foreach (Profile p in all) l.Add(p);
            Fill(presetBox, l, select);
        }

        void ApplyProfile(Profile p)
        {
            if (p == null) return;
            bool saved = p.Base != "", before = applied != null && applied.Base != "";
            applied = p;
            if (FromDrive && (p.Drive == 0 || p.Drive == 1)) sourceBox.SelectedIndex = p.Drive;
            imageType.Text = p.ImageType; sectorSize.Text = p.SectorSize; sectorCount.Text = p.SectorCount; rpm.Text = p.Rpm;
            trackStep.Text = p.TrackStep; sideBox.SelectedIndex = PresetSides(p) + 1; extra.Text = p.Extra;
            FillTargets(); // the extension can change alone
            startTrack.Value = Limit(p.Start, 0, 83); endTrack.Value = Limit(p.End, 0, 83);
            revolutions.Value = Limit(p.Revolutions, 1, 50); readDensity.SelectedIndex = p.Density == 1 ? 1 : 0;

            ChooseKind();
            SetWrittenTracks();
            // The preset chooses the sides here, then these boxes decide. Only "Automatic" looks at the preset again.
            writeSide.SelectedIndex = saved ? Limit(p.WriteSide + 1, 0, 3) : PresetSides(p) + 1;
            // A built-in preset keeps what the user has set here, but not what comes from a saved one.
            if (saved || before)
            {
                writeDensity.SelectedIndex = p.WriteDensity == 1 ? 1 : 0;
                verify.Checked = p.Verify; compareAfter.Checked = p.Compare;
            }
            PresetFormat = null;
            foreach (DiskFormat f in p.Formats) if (PresetFormat == null || f.Name == p.Format) PresetFormat = f; // saved presets can have the second one
            SetBusy(busy);
        }

        /// <summary>The type of the drive to write to: the one set for that drive or, before that, one that suits the preset.</summary>
        void ChooseKind()
        {
            int kind, drive = writeDrive.SelectedIndex;
            if (drive >= 0 && drive < FileItem && int.TryParse(settings["kind" + drive], out kind) && kind >= 0 && kind < driveKind.Items.Count) driveKind.SelectedIndex = kind;
            else if (applied != null && applied.DriveKind >= 0) driveKind.SelectedIndex = Limit(applied.DriveKind, 0, driveKind.Items.Count - 1);
            else if (applied != null && Array.IndexOf(applied.Kinds, driveKind.SelectedIndex) < 0) driveKind.SelectedIndex = applied.Kinds[0];
        }

        enum Range { Start, End, Only, OnlySide, All }

        /// <summary>Right click on a track of the map: the file of this track, and the tracks to write in the Write page or to read in the others.</summary>
        ContextMenuStrip TrackMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add(""); // without items the menu would not open the first time
            menu.Opening += delegate(object o, System.ComponentModel.CancelEventArgs e)
            {
                int key = map.KeyAt(map.PointToClient(Cursor.Position));
                e.Cancel = key < 0 || !FillTrackMenu(menu, key);
            };
            return menu;
        }

        bool FillTrackMenu(ContextMenuStrip menu, int key)
        {
            if (busy) return false;
            bool write = tabs.SelectedIndex == 1, choose = (write ? writeStart : startTrack).Enabled, dump = dumpFolder != "";
            string what = write ? "Write" : "Read", track = "track " + TrackName(key);
            menu.Items.Clear();
            menu.Items.Add("Export " + track + (dump ? "..." : " (RAW dumps only)"), null, delegate { ExportTrack(key); }).Enabled = dump && map.AnalysisOf(key) != null;
            menu.Items.Add("Import " + track + (!dump ? " (RAW dumps only)" : WithArchive ? " (not with 7z)" : "..."), null, delegate { ImportTrack(key); }).Enabled = dump && CanChangeDump;
            menu.Items.Add("Re-read " + track + (!dump ? " (RAW dumps only)" : WithArchive ? " (not with 7z)" : FromDrive ? "" : " (choose its drive as the source)"), null, delegate { StartReread(new List<int>(new int[] { key }), true); }).Enabled = dump && FromDrive && CanChangeDump;
            menu.Items.Add("Show the bytes of " + track, null, delegate { map.Select(key); OpenTrack(key); }).Enabled = dump || ShowsImage || FluxFile(key) != null;
            if (!choose) return true;
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(string.Format("{0} from track {1:00}", what, key / 2), null, delegate { ChooseTracks(Range.Start, key); });
            menu.Items.Add(string.Format("{0} up to track {1:00}", what, key / 2), null, delegate { ChooseTracks(Range.End, key); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(string.Format("{0} only track {1:00}", what, key / 2), null, delegate { ChooseTracks(Range.Only, key); });
            menu.Items.Add(string.Format("{0} only track {1:00}, side {2}", what, key / 2, key % 2), null, delegate { ChooseTracks(Range.OnlySide, key); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("All the tracks of the preset", null, delegate { ChooseTracks(Range.All, key); });
            return true;
        }

        void ChooseTracks(Range range, int key)
        {
            if (tabs.SelectedIndex > 1) tabs.SelectedIndex = 0; // where the choice is seen
            bool write = tabs.SelectedIndex == 1;
            NumericUpDown first = write ? writeStart : startTrack, last = write ? writeEnd : endTrack;
            ComboBox side = write ? writeSide : sideBox;
            int t = key / 2;
            if (range == Range.All)
            {
                if (applied == null) return;
                if (write) SetWrittenTracks(); else { first.Value = Limit(applied.Start, 0, 83); last.Value = Limit(applied.End, 0, 83); }
                side.SelectedIndex = write && applied.Base != "" ? Limit(applied.WriteSide + 1, 0, 3) : PresetSides(applied) + 1;
            }
            else
            {
                if (range != Range.End) first.Value = t;
                if (range != Range.Start || last.Value < t) last.Value = t;
                if (first.Value > t) first.Value = t;
                if (range == Range.OnlySide) side.SelectedIndex = key % 2 + 1;
            }
            SetStatus(string.Format("{0}: tracks {1}-{2}, sides {3}.", write ? "Write" : "Read", first.Value, last.Value, side.Text));
        }

        /// <summary>The changes to a dump taken out of an archive would be lost. A disk being checked can be read again.</summary>
        bool CanChangeDump { get { return dumpFolder == checkFolder || !WithArchive && !IsTemporary(dumpFolder); } }

        /// <summary>A 7z archive is never written again, so with it tracks are not imported or read again. Check only makes none.</summary>
        bool WithArchive { get { return dumpFolder != checkFolder && (pack7z.Checked || packedFolder != "" && dumpFolder == packedFolder); } }

        static string TrackName(int key) { return string.Format("{0:00}.{1}", key / 2, key % 2); }

        /// <summary>The file for a track that a dump does not have, named like the others.</summary>
        static string NewTrack(string folder, SortedDictionary<int, string> tracks, int key)
        {
            string prefix = "track";
            foreach (string f in tracks.Values) { prefix = Path.GetFileName(f); prefix = prefix.Substring(0, prefix.Length - "00.0.raw".Length); break; }
            return Path.Combine(folder, prefix + TrackName(key) + ".raw");
        }

        /// <summary>Saves the stream file of a track of the dump.</summary>
        void ExportTrack(int key)
        {
            Guard(delegate
            {
                string file;
                if (!DiskConvert.FindTracks(dumpFolder).TryGetValue(key, out file)) throw new ArgumentException("The dump does not have this track.");
                string output = AskSave("KryoFlux stream|*.raw", Path.Combine(IsTemporary(dumpFolder) ? readFolder.Text : Path.GetDirectoryName(dumpFolder), "track" + TrackName(key) + ".raw"));
                if (output == null) return;
                if (string.Equals(Path.GetFullPath(output), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("This is the file of the dump: choose another folder or name.");
                File.Copy(file, output, true);
                string m = "Track " + TrackName(key) + " saved: " + output;
                Log(m); SetStatus(m);
            });
        }

        internal Func<string, string> AskTrack = delegate(string title)
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = title; d.Filter = "KryoFlux stream|*.raw";
                return d.ShowDialog(Form.ActiveForm) == DialogResult.OK ? d.FileName : null;
            }
        };

        /// <summary>Puts a stream file in the dump as one of its tracks. What the dump had of this track is moved aside, never deleted.</summary>
        void ImportTrack(int key)
        {
            Guard(delegate
            {
                string folder = dumpFolder, name = TrackName(key);
                string input = AskTrack("File for track " + name);
                if (input == null) return;
                byte[] data = File.ReadAllBytes(input);
                FluxStream flux = FluxStream.Parse(data);
                if (flux.Flux.Length == 0 || flux.IndexTime.Length < 2) throw new InvalidDataException("This is not a stream file with a whole revolution: " + input);
                SortedDictionary<int, string> tracks = DiskConvert.FindTracks(folder);
                bool there = tracks.ContainsKey(key);
                System.Text.RegularExpressions.Match own = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(input), @"(\d\d\.[01])\.raw$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                string other = own.Success && own.Groups[1].Value != name ? "\r\n\r\nThe name of the file is that of track " + own.Groups[1].Value + "." : "";
                if ((there || other != "") && Ask.Show(string.Format("{0} track {1} {2} this file?\r\n\r\n{3}{4}{5}", there ? "Replace" : "Add", name, there ? "of this dump with" : "to this dump from", input, other,
                    there ? "\r\n\r\nThe present track is kept in an \"imported\" folder of the dump." : ""), Text, MessageBoxButtons.YesNo, other != "" ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.Yes) return;
                string target = there ? tracks[key] : NewTrack(folder, tracks, key);
                string problem = ""; DiskSource disk = null; Volume v = null;
                bool source = sourceIsDump && !FromDrive;
                SetStatus("Importing the track...");
                Background(delegate
                {
                    // The other readings go too: their sectors would be used together with those of the new track.
                    string aside = NewSubfolder(folder, "imported");
                    List<string> from = new List<string>(); from.Add(folder);
                    from.AddRange(Directory.GetDirectories(folder, "reread-*")); from.AddRange(Directory.GetDirectories(folder, "replaced-*"));
                    string temporary = target + ".new";
                    File.WriteAllBytes(temporary, data);
                    foreach (string d in from)
                    {
                        string old;
                        if (!DiskConvert.FindTracks(d).TryGetValue(key, out old)) continue;
                        string to = d == folder ? aside : Path.Combine(aside, Path.GetFileName(d));
                        Directory.CreateDirectory(to);
                        File.Move(old, Path.Combine(to, Path.GetFileName(old)));
                    }
                    File.Move(temporary, target);
                    if (!source) v = OpenVolume(folder, out disk, out problem);
                }, delegate(Exception e)
                {
                    if (e != null) { Fail(e); return; }
                    string m = "Track " + name + " imported.";
                    Log(m + " " + input);
                    LoadDump(folder, true, delegate
                    {
                        map.Select(key);
                        if (source) { DescribeDump(folder, m); return; }
                        ShowVolume(disk, v, problem);
                        SetStatus(m + " " + Summary());
                    });
                });
            });
        }

        void SetWrittenTracks()
        {
            if (applied == null || writeStart == null) return; // the page is not complete yet
            writeStart.Value = Limit(applied.WriteStart, 0, 83); writeEnd.Value = Limit(applied.LastWritten(driveKind.SelectedIndex), 0, 83);
        }

        /// <summary>Extension of an image type: the one of the preset, unless the type was changed.</summary>
        string ImageExtension(string type)
        {
            if (type == "") return "";
            if (applied != null && applied.ImageType == type && applied.Extension != "") return applied.Extension;
            return type.StartsWith("22") ? ".g64" : type == "5" ? ".adf" : type.StartsWith("6") ? ".d64" : ".img";
        }

        Profile CurrentProfile()
        {
            Profile p = applied != null ? applied.Clone() : new Profile();
            p.Name = presetBox.Text.Trim();
            p.ImageType = imageType.Text.Trim(); p.SectorSize = sectorSize.Text.Trim(); p.SectorCount = sectorCount.Text.Trim(); p.Rpm = rpm.Text.Trim();
            // The last track of the image is counted on the drive, so it depends on the track step.
            int last;
            if (applied != null && (trackStep.Text == "2") != (applied.TrackStep == "2") && int.TryParse(p.ImageEnd, out last)) p.ImageEnd = (trackStep.Text == "2" ? last * 2 : last / 2).ToString();
            p.TrackStep = trackStep.Text; p.Side = sideBox.SelectedIndex <= 0 ? p.Side : sideBox.SelectedIndex < 3 ? sideBox.Text : BothSides(); p.Extra = extra.Text.Trim();
            p.Start = (int)startTrack.Value; p.End = (int)endTrack.Value; p.Revolutions = (int)revolutions.Value; p.Density = readDensity.SelectedIndex;
            if (p.ImageType != "") p.Extension = ImageExtension(p.ImageType);
            foreach (string v in new string[] { p.ImageType, p.SectorSize, p.SectorCount, p.Rpm })
                if (!System.Text.RegularExpressions.Regex.IsMatch(v, @"^[+-]?[0-9]*a?$")) throw new ArgumentException("Invalid option value: " + v);
            return p;
        }

        /// <summary>The sides of a preset: 0, 1, 2 for both, -1 when it does not say.</summary>
        static int PresetSides(Profile p)
        {
            return p == null || p.ImageType == "" && p.Side == "" ? -1 : p.Side == "0" ? 0 : p.Side == "1" ? 1 : 2;
        }

        int WrittenSides { get { return writeSide.SelectedIndex > 0 ? writeSide.SelectedIndex - 1 : PresetSides(applied); } }

        /// <summary>The -g value for both sides: DTC needs it only for the single sided image types, which then become two images.</summary>
        string BothSides()
        {
            if (applied == null) return "";
            string name = applied.Base != "" ? applied.Base : applied.Name;
            Profile from = Profile.BuiltIn().Find(delegate(Profile b) { return b.Name == name; });
            return from == null || from.Side == "" ? "" : "2";
        }

        /// <summary>Name typed in the preset box, refused when empty or used by a built-in preset.</summary>
        string UserPresetName()
        {
            string name = presetBox.Text.Trim();
            if (name == "") throw new ArgumentException("Type a name in the Preset box first.");
            foreach (Profile b in Profile.BuiltIn())
                if (SameName(b, name)) throw new ArgumentException("Built-in presets cannot be changed. Type a new name in the Preset box.");
            return name;
        }

        static bool SameName(object preset, string name) { return string.Equals(preset.ToString(), name, StringComparison.OrdinalIgnoreCase); }

        void SavePreset()
        {
            Guard(delegate
            {
                string name = UserPresetName();
                Profile p = CurrentProfile();
                p.Base = applied == null ? "Unknown disk" : applied.Base != "" ? applied.Base : applied.Name;
                p.Name = name; p.Drive = FromDrive ? DriveIndex : -1;
                p.DriveKind = driveKind.SelectedIndex; p.WriteDensity = writeDensity.SelectedIndex;
                p.WriteStart = (int)writeStart.Value; p.WriteEnd = (int)writeEnd.Value; p.WriteSide = writeSide.SelectedIndex - 1;
                p.Verify = verify.Checked; p.Compare = compareAfter.Checked; p.Format = PresetFormat == null ? "" : PresetFormat.Name;
                userProfiles.RemoveAll(delegate(Profile x) { return SameName(x, name); });
                userProfiles.Add(p);
                FillPresets(name);
                StoreSettings();
                SetStatus("Preset saved: " + name);
            });
        }

        void DeletePreset()
        {
            Guard(delegate
            {
                string name = UserPresetName();
                if (!userProfiles.Exists(delegate(Profile x) { return SameName(x, name); })) throw new ArgumentException("There is no saved preset with this name.");
                if (Ask.Show("Delete the preset \"" + name + "\"?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                userProfiles.RemoveAll(delegate(Profile x) { return SameName(x, name); });
                FillPresets("");
                StoreSettings();
                SetStatus("Preset deleted: " + name);
            });
        }

        // ---------------------------------------------------------------- helpers

        void PickFile(TextBox box, string filter)
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = filter;
                try { if (box.Text != "") d.InitialDirectory = Path.GetDirectoryName(box.Text); } catch (ArgumentException) { }
                if (d.ShowDialog(this) != DialogResult.OK) return;
                box.Text = d.FileName;
            }
        }

        void PickFolder(TextBox box)
        {
            string folder = FolderPicker.Ask(this, "Folder for the disks", box.Text);
            if (folder != null) box.Text = folder;
        }

        void Guard(MethodInvoker a)
        {
            try { a(); }
            catch (Exception e)
            {
                if (!IsExpected(e)) throw;
                SetStatus(e.Message);
                Ask.Show(e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        static bool IsExpected(Exception e)
        {
            return e is IOException || e is InvalidDataException || e is ArgumentException || e is UnauthorizedAccessException || e is System.Security.SecurityException || e is NotSupportedException || e is System.ComponentModel.Win32Exception;
        }

        /// <summary>The work on a disk has ended, well or with problems. Not used when the user stops it: they are already at the computer.</summary>
        void Ring(bool good) { if (sound.Checked) PlaySound(good); }

        void SetStatus(string s) { status.Text = s.Replace("\r\n", "  "); }

        void Log(string s)
        {
            logBox.AppendText(s + Environment.NewLine);
            log.AppendLine(s);
        }

        int steps; // ends of a step of the work that are running now

        /// <summary>The end of a step, which often starts the next one: the controls are enabled only when it has not.</summary>
        void EndStep(MethodInvoker a)
        {
            steps++;
            try { a(); }
            finally { steps--; if (steps == 0 && !busy) SetBusy(false); }
        }

        void SetBusy(bool b)
        {
            busy = b;
            if (!b && steps > 0) return;
            foreach (Control c in lockable) c.Enabled = !b;
            stopButton.Enabled = b && dtcRunning;
            protectionButton.Enabled = !b && (dumpFolder != "" || ShowsImage);
            if (!b) rereadButton.Enabled = dumpFolder != "" && CanChangeDump && map.Doubtful().Count > 0;
            if (!FromDrive) foreach (Control c in driveOnly) c.Enabled = false;
            Conversion to = readTarget.SelectedItem as Conversion;
            if (ReadTarget != "image") foreach (Control c in imageOnly) c.Enabled = false;
            if (!FromDrive && ReadTarget != "image") sideBox.Enabled = false;
            if (FromImage) foreach (Control c in readOnly) c.Enabled = false;
            bool check = ReadTarget == "check";
            if (check) foreach (Control c in new Control[] { readFolder, readName, pack7z }) c.Enabled = false;
            if (to == null) readTarget.Enabled = readButton.Enabled = false;
            readButton.Text = check ? "Check disk" : FromDrive ? "Read disk" : "Create image";
            readNote.Text = FromImage ? "The source is already an image: it can be written or converted in the Write page."
                : to == null ? "The kind of disk is not known, so there is nothing to make from this dump. Choose a preset to try one."
                : to.Note + (!FromDrive || to.Target == "raw" || check ? "" : pack7z.Checked ? " Only this goes in the 7z archive: the RAW files are deleted when another disk is read or the program ends." : " The RAW files are kept too.");
            Conversion file = writeDrive.SelectedItem as Conversion;
            if (file != null) foreach (Control c in diskOnly) c.Enabled = false;
            if (FromDrive) simulateButton.Enabled = writeButton.Enabled = false; // only a new format can be written
            if (PresetFormat == null) formatButton.Enabled = false;
            if (!CanEdit) addButton.Enabled = deleteButton.Enabled = labelBox.Enabled = false;
            if (!FromDrive) listButton.Enabled = false; // the files of an image or a dump are already listed
            if (workFile == "" && !LabelPending) saveImageButton.Enabled = false;
            if (volume == null) saveListButton.Enabled = extractButton.Enabled = extractAllButton.Enabled = false;
            if (PresetFormat == null) newImageButton.Enabled = false;
            if (file != null && file.Target != "raw") driveKind.Enabled = false; // only stream files depend on the drive
            writeButton.Text = file == null ? "Write disk..." : file.Target == "raw" ? "Create RAW" : "Convert...";
            imageNote.Text = file != null ? file.Note : FromDrive ? "The source is a drive, so only Format disk can be used. To write a disk, open an image or a RAW dump as the source." : "";
            imageNote.Visible = imageNote.Text != "";
        }

        /// <summary>Runs work on a thread pool thread and done on the UI thread. done gets null on success.</summary>
        void Background(MethodInvoker work, Action<Exception> done)
        {
            SetBusy(true);
            ThreadPool.QueueUserWorkItem(delegate
            {
                Exception error = null;
                try { work(); } catch (Exception e) { error = e; }
                try { BeginInvoke((MethodInvoker)delegate { EndStep(delegate { done(error); }); }); } catch (InvalidOperationException) { }
            });
        }

        void Fail(Exception e)
        {
            SetBusy(false);
            Log(e.Message); SetStatus(e.Message);
            Ask.Show(IsExpected(e) ? e.Message : e.ToString(), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        // ---------------------------------------------------------------- DTC process

        void RunDtc(string arguments, string live, Action<int> done)
        {
            if (!File.Exists(dtcPath.Text)) { purpose = ""; throw new FileNotFoundException("Choose DTC.exe in the Settings page first."); }
            onExit = done; liveFolder = live; lastKey = -1; stopping = false; outputFailed = false;
            Log("DTC.exe " + Dtc.WithoutFolders(arguments));
            dtcRunning = true;
            try { runner.Start(dtcPath.Text, arguments); }
            catch { dtcRunning = false; purpose = ""; throw; }
            SetBusy(true);
        }

        void Drain()
        {
            string[] lines;
            lock (pending) { if (pending.Count == 0) return; lines = pending.ToArray(); pending.Clear(); }
            StringBuilder b = new StringBuilder();
            foreach (string l in lines)
            {
                b.AppendLine(l);
                TrackEvent e = Dtc.Parse(l);
                if (e == null)
                {
                    int last; double speed;
                    if (Dtc.ParseCalibration(l, out last, out speed)) { if (last >= 0) foundTrack = last; else if (speed > 0 && speeds != null) speeds.Add(speed); continue; }
                    if (IsFailure(l)) { outputFailed = true; SetStatus(l); }
                    continue;
                }
                int key = e.Track * 2 + e.Side;
                if (key != lastKey) { AnalyseLive(lastKey); lastKey = key; }
                if (e.State == TrackState.None) continue;
                TrackState old = TrackState.None;
                if (imageTracks == null) old = map.Get(key); else imageTracks.TryGetValue(key, out old);
                // An error on a track is final for this run unless DTC later reports the same track as good (retry).
                if (old == TrackState.Bad && e.State != TrackState.Good && e.State != TrackState.Verified) continue;
                if (e.State == TrackState.Captured && old != TrackState.None && old != TrackState.Active) continue;
                if (imageTracks == null) map.Set(key, e.State); else imageTracks[key] = e.State;
                SetStatus(purpose + string.Format("Track {0:00}.{1}: {2}", e.Track, e.Side, e.Text));
            }
            logBox.AppendText(b.ToString());
            log.Append(b);
        }

        static bool IsFailure(string l)
        {
            foreach (string s in new string[] { "Device not found", "not connected", "write protected", "missing index", "operation failed", "Illegal device", "Generic error",
                "Error ", "Syntax error", "Drive speed problem", "rejected", "not supported", "not allowed", "would be unformatted", "completely unformatted", "Inconsistent index", "can't be", "User aborted", "not found" })
                if (l.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>Decodes a finished stream file while DTC works on the next track.</summary>
        void AnalyseLive(int key)
        {
            if (liveFolder == null || key < 0) return;
            string file = Path.Combine(liveFolder, string.Format("track{0:00}.{1}.raw", key / 2, key % 2));
            string folder = liveFolder;
            ThreadPool.QueueUserWorkItem(delegate
            {
                TrackAnalysis a;
                try { a = Mfm.Analyse(FluxStream.Load(file)); }
                catch (Exception e) { if (!IsExpected(e)) throw; return; } // still open: the final pass will read it
                try { BeginInvoke((MethodInvoker)delegate { if (dumpFolder == folder) { map.SetAnalysis(key, a); if (map.Selected == key) ShowTrack(key); } }); } catch (InvalidOperationException) { }
            });
        }

        void DtcExited(int code)
        {
            Drain();
            AnalyseLive(lastKey); // no later line announces the end of the last track
            dtcRunning = false; liveFolder = null;
            Action<int> a = onExit; onExit = null;
            EndStep(delegate
            {
                SetBusy(false);
                if (a != null) a(code);
            });
        }

        void Stop()
        {
            if (!dtcRunning || stopping) return;
            stopping = true; stopButton.Enabled = false; stopRequestedAt = Environment.TickCount;
            SetStatus("Stopping: waiting for DTC to park the drive...");
            if (!runner.RequestStop()) stopRequestedAt = Environment.TickCount - 20000;
        }

        void CheckStop()
        {
            // DTC may measure the speed without end: a few turns of the disk are enough.
            if (speeds != null && dtcRunning && !stopping && (speeds.Count >= 25 || Environment.TickCount - speedStart > 12000)) Stop();
            if (!stopping || !dtcRunning || Environment.TickCount - stopRequestedAt < 20000) return;
            stopRequestedAt = Environment.TickCount;
            if (Ask.Show("DTC does not answer. Close it by force? The drive motor may stay on until the KryoFlux is unplugged.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) runner.Kill();
        }

        void SaveLog()
        {
            if (logPath == null) return;
            string path = logPath;
            logPath = null;
            if (!saveLog.Checked) return;
            try { File.WriteAllText(path, log.ToString()); }
            catch (Exception e) { if (!IsExpected(e)) throw; Log("Log not saved: " + e.Message); }
        }

        /// <summary>The log of a written disk goes with its image, or in the folder of the dump or next to the archive it comes from.</summary>
        string WriteLogPath(string source)
        {
            if (workFile != "" && source == workFile) source = workName;
            bool raw = Path.GetExtension(source).ToLowerInvariant() == ".raw";
            string folder = Path.GetDirectoryName(source), name = raw ? Path.GetFileName(folder) : Path.GetFileName(source);
            if (FromArchive(source)) folder = Path.GetDirectoryName(openedArchive);
            return Path.Combine(folder, name + " write.log");
        }

        // ---------------------------------------------------------------- read

        /// <summary>Last track to use: never after the one found by the drive check, when it was done.</summary>
        int Reachable(int drive, int end)
        {
            int last;
            if (!int.TryParse(settings["maxtrack" + drive], out last) || last < 34 || end <= last) return end;
            Log(string.Format("Tracks after {0} are left out: drive {1} cannot reach them.", last, Drives[drive]));
            return last;
        }

        /// <summary>Finds the last track, then measures the speed. DTC does both without writing.</summary>
        void CheckDrive()
        {
            Guard(delegate
            {
                int drive = checkedDrive.SelectedIndex;
                if (!File.Exists(dtcPath.Text)) throw new FileNotFoundException("Choose DTC.exe in the Settings page first.");
                if (Ask.Show(string.Format("The head of drive {0} is moved to its last track, then the speed is measured.\r\n\r\nInsert any formatted disk: it is needed for the speed, and it is not written.", Drives[drive]),
                    Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
                log.Length = 0; logBox.Clear();
                foundTrack = -1;
                SetStatus("Looking for the last track...");
                RunDtc(Dtc.CalibrationCommand(2, drive), null, delegate
                {
                    if (stopping) { SetStatus("Drive check stopped."); return; }
                    // Without the board there is nothing more to try, and the status line already tells why.
                    if (foundTrack < 0 && outputFailed && log.ToString().IndexOf("Device not found", StringComparison.OrdinalIgnoreCase) >= 0) return;
                    Guard(delegate
                    {
                        SetStatus("Measuring the speed...");
                        speeds = new List<double>(); speedStart = Environment.TickCount;
                        try { RunDtc(Dtc.CalibrationCommand(3, drive), null, delegate { FinishCheck(drive); }); }
                        catch { speeds = null; throw; }
                    });
                });
            });
        }

        void FinishCheck(int drive)
        {
            List<double> l = speeds; speeds = null;
            bool warn = false;
            string m = "Drive " + Drives[drive] + "\r\n\r\n";
            if (foundTrack >= 34)
            {
                settings["maxtrack" + drive] = Math.Min(foundTrack, 83).ToString();
                ShowDriveLimit();
                StoreSettings();
                m += string.Format("Last track: {0}. From now on this drive is never sent further.", foundTrack);
            }
            else { warn = true; m += "The last track could not be found" + (settings["maxtrack" + drive] != "" ? ": the limit found earlier, " + settings["maxtrack" + drive] + ", stays." : ": the tracks are not limited."); }
            m += "\r\n";
            if (l.Count == 0) { warn = true; m += "The speed could not be measured: is there a disk in the drive?"; }
            else
            {
                double sum = 0, wobble = 0;
                foreach (double v in l) sum += v;
                double rpm = sum / l.Count, nominal = rpm > 330 ? 360 : 300, off = (rpm / nominal - 1) * 100;
                foreach (double v in l) wobble = Math.Max(wobble, Math.Abs(v / rpm - 1) * 100);
                m += string.Format("Speed: {0:0.00} rpm, {1:+0.00;-0.00;0.00}% from {2}", rpm, off, nominal);
                m += l.Count > 1 ? string.Format(wobble > 1.5 ? ", but it changes by up to {0:0.00}%." : ", steady within {0:0.00}%.", wobble) : ".";
                // The usual tolerance of a floppy drive is 1.5%.
                if (Math.Abs(off) > 1.5) { warn = true; m += string.Format("\r\nThe drive is too {0}: disks written with it may be unreadable in others.", off > 0 ? "fast" : "slow"); }
                if (wobble > 1.5) { warn = true; m += "\r\nThe speed is not steady: check the disk, the belt or the motor."; }
            }
            Log(m);
            SetStatus(m.Substring(m.IndexOf("\r\n\r\n") + 4).Replace("\r\n", " "));
            Ask.Show(m, Text, MessageBoxButtons.OK, warn ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        void StartRead()
        {
            Guard(delegate
            {
                Profile p = CurrentProfile();
                string name = readName.Text.Trim(), target = ReadTarget;
                if (target == "check") { StartCheck(p); return; }
                if (name == "" || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Trim('.') == "") throw new ArgumentException("Type a valid disk name.");
                p.End = Reachable(DriveIndex, p.End);
                if (p.Start > p.End) throw new ArgumentException("The first track is after the last one.");
                string root = Path.GetFullPath(readFolder.Text), folder = Path.Combine(root, name);
                string archive = pack7z.Checked ? folder + ".7z" : null, stage = archive != null && target != "raw" ? Path.Combine(TempFiles.NewFolder("pack"), name) : null;
                string output = stage == null ? folder : Path.Combine(stage, name);
                string image = target == "image" ? output + p.Extension : null, converted = target == "raw" || target == "image" ? null : output + "." + ExtensionOf(target);
                // Existing dumps are never overwritten.
                string logFile = Path.Combine(folder, name + ".log"); // alone, it is what remains of a reading that failed
                if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length > (File.Exists(logFile) ? 1 : 0)) throw new IOException("This disk already exists, choose another name: " + folder);
                if (archive != null && File.Exists(archive)) throw new IOException("This disk already exists, choose another name: " + archive);
                // DTC adds _s0 or _s1 to the name of single sided images.
                if (image != null)
                    foreach (string f in new string[] { image, output + "_s0" + p.Extension, output + "_s1" + p.Extension })
                        if (File.Exists(f)) throw new IOException("The image already exists: " + f);
                if (converted != null && File.Exists(converted)) throw new IOException("The image already exists: " + converted);
                // The image of a C64 disk is made after the reading, from a dump without the false pulses.
                bool later = image != null && IsCommodore(p);
                string args = Dtc.ReadCommand(p, Path.Combine(folder, "track"), later ? null : image, DriveIndex, p.Side == "0" ? 0 : p.Side == "1" ? 1 : 2);
                if (!File.Exists(dtcPath.Text)) throw new FileNotFoundException("Choose DTC.exe in the Settings page first.");
                Directory.CreateDirectory(folder);
                if (stage != null) Directory.CreateDirectory(stage);
                StoreSettings();
                map.Clear(); sectors.Items.Clear(); log.Length = 0; logBox.Clear();
                dumpFolder = folder; logPath = logFile;
                RunDtc(args, folder, delegate
                {
                    SaveLog();
                    if (!later || stopping || DiskConvert.FindTracks(folder).Count == 0) { FinishRead(folder, target, converted, archive, stage, p); return; }
                    CreateImage(p, folder, image, delegate { SaveLog(); FinishRead(folder, target, converted, archive, stage, p); });
                });
            });
        }

        /// <summary>Reads the disk to a temporary folder, only to show its state.</summary>
        void StartCheck(Profile p)
        {
            p.End = Reachable(DriveIndex, p.End);
            if (p.Start > p.End) throw new ArgumentException("The first track is after the last one.");
            if (!File.Exists(dtcPath.Text)) throw new FileNotFoundException("Choose DTC.exe in the Settings page first.");
            string folder = TempFiles.NewFolder("check"), args = Dtc.ReadCommand(p, Path.Combine(folder, "track"), null, DriveIndex, p.Side == "0" ? 0 : p.Side == "1" ? 1 : 2);
            StoreSettings();
            ClearFiles();
            if (checkFolder != "") RemoveFolder(checkFolder);
            Directory.CreateDirectory(folder);
            map.Clear(); sectors.Items.Clear(); log.Length = 0; logBox.Clear();
            dumpFolder = checkFolder = folder; logPath = null;
            RunDtc(args, folder, delegate { FinishRead(folder, "check", null, null, null, p); });
        }

        /// <summary>
        /// Lets DTC create the image of the preset from the dump chosen as the source. The board is not used and the dump
        /// is not changed.
        /// </summary>
        void StartImage()
        {
            Guard(delegate
            {
                Profile p = CurrentProfile();
                string name = readName.Text.Trim();
                if (name == "" || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Trim('.') == "") throw new ArgumentException("Type a valid disk name.");
                string target = ReadTarget;
                SortedDictionary<int, string> tracks = DiskConvert.FindTracks(sourceFile);
                if (tracks.Count == 0) throw new InvalidDataException("No track files in " + sourceFile);
                string own = OwnTarget(p, target, sourceFile), output = Path.Combine(Path.GetFullPath(readFolder.Text), name);
                string archive = pack7z.Checked ? output + ".7z" : null, stage = archive == null ? null : Path.Combine(TempFiles.NewFolder("pack"), name);
                if (archive != null)
                {
                    if (File.Exists(archive)) throw new IOException("This disk already exists, choose another name: " + archive);
                    Directory.CreateDirectory(Path.GetDirectoryName(archive));
                    output = Path.Combine(stage, name);
                }
                if (own != "")
                {
                    string file = output + (target == "image" ? p.Extension : "." + ExtensionOf(target));
                    if (File.Exists(file)) throw new IOException("The image already exists: " + file);
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    StoreSettings();
                    SetStatus("Creating the image...");
                    if (archive == null) Convert(own, sourceFile, file); else ConvertPacked(own, sourceFile, file, stage, archive);
                    return;
                }
                int low = 83, high = 0;
                foreach (int key in tracks.Keys) { low = Math.Min(low, key / 2); high = Math.Max(high, key / 2); }
                p.Start = Math.Max(p.Start, low); p.End = Math.Min(p.End, high);
                if (p.Start > p.End) throw new ArgumentException("The dump has none of these tracks.");
                // DTC adds _s0 or _s1 to the name of single sided images.
                string[] images = { output + p.Extension, output + "_s0" + p.Extension, output + "_s1" + p.Extension };
                foreach (string f in images) if (File.Exists(f)) throw new IOException("The image already exists: " + f);
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                StoreSettings();
                CreateImage(p, sourceFile, images[0], delegate(Dictionary<int, TrackState> seen)
                {
                    List<string> made = new List<string>(), bad = new List<string>();
                    foreach (string f in images)
                    {
                        if (!File.Exists(f)) continue;
                        if (new FileInfo(f).Length > 0) made.Add(Path.GetFileName(f)); else File.Delete(f); // DTC leaves an empty file when it fails
                    }
                    foreach (KeyValuePair<int, TrackState> t in seen) if (t.Value == TrackState.Bad && tracks.ContainsKey(t.Key)) bad.Add(string.Format("{0:00}.{1}", t.Key / 2, t.Key % 2));
                    bad.Sort();
                    if (stopping) { SetStatus("Stopped: the image is not complete."); return; }
                    if (made.Count == 0) { if (!outputFailed) SetStatus("DTC created no image: check that the preset fits this disk."); return; }
                    string m = "Image created: " + string.Join(", ", made.ToArray()) + "."
                        + (bad.Count == 0 ? "" : string.Format(" DTC reports errors on {0} tracks: {1}.", bad.Count, string.Join(", ", bad.ToArray())));
                    SetStatus(m);
                    if (archive != null)
                        Background(delegate { PackDump(stage, archive); RemoveFolder(Path.GetDirectoryName(stage)); }, delegate(Exception e) { EndConvert(e, m, archive); });
                });
            });
        }

        static bool IsCommodore(Profile p) { return p.Extension == ".d64" || p.Extension == ".g64" || p.Name.StartsWith("Commodore 64", StringComparison.Ordinal); }

        /// <summary>DTC creates an image from a dump, without the false pulses when the preset is for C64 disks. done: what it says of the tracks.</summary>
        void CreateImage(Profile p, string dump, string image, Action<Dictionary<int, TrackState>> done)
        {
            string prefix = "";
            C64.Ready ready = new C64.Ready();
            Action start = delegate
            {
                int first = p.Start, end = p.End; string side = p.Side;
                if (ready.Turned) { p.Start += C64.Hidden; p.End = Math.Min(83, p.End + C64.Hidden); p.Side = "0"; }
                // A fat track would be written twice, in an image that nobody can open.
                if (p.Extension == ".d64" && ready.Last >= 68) p.End = Math.Min(p.End, ready.Last);
                string args = Dtc.ImageCommand(p, prefix, image);
                p.Start = first; p.End = end; p.Side = side;
                imageTracks = new Dictionary<int, TrackState>();
                SetStatus("Creating the image...");
                try { RunDtc(args, null, delegate { Dictionary<int, TrackState> seen = imageTracks; imageTracks = null; done(seen); }); }
                catch { imageTracks = null; throw; }
            };
            MethodInvoker find = delegate
            {
                foreach (string f in DiskConvert.FindTracks(dump).Values) { prefix = f.Substring(0, f.Length - "00.0.raw".Length); break; }
            };
            if (!IsCommodore(p)) { find(); start(); return; }
            SetStatus("Preparing the dump...");
            Background(delegate
            {
                string clean = TempFiles.NewFolder("clean");
                ready = C64.Clean(dump, clean, true, p.Side == "1" ? 1 : -1);
                if (ready.Made) dump = clean;
                find();
            }, delegate(Exception e)
            {
                if (e != null) { Fail(e); return; }
                SetBusy(false);
                if (ready.Report != "") Log(ready.Report);
                Guard(delegate { start(); });
            });
        }

        /// <summary>Recognises the disk in the drive and chooses the preset, then lists the files when asked.</summary>
        void StartAnalysis(bool list)
        {
            Guard(delegate
            {
                if (!File.Exists(dtcPath.Text)) throw new FileNotFoundException("Choose DTC.exe in the Settings page first.");
                string folder = TempFiles.NewFolder("analyze");
                Directory.CreateDirectory(folder);
                map.Clear(); sectors.Items.Clear(); log.Length = 0; logBox.Clear();
                ClearFiles(); sourceFormat.Text = "";
                filesDrive = DriveIndex; listFiles = list;
                Analyze(folder, new List<int>(), new int[] { 0, 0 });
            });
        }

        /// <summary>Reads some more tracks and tries to recognise the disk, until the result is sure. Every track takes more than 2 seconds.</summary>
        void Analyze(string folder, List<int> read, int[] range)
        {
            purpose = "Recognising the disk - ";
            ReadRanges(folder, new List<int[]>(new int[][] { range }), 0, 2, delegate
            {
                for (int c = range[0]; c <= range[1]; c++) read.Add(c);
                FormatDetector r = null;
                SetStatus("Analyzing...");
                Background(delegate { r = FormatDetector.Detect(folder); }, delegate(Exception e)
                {
                    if (e != null) { Fail(e); return; }
                    SetBusy(false);
                    int[] more = r.Missing(read);
                    if (more != null) { Analyze(folder, read, more); return; }
                    ApplyDetected(r);
                    if (r.HasFiles && listFiles) { ListAnalyzed(folder, read, r.Step); return; }
                    dumpFolder = ""; // these few tracks are not a dump
                    filesInfo.Text = r.HasFiles ? "To list the files of this floppy press the button with the folder." : r.Text;
                    SetBusy(false);
                });
            });
        }

        void ApplyDetected(FormatDetector r)
        {
            ApplyDetectedPreset(r);
            Log("Detected: " + r.Text);
            if (r.Note != "") Log("Note: " + r.Note.Trim());
            Log(r.Preset != "" ? "Preset chosen: " + r.Preset : "No preset chosen: read the disk as \"Unknown disk\".");
            sourceFormat.Text = Describe(r, true);
            SetStatus("Floppy analyzed.");
        }

        void ApplyDetectedPreset(FormatDetector r)
        {
            if (r.Preset != "")
            {
                int density = readDensity.SelectedIndex;
                presetBox.SelectedIndex = -1; // applies the preset again when it is already selected
                presetBox.SelectedIndex = presetBox.FindStringExact(r.Preset);
                readDensity.SelectedIndex = density;
                if (r.TrackStep != "") trackStep.Text = r.TrackStep;
                if (r.LastTrack >= 0) endTrack.Value = r.LastTrack;
            }
        }

        void FinishRead(string folder, string target, string converted, string archive, string stage, Profile p)
        {
            bool stopped = stopping, failed = outputFailed; string reason = status.Text;
            LoadDump(folder, false, delegate(int files)
            {
                string s = Summary();
                if (stopped) s = "Stopped. " + s;
                else if (files == 0) s = "Nothing was read. " + (failed ? reason : "");
                SetStatus(s);
                if (!stopped && files == 0) Ring(false);
                if (stopped || files == 0) return;
                bool good = map.Count(TrackState.Bad) == 0;
                if (target == "check" && map.Count(TrackState.Good) + map.Count(TrackState.Unstable) + map.Count(TrackState.Bad) == 0)
                {
                    good = false;
                    s = "Nothing could be checked: no sectors of a known format were found.";
                }
                string result = null, problem = "", now = folder, old = packedFolder; DiskSource disk = null; Volume v = null; Exception failure = null, unpacked = null;
                if (archive != null) SetStatus("Creating the 7z archive...");
                Background(delegate
                {
                    if (converted != null)
                        try { result = ConvertDump(target, folder, converted); } catch (Exception e) { if (!IsExpected(e)) throw; failure = e; }
                    if (archive != null && failure == null)
                        try
                        {
                            if (stage != null)
                            {
                                CheckImages(stage);
                                CopyLogs(folder, stage);
                            }
                            PackDump(stage ?? folder, archive);
                            // The files are still needed by the other functions, until another disk is read or the program ends.
                            string work = Path.Combine(TempFiles.NewFolder("dump"), Path.GetFileName(folder));
                            CopyFolder(folder, work);
                            now = work;
                            Directory.Delete(folder, true);
                        }
                        catch (Exception e) { if (!IsExpected(e) && !(e is OutOfMemoryException)) throw; unpacked = e; }
                    if (stage != null)
                    {
                        if (now == folder) SaveImages(stage, Path.GetDirectoryName(folder));
                        RemoveFolder(Path.GetDirectoryName(stage));
                    }
                    v = OpenVolume(now, out disk, out problem);
                }, delegate(Exception e)
                {
                    if (now != folder) { dumpFolder = packedFolder = now; packedFile = archive; }
                    if (disk != null) disk.Name = ShownName(now);
                    if (e == null) ShowVolume(disk, v, problem);
                    if (now != folder) { Log("7z archive created: " + archive); if (old != "") RemoveFolder(Path.GetDirectoryName(old)); }
                    if (unpacked != null)
                        failure = new IOException((now == folder ? "The 7z archive was not created, the RAW files are in their folder: " : "The 7z archive is ready, but the folder of the RAW files could not be deleted: ")
                            + unpacked.Message + (failure == null ? "" : "\r\n\r\n" + failure.Message));
                    Ring(good && e == null && failure == null);
                    if (e != null || failure != null) { Fail(e ?? failure); return; }
                    if (converted == null) SetBusy(false); else EndConvert(null, result, archive ?? converted);
                    SetStatus((result == null ? "" : result + " ") + s);
                });
            });
        }

        /// <summary>Saves a dump in an archive, which takes its name only after it has been read again and found equal.</summary>
        static void PackDump(string folder, string archive)
        {
            string temp = archive + ".tmp";
            try
            {
                SevenZipWriter.Pack(folder, temp);
                if (!SevenZipWriter.Matches(folder, temp)) throw new InvalidDataException("The archive just written is not equal to the files.");
                if (File.Exists(archive)) File.Replace(temp, archive, null); else File.Move(temp, archive);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        /// <summary>DTC leaves an empty file when it cannot make an image.</summary>
        static void CheckImages(string stage)
        {
            foreach (string f in Directory.GetFiles(stage)) if (new FileInfo(f).Length == 0) File.Delete(f);
            if (Directory.GetFiles(stage).Length == 0) throw new InvalidDataException("DTC created no image: check that the preset fits this disk.");
        }

        /// <summary>Saves the images without an archive. Existing files stay as they are.</summary>
        static void SaveImages(string stage, string folder)
        {
            foreach (string f in Directory.GetFiles(stage))
            {
                string to = Path.Combine(folder, Path.GetFileName(f));
                try { if (Path.GetExtension(f) != ".log" && new FileInfo(f).Length > 0 && !File.Exists(to)) File.Copy(f, to); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>The logs of the reading and of the later ones, which are all called reread.log.</summary>
        static void CopyLogs(string folder, string stage)
        {
            foreach (string f in Directory.GetFiles(folder, "*.log")) File.Copy(f, Path.Combine(stage, Path.GetFileName(f)));
            foreach (string d in Directory.GetDirectories(folder, "reread-*"))
                if (File.Exists(Path.Combine(d, "reread.log"))) File.Copy(Path.Combine(d, "reread.log"), Path.Combine(stage, Path.GetFileName(d) + ".log"));
        }

        static void CopyFolder(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            foreach (string d in Directory.GetDirectories(from)) CopyFolder(d, Path.Combine(to, Path.GetFileName(d)));
        }

        static void RemoveFolder(string folder)
        {
            try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        string Summary()
        {
            int good = map.Count(TrackState.Good), unstable = map.Count(TrackState.Unstable), bad = map.Count(TrackState.Bad);
            string s = string.Format("Good tracks: {0}, unstable: {1}, with errors: {2}.", good, unstable, bad);
            if (unstable + bad > 0 && CanChangeDump) s += " You can re-read the doubtful ones.";
            return s;
        }

        // ---------------------------------------------------------------- source

        /// <summary>A drive or the opened file has become the source.</summary>
        void SourceChanged()
        {
            if (FromDrive) { settledSource = lastDrive = checkedDrive.SelectedIndex = sourceBox.SelectedIndex; sourceFormat.Text = ""; }
            else settledSource = FileItem;
            ShowEntries();
            if (!FromImage) FillDestinations(new string[0]);
            FillTargets();
            if (!busy) protectionButton.Enabled = dumpFolder != "" || ShowsImage;
        }

        void OpenFile()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = "RAW dumps, disk images and archives|*.raw;*.ipf;*.adf;*.g64;*.d64;*.d71;*.img;*.ima;*.st;*.msa;*.mgt;*.sad;*.ssd;*.dsd;*.adl;*.adm;*.ads;*.hdm;*.xdf;*.dim;*.dsk;*.hfe;*.apd;*.akai;*.dc42;*.image;*.2hd;*.d88;*.d77;*.d68;*.88d;*.fdd;*.fdi;*.trd;*.scl;*.udi;*.imd;*.td0;*.stx;*.2mg;*.2img;*.po;*.zip;*.7z;*.rar;*.sit;*.hqx;*.bin;*.scp|*.*|*.*";
                // Often the disk just read is the one to open.
                string near = dumpFolder != "" && !IsTemporary(dumpFolder) ? dumpFolder : sourceFile == "" ? readFolder.Text : FromArchive(sourceFile) || sourceFile == workFile ? OutputFolder(sourceFile) : sourceIsDump ? sourceFile : Path.GetDirectoryName(sourceFile);
                if (Directory.Exists(near)) d.InitialDirectory = near;
                if (d.ShowDialog(this) == DialogResult.OK) OpenSource(d.FileName);
            }
        }

        /// <summary>Opens a dump (its folder or one of its files), an image or an archive as the source.</summary>
        internal void OpenSource(string path)
        {
            if (!LeaveImage()) return;
            if (Archive.Is(path) && File.Exists(path)) { OpenArchive(path); return; }
            OpenEntry(path);
        }

        /// <summary>Opens the source given on the command line and shows its files. There, a folder that ends with \ before a quote keeps the quote.</summary>
        internal void OpenArgument(string path)
        {
            path = path.Split('"')[0];
            tabs.SelectedIndex = 2; // its files are what the user wants to see
            Guard(delegate { path = Path.GetFullPath(path); OpenSource(path); });
        }

        /// <summary>Opens the same file again: the preset and the list of the files may belong to another disk now.</summary>
        void Reopen() { if (LabelPending) ApplyLabel(); else OpenEntry(sourceFile); }

        void OpenEntry(string path)
        {
            Guard(delegate
            {
                if (Directory.Exists(path)) OpenDump(path);
                else if (!File.Exists(path)) throw new FileNotFoundException("File not found: " + path);
                else if (path.EndsWith(".raw", StringComparison.OrdinalIgnoreCase)) OpenDump(Path.GetDirectoryName(path));
                else OpenImage(path);
            });
        }

        static bool Inside(string path, string folder) { return (path + "\\").StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase); }

        static bool IsTemporary(string folder) { return Inside(folder, TempFiles.Root); }

        bool FromArchive(string path) { return archiveFolder != "" && Inside(path, archiveFolder); }

        /// <summary>Name of a dump: the files of an archive can be in no folder.</summary>
        string DumpName(string folder) { return folder == archiveFolder ? Path.GetFileNameWithoutExtension(openedArchive) : Path.GetFileName(folder); }

        /// <summary>A path for the user: what comes from an archive is in a temporary folder.</summary>
        string ShownName(string path) { return checkFolder != "" && path == checkFolder ? "The disk just checked" : workFile != "" && path == workFile ? workName + " (not saved)" : packedFolder != "" && Inside(path, packedFolder) ? (packedFile + " > " + path.Substring(packedFolder.Length).TrimStart('\\')).TrimEnd(' ', '>') : FromArchive(path) ? (openedArchive + " > " + path.Substring(archiveFolder.Length).TrimStart('\\')).TrimEnd(' ', '>') : path; }

        /// <summary>The list of what an archive holds, only when there is something to choose.</summary>
        void ShowEntries() { entryBox.Visible = !FromDrive && archiveEntries.Count > 1 && FromArchive(sourceFile); }

        /// <summary>Extracts an archive to a temporary folder and opens the first image or dump.</summary>
        void OpenArchive(string path)
        {
            string folder = TempFiles.NewFolder("archive");
            List<string> entries = new List<string>();
            SetStatus(path.EndsWith(".scp", StringComparison.OrdinalIgnoreCase) ? "Opening the SCP file..." : "Opening the archive...");
            Background(delegate
            {
                string problem = "";
                foreach (string f in Archive.Extract(path, folder))
                {
                    if (!f.EndsWith(".raw", StringComparison.OrdinalIgnoreCase)) { entries.Add(f); continue; }
                    string dump = Path.GetDirectoryName(f);
                    try { if (DiskConvert.FindTracks(dump).Count > 0) entries.Add(dump); }
                    catch (InvalidDataException e) { problem = (dump == folder ? "" : dump.Substring(folder.Length + 1) + ": ") + e.Message.Split(':')[0] + "."; }
                }
                // The earlier readings of a dump are part of it.
                entries.RemoveAll(delegate(string d)
                {
                    string name = Path.GetFileName(d);
                    return (name.StartsWith("reread-") || name.StartsWith("replaced-") || name.StartsWith("imported-")) && entries.Contains(Path.GetDirectoryName(d));
                });
                if (entries.Count == 0) throw new InvalidDataException(problem != "" ? problem : "This archive has no disk image and no RAW dump with KryoFlux track names.");
            }, delegate(Exception e)
            {
                if (e != null) { Fail(e); return; }
                SetBusy(false);
                openedArchive = path; archiveFolder = folder; archiveEntries = entries;
                entryBox.Items.Clear();
                foreach (string d in entries) entryBox.Items.Add(d == folder ? DumpName(d) : d.Substring(folder.Length + 1));
                entryBox.SelectedIndex = 0;
                OpenEntry(entries[0]);
            });
        }

        /// <summary>Makes a file the source. Its name takes the place of the last item of the list.</summary>
        void SetSource(string path, bool dump)
        {
            sourceFile = path; sourceIsDump = dump;
            if (path != workFile) { if (path != savedAs) savedAs = ""; workFile = workName = ""; }
            else if (savedAs != workName) savedAs = "";
            sourceBox.Items[FileItem] = (dump ? "RAW dump: " : "Image: ") + ShownName(path);
            if (sourceBox.SelectedIndex != FileItem) sourceBox.SelectedIndex = FileItem; else SourceChanged();
        }

        /// <summary>Makes an image the source, chooses its preset and lists its files and the conversions that suit it.</summary>
        void OpenImage(string path)
        {
            string text = "", preset = "", problem = ""; string[] targets = new string[0]; int last = 0;
            DiskSource disk = null; Volume v = null; CellDisk cells = null; Dictionary<int, TrackAnalysis> found = null;
            SetStatus("Analyzing...");
            Background(delegate
            {
                try
                {
                    text = ImageConvert.Identify(path, out targets, out preset);
                    last = ImageConvert.LastCylinder(path);
                    v = OpenVolume(path, out disk, out problem);
                }
                catch (Exception e) { if (!IsExpected(e)) throw; text = e.Message; }
                try { found = ImageConvert.Tracks(path, out cells); }
                catch (Exception e) { if (!IsExpected(e)) throw; } // already told above
            }, delegate(Exception e)
            {
                if (e != null) { Fail(e); return; }
                SetBusy(false);
                map.Clear(); sectors.Items.Clear(); dumpFolder = "";
                SetSource(path, false);
                imageCells = found == null ? null : cells;
                protectionButton.Enabled = ShowsImage;
                if (found != null) foreach (KeyValuePair<int, TrackAnalysis> t in found)
                {
                    map.Set(t.Key, t.Value.Best().Count == 0 && ImageConvert.IsEmpty(cells, t.Key) ? TrackState.Unformatted : TrackState.Captured);
                    map.SetAnalysis(t.Key, t.Value);
                }
                if (disk != null) disk.Name = ShownName(path);
                Profile now = presetBox.SelectedItem as Profile;
                // A saved preset for the same kind of disk stays.
                if (preset != "" && (now == null || now.Name != preset && now.Base != preset)) presetBox.SelectedIndex = presetBox.FindStringExact(preset);
                Extend(last);
                FillDestinations(targets);
                sourceFormat.Text = text;
                if (editNote == "") { Log("Opened: " + ShownName(path)); Log(text); }
                string done = editNote; editNote = "";
                ShowVolume(disk, v, problem != "" ? problem : text);
                // The format is under the preset and the files are in their page.
                if (done != "") Log(done);
                SetStatus(done != "" ? done : "Image opened.");
                SetBusy(false); // now it is known whether the files can be changed
                if (tabs.SelectedIndex == 0) tabs.SelectedIndex = 1; // there is nothing to read
            });
        }

        int extended; // last track to write, when it was moved for an image that goes further than its preset

        /// <summary>Some protected disks have data after the last track of their format: it has to be written too.</summary>
        void Extend(int last)
        {
            if (extended > 0 && writeEnd.Value == extended && applied != null) writeEnd.Value = Limit(applied.LastWritten(driveKind.SelectedIndex), 0, 83);
            extended = 0;
            if (last <= writeEnd.Value || last > 83) return;
            writeEnd.Value = extended = last;
        }

        /// <summary>The destinations of the Write page: the drives and what the image can become.</summary>
        void FillDestinations(string[] targets)
        {
            Conversion chosen = writeDrive.SelectedItem as Conversion;
            if (chosen != null) writeDrive.SelectedIndex = -1;
            while (writeDrive.Items.Count > FileItem) writeDrive.Items.RemoveAt(FileItem);
            if (!FromImage) return;
            foreach (Conversion c in ImageConversions) if (c.Target == "raw" || Array.IndexOf(targets, c.Target) >= 0) writeDrive.Items.Add(c);
            if (chosen != null && writeDrive.Items.Contains(chosen)) writeDrive.SelectedItem = chosen;
        }

        internal void OpenDump(string folder) { LoadDump(folder, true, delegate(int files) { OpenedDump(folder, files); }); }

        void OpenedDump(string folder, int files)
        {
            if (files == 0) { SetStatus("No track files in " + folder); return; }
            folder = folder.TrimEnd('\\');
            SetSource(folder, true);
            readName.Text = DumpName(folder); // for the image that can be created from it
            Log("Opened: " + ShownName(folder));
            DescribeDump(folder, "Dump opened.");
        }

        /// <summary>What a dump holds, shown under the preset.</summary>
        static string Describe(FormatDetector r, bool firstTracks)
        {
            if (!firstTracks) return string.Format("Format unknown: the dump has none of the tracks {0}-{1}.", FormatDetector.FirstTrack, FormatDetector.FinalTrack);
            return "Detected: " + r.Text + (r.Note != "" ? " - " + r.Note.Trim() : "");
        }

        static bool HasFirstTracks(string folder)
        {
            foreach (int key in DiskConvert.FindTracks(folder).Keys) if (key / 2 <= FormatDetector.FinalTrack) return true;
            return false;
        }

        /// <summary>Lists what the dump shown in the map has that a normal disk has not.</summary>
        void ReportProtections()
        {
            string folder = dumpFolder; ProtectionReport r = null; CellDisk cells = ShowsImage ? imageCells : null;
            SetStatus("Looking for protections...");
            Background(delegate { r = cells != null ? ProtectionReport.Analyse(cells) : ProtectionReport.Analyse(folder); }, delegate(Exception e)
            {
                if (e != null) { Fail(e); return; }
                SetBusy(false);
                Log("Protection report: " + ShownName(cells != null ? sourceFile : folder));
                foreach (ProtectionReport.Finding f in r.Findings) Log(f.Where + ": " + f.What);
                Log(r.Verdict); SetStatus(r.Verdict);
                if (reportWindow != null) reportWindow.Close();
                reportWindow = new ReportViewer(r, ShownName(cells != null ? sourceFile : folder));
                reportWindow.Icon = Icon; reportWindow.Font = Font;
                reportWindow.FormClosed += delegate { reportWindow = null; };
                ShowCentered(reportWindow);
            });
        }

        /// <summary>Tells the format of a dump and fills the Files page.</summary>
        void DescribeDump(string folder, string done)
        {
            Dictionary<string, TrackAnalysis> known = decoded; decoded = null;
            FormatDetector r = null; bool first = false; DiskSource disk = null; Volume v = null; string problem = "";
            SetStatus("Analyzing...");
            Background(delegate
            {
                r = FormatDetector.Detect(folder); first = HasFirstTracks(folder);
                if (r.HasFiles) v = OpenVolume(folder, known, out disk, out problem);
                if (disk != null) disk.Name = ShownName(folder);
            }, delegate(Exception e)
            {
                if (e != null) { Fail(e); return; }
                SetBusy(false);
                ApplyDetectedPreset(r);
                string s = sourceFormat.Text = Describe(r, first);
                if (problem != "") Log("Files not listed: " + problem);
                Log(s);
                ShowVolume(disk, v, problem != "" ? problem : s);
                SetStatus(done + " " + Summary());
            });
        }

        Dictionary<string, TrackAnalysis> decoded; // stream files of the dump just loaded, for DescribeDump

        /// <summary>Decodes every track of a dump. clear drops what DTC reported about it.</summary>
        void LoadDump(string folder, bool clear, Action<int> done)
        {
            if (clear) { map.Clear(); sectors.Items.Clear(); }
            dumpFolder = folder;
            SetStatus("Analysing sectors...");
            Dictionary<int, TrackAnalysis> r = new Dictionary<int, TrackAnalysis>();
            Dictionary<string, TrackAnalysis> byFile = new Dictionary<string, TrackAnalysis>();
            decoded = null;
            Background(delegate
            {
                foreach (KeyValuePair<int, string> f in DiskConvert.FindTracks(folder)) byFile[f.Value] = r[f.Key] = Mfm.Analyse(FluxStream.Load(f.Value));
            }, delegate(Exception e)
            {
                if (e != null) { Fail(e); return; }
                foreach (KeyValuePair<int, TrackAnalysis> t in r)
                {
                    if (map.Get(t.Key) == TrackState.None) map.Set(t.Key, TrackState.Captured);
                    map.SetAnalysis(t.Key, t.Value);
                }
                SetBusy(false);
                if (map.Selected >= 0) ShowTrack(map.Selected);
                decoded = byFile;
                done(r.Count);
            });
        }

        /// <summary>RAW file of a track shown in the map, null when there is none.</summary>
        string FluxFile(int key)
        {
            if (key < 0 || map.Get(key) == TrackState.None) return null;
            List<string> folders = new List<string>();
            if (dumpFolder != "") folders.Add(dumpFolder);
            else if (filesDisk != null && filesDisk.Live && Directory.Exists(filesDisk.Folder))
            {
                folders.Add(filesDisk.Folder);
                folders.AddRange(Directory.GetDirectories(filesDisk.Folder));
            }
            foreach (string f in folders)
            {
                string file;
                if (Directory.Exists(f) && DiskConvert.FindTracks(f).TryGetValue(key, out file)) return file;
            }
            return null;
        }

        /// <summary>The map shows the tracks of an image, not a reading.</summary>
        bool ShowsImage { get { return imageCells != null && dumpFolder == "" && FromImage; } }

        /// <summary>The signal of a track, from the dump or from an image that describes the tracks; null with the reason when there is none.</summary>
        FluxStream StreamOf(int key, out TrackAnalysis a, out string problem)
        {
            problem = key < 0 ? "Select a track in the map." : FromImage && !ShowsImage ? "This image has only the data of the sectors, not the signal." : "There is nothing to show for this track.";
            a = null;
            try
            {
                string file = FluxFile(key);
                FluxStream s = file != null ? FluxStream.Load(file) : ShowsImage ? ImageConvert.Stream(imageCells, key) : null;
                if (s != null) a = map.AnalysisOf(key) ?? Mfm.Analyse(s);
                if (s != null && a.Turned && !s.Turned) s.Turn();
                return s;
            }
            catch (Exception e) { if (!IsExpected(e)) throw; problem = e.Message; return null; }
        }

        /// <summary>Opens a window in the middle of this one. Windows does it by itself only for dialogs. One that would cover another is moved a little.</summary>
        void ShowCentered(Form f)
        {
            f.StartPosition = FormStartPosition.Manual;
            f.Load += delegate
            {
                Rectangle own = WindowState == FormWindowState.Minimized ? RestoreBounds : Bounds, area = Screen.FromRectangle(own).WorkingArea;
                Point p = new Point(own.X + (own.Width - f.Width) / 2, own.Y + (own.Height - f.Height) / 2);
                while (Array.Exists(OwnedForms, delegate(Form x) { return x != f && x.Visible && x.Location == p; })) p.Offset(24, 24);
                f.Location = new Point(Math.Max(area.X, Math.Min(p.X, area.Right - f.Width)), Math.Max(area.Y, Math.Min(p.Y, area.Bottom - f.Height)));
            };
            f.Show(this);
        }

        /// <summary>Shows all the bytes of a track in its window, opened when needed.</summary>
        void OpenTrack(int key)
        {
            bool open = trackWindow != null;
            if (!open)
            {
                trackWindow = new TrackViewer(logBox.Font);
                trackWindow.Icon = Icon; trackWindow.Font = Font;
                trackWindow.SaveAs = SaveTrackBytes;
                trackWindow.FormClosed += delegate { trackWindow = null; };
            }
            ShowBytes(key);
            if (open) trackWindow.Activate(); else ShowCentered(trackWindow);
        }

        void ShowBytes(int key)
        {
            if (trackWindow == null) return;
            string problem; TrackAnalysis a;
            FluxStream s = StreamOf(key, out a, out problem);
            string title = key < 0 ? "Track bytes" : "Track " + TrackName(key);
            if (s == null) trackWindow.ShowMessage(title, problem); else trackWindow.ShowTrack(title, s, a);
        }

        void SaveTrackBytes(string name, byte[] bytes)
        {
            Guard(delegate
            {
                string output = AskSave("Bytes of the track|*.bin", Path.Combine(readFolder.Text, name));
                if (output == null) return;
                File.WriteAllBytes(output, bytes);
                Log("Track saved: " + output); SetStatus("Track saved: " + Path.GetFileName(output));
            });
        }

        /// <summary>Draws the flux of a track, only when the graph can be seen.</summary>
        void ShowFlux(int key)
        {
            if (details.SelectedIndex != 1 && fluxWindow == null) return;
            string problem; TrackAnalysis a;
            FluxStream s = StreamOf(key, out a, out problem);
            foreach (FluxView v in new FluxView[] { flux, fluxWindow })
            {
                if (v == null) continue;
                if (s == null) v.ShowMessage(problem);
                else v.ShowTrack(string.Format("Track {0:00}.{1}", key / 2, key % 2), s, a);
            }
            int chosen = fluxRevolution.SelectedIndex;
            fluxRevolution.Items.Clear(); fluxRevolution.Items.Add("All revolutions");
            for (int i = 1; i <= flux.Revolutions; i++) fluxRevolution.Items.Add("Revolution " + i);
            fluxRevolution.SelectedIndex = chosen < fluxRevolution.Items.Count ? chosen : 0;
        }

        void EnlargeFlux()
        {
            if (fluxWindow != null) { fluxWindow.FindForm().Activate(); return; }
            Form f = new Form();
            f.Text = "Flux graph"; f.Icon = Icon; f.Font = Font; f.Size = new Size(1100, 600); f.StartPosition = FormStartPosition.CenterParent; f.ShowInTaskbar = false;
            fluxWindow = new FluxView(); fluxWindow.Dock = DockStyle.Fill;
            f.Controls.Add(fluxWindow);
            f.FormClosed += delegate { fluxWindow = null; };
            ShowCentered(f);
            ShowFlux(map.Selected);
        }

        /// <summary>Saves the two circles as a picture.</summary>
        void SaveDiskMap()
        {
            Guard(delegate
            {
                if (map.Count(TrackState.None) == TrackMap.Keys) throw new ArgumentException("The disk map is empty: read a disk, or open a dump or an image that describes the tracks.");
                bool image = dumpFolder == "" && FromImage;
                string path = image ? sourceFile : dumpFolder;
                bool named = path != "" && (!IsTemporary(path) || FromArchive(path) || path == workFile); // not a disk just listed or checked
                string name = !named ? "Disk" : image ? BaseName(path) : DumpName(path);
                string output = AskSave("PNG picture|*.png", Path.Combine(named ? OutputFolder(path) : readFolder.Text, name + " map.png"));
                if (output == null) return;
                using (Bitmap b = DiskView.Picture(map, name)) b.Save(output, System.Drawing.Imaging.ImageFormat.Png);
                Log("Disk map saved: " + output); SetStatus("Disk map saved: " + Path.GetFileName(output));
            });
        }

        void EnlargeDisk()
        {
            if (diskWindow != null) { diskWindow.Activate(); return; }
            diskWindow = new Form();
            diskWindow.Text = "Disk map"; diskWindow.Icon = Icon; diskWindow.Font = Font; diskWindow.Size = new Size(1100, 640); diskWindow.StartPosition = FormStartPosition.CenterParent; diskWindow.ShowInTaskbar = false;
            DiskView v = new DiskView(map); v.Dock = DockStyle.Fill;
            diskWindow.Controls.Add(v);
            diskWindow.FormClosed += delegate { diskWindow = null; };
            ShowCentered(diskWindow);
        }

        void ShowTrack(int key)
        {
            ShowFlux(key); ShowBytes(key);
            ListSectors(key);
            TrackAnalysis a = map.AnalysisOf(key);
            if (a != null && !busy) SetStatus(string.Format("Track {0:00}.{1}: {2}, " + (a.Amiga ? "AmigaDOS, " : a.Mac ? "Macintosh, " : a.C64 ? "Commodore 64, " : a.Fm ? "single density, " : "") + "cell {3:0.00} us, revolution {4:0.0} ms", key / 2, key % 2, TrackMap.NameOf(map.Get(key)), a.CellUs, a.RevolutionMs));
        }

        /// <summary>Whether the chosen sector has something to show.</summary>
        bool HasData()
        {
            List<Sector> l = sectors.SelectedItems.Count == 1 ? sectors.SelectedItems[0].Tag as List<Sector> : null;
            return l != null && l.Exists(delegate(Sector s) { return s.Data != null && !s.Undecoded; });
        }

        /// <summary>Shows the chosen sector in its window, opened when needed.</summary>
        void OpenSector()
        {
            if (!HasData()) return;
            ListViewItem i = sectors.SelectedItems[0];
            TrackAnalysis a = map.AnalysisOf(map.Selected);
            int page = a != null && a.Amiga ? 28591 : a != null && a.Mac ? 10000 : volume != null ? volume.CodePage : 437;
            bool open = sectorWindow != null;
            if (!open)
            {
                sectorWindow = new SectorViewer(logBox.Font);
                sectorWindow.Icon = Icon;
                sectorWindow.FormClosed += delegate { sectorWindow = null; };
            }
            sectorWindow.ShowSector(string.Format("Track {0:00}.{1}, sector {2}", map.Selected / 2, map.Selected % 2, i.SubItems[2].Text), (List<Sector>)i.Tag, page);
            if (!open) ShowCentered(sectorWindow);
        }

        /// <summary>The sectors of a track. Those of the files selected in the Files page have a blue background.</summary>
        void ListSectors(int key)
        {
            sectors.BeginUpdate();
            sectors.Items.Clear();
            TrackAnalysis a = map.AnalysisOf(key);
            SortedDictionary<int, KeyValuePair<int, int>> inFile;
            if (!located.TryGetValue(key, out inFile)) inFile = new SortedDictionary<int, KeyValuePair<int, int>>();
            if (a != null)
            {
                List<Sector> l = new List<Sector>(a.Best().Values);
                l.Sort(delegate(Sector x, Sector y) { return x.Key.CompareTo(y.Key); });
                foreach (Sector s in l)
                {
                    int ok = 0, all = 0;
                    List<Sector> readings = new List<Sector>();
                    foreach (Sector x in a.Sectors) if (x.HeaderOk && x.Key == s.Key) { all++; if (x.DataOk) ok++; readings.Add(x); }
                    ListViewItem i = new ListViewItem(new string[] { (a.C64 ? s.C + 1 : s.C).ToString(), s.H.ToString(), s.R.ToString(), (128 << (s.N & 7)).ToString(),
                        s.DataOk ? s.Restored ? "OK, lost pulses restored" : "OK" : s.HeaderOnly ? "header only" : s.Data == null ? "no data" : "bad CRC", ShowsImage ? "" : ok + " / " + all });
                    if (!s.DataOk && !s.HeaderOnly) i.ForeColor = Color.Firebrick;
                    i.Tag = readings;
                    sectors.Items.Add(i);
                }
                if (a.MissingCount > 0)
                    for (int r = 0; r < l.Count + a.MissingCount; r++)
                    {
                        if (l.Exists(delegate(Sector x) { return x.R == r; })) continue;
                        ListViewItem i = new ListViewItem(new string[] { (a.C64 ? l[0].C + 1 : key / 2).ToString(), (key % 2).ToString(), r.ToString(), a.C64 ? "256" : "512", "missing", "0" });
                        i.ForeColor = Color.Firebrick;
                        sectors.Items.Insert(Math.Min(r, sectors.Items.Count), i);
                    }
            }
            // An image has no readings to show, but the place of a file is known.
            else foreach (KeyValuePair<int, KeyValuePair<int, int>> s in inFile)
            {
                ListViewItem i = new ListViewItem(new string[] { (key / 2).ToString(), (key % 2).ToString(), s.Key.ToString(), s.Value.Key.ToString(), "selected file", "" });
                Sector x = filesDisk == null || filesDisk.Live ? null : filesDisk.ReadSector(key / 2, key % 2, s.Key, s.Value.Value, s.Value.Key);
                if (x != null) i.Tag = new List<Sector>(new Sector[] { x });
                sectors.Items.Add(i);
            }
            foreach (ListViewItem i in sectors.Items)
                if (inFile.ContainsKey(int.Parse(i.SubItems[2].Text))) i.BackColor = Color.FromArgb(187, 222, 251);
            sectors.EndUpdate();
        }

        // ---------------------------------------------------------------- re-read

        static string NewSubfolder(string folder, string name)
        {
            int n = 1;
            while (Directory.Exists(Path.Combine(folder, name + "-" + n))) n++;
            return Path.Combine(folder, name + "-" + n);
        }

        /// <summary>Reads these tracks again, with both sides of each cylinder unless a single track was chosen.</summary>
        void StartReread(List<int> keys, bool single)
        {
            Guard(delegate
            {
                if (keys.Count == 0 || dumpFolder == "") return;
                if (Ask.Show(string.Format("Is the same disk in drive {0}?\r\n\r\n{1}\r\n\r\nTracks to re-read: {2}", Drives[DriveIndex], ShownName(dumpFolder), single ? TrackName(keys[0]) : keys.Count.ToString()),
                    Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                // Runs of consecutive tracks, both sides together.
                List<int[]> ranges = new List<int[]>();
                foreach (int k in keys)
                {
                    int t = k / 2;
                    if (ranges.Count > 0 && t <= ranges[ranges.Count - 1][1] + 1) ranges[ranges.Count - 1][1] = t; else ranges.Add(new int[] { t, t });
                }
                string folder = dumpFolder, temp = NewSubfolder(folder, "reread");
                Directory.CreateDirectory(temp);
                log.Length = 0; logPath = Path.Combine(temp, "reread.log");
                RereadNext(folder, temp, ranges, 0, single ? keys[0] : -1);
            });
        }

        /// <summary>only: the single track that was chosen, or -1.</summary>
        void RereadNext(string folder, string temp, List<int[]> ranges, int i, int only)
        {
            if (i == ranges.Count || stopping || outputFailed && i > 0) { SaveLog(); MergeReread(folder, temp, only); return; }
            Profile p = CurrentProfile();
            p.ImageType = ""; p.Start = ranges[i][0]; p.End = Reachable(DriveIndex, ranges[i][1]); p.Revolutions = (int)rereadRevs.Value;
            if (p.Start > p.End) { RereadNext(folder, temp, ranges, i + 1, only); return; }
            Guard(delegate { RunDtc(Dtc.ReadCommand(p, Path.Combine(temp, "track"), null, DriveIndex, only < 0 ? WrittenSide(folder, 2) : only % 2), null, delegate { RereadNext(folder, temp, ranges, i + 1, only); }); });
        }

        /// <summary>Keeps the better capture of each track; the replaced one is moved aside, never deleted.</summary>
        void MergeReread(string folder, string temp, int only)
        {
            int better = 0, seen = 0;
            bool stopped = stopping;
            Background(delegate
            {
                string aside = null;
                SortedDictionary<int, string> old = DiskConvert.FindTracks(folder);
                foreach (KeyValuePair<int, string> f in DiskConvert.FindTracks(temp))
                {
                    seen++;
                    TrackAnalysis a = Mfm.Analyse(FluxStream.Load(f.Value));
                    string target = NewTrack(folder, old, f.Key);
                    if (old.ContainsKey(f.Key))
                    {
                        TrackAnalysis b = Mfm.Analyse(FluxStream.Load(old[f.Key]));
                        bool win = a.GoodCount > b.GoodCount || a.GoodCount == b.GoodCount && a.GoodCount > 0 && a.BadCount == 0 && a.UnstableCount < b.UnstableCount;
                        if (!win) continue;
                        target = old[f.Key];
                        if (aside == null) { aside = NewSubfolder(folder, "replaced"); Directory.CreateDirectory(aside); }
                        File.Move(target, Path.Combine(aside, Path.GetFileName(target)));
                    }
                    File.Copy(f.Value, target);
                    better++;
                }
            }, delegate(Exception e)
            {
                if (e != null) { if (!stopped) Ring(false); Fail(e); return; }
                LoadDump(folder, true, delegate
                {
                    if (!stopped) Ring(seen > 0 && (only < 0 ? map.Count(TrackState.Bad) == 0 : map.Get(only) != TrackState.Bad));
                    string m = string.Format("Re-read {0} tracks, improved {1}. ", seen, better);
                    if (only >= 0)
                    {
                        map.Select(only);
                        m = "Track " + TrackName(only) + (seen == 0 ? " was not read. " : better == 0 ? " read again, but not better: the earlier reading stays. " : " read again: the new reading is better and was kept. ");
                    }
                    SetStatus(m + Summary());
                });
            });
        }

        // ---------------------------------------------------------------- write

        /// <summary>The preset can tell that an 800K image is for a Mac when the image itself does not.</summary>
        bool MacPreset { get { return imageType.Text.Trim() == "9"; } }

        int DriveRpm { get { return driveKind.SelectedIndex == 1 ? 360 : 300; } }

        /// <summary>40-track disks use every second track of an 80-track drive.</summary>
        int StepFor(CellDisk d, int kind)
        {
            if (kind == 2 && d.Cylinders > 42) throw new InvalidDataException("An 80-track image does not fit in a 40-track drive.");
            return kind == 1 && d.Cylinders <= 42 ? 2 : 1;
        }

        void StartWrite(bool simulate)
        {
            Guard(delegate
            {
                if (FromDrive) throw new ArgumentException("Open the image to write as the source.");
                string source = sourceFile;
                if (FromDump) foreach (string f in DiskConvert.FindTracks(sourceFile).Values) { source = f; break; }
                if (!File.Exists(source)) throw new FileNotFoundException("File not found: " + ShownName(source));
                Conversion c = writeDrive.SelectedItem as Conversion;
                if (c != null) { if (c.Target == "raw") ImageToRaw(source); else ConvertImage(source, c.Target); return; }
                if (writeStart.Value > writeEnd.Value) throw new ArgumentException("The first track is after the last one.");
                Write(source, null, simulate, (int)writeStart.Value, (int)writeEnd.Value, WrittenSides);
            });
        }

        void StartFormat(bool simulate)
        {
            Guard(delegate
            {
                DiskFormat f = PresetFormat;
                if (f == null) throw new ArgumentException("Choose a preset with a disk format.");
                int kind = driveKind.SelectedIndex;
                f.CheckDrive(kind);
                if (writeStart.Value > writeEnd.Value) throw new ArgumentException("The first track is after the last one.");
                // Old data after the last track is erased too, as far as the drive is allowed to go, unless the user wants less.
                int last = f.LastTrack(kind), end = (int)writeEnd.Value;
                if (kind == 2) end = Math.Min(last, end);
                else if (applied == null || end == applied.LastWritten(kind)) end = Math.Max(last, end);
                if (writeStart.Value > end) throw new ArgumentException(string.Format("This format ends at track {0}.", last));
                Write(null, f, simulate, (int)writeStart.Value, end, WrittenSides);
            });
        }

        /// <summary>Writes an image file, or an empty disk when format is set.</summary>
        void Write(string source, DiskFormat format, bool simulate, int start, int end, int side)
        {
            if (!File.Exists(dtcPath.Text)) throw new FileNotFoundException("Choose DTC.exe in the Settings page first.");
            if (!simulate && writeDrive.SelectedIndex < 0) throw new ArgumentException("Choose the destination.");
            string ext = format != null ? format.Extension : Path.GetExtension(source).ToLowerInvariant();
            int type;
            switch (ext)
            {
                case ".ipf": type = 1; break;
                case ".adf": type = source != null && (Geometry.Archimedes(source, new FileInfo(source).Length) != null || ImageConvert.IsBbcAdfs(source)) ? 4 : 2; break;
                case ".g64": type = 3; break;
                case ".raw": case ".img": case ".ima": case ".st": case ".msa": case ".mgt": case ".sad": case ".ads": case ".adm": case ".adl": case ".ssd": case ".dsd": case ".hdm": case ".xdf": case ".dim": case ".dsk": case ".hfe": case ".apd": case ".akai": case ".dc42": case ".image": case ".2hd": case ".d88": case ".d77": case ".d68": case ".88d": case ".fdd": case ".fdi": case ".trd": case ".scl": case ".udi": case ".stx": case ".imd": case ".td0": case ".2mg": case ".2img": case ".po": type = 4; break;
                case ".d64": case ".d71": throw new NotSupportedException("D64 and D71 images cannot be written: use a G64 image or a RAW dump.");
                default: throw new NotSupportedException("Unsupported source: " + ext);
            }
            int drive = writeDrive.SelectedIndex;
            string driveName = drive < 0 ? "" : Drives[drive], cut = "";
            if (!simulate && Reachable(drive, end) < end)
            {
                cut = string.Format(" (this drive cannot reach {0})", end);
                end = Reachable(drive, end);
                if (start > end) throw new ArgumentException("This drive cannot reach these tracks.");
            }
            string part = side == 0 || side == 1 ? "side " + side + " of " : "";
            if (start > 0 || cut == "" && end < (format != null ? format.LastTrack(driveKind.SelectedIndex) : applied != null ? applied.LastWritten(driveKind.SelectedIndex) : 0))
                part = (start == end ? "track " + start : string.Format("tracks {0}-{1}", start, end)) + (part == "" ? " of " : ", " + part);
            if (!simulate && Ask.Show(string.Format("EVERYTHING on {7}the disk in drive {0} will be erased.\r\n\r\n{1}\r\nDrive type: {2}\r\nTracks: {3}-{4}{6}\r\n\r\n{5} the disk?", driveName,
                format != null ? "Format: " + format.Name : "Image: " + ShownName(ext == ".raw" ? Path.GetDirectoryName(source) : source), driveKind.Text, start, end, format != null ? "Format" : "Write", cut, part),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            StoreSettings();
            map.Clear(); sectors.Items.Clear(); log.Length = 0; logBox.Clear(); dumpFolder = ""; imageCells = null;
            logPath = simulate || format != null ? null : WriteLogPath(source);

            string raw = ext == ".raw" ? Path.GetDirectoryName(source) : type == 4 ? TempFiles.NewFolder("write") : null;
            string dummy = Path.Combine(TempFiles.NewFolder("dummy"), "track00.0.raw");
            int rpmNow = DriveRpm, kind = driveKind.SelectedIndex; bool mac = MacPreset;
            SetStatus("Preparing the image...");
            string splices = "";
            writeWord = format != null ? "formatted" : "written";
            Background(delegate
            {
                if (format != null)
                {
                    string folder = TempFiles.NewFolder("format");
                    Directory.CreateDirectory(folder);
                    source = Path.Combine(folder, "empty" + format.Extension);
                    File.WriteAllBytes(source, format.Create(DateTime.Now, Environment.TickCount));
                }
                if (ext == ".raw")
                {
                    string moved = TempFiles.NewFolder("write");
                    if (Splice.Move(raw, moved, start, end, side, out splices)) raw = moved;
                    else if (splices == "")
                    {
                        C64.Ready ready = C64.Clean(raw, moved, false);
                        if (ready.Made) { raw = moved; splices = ready.Report; }
                    }
                }
                if (type == 4 && ext != ".raw")
                {
                    CellDisk d = ImageConvert.Load(source, format == null ? mac : format.Mac);
                    DiskConvert.SaveStreams(d, raw, rpmNow, StepFor(d, kind));
                    // A single sided disk can go on side 1 too, and an empty one on both.
                    if (d.Heads == 1 && (side == 1 || side == 2 && format != null))
                        foreach (string f in DiskConvert.FindTracks(raw).Values)
                        {
                            File.Copy(f, f.Substring(0, f.Length - 5) + "1.raw");
                            if (side == 1) File.Delete(f);
                        }
                }
                if (simulate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dummy));
                    File.WriteAllBytes(dummy, FluxStream.Build(Mfm.EncodeTrack(0, 0, 9, 512, new byte[9 * 512], 0, 6250), 2, 2));
                }
            }, delegate(Exception e)
            {
                if (e != null) { Fail(e); return; }
                SetBusy(false);
                if (splices != "") Log(splices);
                Guard(delegate
                {
                    string file = source;
                    if (raw != null)
                    {
                        file = null;
                        foreach (string f in DiskConvert.FindTracks(raw).Values) { file = f; break; }
                        if (file == null) throw new InvalidDataException("No stream files in " + raw);
                    }
                    if (simulate)
                        RunDtc(Dtc.SimulateCommand(dummy, file, type, start, end, side), null, delegate { FinishSimulation(dummy); });
                    else
                        RunDtc(Dtc.WriteCommand(file, type, drive, writeDensity.SelectedIndex, start, end, side, verify.Checked), null, delegate(int code) { FinishWrite(raw, drive, start, end, side, code); });
                });
            });
        }

        void FinishSimulation(string dummy)
        {
            // The run always ends with "Illegal device operation": that is where real writing would begin.
            bool ok = log.ToString().IndexOf("Write mode:", StringComparison.Ordinal) >= 0;
            SetStatus(ok ? "Simulation passed: DTC accepts this image. Nothing was written."
                : "Simulation failed: see the log.");
            try { File.Delete(dummy); Directory.Delete(Path.GetDirectoryName(dummy)); } catch (IOException) { }
        }

        void FinishWrite(string raw, int drive, int start, int end, int side, int code)
        {
            int written = map.Count(TrackState.Written) + map.Count(TrackState.Verified) + map.Count(TrackState.Active), bad = map.Count(TrackState.Bad);
            if (stopping) { SetStatus("Interrupted: the disk is incomplete."); return; }
            if (outputFailed || bad > 0 || written == 0 || code != 0)
            {
                string m = string.Format("The disk was not {0} correctly (tracks with errors: {1}). See the log.", writeWord, bad);
                SetStatus(m); Ring(false);
                Ask.Show(m, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (raw == null || !compareAfter.Checked)
            {
                Ring(true);
                SetStatus(string.Format("Disk {0}: {1} tracks, {2} verified by DTC.", writeWord, written, map.Count(TrackState.Verified)));
                return;
            }
            Guard(delegate
            {
                string back = TempFiles.NewFolder("readback");
                Directory.CreateDirectory(back);
                Profile p = new Profile(); p.Start = start; p.End = end; p.Revolutions = 3; p.Density = writeDensity.SelectedIndex;
                map.Clear(); dumpFolder = back;
                RunDtc(Dtc.ReadCommand(p, Path.Combine(back, "track"), null, drive, side == 2 ? 2 : WrittenSide(raw, side)), back, delegate { Compare(raw, back, start, end, side); });
            });
        }

        /// <summary>The only side that a dump has, 2 for both: the other one does not need to be read.</summary>
        static int WrittenSide(string raw, int side)
        {
            if (side == 0 || side == 1) return side;
            bool[] has = new bool[2];
            foreach (int key in DiskConvert.FindTracks(raw).Keys) has[key % 2] = true;
            return has[0] && has[1] ? 2 : has[1] ? 1 : 0;
        }

        void Compare(string raw, string back, int start, int end, int side)
        {
            if (stopping) { SetStatus("Disk " + writeWord + ", but the comparison was interrupted."); return; }
            List<string> diff = null; int n = 0, left = 0;
            // With "0 + 1" DTC erases a side that has no data in the source.
            int only = WrittenSide(raw, side), blank = side == 2 && only != 2 ? 1 - only : -1;
            SetStatus("Comparing sectors...");
            Background(delegate
            {
                diff = DiskConvert.CompareStreams(raw, back, start, end, side, out n);
                if (blank >= 0) left = DiskConvert.CountSectors(back, blank, start, end);
            }, delegate(Exception e)
            {
                Ring(e == null && diff.Count == 0 && left == 0);
                if (e != null) { Fail(e); return; }
                SetBusy(false);
                string m;
                if (n == 0) m = "Disk written. The source has no known sectors, so there was nothing to compare.";
                else if (diff.Count == 0) m = string.Format("Disk {0} and compared: all {1} sectors match.", writeWord, n);
                else m = string.Format("The disk differs from the image in {0} sectors of {1}: {2}", diff.Count, n, string.Join(", ", diff.GetRange(0, Math.Min(30, diff.Count)).ToArray()));
                if (blank >= 0) m += left == 0 ? string.Format(" Side {0} is blank.", blank) : string.Format(" Side {0} was not erased: it still has {1} sectors.", blank, left);
                Log(m); SetStatus(m);
                if (diff.Count > 0 || left > 0) Ask.Show(m, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            });
        }

        // ---------------------------------------------------------------- convert

        internal Func<string, string, string> AskSave = delegate(string filter, string suggested)
        {
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Filter = filter; d.FileName = Path.GetFileName(suggested); d.InitialDirectory = Path.GetDirectoryName(suggested);
                return d.ShowDialog() == DialogResult.OK ? d.FileName : null;
            }
        };

        void Convert(string target, string folder, string output)
        {
            string result = null;
            Background(delegate { result = ConvertDump(target, folder, output); }, delegate(Exception e) { EndConvert(e, result, output); });
        }

        /// <summary>The same, in a 7z archive.</summary>
        void ConvertPacked(string target, string folder, string output, string stage, string archive)
        {
            string result = null;
            Background(delegate
            {
                result = ConvertDump(target, folder, output);
                PackDump(stage, archive);
                RemoveFolder(Path.GetDirectoryName(stage));
            }, delegate(Exception e) { EndConvert(e, result, archive); });
        }

        /// <summary>
        /// Target of ConvertDump, empty when DTC has to create the image. DTC reads one file for each track: only the
        /// program can join the good sectors of more readings.
        /// </summary>
        static string OwnTarget(Profile p, string target, string folder)
        {
            if (target != "image") return target;
            if (Directory.GetDirectories(folder, "reread-*").Length + Directory.GetDirectories(folder, "replaced-*").Length == 0) return "";
            if (p.ImageType == "5") return "adf";
            if (p.ImageType == "9") return p.Side == "" ? "mac800" : "mac400";
            if (p.Extension == ".ads" || p.Extension == ".adm" || p.Extension == ".adl" || p.Extension == ".ssd" || p.Extension == ".dsd") return "img";
            return p.ImageType == "4" && p.Side == "" && (p.SectorSize == "2" || p.SectorSize == "3") ? "img" : "";
        }

        static string ExtensionOf(string target) { return target == "hfe3" ? "hfe" : target; }

        static string ConvertDump(string target, string folder, string output)
        {
            if (target == "hfe" || target == "hfe3") return DiskConvert.StreamsToHfe(folder, output, target == "hfe3");
            if (target == "apd") return Apd.FromStreams(folder, output);
            List<string> all = new List<string>(); all.Add(folder);
            all.AddRange(Directory.GetDirectories(folder, "reread-*")); all.AddRange(Directory.GetDirectories(folder, "replaced-*"));
            if (target.StartsWith("mac")) return DiskConvert.StreamsToMac(all, target == "mac800" ? 2 : 1, output);
            if (target == "msa") return DiskConvert.StreamsToMsa(all, output);
            if (target == "stx") return StxWriter.FromStreams(all, output);
            if (target == "2mg") return DiskConvert.StreamsTo2mg(all, output);
            if (target == "imd") return DiskConvert.StreamsToImd(all, output);
            if (target == "d88") return DiskConvert.StreamsToD88(all, output);
            if (target == "duf") return Duf.FromStreams(all, output);
            int missing;
            return target == "adf" ? DiskConvert.StreamsToAdf(all, output, out missing) : DiskConvert.StreamsToImg(all, output, out missing);
        }

        /// <summary>Turns an image into stream files, in a new folder next to it.</summary>
        void ImageToRaw(string source)
        {
            string ext = Path.GetExtension(source).ToLowerInvariant();
            if (ext == ".ipf" || ext == ".g64" || ext == ".adf" && Geometry.Archimedes(source, new FileInfo(source).Length) == null && !ImageConvert.IsBbcAdfs(source))
                throw new NotSupportedException("Only sector images, HFE and APD files can become a RAW dump, not Amiga ADF, IPF or G64.");
            string output = Path.Combine(OutputFolder(source), BaseName(source) + " RAW"), result = null;
            int r = DriveRpm, kind = driveKind.SelectedIndex; bool mac = MacPreset;
            Background(delegate
            {
                CellDisk d = ImageConvert.Load(source, mac);
                int step = StepFor(d, kind);
                DiskConvert.SaveStreams(d, output, r, step);
                result = string.Format("RAW dump created for {0} rpm, track step {1}.", r, step);
            }, delegate(Exception e) { EndConvert(e, result, output); });
        }

        /// <summary>What is made from an image goes next to it, or next to its archive.</summary>
        string BaseName(string image) { return Path.GetFileNameWithoutExtension(workFile != "" && image == workFile ? workName : image); }

        string OutputFolder(string image) { return Path.GetDirectoryName(workFile != "" && image == workFile ? workName : FromArchive(image) ? openedArchive : image); }

        void ConvertImage(string source, string target)
        {
            if (target == "trim") { Trim(source); return; }
            string result = null, suggested = ExtensionOf(target), filter = suggested.ToUpperInvariant() + "|*." + suggested;
            if (target == "img")
            {
                bool x68 = source.EndsWith(".dim", StringComparison.OrdinalIgnoreCase) || D88.Is(source) && presetBox.Text.StartsWith("Sharp"), arc = Geometry.Archimedes(source, new FileInfo(source).Length) != null
                    || source.EndsWith(".apd", StringComparison.OrdinalIgnoreCase);
                // The most likely format comes first.
                filter = (x68 ? "X68000 XDF|*.xdf|" : arc ? "Acorn Archimedes ADF|*.adf|" : "") + "IMG|*.img|SAM Coupe MGT|*.mgt|Atari ST|*.st|PC-98 / FM Towns HDM|*.hdm|MSX DSK|*.dsk"
                    + (x68 ? "" : "|X68000 XDF|*.xdf") + (arc ? "" : "|Acorn Archimedes ADF|*.adf");
                suggested = x68 ? "xdf" : arc ? "adf" : "img";
                if (presetBox.Text == AppleII.Preset) { filter = "Apple II PO|*.po|IMG|*.img"; suggested = "po"; }
                if (Stx.Is(source) || Msa.Is(source)) { filter = "Atari ST|*.st|IMG|*.img"; suggested = "st"; }
            }
            if (target == "adfs")
            {
                string[] none; string preset;
                ImageConvert.Identify(source, out none, out preset);
                // A disk of 640K can have only one side in the image.
                suggested = preset.EndsWith("640K") && DiskConvert.LoadHfe(source).Heads == 2 ? "adl" : preset.EndsWith("160K") ? "ads" : "adm";
                filter = "BBC ADFS " + suggested.ToUpperInvariant() + "|*." + suggested;
            }
            if (target == "dfs")
            {
                string[] none; string preset;
                ImageConvert.Identify(source, out none, out preset);
                suggested = preset.EndsWith("two sides") ? "dsd" : "ssd";
                filter = "BBC DFS " + suggested.ToUpperInvariant() + "|*." + suggested;
            }
            string output = AskSave(filter, Path.Combine(OutputFolder(source), BaseName(source) + "." + suggested));
            if (output == null) return;
            SetStatus("Converting...");
            Background(delegate { result = ImageConvert.Run(source, target, output); }, delegate(Exception e) { EndConvert(e, result, output); });
        }

        void Trim(string source)
        {
            int data, sectors = DiskConvert.TrimmedSectors(source, out data);
            if (data > 0 && Ask.Show(string.Format("{0} of the {1} sectors to remove contain data. The original image is not changed.\r\n\r\nSave the trimmed copy anyway?", data, sectors),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            long size = new FileInfo(source).Length;
            int cylinders = size == Geometry.Pc98LongBytes ? 77 : DiskConvert.IsLongAdf(source, size) ? 80 : 0;
            string ext = Path.GetExtension(source);
            if (ext.ToLowerInvariant() == ".adm") ext = ".ads"; // only 160K are left
            string output = AskSave("Disk image|*" + ext, Path.Combine(OutputFolder(source), BaseName(source) + (cylinders > 0 ? " " + cylinders : " trimmed") + ext));
            if (output == null) return;
            DiskConvert.Trim(source, output);
            string m = (cylinders > 0 ? "Copy with " + cylinders + " cylinders saved: " : string.Format("Copy of {0}K saved: ", new FileInfo(output).Length / 1024)) + Path.GetFileName(output) + (data > 0 ? string.Format(" ({0} sectors with data left out)", data) : "");
            Log(output); Log(m); SetStatus(m);
        }

        void EndConvert(Exception e, string result, string output)
        {
            if (e != null) { Fail(e); return; }
            SetBusy(false);
            Log(output); Log(result); SetStatus(result);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (dtcRunning)
            {
                e.Cancel = true;
                Ask.Show("DTC is still working: press Stop first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else if (!LeaveImage()) e.Cancel = true;
            else { SaveLog(); StoreSettings(); }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            TempFiles.Release();
        }
    }
}
