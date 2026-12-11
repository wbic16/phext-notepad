using Coordinate = Phext.Coordinate;

namespace PhextNotepad
{
    /// <summary>
    /// Editor-side coordinate handling that libphext-cs deliberately does
    /// not cover: strict address-bar parsing, navigation deltas, and the
    /// zeroed "root" coordinates the tree view uses as node names.
    ///
    /// The phext semantics themselves — canonical coordinate text, break
    /// arithmetic, explode / implode — live in libphext-cs (the Phext
    /// namespace). This file only adapts coordinates to the editor's UI;
    /// it implements no phext behavior of its own.
    /// </summary>
    public static class EditorCoordinates
    {
        /// <summary>
        /// Strictly parses a full 9-component address ("1.1.1/1.1.1/1.1.1",
        /// '.' and ';' accepted as separators). Every component must be
        /// present and numeric; anything else is not an address. This is
        /// the gate the address bar and node-name jumps used to apply
        /// through the old Coordinates.Load / Intermediate flag.
        /// </summary>
        /// <summary>
        /// Parses a hop address: "$N:" followed by a coordinate names a scroll in
        /// time hop N (the Nth phext of a chain, 1-based). Without the prefix, hop is 0,
        /// meaning "the hop already open". Mirrors libphext's "$N:coord" universe addressing.
        /// </summary>
        public static bool TryParseHopAddress(string? text, out int hop, out Coordinate coord)
        {
            hop = 0;
            coord = new Coordinate();
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            var t = text.Trim();
            if (t.StartsWith('$'))
            {
                var colon = t.IndexOf(':');
                if (colon < 2 || !int.TryParse(t[1..colon], out hop) || hop < 1)
                {
                    hop = 0;
                    return false;
                }
                t = t[(colon + 1)..];
            }
            return TryParseAddress(t, out coord);
        }

        public static bool TryParseAddress(string? text, out Coordinate coord)
        {
            coord = new Coordinate();
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            var parts = text.Replace('.', '/').Replace(';', '/')
                            .Split('/', StringSplitOptions.None);
            if (parts.Length != 9)
            {
                return false;
            }
            var values = new int[9];
            for (int i = 0; i < 9; ++i)
            {
                if (!int.TryParse(parts[i], out values[i]))
                {
                    return false;
                }
            }
            coord = new Coordinate(values[0], values[1], values[2],
                                   values[3], values[4], values[5],
                                   values[6], values[7], values[8]);
            return true;
        }

        /// <summary>
        /// The old Coordinates.IsValid gate: every component at zero or
        /// above. (libphext-cs Coordinate.IsValid is stricter — it also
        /// rejects the zeroed root coordinates the tree view navigates
        /// by — so the editor keeps its own gate for navigation.)
        /// </summary>
        public static bool IsAddressable(this Coordinate c)
        {
            return c.Library >= 0 && c.Shelf >= 0 && c.Series >= 0 &&
                   c.Collection >= 0 && c.Volume >= 0 && c.Book >= 0 &&
                   c.Chapter >= 0 && c.Section >= 0 && c.Scroll >= 0;
        }

        /// <summary>Any component moved off zero (a navigation delta).</summary>
        public static bool HasDelta(this Coordinate c)
        {
            return c.Library != 0 || c.Shelf != 0 || c.Series != 0 ||
                   c.Collection != 0 || c.Volume != 0 || c.Book != 0 ||
                   c.Chapter != 0 || c.Section != 0 || c.Scroll != 0;
        }

        /// <summary>Back to the origin scroll, 1.1.1/1.1.1/1.1.1.</summary>
        public static void Reset(this Coordinate c)
        {
            c.Library = 1;
            c.Shelf = 1;
            c.Series = 1;
            c.Collection = 1;
            c.Volume = 1;
            c.Book = 1;
            c.Chapter = 1;
            c.Section = 1;
            c.Scroll = 1;
        }

        /// <summary>A copy with every component raised to at least 1.</summary>
        public static Coordinate Clamp(this Coordinate c)
        {
            return new Coordinate(
                Math.Max(1, c.Library), Math.Max(1, c.Shelf), Math.Max(1, c.Series),
                Math.Max(1, c.Collection), Math.Max(1, c.Volume), Math.Max(1, c.Book),
                Math.Max(1, c.Chapter), Math.Max(1, c.Section), Math.Max(1, c.Scroll));
        }

        /// <summary>
        /// Formats a coordinate for a tree node name. Unlike
        /// Coordinate.ToString — which returns "" for a coordinate with a
        /// zeroed component — node names must spell out the root
        /// coordinates too ("1.1.1/1.1.1/1.1.0" names a section node), so
        /// this formats all nine components unconditionally. For any
        /// scroll coordinate the result is identical to ToString().
        /// </summary>
        public static string NodeName(this Coordinate c)
        {
            return $"{c.Library}.{c.Shelf}.{c.Series}/{c.Collection}.{c.Volume}.{c.Book}/{c.Chapter}.{c.Section}.{c.Scroll}";
        }

        // Root coordinates: a copy with every component below the named
        // level zeroed. These name the intermediate tree nodes; they are
        // an editor display device, not phext addresses.

        public static Coordinate LibraryRoot(this Coordinate c)
        {
            return new Coordinate(c)
            {
                Shelf = 0, Series = 0,
                Collection = 0, Volume = 0, Book = 0,
                Chapter = 0, Section = 0, Scroll = 0
            };
        }

        public static Coordinate ShelfRoot(this Coordinate c)
        {
            return new Coordinate(c)
            {
                Series = 0,
                Collection = 0, Volume = 0, Book = 0,
                Chapter = 0, Section = 0, Scroll = 0
            };
        }

        public static Coordinate SeriesRoot(this Coordinate c)
        {
            return new Coordinate(c)
            {
                Collection = 0, Volume = 0, Book = 0,
                Chapter = 0, Section = 0, Scroll = 0
            };
        }

        public static Coordinate CollectionRoot(this Coordinate c)
        {
            return new Coordinate(c)
            {
                Volume = 0, Book = 0,
                Chapter = 0, Section = 0, Scroll = 0
            };
        }

        public static Coordinate VolumeRoot(this Coordinate c)
        {
            return new Coordinate(c)
            {
                Book = 0,
                Chapter = 0, Section = 0, Scroll = 0
            };
        }

        public static Coordinate BookRoot(this Coordinate c)
        {
            return new Coordinate(c)
            {
                Chapter = 0, Section = 0, Scroll = 0
            };
        }

        public static Coordinate ChapterRoot(this Coordinate c)
        {
            return new Coordinate(c)
            {
                Section = 0, Scroll = 0
            };
        }

        public static Coordinate SectionRoot(this Coordinate c)
        {
            return new Coordinate(c)
            {
                Scroll = 0
            };
        }
    }
}
