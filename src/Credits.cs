// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.Text;

namespace KryoFluxGui
{
    /// <summary>
    /// Protections that leave their name in a sector, as many of those of the Spectrum +3 and of the Amstrad CPC do, and one known by the numbers of its headers.
    /// The name alone tells that the loader is on the disk, not that the tracks it checks are still there.
    /// </summary>
    static class Credits
    {
        // Name of the protection, and the text that is in the sector.
        static readonly string[,] Texts =
        {
            { "Speedlock", "SPEEDLOCK DISC PROTECTION SYSTEM" }, { "Speedlock", "SPEEDLOCK +3 DISC PROTECTION SYSTEM" },
            { "Alkatraz", "THE ALKATRAZ PROTECTION SYSTEM" },
            { "Paul Owens", "PAUL OWENS\u0080PROTECTION SYS" },
            { "Three Inch Loader", "Loader Copyright Three Inch Software" }, { "Three Inch Loader", "Loader \u007F1988 Three Inch Software" },
            { "Hexagon", "HEXAGON DISK PROTECTION" }, { "Hexagon", "HEXAGON Disk Protection" },
            { "New Frontier", "NEW DISK PROTECTION SYSTEM. (C) 1990 BY NEW FRONTIER SOFT" },
            { "Laser Load", "Laser Load   By C.J.Pink" },
            { "W.R.M Disc Protection", "W.R.M Disc" },
            { "P.M.S. Loader", "P.M.S. LOADER [C]" }, { "P.M.S. Loader", "P.M.S.LOADER [C]" }, { "P.M.S. Loader", "[C] P.M.S. 1986" },
            { "Studio B Disc format", "Disc format (c) 1986 Studio B Ltd." },
            { "Mean Protection System", "MEAN PROTECTION SYSTEM" },
            { "ERE (Remi Herbulot)", "PROTECTION      Remi HERBULOT" }, { "ERE (Remi Herbulot)", "PROTECTION  V2.1Remi HERBULOT" },
            { "KBI", "(c) 1986 for KBI " }, { "CAAV", "ALAIN LAURENT GENERATION 5 1989" },
            { "Amsoft", "Amsoft disc protection system" }
        };

        static readonly Encoding Latin = Encoding.GetEncoding(28591);

        /// <summary>The protections named on a track, with the number of the sector.</summary>
        public static List<KeyValuePair<string, int>> Find(TrackAnalysis a)
        {
            List<KeyValuePair<string, int>> l = new List<KeyValuePair<string, int>>();
            foreach (Sector s in a.Best().Values)
            {
                if (s.Data == null || s.Undecoded) continue;
                string text = Latin.GetString(s.Data);
                for (int i = 0; i < Texts.GetLength(0); i++)
                    if (text.IndexOf(Texts[i, 1], StringComparison.Ordinal) >= 0 && !l.Exists(delegate(KeyValuePair<string, int> k) { return k.Key == Texts[i, 0]; }))
                        l.Add(new KeyValuePair<string, int>(Texts[i, 0], s.R));
            }
            return l;
        }

        /// <summary>DiscSYS: sixteen headers, in each of which the cylinder, the side, the number and the size are all the same, from 0 to 15.</summary>
        public static bool IsDiscSys(TrackAnalysis a)
        {
            int found = 0;
            foreach (Sector s in a.Best().Values) if (s.C == s.R && s.H == s.R && s.N == s.R && s.R < 16) found |= 1 << s.R;
            return found == 0xFFFF;
        }
    }
}
