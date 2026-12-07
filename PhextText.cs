using System.IO.Hashing;
using System.Text;
using Coordinate = Phext.Coordinate;
using PhextConstants = Phext.PhextConstants;

namespace PhextNotepad
{
    public class ScrollNode
    {
        public TreeNode Node { get; set; } = new();
        public string Text { get; set; } = string.Empty;
    };
    public interface IPhextNode<T, S>
        where T : notnull
    {
        public TreeNode Node { get; set; }
        public SortedDictionary<T, S> Children { get; set; }
        public char Delimiter { get; }
    };
    public class SectionNode : IPhextNode<int, ScrollNode>
    {
        public TreeNode Node { get; set; } = new();
        public SortedDictionary<int, ScrollNode> Scroll { get; set; } = new();
        public SortedDictionary<int, ScrollNode> Children
        {
            get { return Scroll; }
            set { Scroll = value; }
        }
        public char Delimiter { get { return PhextConstants.SECTION_BREAK; } }
    };
    public class ChapterNode : IPhextNode<int, SectionNode>
    {
        public TreeNode Node { get; set; } = new();
        public SortedDictionary<int, SectionNode> Section { get; set; } = new();
        public SortedDictionary<int, SectionNode> Children
        {
            get { return Section; }
            set { Section = value; }
        }
        public char Delimiter { get { return PhextConstants.CHAPTER_BREAK; } }
    };
    public class BookNode : IPhextNode<int, ChapterNode>
    {
        public TreeNode Node { get; set; } = new();
        public SortedDictionary<int, ChapterNode> Chapter { get; set; } = new();
        public SortedDictionary<int, ChapterNode> Children
        {
            get { return Chapter; }
            set { Chapter = value; }
        }
        public char Delimiter { get { return PhextConstants.BOOK_BREAK; } }
    };

    public class VolumeNode : IPhextNode<int, BookNode>
    {
        public TreeNode Node { get; set; } = new();
        public SortedDictionary<int, BookNode> Book { get; set; } = new();
        public SortedDictionary<int, BookNode> Children
        {
            get { return Book; }
            set { Book = value; }
        }
        public char Delimiter { get { return PhextConstants.VOLUME_BREAK; } }
    };

    public class CollectionNode : IPhextNode<int, VolumeNode>
    {
        public TreeNode Node { get; set; } = new();
        public SortedDictionary<int, VolumeNode> Volume { get; set; } = new();
        public SortedDictionary<int, VolumeNode> Children
        {
            get { return Volume; }
            set { Volume = value; }
        }
        public char Delimiter { get { return PhextConstants.COLLECTION_BREAK; } }
    };

    public class SeriesNode : IPhextNode<int, CollectionNode>
    {
        public TreeNode Node { get; set; } = new();
        public SortedDictionary<int, CollectionNode> Collection { get; set; } = new();
        public SortedDictionary<int, CollectionNode> Children
        {
            get { return Collection; }
            set { Collection = value; }
        }
        public char Delimiter { get { return PhextConstants.SERIES_BREAK; } }
    };

    public class ShelfNode : IPhextNode<int, SeriesNode>
    {
        public TreeNode Node { get; set; } = new();
        public SortedDictionary<int, SeriesNode> Series { get; set; } = new();
        public SortedDictionary<int, SeriesNode> Children
        {
            get { return Series; }
            set { Series = value; }
        }
        public char Delimiter { get { return PhextConstants.SHELF_BREAK; } }
    };

    public class LibraryNode : IPhextNode<int, ShelfNode>
    {
        public TreeNode Node { get; set; } = new();
        public SortedDictionary<int, ShelfNode> Shelf { get; set; } = new();
        public SortedDictionary<int, ShelfNode> Children
        {
            get { return Shelf; }
            set { Shelf = value; }
        }
        public char Delimiter { get { return PhextConstants.LIBRARY_BREAK; } }
    };

    public class RootNode
    {
        public SortedDictionary<int, LibraryNode> Library { get; set; } = new();
    };

    public class PhextText
    {
        public Coordinate Coords = new();

