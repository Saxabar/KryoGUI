# KryoGUI

A small Windows program that reads and writes floppy disks with a KryoFlux board. It drives the official
`DTC.exe`, which is not included.

Version 0.9. Website: https://saxabar.github.io/KryoGUI/

![KryoGUI with the track map and the disk map](docs/screenshot.png)

**Status: work in progress.** The decoder and the converters are verified on real dumps. On real hardware, a 3.5"
720K disk, an 880K Amiga one and a 400K Macintosh one have been written, read back and compared successfully, and the last two work
on an Amiga and on a Macintosh 128K. The Files page works with PC floppies in 3.5" and 5.25" drives and with an 800K Archimedes one
(ADFS D).

## Without a KryoFlux board

The board and DTC are needed only to read, write, format and check real disks. Everything that works on files needs neither of them:
opening images and RAW dumps, listing, extracting and changing files, converting images, the track map, the flux graph, the bytes of a track and the protection report.

So it can help also those who have a [Greaseweazle](https://github.com/keirf/greaseweazle) or another board, or only an emulator or a Gotek.
KryoGUI does not drive the other boards, but it can share files with their programs. The one of Greaseweazle saves KryoFlux streams when the name
of the file ends with the track and the side, like `disk00.0.raw`: KryoGUI opens the same kind of files. In the other direction, that program accepts
RAW files, HFE and many other images that KryoGUI creates. KryoGUI also opens SCP files, which the programs of SuperCard Pro and Greaseweazle save. IPF and G64 images can only be written, with DTC.

## Requirements

- .NET Framework 4 (included in Windows 8 and later, installable on Windows 7).
- To use a KryoFlux board: [DTC](https://www.kryoflux.com/?page=download) 3.50, with its firmware file and `CAPSImg.dll` in the same folder.

## Build

Run `build.bat`. It uses the C# compiler included in Windows and creates `bin\KryoGUI.exe`.
The code is limited to C# 5, the newest version that compiler supports.

## Features

- **Source, Analyze and Preset** are above the pages, because every page works on the same disk. The source is a drive, a RAW
  dump or a disk image; the last two can also be in an archive. Opening a file tells its format, chooses its preset and lists
  its files; those of a floppy are listed when asked in the Files page. From a drive the program reads or formats, from a dump it creates images or writes a disk, from an image it writes
  or converts. The drive to write to is always chosen by hand in the Write page, and no preset selects it.
  A file or the folder of a dump can also be dragged from Windows on the window. On the list of the files of an image that can be changed, it is added to the image instead.
  The source can also be given on the command line, `KryoGUI.exe "C:\disks\game.adf"`: an image, an archive, a `.raw` file or the
  folder of a dump. This also works by dropping a file on the icon of the program, or with Windows' *Open with*. The program then starts on the Files page.
- **Read**: stream files plus an optional image. Existing dumps are never overwritten. DTC adds `_s0` or `_s1` to the name of
  single sided images. To re-read the doubtful tracks of a dump, open it and then choose the drive that holds the disk. This
  is not possible for a dump in an archive.
- **Check a disk without saving it**: choose `Check only (nothing saved)` as the destination in the Read page. The chosen tracks are read and the
  map, the sectors and the files are shown as after a normal reading, and single tracks can be read again or exported. The files just read stay in a temporary folder
  until another disk is checked or the program ends. This tells whether the sectors are readable, not whether their content is the original one.
- **Presets**: one list for reading, writing and formatting, in alphabetical order. PC, Amiga, Macintosh, Apple II, Atari ST and 8-bit, MSX, SAM Coupe,
  Spectrum and Amstrad, C64, X68000, PC-98, FM Towns, PC-88, BBC, Archimedes, samplers (Akai, Ensoniq, E-mu), CP/M and other
  computers, 8" disks, plus the image types of DTC for protected C64 disks. Many of them describe the usual
  geometry of those disks and were checked only with generated dumps: when the image is not right, the RAW files are still there.
  40-track disks are read with a track step of 2, for an 80-track drive; Analyze corrects it when needed.
  To make your own, change the settings, type a new name in the Preset box and press `+`; `-` deletes it.
  A saved preset keeps the settings of both pages. The write presets of earlier versions join the list, after a
  copy of the settings file is made (`KryoGUI.ini.bak`).
- **Drive type** (in the Write page): once chosen for a drive it is remembered. Before that, it follows the preset.
- **Settings**: the path of `DTC.exe` and the check of the drives. The page opens by itself when DTC is not found.
  *Associate disk images* opens them with KryoGUI from Windows, for the current user, together with RAW files (the whole dump is opened), SIT and HQX;
  ZIP, 7z and RAR are left out. A type that belongs to another program stays there, and KryoGUI is added to its *Open with* menu. The same button removes everything.
- **Check drive** (in the Settings page, with its own choice of the drive): finds the last track the drive can reach (`dtc -c2`) and measures its speed with any
  formatted disk (`dtc -c3`); nothing is written. The last track is remembered for each drive, and from then on no reading or
  writing goes past it: before a write, the confirmation tells when tracks are left out. Repeat it after changing a drive.
- **Analyze**: recognises the disk and chooses the preset. From a drive it reads only what
  is needed: track 0 for most disks, track 2 as well for 40-track disks, tracks 4 and 5 as well in doubtful cases (SAM Coupe,
  damaged or unformatted disks). It recognises PC, MSX, Atari ST, SAM Coupe, Amiga, C64, Macintosh, Apple II / IIgs (ProDOS), Spectrum TR-DOS, Akai and Ensoniq samplers, CP/M (Morrow, Osborne, Kaypro, standard 8"), Amstrad CPC and PCW, Spectrum +3,
  X68000, PC-98, FM Towns, BBC (ADFS and DFS) and Acorn Archimedes disks, and tells when the result is uncertain.
  A disk without data is reported as unformatted or erased. A copy protection further
  in the disk is not looked for: read the disk and use Protections.
  On a file, it opens the file again.
  Commodore 1581 disks are only named: there is no preset for them.
  SAM Coupe originals with a custom format are recognised by their directory, and the preset is not changed.
  X68000, PC-98 and FM Towns 1.2M disks have the same structure: only the boot sector tells them apart.
- **Track map**: good, unstable and bad tracks, with the state of every sector of PC-type, AmigaDOS and Macintosh 400K/800K disks.
  Images that describe the tracks (HFE, G64, UDI, STX, APD, DSK of Amstrad and Spectrum +3, D88, IMD and TD0) fill it too, with the sector list, the disk map
  and the flux graph. There the colours tell what the image holds, not how well a disk was read, and the flux is rebuilt from the image.
  Images with only the data of the sectors, such as IMG and ADF, leave it empty.
- **Sector content**: double-click a sector in the list, or right-click it, to see its bytes in hexadecimal. Every reading can be
  chosen, and the bytes that change from one to another are in orange: a weak or damaged point, or a protection. The window
  follows the sector chosen in the list. For an image with only the data of the sectors, such as IMG and ADF, the list has
  only those of the files selected in the Files page.
- **Flux graph** (tab next to the sector list): the flux of the track chosen in the map. Every point is the time between two
  pulses, placed by its position in the revolution; the histogram of the times is on the right and the sectors are below
  (`!` bad, `?` good only in some revolutions, on several rows when one begins inside another). A good track has thin
  separate bands, a weak or damaged area scatters between them, an unformatted track is only noise. "Unclear intervals" is
  the share of times far from any whole number of cells. One revolution or all of them, wheel to zoom, drag to move, double
  click for the whole revolution, Enlarge for a larger window.
- **Track bytes** (button over the flux graph, or right button on a track of the map): all the bytes of a revolution from index to index, as on the
  disk, with sync marks, headers, data, checksums and the gaps between the sectors in different colours. The list on the left tells where each part begins and whether its
  checksum is right; choosing one goes to its bytes. In orange the bytes of the sectors that other revolutions read in another way: damage, or weak bits. It can also show
  the clock bits, and save the bytes to a file. It works with RAW dumps and with the images that describe the tracks, and helps with protections, unknown formats
  and damaged disks. Amiga, Macintosh and C64 disks encode their sectors once more: there they are shown decoded, so
  their text can be read, and a list over the bytes chooses to see them as they are on the disk.
- **Disk map** (tab next to the flux graph): the two sides of the disk as circles, with the first track outside and the index at the
  top. Every sector is where it is on the disk, with the colours of the track map; the gaps of a track with errors are red, those of
  an unstable one are orange. The mouse tells track and sector, a click selects the track. `Enlarge` opens it in a larger window, `Save PNG`
  saves it as a picture with the name of the disk and the meaning of the colours.
- **Re-read doubtful tracks**: more revolutions on those tracks only. The better capture is kept and the
  replaced one is moved to a `replaced-N` folder.
- **One track of a dump**: right-click it in the map. `Export track` saves its stream file, such as `track40.1.raw`; `Import track` puts a
  stream file in its place, or adds the track when the dump does not have it. All that the dump had of that track, earlier readings included, is moved to an
  `imported-N` folder and not used any more. A dump in an archive can only be exported from.
  `Re-read track` reads only that track and side again, good or not, with the revolutions set next to `Re-read doubtful tracks`, and keeps the better
  capture: open the dump, then choose the drive that holds the disk as the source.
- **Write**: IPF, ADF, G64 and stream files directly; IMG, ST, MSA (Atari ST), MGT, SAD (SAM Coupe), HDM, XDF, 2HD, DIM (X68000), D88 (`.d88`, `.d77`, `.d68`, `.88d`), FDD (PC-98 images of Virtual98), FDI (PC-98 images of Anex86, and those of the ZX Spectrum), TRD, SCL and UDI (Spectrum TR-DOS and others), IMD (ImageDisk), TD0 (Teledisk), STX (Atari ST), 2MG and PO (Apple II, 800K), DSK (plain sector images of MSX disks) HFE (versions 1 and 3),
  APD, BBC ADFS (`.ads`, `.adm`, `.adl`), BBC DFS (`.ssd`, `.dsd`, in single density) and Acorn Archimedes ADF through a temporary stream dump. Archimedes and Amiga ADF files are told apart by their size.
  Every write must be confirmed. Stream-based writes, which DTC cannot
  verify, can be read back and compared sector by sector.
- **Macintosh 400K and 800K disks** (GCR): plain sector images and DiskCopy 4.2 files (`.dc42`, `.image`), tags included, are
  written on a normal 300 rpm 3.5" drive: the length of the cells changes along the disk, as the speed of the Mac drive
  would do. Use double density disks. No other tool is needed. SAM Coupe and other computers also have 800K images: a plain
  one is recognised by its Mac file system, otherwise choose the `Macintosh 800K` preset by hand. A DiskCopy file can
  become a plain image. 1.44M Mac disks are like the PC ones.
  On the outer tracks (0-15) a PC drive can lose pulses that a Mac reads well: they are put back when the checksum of the sector
  is then right, and the list of the sectors says so.
- **Disk Copy 6 images** (NDIF, Macintosh) are opened like archives, from a MacBinary (`.bin`), BinHex, StuffIt or a ZIP made on a Mac: these
  keep the resource fork, and without it the image cannot be read. Images that are not compressed, and those with the ADC and RLE compressions, are
  supported; the KenCode, LZH and StuffIt ones, those with a password and those in several parts are not.
- **Archives**: ZIP, 7z, RAR, StuffIt (`.sit`) and BinHex (`.hqx`) files can be chosen as the source, also
  one inside another. Their images and RAW dumps are extracted to a temporary folder, and a list lets you choose when there is more than
  one. Every checksum is verified. The program opens ZIP, 7z (LZMA, LZMA2, Deflate), StuffIt (classic and version 5: stored, RLE, the usual
  LZ77 + Huffman of StuffIt 3, except its predefined tables, and the usual Arsenic of StuffIt 5) and BinHex by itself. RAR files are opened by the `tar` program of Windows 10 version
  1803 or later; for the variants it does not know (some RAR 4 files, names in other alphabets) by 7-Zip or WinRAR, when
  installed. StuffIt X (`.sitx`), passwords and multi-volume archives are not supported.
- **D88 and FDD images** (PC-88, PC-98, X1, FM-7, X68000): sector numbers, sizes, single density tracks, deleted marks and wrong
  checksums are written as the image describes them; tracks missing from the image are written without sectors. A file with several disks is opened like an
  archive, with a list to choose from. An image whose tracks hold more data than a real one can be opened, but not written.
  FDD images work in the same way, but cannot be created: they become a D88, or a sector image when the sectors are standard.
  A D88 made from a dump marks the damaged sectors. 1.2M disks turn at 360 rpm, and those with 18 sectors at 300.
- **IMD and TD0 images** (CP/M and other old computers, also with single density or 8" formats): handled like the D88 ones. A dump, or
  another image, can become an IMD; TD0 images cannot be created. Those compressed by the first versions of Teledisk or split in more files
  are refused. When a TD0 was made without the free sectors, the program tells it and fills them with the byte F6.
  When a sector is damaged in the TD0 file itself, only that sector is marked as wrong.
- **DSK images of Amstrad CPC, PCW and Spectrum +3 disks** (CPCEMU format, normal and extended): opened by their content, since MSX and Macintosh images use the
  same extension. Wrong checksums, deleted sectors, odd numbers and sectors larger than the track are written again as they are. Of the weak
  sectors, kept as several readings, only the first reading is written: a protection that needs them does not work. They cannot be created.
- **SCP files** (SuperCard Pro, Greaseweazle and others) are opened like a RAW dump in an archive: the map, the files, the protection report, the images and
  writing work in the same way, and the file is not changed. With only one revolution there is nothing to compare, so weak bits are not
  noticed. SCP files cannot be created.
- **UDI images** (ZX Spectrum): they hold all the bytes of every track, so also custom formats can be written to a disk. They can become HFE, IMD and, when
  the disk is a normal one, D88, TRD or a sector image; UDI images cannot be created. The tracks of version 1.1 with weak bits or with both densities are refused, and
  the checksum of the file is not verified.
- **MSA images** (Atari ST): the same sectors as an ST image in a smaller file, with or without compression. They are opened, written to a disk and converted,
  and can be made from a dump, an ST image, or the HFE or STX of a normal disk. To change their files, convert them to ST first.
  ST and MSA images can have up to 84 cylinders and 11 sectors on a track. Eleven sectors are written with the shortest gaps and with cells 2% shorter, or they would not fit.
- **STX images** (Atari ST, Pasti): the tracks are built again from what the image describes: position and speed of the sectors,
  weak bits, wrong checksums, sectors inside others or without data, long tracks, and tracks with a format of their own. The program
  lists the protected tracks. Weak bits are written as pulses that can be read in two ways. An STX holds only what the drive
  controller could see, so not every protection is sure to work on a real disk. The comparison after writing checks only the
  normal sectors. A conversion to HFE loses weak bits and changes of speed, HFE version 3 keeps them; one to a sector image loses the whole protection.
  A dump (RAW or SCP) of a double density disk can become an STX, for the emulators that read Pasti images: choose the `Atari ST` preset and `STX` in the
  Read page. It holds the place, the speed and the state of every sector, and all the bytes of the tracks. The bits that change between the revolutions
  of a sector that is never good are marked as weak, so a damaged sector can look like a protected one: the log tells how many there are.
  Read at least 3 revolutions, 5 or more when the disk is protected. Keep the RAW files too.
- **HFE version 3** (`HFE v3`, in the Read and Write pages): for floppy emulators that read it, such as a Gotek with FlashFloppy or an HxC.
  From an STX it keeps the weak bits and the changes of speed. From a RAW dump it compares the revolutions: in the MFM sectors that are never
  good, the bits that change become weak, and the emulator changes them at every revolution. A damaged sector looks the same.
  For a disk without weak bits use the normal HFE, which more programs can read.
- **Apple II and IIgs 800K disks**: 2MG and PO images are written on a normal 300 rpm 3.5" drive like the Macintosh ones, and a dump can
  become PO or 2MG. The length of the file is used when the header of a 2MG is wrong. Images of 5.25" disks can only be opened to
  list their files; those of hard disks are refused.
- **Format disk**: writes an empty disk in the format of the preset, and is available only for these: PC from 160K to 1.44M,
  MSX, Atari ST 360K and 720K, SAM Coupe 800K, Amiga 880K (`Amiga ADF` for OFS, `Amiga ADF (FFS)` for FFS), PC-98 1.2M, 720K
  and 640K, FM Towns 1.2M, Macintosh 400K (MFS), 800K and 1.44M (HFS), Apple II 3.5" 800K (ProDOS). The disks are not bootable.
  Those of the PC-98 and FM Towns can be written in a 5.25" 1.2M drive or in a 3.5" one. The two verification check boxes apply here too.
- **Choosing the tracks**: right click a track of the map, with the Read or Write page open, to start or end there or to take only that
  track, on both sides or on one. Reading, writing, formatting and verification follow it. A track is the smallest part that can be written.
- **RAW dumps of Amiga and Mac disks**: these computers ignore the index, so a sector can be across it and would be broken where the
  written track starts and ends. Before writing, the start of those tracks is moved to the widest gap between two sectors; the pulses
  stay the same. The log lists the moved tracks and the tracks without known sectors, as those of many protections, which are written
  as they are, from index to index. The dump is not changed. Those of C64 disks are cleaned (see *C64 disks* below), and the dumps of the other systems are written as they are.
- **Sides** (Read and Write): the preset sets it, then only this box decides which sides are read, written, formatted and verified.
  `Automatic` follows the preset. With `0 + 1`, writing a single sided image also erases side 1.
- **Simulate**: the analysis-only run described in the KryoFlux manual (`-m1`). It does not use the board.
- **Destination** (in the Read page): only what suits the preset. The RAW files alone, the image of the preset (IMG, XDF,
  ADF, D64, G64...), HFE for PC-type disks, D88 for PC-type and Japanese disks, IMD for any disk with MFM or FM sectors, PO and 2MG for Apple II, APD for Archimedes, DUF for X68000. When reading a disk the RAW files are always
  kept. With a dump as the source the same images are made without the disk, with the name and in the folder of the page.
  DTC creates the image of the preset; when the dump has re-read tracks the program does it, joining the good sectors.
  The preset `Unknown disk` gives only the RAW files. To turn an IMG, DIM, D88, IMD, TD0, STX, MSA, 2MG, HFE, APD or BBC image into RAW, use the Write page with `RAW dump` as the
  destination: no disk is written.
  APD (Archimedes Protected Disk) images keep one revolution of every track as it is, so most protections of Archimedes
  disks survive, single density tracks included. Weak bits and variable speed tracks do not: keep the RAW files too.
  DUF images are for XM6 Pro-68k and for X68000 disks with the protection on track 4.1. A second file holds that track: copy
  it to the `Data` folder of the emulator. Its name comes from the SHA-1 of the image, and one of its 64 characters is not
  known yet: the program warns when the name needs it.
- **Files**: lists and extracts the files of PC, MSX, Atari ST, PC-98, FM Towns and X68000 disks (FAT12), of Acorn Archimedes disks
  (ADFS D, E and F), of BBC disks (ADFS S, M and L, Olivetti Prodest PC 128S included, and single density DFS), of
  SAM Coupe and Spectrum +D disks, of Spectrum TR-DOS disks (extracted as Hobeta files, with their type and address), of Amiga disks (OFS and FFS, 880K and 1760K) of Macintosh disks (MFS and HFS, 400K, 800K and 1.44M) of Apple II and IIgs disks (ProDOS), of Akai (S900, S950, S1000, S3000) and Ensoniq (EPS, EPS-16 Plus, ASR, VFX-SD, SD-1) disks and of CP/M disks (Morrow Micro-Decision with one and two sides, Osborne 1, Executive and Vixen, Kaypro II, 1 and 4, the standard 8" format with 26 sectors in single density, Amstrad CPC, Amstrad PCW and Spectrum +3, DEC VT180 and Rainbow, IBM PC with CP/M-86 on one side, and Zenith Z-100 on one side), from a sector image,
  an HFE, a UDI, an APD, a dump, or the floppy in the drive. An image, a dump and the disk just read are listed at once; a floppy in the drive is
  listed with the button with the folder. A floppy is read only
  where needed: the first tracks for the list, then the tracks
  of the chosen files. Tracks with errors are read a second time, and files that stay damaged are reported. Before
  extracting, the program checks that the disk in the drive is still the one that was listed.
  The tracks of the selected files have a blue border in the map, and their sectors a blue background in the sector list; the
  status line counts them. Nothing is read from the drive for this. Right-click a file to open it as text or in
  hexadecimal without extracting it; the window can switch between the two and change the character set.
  Archimedes files keep their type after a comma, such as `!Run,feb`, or their load and execution addresses when they have
  no type; a `/` in a name becomes a dot. BBC files have the addresses as well, because their programs need them. An image of
  one side of a 640K BBC disk lists all its files, but reports as damaged those that go on to the other side.
  SAM Coupe files are extracted without the 9 bytes that the system puts before them; the dates of MasterDOS are kept, the
  type and the start address are not. When the length written on the disk makes no sense, the whole sectors are extracted.
  Macintosh files with a resource fork are extracted as MacBinary (`.bin`), which keeps both forks, the type and the creator;
  the others are extracted as they are. CP/M files are always as long as their last record of 128 bytes; those of the user areas
  from 1 to 15 go in folders `USER1`, `USER2`... The second part of an Apple IIgs file is a separate file that ends with `.rsrc`; the
  type of ProDOS files is not kept.
  The files of Akai disks are extracted as they are, with the type and the sampler in the extension: `.S1` is a sample of an S1000 and
  `.P9` a program of an S900; `.S9C` is a compressed sample of an S950. Those of the Ensoniq samplers become EFE files, or EFA on 1.6M
  disks, with the header that other programs for these samplers expect; those of the VFX-SD and SD-1 end with `.SD1` and have no header.
  `Extract samples as WAV...`, in the menu of the right button, saves the samples of the selected files (S900, S950 also compressed, S1000, S3000, and
  the instruments of the EPS, EPS-16 Plus and ASR) as 16 bit WAV files, with their sample rate, note and loop. An instrument with more samples becomes a
  folder; one that continues on another disk cannot be converted.
- **Changing the files of an image** (Files page): in the plain sector images of PC, Atari ST, MSX, PC-98, FM Towns, X68000, Amiga and Macintosh disks
  (IMG, ST, DSK, HDM, XDF, ADF...) files and folders can be added with `Add...` or dragged from Windows into the list, renamed and deleted, and
  new folders made with the right button. The changes stay in a temporary copy until the button with
  the floppy saves them: the first time it asks where, then the same image is saved again without asking. The original stays as it is unless you
  choose its name. The program offers to save when another image is opened or the window is closed, and checks every change. Names are shortened to 8 characters and an extension of 3 (18 and 3 on Human68k disks, 30 in all on the Amiga, 31 on the Macintosh), and the log tells which ones. For an HFE, a
  DIM, a dump or a floppy, make a sector image first.
  The label of the disk is in the box above the list, where it can be changed; the new one is written when the image is saved. `Date and attributes...`, with the right button, changes those of
  the selected files. `New image...` creates an empty image in the format of the preset, ready to be filled if it is one of these disks.
  Amiga disks with directory cache or links between files can be listed but not changed.
  A MacBinary file (`.bin`) added to a Macintosh disk, 400K, 800K or 1.44M, gets back its two forks, its type and its creator, so programs extracted from another
  disk work; any other file becomes a document. 400K disks (MFS) have no folders.
- **List of the files**: the right button on the titles of the list chooses the columns (size, date, attributes, CRC32), which can also be
  dragged to another place; the program remembers them. The attributes are those of FAT disks (R read only, H hidden, S system, A archive) and of Amiga disks, as its `List` command shows them
  (`hsparwed`), and of Macintosh disks: L locked, I invisible.
  The CRC32 is that of the file as it is extracted, for images and RAW dumps; it says `damaged` when some sectors cannot be read, and stays empty
  for a floppy in the drive, where it would need to read the whole disk.
  The button with the sheet saves the list as a text, for any disk.
- **Protections** (in the Read page): looks in the dump just read or opened for what a normal disk of its format does not have:
  tracks with other sectors, sizes, numbers or density, sectors beginning inside another one, wrong checksums that never
  change, data that changes at every revolution, long tracks, parts written at another speed, unformatted tracks. It tells whether a sector image is enough or
  the RAW files must be kept. It also finds short tracks, parts without any signal, data hidden in the gaps and sectors across the index.
  It works on the images that describe the tracks too (STX, +3 and CPC DSK, UDI, HFE, D88, APD): there the bits are always the same, so a weak sector looks like one with a wrong checksum.
  Of the protections it names Copylock: on Amiga disks when the track has all its sync words, in their order and at their distance, and on Atari ST disks when
  a sector begins with the name of its author. It also tells whether the parts of different speed are still there. Other versions are not recognised.
  On PC-type disks it names DiscSYS by its sixteen headers, and the protections that write their name in a sector: Speedlock, Alkatraz, Paul Owens, Three Inch Loader, Hexagon and New Frontier
  of the Spectrum +3, KBI, and others of the Amstrad CPC (ERE, Laser Load, P.M.S., W.R.M, Studio B, Mean, CAAV, Amsoft). Versions without the name are not recognised.
  Headers in a row without data, as on the disks of *Lemmings*, are not counted as errors. Damaged sectors can look like weak bits. On C64 disks it looks for what the DOS
  of the 1541 does not write: wrong checksums in the data and in the headers, headers without data, other disk identifiers, more sectors, tracks after the 35th, with the density of other
  tracks, with their own format, or with only a sync mark. It names RapidLok by the marks of its sectors and V-MAX! (versions 2 to 4) by the bytes
  of its loader on track 20. It also finds a fat track, written as wide as two, as on many Activision disks. The others, such as the Cyan Loader, have no mark that is only theirs. It does not look at the half tracks, so a C64 disk without signs can still be protected.
  For the tracks without known sectors it also looks for the place where the recording closes: when it is not at the index, a copy
  made from the RAW files is cut in another place and may not work.
- **PC-98, FM Towns and X68000 1.2M disks** (77 cylinders, 8 sectors of 1024 bytes, 360 rpm) can be written in a 5.25" 1.2M
  drive or in a 3.5" 300 rpm drive, where the data is slowed down to keep its place on the disk.
- **Image conversions** (in the Write page): the conversions that suit the image are added to the destinations. What starts from a RAW dump is in the Read page, what starts from an image file in the Write page.
  Sector images (IMG, ST, MSA, MGT, SAD, DSK, HDM, XDF, Archimedes ADF) and X68000 DIM to each other, to HFE and, for Archimedes, to
  APD; HFE and APD back to sector images; an HFE of an Amiga disk to ADF. BBC images to HFE and back. D88 images to HFE
  and, when the sectors are standard, to sector images and DIM; sector images, DIM, FDD, FDI, IMD, TD0 and HFE to D88.
  IMD and TD0 to HFE and, when the format is known, to sector images; any image with MFM or FM sectors to IMD. STX images to HFE and, when they have normal sectors, to
  sector images; 2MG to PO and back. DIM images with 9 sectors of 1024 bytes (2HS and
  2HDE) and FDI images of the ZX Spectrum, and the DSK images of emulators for Amstrad CPC, PCW and Spectrum +3 disks (both versions), keep the number and the state of every sector: they can be written, and become HFE, D88 and IMD.
  A normal TR-DOS disk becomes a TRD image, and a TRD image becomes HFE, D88 and IMD. An SCL image, which has only the files, is put on a 640K disk and does the same.
  Akai and Ensoniq images have the size of those of other computers, and are recognised by their content: they become HFE and IMD, and back.
  Amiga ADF, IPF and G64 are not converted; an ADF with more than 80 cylinders can be trimmed.
- **Trim** (one of the destinations of the Write page): saves a copy of an image without what is after the end of its disk: the last 3 cylinders of an
  80-cylinder PC-98 or X68000 image, the cylinders after the 80th of an Amiga ADF (some copy programs format 82 of them), or the tracks that a BBC disk does not have (a 160K ADFS or a 40-track DFS disk in a longer image). It
  warns when they contain data. The original is never changed.

## Limits

- Sector analysis handles IBM MFM and FM, AmigaDOS and Macintosh or Apple II 3.5" GCR only. IMG files use 512-byte sectors, 1024-byte
  sectors for PC-98 type, Archimedes and Akai disks, or 256-byte sectors for BBC disks; HFE is for PC-type disks.
- **C64 disks**: the false pulses that the drives for PC disks add to the long intervals of these disks are removed when the sectors are decoded, before DTC creates an image and before a dump is written. The log tells how many they were, and the RAW files stay as they were read.
  A fat track is stored once in a D64 image.
  The files are listed and extracted from floppies, dumps, G64, D64 and D71 images, and cannot be changed.
  **The second side of a C64 disk** is used by turning the disk over by hand, but most drives for PCs refuse a turned disk, because they no longer see its index hole. Leave the disk as it is and
  read its side 1 instead (`0 + 1` reads both): the program turns the data, which are backwards, in the map, in the list of the files, in the protection report and in the images. The upper head of these drives is
  8 cylinders nearer to the centre, so the tracks 1 to 4 of that side are out of its reach: the files that use them are marked as incomplete. When a dump has both sides, the files are those of side 0, and
  the box of the sides chooses which one goes in the image.
  In the map the tracks go by two and begin from 0, as the drive counts them, while the sector list has the numbers of the Commodore, from 1 to 35.
  Of a GEOS file made of many parts only the list of the parts is extracted. 1581 disks are recognised, but their files cannot be listed.
- Files cannot be listed on iS-DOS disks of the Spectrum. Of the CP/M disks, only those of the computers listed above are known: every computer had its own layout.
- Single density (FM) sectors are decoded on every disk, but only BBC DFS, Osborne 1 and standard 8" CP/M disks are recognised and listed. The others
  can be written from D88, FDD, IMD and TD0 images.
- A BBC ADFS image that holds less than its disk (one side of a 640K disk, or the first 40 tracks) is written as it is: the
  program tells it when the image is opened.
- Disks of some CP/M computers, with 512-byte sectors numbered from 0, cannot become an IMG: use IMD.
- IMG files cannot hold copy protections. HFE files lose weak bits, unless they are version 3. An HFE version 3 made from a RAW dump
  does not keep changes of speed, nor weak bits outside the sectors or in single density.
- What Analyze, the Files page, writing and archives need is kept in `%TEMP%\KryoGUI` and deleted when the program
  closes. To keep a reading use Read disk, which saves it in the folder of the Read page.
- **Sound** (at the bottom of the window): plays a sound when a disk has been read, written or formatted: two soft notes when all is well,
  a low "boing" when there are tracks with errors, different sectors or other problems.
- **Save log** (at the bottom of the window): saves the log of every disk read or written, as the standard program does: the command
  with all its options (the files without their folder), then the output of DTC. The log of a reading (`<disk name>.log`) is in the folder of its RAW files, the one of a
  written disk (`<image> write.log`) next to its image, or next to the archive that holds it. The other operations are only shown in the window.
- **7z** (next to the disk name, in the Read page): what is chosen as the destination goes in `<disk name>.7z`, inside a folder with the name of the
  disk, with the log when it is saved. With `RAW dump` the archive holds the RAW files, with another destination only the image: then the RAW
  files are deleted when another disk is read or the program ends. The archive is read again and compared before anything is deleted; when it
  or the image cannot be made, the RAW files stay in their folder. The archive is never changed afterwards:
  while `7z` is on, and for a disk read into an archive, `Import track`, `Re-read track` and `Re-read doubtful tracks` are off.
  A reading that was stopped is not archived. It also works for the images made from a dump. No other program is needed, and 7-Zip can open the archives.
- Settings, window size included, are saved in `KryoGUI.ini`, next to the program, when it is closed. The first time, those of `kryoflux-gui.ini`
  (the name up to version 0.6) are copied.

## Core test tool

`tests\CoreTest.cs` is a command line tool for the decoder and the converters (`list`, `toimg`, `toadf`, `tohfe`, `tohfe3`,
`toraw`, `detect`, `trim`, `files`, `extract`, `compare`). Build it with every core file:

    csc -out:coretest.exe src\FluxStream.cs src\Mfm.cs src\Mac.cs src\MacFiles.cs src\AmigaDos.cs src\Lzma.cs src\SevenZipWriter.cs src\Archive.cs src\Arsenic.cs src\Convert.cs src\HfeV3.cs src\FormatDetector.cs src\Files.cs src\FatEdit.cs src\Adfs.cs src\Dfs.cs src\TrDos.cs src\Samplers.cs src\D88.cs src\Archival.cs src\Cpm.cs src\Stx.cs src\AppleII.cs src\SamFiles.cs src\Apd.cs src\Duf.cs src\ImageConvert.cs tests\CoreTest.cs

## License

Copyright (c) 2026 Giuseppe Papa. Released under the [MIT license](LICENSE).

KryoFlux and DTC belong to their respective owners. This program is not affiliated with them.

## Credits

Some track gaps and format details come from the disk definitions of
[Greaseweazle](https://github.com/keirf/greaseweazle) by Keir Fraser (public domain, Unlicense).
