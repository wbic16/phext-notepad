using System.Text;
using Coordinate = Phext.Coordinate;
using PhextConstants = Phext.PhextConstants;
using PhextEngine = Phext.PhextEngine;

namespace PhextNotepad
{
    public class InsertResult
    {
        public bool PushToSQ { get; set; } = false;
        public Coordinate Coord { get; set; } = new();
        public string Scroll { get; set; } = string.Empty;
    }
    public class PhextModel
    {
        public PhextModel()
        {
            Coords.Reset();
        }
        public PhextText Phext = new();
        public Dictionary<Coordinate, string> PendingScrolls = new();
        public Coordinate Coords
        {
            get
            {
                return Phext.Coords;
            }
            set
            {
                Phext.Coords = value;
            }
        }

        public int LeafCount
        {
            get
            {
                return Phext.LeafCount;
            }
        }

        public int WordCount
        {
            get
            {
                return Phext.WordCount;
            }
        }

        public int ByteCount
        {
            get
            {
                return Phext.ByteCount;
            }
        }

        public int ScrollWordCount
        {
            get
            {
                return Phext.ScrollWordCount;
            }
        }

        // The phext break characters themselves are libphext-cs
        // PhextConstants; only the word break is editor vocabulary.
        public const char WORD_BREAK = '\x20';

        public string getHierarchicalChecksum()
        {
            return Phext.HierarchicalChecksum;
        }

        public void Load(string data, bool showCoordinates, TreeView? treeView = null, bool resetPhext = true)
        {
            // The phext itself is parsed by libphext-cs. Explode yields
            // exactly the scrolls that exist - a scroll exists iff it
            // holds at least one byte - which is the same set the old
            // hand-rolled char walk stored. What remains in this method
            // is the editor's own work: building the TreeView tree and
            // the PhextText node tree over that map, in coordinate order.
            if (resetPhext)
            {
                Phext = new();
            }
            PendingScrolls.Clear();

            var map = PhextEngine.Explode(data);

            TreeNode? libraryNode = null;
            TreeNode? shelfNode = null;
            TreeNode? seriesNode = null;
            TreeNode? collectionNode = null;
            TreeNode? volumeNode = null;
            TreeNode? bookNode = null;
            TreeNode? chapterNode = null;
            TreeNode? sectionNode = null;
            string libraryKey = "";
            string shelfKey = "";
            string seriesKey = "";
            string collectionKey = "";
            string volumeKey = "";
            string bookKey = "";
            string chapterKey = "";
            string sectionKey = "";

            foreach (var (coord, scroll) in map.OrderBy(kv => kv.Key))
            {
                var key = coord.LibraryRoot().NodeName();
                if (key != libraryKey)
                {
                    libraryKey = key;
                    shelfKey = ""; seriesKey = ""; collectionKey = "";
                    volumeKey = ""; bookKey = ""; chapterKey = ""; sectionKey = "";
                    libraryNode = Phext.GetLibraryTreeRoot(coord);
                    treeView?.Nodes.Add(libraryNode);
                    Phext.Coords = new Coordinate(coord);
                    Phext.SetLibraryNode(libraryNode, coord);
                }
                key = coord.ShelfRoot().NodeName();
                if (key != shelfKey)
                {
                    shelfKey = key;
                    seriesKey = ""; collectionKey = "";
                    volumeKey = ""; bookKey = ""; chapterKey = ""; sectionKey = "";
                    shelfNode = Phext.GetShelfTreeRoot(coord);
                    libraryNode?.Nodes.Add(shelfNode);
                    Phext.Coords = new Coordinate(coord);
                    Phext.SetShelfNode(shelfNode, coord);
                }
                key = coord.SeriesRoot().NodeName();
                if (key != seriesKey)
                {
                    seriesKey = key;
                    collectionKey = "";
                    volumeKey = ""; bookKey = ""; chapterKey = ""; sectionKey = "";
                    seriesNode = Phext.GetSeriesTreeRoot(coord);
                    shelfNode?.Nodes.Add(seriesNode);
                    Phext.Coords = new Coordinate(coord);
                    Phext.SetSeriesNode(seriesNode, coord);
                }
                key = coord.CollectionRoot().NodeName();
                if (key != collectionKey)
                {
                    collectionKey = key;
                    volumeKey = ""; bookKey = ""; chapterKey = ""; sectionKey = "";
                    collectionNode = Phext.GetCollectionTreeRoot(coord);
                    seriesNode?.Nodes.Add(collectionNode);
                    Phext.Coords = new Coordinate(coord);
                    Phext.SetCollectionNode(collectionNode, coord);
                }
                key = coord.VolumeRoot().NodeName();
                if (key != volumeKey)
                {
                    volumeKey = key;
                    bookKey = ""; chapterKey = ""; sectionKey = "";
                    volumeNode = Phext.GetVolumeTreeRoot(coord);
                    collectionNode?.Nodes.Add(volumeNode);
                    Phext.Coords = new Coordinate(coord);
                    Phext.SetVolumeNode(volumeNode, coord);
                }
                key = coord.BookRoot().NodeName();
                if (key != bookKey)
                {
                    bookKey = key;
                    chapterKey = ""; sectionKey = "";
                    bookNode = Phext.GetBookTreeRoot(coord);
                    volumeNode?.Nodes.Add(bookNode);
                    Phext.Coords = new Coordinate(coord);
                    Phext.SetBookNode(bookNode, coord);
                }
                key = coord.ChapterRoot().NodeName();
                if (key != chapterKey)
                {
                    chapterKey = key;
                    sectionKey = "";
                    chapterNode = Phext.GetChapterTreeRoot(coord);
                    bookNode?.Nodes.Add(chapterNode);
                    Phext.Coords = new Coordinate(coord);
                    Phext.SetChapterNode(chapterNode, coord);
                }
                key = coord.SectionRoot().NodeName();
                if (key != sectionKey)
                {
                    sectionKey = key;
                    sectionNode = Phext.GetSectionTreeRoot(coord);
                    chapterNode?.Nodes.Add(sectionNode);
                    Phext.Coords = new Coordinate(coord);
                    Phext.SetSectionNode(sectionNode, coord);
                }
                insertScroll(coord, scroll, sectionNode, showCoordinates);
            }
            Coords.Reset();
        }