        // Editor cursor state within the current scroll. This used to ride
        // on the old Coordinates class; libphext-cs coordinates are pure
        // phext addresses, so the cursor lives here with the document.
        public int Line { get; set; } = 1;
        public int Column { get; set; } = 1;
        public RootNode Root = new();
        public Dictionary<string, TreeNode> Cache = new();
        public int LeafCount { get; private set; } = 0;
        public int WordCount { get; private set; } = 0;
        private XxHash128 _hasher = new XxHash128();

        public string HierarchicalChecksum
        {
            get
            {
                string result = "";
                Coordinate walker = new();
                foreach (var lib_key in Root.Library.Keys)
                {
                    var library = Root.Library[lib_key];
                    while (walker.Library < lib_key)
                    {
                        walker.LibraryBreak();
                    }
                    foreach (var shelf_key in library.Shelf.Keys)
                    {
                        while (walker.Shelf < shelf_key)
                        {
                            walker.ShelfBreak();
                        }
                        var shelf = library.Shelf[shelf_key];
                        foreach (var series_key in shelf.Series.Keys)
                        {
                            while (walker.Series < series_key)
                            {
                                walker.SeriesBreak();
                            }
                            var series = shelf.Series[series_key];
                            foreach (var collection_key in series.Collection.Keys)
                            {
                                while (walker.Collection < collection_key)
                                {
                                    walker.CollectionBreak();
                                }
                                var collection = series.Collection[collection_key];
                                foreach (var volume_key in collection.Volume.Keys)
                                {
                                    while (walker.Volume < volume_key)
                                    {
                                        walker.VolumeBreak();
                                    }
                                    var volume = collection.Volume[volume_key];
                                    foreach (var book_key in volume.Book.Keys)
                                    {
                                        while (walker.Book < book_key)
                                        {
                                            walker.BookBreak();
                                        }
                                        var book = volume.Book[book_key];
                                        foreach (var chapter_key in book.Chapter.Keys)
                                        {
                                            while (walker.Chapter < chapter_key)
                                            {
                                                walker.ChapterBreak();
                                            }
                                            var chapter = book.Chapter[chapter_key];
                                            foreach (var section_key in chapter.Section.Keys)
                                            {
                                                while (walker.Section < section_key)
                                                {
                                                    walker.SectionBreak();
                                                }
                                                var section = chapter.Section[section_key];
                                                foreach (var scroll_key in section.Scroll.Keys)
                                                {
                                                    while (walker.Scroll < scroll_key)
                                                    {
                                                        walker.ScrollBreak();
                                                    }
                                                    var scroll = section.Scroll[scroll_key];                                                    
                                                    if (scroll.Text.Length == 0)
                                                    {
                                                        continue;
                                                    }
                                                    _hasher.Reset();
                                                    _hasher.Append(Encoding.UTF8.GetBytes(scroll.Text));

                                                    result += walker.ToString() + ": ";
                                                    result += _hasher.GetCurrentHashAsUInt128().ToString("x32");
                                                    result += "\n";
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                return result;
            }
        }
        // Maintained incrementally in setScroll (the only place a scroll's
        // text ever changes), the same way WordCount is. This getter used
        // to walk all nine levels of the tree summing every scroll on
        // every access — and UpdateUI reads it on every cursor move and
        // navigation, so working in a large phext paid a full-document
        // traversal per keystroke-adjacent event.
        private int _byteCount = 0;
        public int ByteCount {
            get
            {
                return _byteCount;
            }
        }

        public int ScrollWordCount
        {
            get
            {
                return GetWordCount(getScroll());
            }
        }
        public LibraryNode Library
        {
            get
            {
                if (!Root.Library.ContainsKey(Coords.Library))
                {
                    Root.Library[Coords.Library] = new();
                }
                return Root.Library[Coords.Library];
            }
            set
            {
                Root.Library[Coords.Library] = value;
            }
        }

        public ShelfNode Shelf
        {
            get
            {
                if (!Library.Shelf.ContainsKey(Coords.Shelf))
                {
                    Library.Shelf[Coords.Shelf] = new();
                }
                return Library.Shelf[Coords.Shelf];
            }
            set
            {
                Library.Shelf[Coords.Shelf] = value;
            }
        }

        public SeriesNode Series
        {
            get
            {
                if (!Shelf.Series.ContainsKey(Coords.Series))
                {
                    Shelf.Series[Coords.Series] = new();
                }
                return Shelf.Series[Coords.Series];
            }
            set
            {
                Shelf.Series[Coords.Series] = value;
            }
        }

        public CollectionNode Collection
        {
            get
            {
                if (!Series.Collection.ContainsKey(Coords.Collection))
                {
                    Series.Collection[Coords.Collection] = new();
                }
                return Series.Collection[Coords.Collection];
            }
            set
            {
                Series.Collection[Coords.Collection] = value;
            }
        }

        public VolumeNode Volume
        {
            get
            {
                if (!Collection.Volume.ContainsKey(Coords.Volume))
                {
                    Collection.Volume[Coords.Volume] = new();
                }
                return Collection.Volume[Coords.Volume];
            }
            set
            {
                Collection.Volume[Coords.Volume] = value;
            }
        }

        public BookNode Book
        {
            get
            {
                if (!Volume.Book.ContainsKey(Coords.Book))
                {
                    Volume.Book[Coords.Book] = new();
                }
                return Volume.Book[Coords.Book];
            }
            set
            {
                Volume.Book[Coords.Book] = value;
            }
        }

        public ChapterNode Chapter
        {
            get
            {
                if (!Book.Chapter.ContainsKey(Coords.Chapter))
                {
                    Book.Chapter[Coords.Chapter] = new();
                }
                return Book.Chapter[Coords.Chapter];
            }
            set
            {
                Book.Chapter[Coords.Chapter] = value;
            }
        }

        public SectionNode Section
        {
            get
            {
                if (!Chapter.Section.ContainsKey(Coords.Section))
                {
                    Chapter.Section[Coords.Section] = new();
                }
                return Chapter.Section[Coords.Section];
            }
            set
            {
                Chapter.Section[Coords.Section] = value;
            }
        }
        public ScrollNode Scroll
        {
            get
            {
                if (!Section.Scroll.ContainsKey(Coords.Scroll))
                {
                    Section.Scroll[Coords.Scroll] = new();
                }
                return Section.Scroll[Coords.Scroll];
            }
            set
            {
                Section.Scroll[Coords.Scroll] = value;
            }
        }

        public static int GetWordCount(string text)
        {
            var array = text.ToCharArray();
            int words = 0;
            bool breaking = true;
            for (int i = 0; i < array.Length; ++i)
            {
                var ch = array[i];
                if (PhextModel.IsBreakCharacter(ch))
                {
                    breaking = true;
                }
                if (PhextModel.IsTextCharacter(ch) && breaking)
                {
                    breaking = false;
                    ++words;
                }
            }
            return words;
        }

        public void setScroll(string text, TreeNode? node = null)
        {
            if (text.Length > 0)
            {
                var priorText = Scroll.Text;
                var priorCount = GetWordCount(priorText);
                Scroll.Text = text;
                _byteCount += text.Length - priorText.Length;
                ++LeafCount;
                var count = GetWordCount(text);
                WordCount += (count - priorCount);
                if (node != null)
                {
                    Scroll.Node = node;
                    Cache[node.Name] = node;
                }
            }
            // note: the key checks here optimize performance on sparse files
            if (text.Length == 0 &&
                Root.Library.ContainsKey(Coords.Library) &&
                Library.Shelf.ContainsKey(Coords.Shelf) &&
                Shelf.Series.ContainsKey(Coords.Series) &&
                Series.Collection.ContainsKey(Coords.Collection) &&
                Collection.Volume.ContainsKey(Coords.Volume) &&
                Volume.Book.ContainsKey(Coords.Book) &&
                Book.Chapter.ContainsKey(Coords.Chapter) &&
                Chapter.Section.ContainsKey(Coords.Section) &&
                Section.Scroll.ContainsKey(Coords.Scroll))
            {
                _byteCount -= Section.Scroll[Coords.Scroll].Text.Length;
                Section.Scroll.Remove(Coords.Scroll);
                if (Section.Scroll.Count == 0)
                {
                    Chapter.Section.Remove(Coords.Section);
                }
                if (Chapter.Section.Count == 0)
                {
                    Book.Chapter.Remove(Coords.Chapter);
                }
                if (Book.Chapter.Count == 0)
                {
                    Volume.Book.Remove(Coords.Book);
                }
                if (Volume.Book.Count == 0)
                {
                    Collection.Volume.Remove(Coords.Volume);
                }
                if (Collection.Volume.Count == 0)
                {
                    Series.Collection.Remove(Coords.Collection);
                }
                if (Series.Collection.Count == 0)
                {
                    Shelf.Series.Remove(Coords.Series);
                }
                if (Shelf.Series.Count == 0)
                {
                    Library.Shelf.Remove(Coords.Shelf);
                }
                if (Root.Library.Count == 0)
                {
                    Root.Library.Remove(Coords.Library);
                }
                --LeafCount;
            }
        }

        public void processDelta(Coordinate delta)
        {
            if (delta.Library != 0)
            {
                Coords.Library += delta.Library;
                if (Coords.Library < 1) { Coords.Library = 1; }
                Coords.Shelf = 1;
                Coords.Series = 1;
                Coords.Collection = 1;
                Coords.Volume = 1;
                Coords.Book = 1;
                Coords.Chapter = 1;
                Coords.Section = 1;
                Coords.Scroll = 1;
                return;
            }
            if (delta.Shelf != 0)
            {
                Coords.Shelf += delta.Shelf;
                if (Coords.Shelf < 1) { Coords.Shelf = 1; }
                Coords.Series = 1;
                Coords.Collection = 1;
                Coords.Volume = 1;
                Coords.Book = 1;
                Coords.Chapter = 1;
                Coords.Section = 1;
                Coords.Scroll = 1;
                return;
            }
            if (delta.Series != 0)
            {
                Coords.Series += delta.Series;
                if (Coords.Series < 1) { Coords.Series = 1; }
                Coords.Collection = 1;
                Coords.Volume = 1;
                Coords.Book = 1;
                Coords.Chapter = 1;
                Coords.Section = 1;
                Coords.Scroll = 1;
                return;
            }
            if (delta.Collection != 0)
            {
                Coords.Collection += delta.Collection;
                if (Coords.Collection < 1) { Coords.Collection = 1; }
                Coords.Volume = 1;
                Coords.Book = 1;
                Coords.Chapter = 1;
                Coords.Section = 1;
                Coords.Scroll = 1;
                return;
            }
            if (delta.Volume != 0)
            {
                Coords.Volume += delta.Volume;
                if (Coords.Volume < 1) { Coords.Volume = 1; }
                Coords.Book = 1;
                Coords.Chapter = 1;
                Coords.Section = 1;
                Coords.Scroll = 1;
                return;
            }
            if (delta.Book != 0)
            {
                Coords.Book += delta.Book;
                if (Coords.Book < 1) { Coords.Book = 1; }
                Coords.Chapter = 1;
                Coords.Section = 1;
                Coords.Scroll = 1;
                return;
            }

            if (delta.Chapter != 0)
            {
                Coords.Chapter += delta.Chapter;
                if (Coords.Chapter < 1) { Coords.Chapter = 1; }
                Coords.Section = 1;
                Coords.Scroll = 1;
                return;
            }

            if (delta.Section != 0)
            {
                Coords.Section += delta.Section;
                Coords.Scroll = 1;
                return;
            }

            Coords.Scroll += delta.Scroll;
        }

        public string getScroll()
        {
            return Scroll.Text;
        }

        public string EditorSummary(string action = "")
        {
            var result = $"LB: {Coords.Library}  SF: {Coords.Shelf}  SR: {Coords.Series}  /  CN: {Coords.Collection}  VM: {Coords.Volume}  BK: {Coords.Book}  /  CH: {Coords.Chapter}  SN: {Coords.Section}  SC: {Coords.Scroll}  -- Line: {Line}, Column: {Column}";
            if (action.Length > 0)
            {
                result += $" {action}";
            }
            return result;
        }

        public void SetLibraryNode(TreeNode libraryNode, Coordinate local)
        {
            if (!Root.Library.ContainsKey(local.Library))
            {
                Root.Library[local.Library] = new()
                {
                    Node = libraryNode
                };
            }
            Cache[libraryNode.Name] = libraryNode;
        }

        public void SetShelfNode(TreeNode shelfNode, Coordinate local)
        {
            if (!Library.Shelf.ContainsKey(local.Shelf))
            {
                Library.Shelf[local.Shelf] = new()
                {
                    Node = shelfNode
                };
            }
            Cache[shelfNode.Name] = shelfNode;
        }

        public void SetSeriesNode(TreeNode seriesNode, Coordinate local)
        {
            if (!Shelf.Series.ContainsKey(local.Series))
            {
                Shelf.Series[local.Series] = new()
                {
                    Node = seriesNode
                };
            }
            Cache[seriesNode.Name] = seriesNode;
        }

        public void SetCollectionNode(TreeNode collectionNode, Coordinate local)
        {
            if (!Series.Collection.ContainsKey(local.Collection))
            {
                Series.Collection[local.Collection] = new()
                {
                    Node = collectionNode
                };
            }
            Cache[collectionNode.Name] = collectionNode;
        }

        public void SetVolumeNode(TreeNode volumeNode, Coordinate local)
        {
            if (!Collection.Volume.ContainsKey(local.Volume))
            {
                Collection.Volume[local.Volume] = new()
                {
                    Node = volumeNode
                };
            }
            Cache[volumeNode.Name] = volumeNode;
        }

        public void SetBookNode(TreeNode bookNode, Coordinate local)
        {
            if (!Volume.Book.ContainsKey(local.Book))
            {
                Volume.Book[local.Book] = new()
                {
                    Node = bookNode
                };
            }
            Cache[bookNode.Name] = bookNode;
        }

        public void SetChapterNode(TreeNode chapterNode, Coordinate local)
        {
            if (!Book.Chapter.ContainsKey(local.Chapter))
            {
                Book.Chapter[local.Chapter] = new()
                {
                    Node = chapterNode
                };
            }
            Cache[chapterNode.Name] = chapterNode;
        }

        public void SetSectionNode(TreeNode sectionNode, Coordinate local)
        {
            if (!Book.Chapter.ContainsKey(local.Chapter))
            {
                Book.Chapter[local.Chapter] = new();
            }
            if (!Book.Chapter[local.Chapter].Section.ContainsKey(local.Section))
            {
                Book.Chapter[local.Chapter].Section[local.Section] = new()
                {
                    Node = sectionNode
                };
            }
            Cache[sectionNode.Name] = sectionNode;
        }

        private TreeNode CreateNamedRootNode(string text, Coordinate local)
        {
            var name = local.NodeName();
            var node = new TreeNode(text)
            {
                Name = name
            };
            Cache[name] = node;
            return node;
        }

        public TreeNode GetSectionTreeRoot(Coordinate local)
        {
            return CreateNamedRootNode($"Section {local.Section}", local.SectionRoot());
        }

        public TreeNode GetChapterTreeRoot(Coordinate local)
        {
            return CreateNamedRootNode($"Chapter {local.Chapter}", local.ChapterRoot());
        }

        public TreeNode GetBookTreeRoot(Coordinate local)
        {
            return CreateNamedRootNode($"Book {local.Book}", local.BookRoot());
        }

        public TreeNode GetVolumeTreeRoot(Coordinate local)
        {
            return CreateNamedRootNode($"Volume {local.Volume}", local.VolumeRoot());
        }

        public TreeNode GetCollectionTreeRoot(Coordinate local)
        {
            return CreateNamedRootNode($"Collection {local.Collection}", local.CollectionRoot());
        }

        public TreeNode GetSeriesTreeRoot(Coordinate local)
        {
            return CreateNamedRootNode($"Series {local.Series}", local.SeriesRoot());
        }

        public TreeNode GetShelfTreeRoot(Coordinate local)
        {
            return CreateNamedRootNode($"Shelf {local.Shelf}", local.ShelfRoot());
        }

        public TreeNode GetLibraryTreeRoot(Coordinate local)
        {
            return CreateNamedRootNode($"Library {local.Library}", local.LibraryRoot());
        }

        public TreeNode? Find(Coordinate coordinates)
        {
            string test = coordinates.NodeName();
            if (Cache.ContainsKey(test))
            {
                return Cache[test];
            }

            return null;
        }
    }
}