        private void insertScroll(Coordinate coord, string scroll, TreeNode? sectionNode, bool showCoordinates)
        {
            if (scroll == "---sq:Scroll-Missing---")
            {
                // hack to patch missing scrolls back to SQ
                Phext.Coords = new Coordinate(coord);
                var prior = Phext.getScroll();
                PendingScrolls[new Coordinate(coord)] = prior;
                return;
            }

            var key = coord.ToString();
            var line = GetScrollSummary(coord, scroll);
            var scrollNode = sectionNode?.Nodes.Add(key, (showCoordinates ? $"{key}! {line}" : line));
            Phext.Coords = new Coordinate(coord);
            Phext.setScroll(scroll, scrollNode);
        }

        public static string GetScrollSummary(Coordinate coords, string scroll)
        {
            var firstLine = scroll.TrimStart().Split("\n")[0];
            var line = firstLine.Length > 40 ? firstLine[..40] : firstLine;
            if (line.Length > 0)
            {
                return line;
            }
            return $"Scroll #{coords.Scroll}";
        }

        public string Serialize()
        {
            // The tree is flattened back into a coordinate map and
            // libphext-cs implodes it: the library owns the break
            // arithmetic the old Serialize_* walkers hand-rolled.
            var map = new Dictionary<Coordinate, string>();
            foreach (var (coord, scrollText) in EnumerateScrolls())
            {
                if (scrollText.Length > 0)
                {
                    map[coord] = scrollText;
                }
            }
            return PhextEngine.Implode(map);
        }

        private IEnumerable<(Coordinate Coord, string Text)> EnumerateScrolls()
        {
            foreach (var (libraryIndex, library) in Phext.Root.Library)
            foreach (var (shelfIndex, shelf) in library.Shelf)
            foreach (var (seriesIndex, series) in shelf.Series)
            foreach (var (collectionIndex, collection) in series.Collection)
            foreach (var (volumeIndex, volume) in collection.Volume)
            foreach (var (bookIndex, book) in volume.Book)
            foreach (var (chapterIndex, chapter) in book.Chapter)
            foreach (var (sectionIndex, section) in chapter.Section)
            foreach (var (scrollIndex, scroll) in section.Scroll)
            {
                yield return (new Coordinate(libraryIndex, shelfIndex, seriesIndex,
                    collectionIndex, volumeIndex, bookIndex,
                    chapterIndex, sectionIndex, scrollIndex), scroll.Text);
            }
        }

        public static bool IsBreakCharacter(char ch)
        {
            return ch == WORD_BREAK || PhextConstants.IsPhextBreak(ch);
        }

        public static bool IsTextCharacter(char ch)
        {
            return ch >= WORD_BREAK;
        }

        public TreeNode? Find(Coordinate coordinates)
        {
            return Phext.Find(coordinates);
        }

        public TreeNode CreateNode(TreeNode sectionNode, string line, bool showKey)
        {
            var key = Coords.ToString();
            var scrollNode = sectionNode.Nodes.Add(key, (showKey ? $"{key}: {line}" : line));
            Phext.Section.Node = scrollNode;
            Phext.Cache[scrollNode.Name] = scrollNode;
            return scrollNode;
        }
    }
}
