using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Policy;
using System.Windows.Forms;
using Coordinate = Phext.Coordinate;
using PhextConstants = Phext.PhextConstants;

namespace PhextNotepad
{
    public partial class PhextForm : Form
    {
        private static readonly string PHEXT_FILTER = "Phext (*.phext)|*.phext|All files (*.*)|*.*";
        private PhextModel _model = new();
        private static readonly HttpClient _http = new HttpClient();
        private bool _syncing = false;
        private int _applyingTreeView = 0;
        private bool _splitterReady = false;
        private int _treeSplitDistance = 642;

        // Vim Integration
        [DllImport("USER32.DLL")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int X, int Y, int cx, int cy, uint flags);

        // Editor State
        private int _priorLine = 1;
        private int _priorColumn = 1;
        private Coordinate? _checkout = null;
        private PhextConfig _settings = new();
        private Font SCROLL_NODE_FONT = new("Emise", 11);

        public PhextForm(string[] args)
        {
            InitializeComponent();
            AddHopMenuItems();
            AddHopTabs();

            try
            {
                editorSplit.Panel1MinSize = 120;
                editorSplit.Panel2MinSize = 160;
            }
            catch (ArgumentOutOfRangeException)
            {
                // Min sizes are retried once the split has a real width.
            }
            _treeSplitDistance = _settings.TreeSplitDistance;
            ApplySplitterDistance();

            lockToScrollMenuItem.Checked = Control.IsKeyLocked(Keys.Scroll);
            LoadFonts();
            scrollLockUIUpdate();
            if (args.Length > 0)
            {
                var filename = args[0];
                if (File.Exists(filename))
                {
                    _settings.Filename = filename;
                    _settings.Coords = args.Length > 1 ? args[1] : _settings.Coords;
                }
            }

            if (_settings.Filename.Length == 0)
            {
                LoadDefaultPhext();
            }

            if (_settings.Filename.Length > 0 && File.Exists(_settings.Filename))
            {
                LoadFile(_settings.Filename, false);
            }
        }

        private void LoadDefaultPhext()
        {
            _settings.Filename = "";
            var currentAssembly = Assembly.GetExecutingAssembly();
            var stream = currentAssembly.GetManifestResourceStream("PhextNotepad.Baseline.phext");
            if (stream != null)
            {
                var reader = new StreamReader(stream);
                var buffer = reader.ReadToEnd();
                if (buffer != null)
                {
                    LoadData(buffer, true);
                }
            }
        }

        private void aboutToolStripMenuItem_Click(object sender, EventArgs e)
        {
            var version = Assembly.GetExecutingAssembly()?.GetName()?.Version;
            if (version == null)
            {
                version = new Version(0, 0, 5);
            }
            MessageBox.Show($@"Phext Notepad

A reference editor for Plain Hypertext.

Contact me (Will Bickford) at x.com/wbic16 for more info!
", $"Phext Notepad {version.Major}.{version.Minor}.{version.Build}");
        }

        private void textBox_TextChanged(object sender, EventArgs e)
        {
            collectScroll();
        }

        private void collectScroll()
        {
            if (_checkout == null || _checkout.ToString() != _model.Coords.ToString())
            {
                return;
            }
            reloadMenuItem.Enabled = true;
            _model.Phext.setScroll(textBox.Text);
            if (textBox.Text.Length == 0)
            {
                return;
            }
            treeView.BeginUpdate();
            treeView.SuspendLayout();
            var node = getTreeNode(_model.Phext.Coords);
            if (node != null)
            {
                if (textBox.Lines != null && textBox.Lines.Length >= 1)
                {
                    var line = PhextModel.GetScrollSummary(_model.Phext.Coords, textBox.Text);
                    node.Text = _settings.ShowCoordinates ? $"{node.Name}? {line}" : line;
                }
            }
            else
            {
                var parent = getParentTreeNode(_model.Phext.Coords);
                if (parent != null)
                {
                    TreeNode sectionNode;
                    if (parent.Text.StartsWith("Chapter"))
                    {
                        var sectionName = _model.Phext.Coords.SectionRoot().NodeName();
                        sectionNode = parent.Nodes.Add(sectionName, $"Section {_model.Phext.Coords.Section}");
                        _model.Phext.Cache[sectionName] = sectionNode;
                    }
                    else
                    {
                        sectionNode = parent;
                    }

                    var line = PhextModel.GetScrollSummary(_model.Phext.Coords, textBox.Text);
                    var scrollNode = _model.CreateNode(sectionNode, line, _settings.ShowCoordinates);
                    scrollNode.NodeFont = SCROLL_NODE_FONT;
                    treeView.SelectedNode = scrollNode;
                    textBox.SelectionStart = textBox.Text.Length;
                    // Only a structural change needs the tree re-expanded;
                    // this used to run on every keystroke, walking every
                    // node in the tree each time.
                    treeView.ExpandAll();
                }
            }

            treeView.ResumeLayout();
            treeView.EndUpdate();
        }

        private void loadScroll()
        {
            textBox.SuspendLayout();
            _checkout = new Coordinate(_model.Coords);
            textBox.Text = _model.Phext.getScroll();
            String[] test = textBox.Text.Split("\n");
            if (test.Count() < _model.Phext.Line)
            {
                _model.Phext.Line = 1;
                _priorLine = 1;
                _priorColumn = 1;
            }
            phextCoordinate.Enabled = true;
            coordinateLabel.Enabled = true;
            UpdateUI($"Loaded {_settings.Filename}");

            if (treeView.Visible)
            {
                treeView.Enabled = true;
                var id = $"{_model.Coords}";
                var node = treeView.Nodes.Find(id, true);
                if (node != null && node.Length >= 1)
                {
                    treeView.SelectedNode = node[0];
                }
            }

            textBox.ResumeLayout();
        }

        private void openToolStripMenuItem_Click(object sender, EventArgs e)
        {
            OpenNewFile();
        }

        private void OpenNewFile()
        {
            var dialog = new OpenFileDialog
            {
                Filter = PHEXT_FILTER,
                FileName = _settings.Filename
            };
            var result = dialog.ShowDialog();
            if (result == DialogResult.OK)
            {
                LoadFile(dialog.FileName, true);
            }
        }

        // The bundled faces (Fonts\Emise.ttf, Fonts\Love.ttf, and
        // Fonts\Penny-v7s.ttf beside the executable) are loaded as
        // private fonts so they render without a system install. A
        // user-chosen Font name still wins:
        // the private collection is only consulted when it carries the
        // requested face.
        private static readonly PrivateFontCollection BundledFonts = new();
        private static bool _bundledFontsTried = false;

        private static void LoadBundledFonts()
        {
            if (_bundledFontsTried) return;
            _bundledFontsTried = true;
            try
            {
                foreach (var file in new[] { "Emise.ttf", "Love.ttf", "Penny-v7s.ttf" })
                {
                    var path = Path.Combine(AppContext.BaseDirectory, "Fonts", file);
                    if (File.Exists(path))
                    {
                        BundledFonts.AddFontFile(path);
                    }
                }
            }
            catch (Exception)
            {
                // A missing or unreadable bundled font must never break the
                // editor; LoadFonts falls back to the named system font.
            }
        }

        private void LoadFonts()
        {
            try
            {
                LoadBundledFonts();
                FontFamily? family = null;
                foreach (var candidate in BundledFonts.Families)
                {
                    if (string.Equals(candidate.Name, _settings.Font, StringComparison.OrdinalIgnoreCase))
                    {
                        family = candidate;
                        break;
                    }
                }
                SCROLL_NODE_FONT = family != null
                    ? new Font(family, _settings.FontSize)
                    : new Font(_settings.Font, _settings.FontSize);
                textBox.Font = SCROLL_NODE_FONT;
                treeView.Font = SCROLL_NODE_FONT;
            }
            catch (Exception)
            {
                _settings.LastError = "Invalid Font Settings";
            }
        }

        private void RefreshSettings()
        {
            _settings.Reload();
            LoadFonts();
            _treeSplitDistance = _settings.TreeSplitDistance;
            SetTreeViewEnabled(_settings.TreeView);
            textBox.WordWrap = _settings.WordWrap;
            textBox.ZoomFactor = _settings.ZoomFactor;
            var menu = CreateRecentFilesMenu(_settings.RecentFile);
            recentToolStripMenuItem.DropDownItems.Clear();
            recentToolStripMenuItem.DropDownItems.AddRange(menu);
            showCoordinatesToolStripMenuItem.Checked = _settings.ShowCoordinates;
            SetEditorTheme();

            if (!File.Exists(_settings.IniFilePath))
            {
                _settings.Save();
            }
        }
        private ToolStripMenuItem[] CreateRecentFilesMenu(SortedDictionary<int, string> files)
        {
            var items = new List<ToolStripMenuItem>();
            var i = 0;
            var used = new HashSet<string>();
            foreach (var key in files.Keys.OrderByDescending(q => q))
            {
                var filename = files[key];
                if (used.Contains(filename)) { continue; }
                used.Add(filename);
                if (!File.Exists(filename))
                {
                    continue;
                }
                var next = new ToolStripMenuItem
                {
                    Name = $"RecentMenuItem{++i}",
                    Text = filename
                };
                next.Click += new EventHandler(MenuItemClickHandler);
                items.Add(next);
            }

            return items.ToArray();
        }

        public void MenuItemClickHandler(object? sender, EventArgs e)
        {
            if (sender != null)
            {
                ToolStripMenuItem clickedItem = (ToolStripMenuItem)sender;
                LoadFile(clickedItem.Text, true);
            }
        }

        private void LoadFile(string? filename, bool resetView)
        {
            if (filename == null) { return; }
            RefreshSettings();
            if (File.Exists(filename))
            {
                _checkout = null;
                var data = File.ReadAllText(filename);
                _settings.Filename = filename;
                syncRemoteFromFilename(filename);
                LoadData(data, resetView);
                UpdateUI($"{filename}");
            }
            else
            {
                UpdateUI($"!{filename}");
            }
        }

        public static string FormatNumber(int num)
        {
            if (num >= 100000)
                return FormatNumber(num / 1000) + "K";

            if (num >= 10000)
                return (num / 1000D).ToString("0.#") + "K";

            return num.ToString("#,0");
        }

        private async void LoadData(string data, bool resetView, bool resetPhext = true)
        {
            treeView.SuspendLayout();
            treeView.BeginUpdate();
            if (resetPhext)
            {
                treeView.Nodes.Clear();
            }
            _model.Load(data, _settings.ShowCoordinates, treeView, resetPhext);
            RefreshHopTabs();
            if (_model.PendingScrolls.Count() > 0 && _syncing)
            {
                var list = _model.PendingScrolls.ToList();
                foreach (var (key, value) in list)
                {
                    string syncKey = new(key.ToString());
                    string syncValue = new(value);
                    await pushScroll(syncKey, syncValue);
                }
            }
            treeView.ExpandAll();
            treeView.EndUpdate();
            treeView.ResumeLayout();
            if (resetView)
            {
                jumpToOrigin();
            }
            else
            {
                coordinateJump(_settings.Coords, false);
            }
        }

        private void jumpToOrigin()
        {
            _model.Coords.Reset();
            coordinateJump(_settings.Coords, false);
        }

        private void newToolStripMenuItem_Click(object sender, EventArgs e)
        {
            _settings.Filename = "";
            _model.Phext.Coords.Reset();
            _settings.Coords = _model.Address();
            LoadData("", true);
        }

        private void exitToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SyncEditorState();
            Close();
        }

        private void saveToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SaveCurrentFile(false, true);
        }

        private void SaveCurrentFile(bool chooseFile, bool reload)
        {
            if (chooseFile || _settings.Filename.Length == 0)
            {
                if (!ChooseSaveFilename())
                {
                    return;
                }
            }

            collectScroll();
            var serialized = _model.Serialize();
            File.WriteAllText(_settings.Filename, serialized);

            _settings.Coords = _model.Address();
            if (!_settings.Filename.EndsWith("PhextNotepad\\Phext.ini"))
            {
                _settings.Save();
            }
            if (reload)
            {
                LoadFile(_settings.Filename, false);
            }
            UpdateUI($"Saved {_settings.Filename}");
        }

        private void textBox_SelectionChanged(object sender, EventArgs e)
        {
            _model.Phext.Line = 1;
            var total = 0;
            var offset = textBox.SelectionStart;
            var index = offset + textBox.SelectionLength - 1;
            if (index > -1 && index < textBox.Text.Length && textBox.Text[index] == '\n' && textBox.SelectionLength > 0)
            {
                --textBox.SelectionLength;
            }
            foreach (var line in textBox.Lines)
            {
                var delta = line.Length + 1;
                if ((total + delta) <= offset)
                {
                    total += delta;
                    ++_model.Phext.Line;
                    _model.Phext.Column = 1;
                }
                else
                {
                    _model.Phext.Column = offset - total + 1;
                    break;
                }
            }
            UpdateUI();
        }

        // ---- Time hops ---------------------------------------------------------------
        private void SwitchHopView(int hop)
        {
            if (!_model.IsChain || hop == _model.CurrentHop || hop < 1 || hop > _model.HopCount)
            {
                return;
            }
            treeView.SuspendLayout();
            treeView.BeginUpdate();
            _model.SwitchHop(hop, _settings.ShowCoordinates, treeView);
            treeView.ExpandAll();
            treeView.EndUpdate();
            treeView.ResumeLayout();
            _checkout = null;
            _model.Coords.Reset();
            loadScroll();
            _checkout = new Coordinate(_model.Coords);
            RefreshHopTabs();
            UpdateUI($"Hop {_model.CurrentHop} of {_model.HopCount}");
        }

        private void StepHop(int delta)
        {
            if (!_model.IsChain) { return; }
            collectScroll();
            var target = Math.Clamp(_model.CurrentHop + delta, 1, _model.HopCount);
            SwitchHopView(target);
        }

        // One tab per time hop, above the editor: click a tab to shift the aperture.
        private readonly TabControl hopTabs = new()
        {
            Dock = DockStyle.Top,
            Visible = false,
            TabStop = false,
            Name = "hopTabs",
        };
        private bool _hopTabsUpdating = false;

        private void AddHopTabs()
        {
            // ItemSize is not measured until the control has a handle, so size the
            // strip from the real tab rectangle once it exists (and on DPI/font change).
            SizeHopTabs();
            hopTabs.HandleCreated += (_, _) => SizeHopTabs();
            hopTabs.FontChanged += (_, _) => SizeHopTabs();
            hopTabs.DpiChangedAfterParent += (_, _) => SizeHopTabs();
            hopTabs.SelectedIndexChanged += (_, _) =>
            {
                if (_hopTabsUpdating || hopTabs.SelectedIndex < 0) { return; }
                collectScroll();
                SwitchHopView(hopTabs.SelectedIndex + 1);
            };
            var parent = editorSplit.Parent ?? this;
            parent.Controls.Add(hopTabs);
            // Docking runs from the highest child index down: place the tabs just
            // behind the fill-docked split so they dock above it, below the menu.
            parent.Controls.SetChildIndex(hopTabs, parent.Controls.GetChildIndex(editorSplit) + 1);
        }

        private void SizeHopTabs()
        {
            var height = hopTabs.Font.Height + 12;
            if (hopTabs.IsHandleCreated && hopTabs.TabPages.Count > 0)
            {
                var tab = hopTabs.GetTabRect(0);
                if (tab.Height > 0)
                {
                    height = tab.Bottom + 3;
                }
            }
            if (hopTabs.Height != height)
            {
                hopTabs.Height = height;
            }
        }

        /// <summary>Rebuilds the hop tabs after a load, and selects the open hop.</summary>
        private void RefreshHopTabs()
        {
            _hopTabsUpdating = true;
            try
            {
                hopTabs.SuspendLayout();
                if (hopTabs.TabPages.Count != _model.HopCount)
                {
                    hopTabs.TabPages.Clear();
                    for (int hop = 1; hop <= _model.HopCount; ++hop)
                    {
                        hopTabs.TabPages.Add($"hop{hop}", $"${hop}");
                    }
                }
                hopTabs.Visible = _model.IsChain;
                SizeHopTabs();
                if (_model.CurrentHop >= 1 && _model.CurrentHop <= hopTabs.TabPages.Count)
                {
                    hopTabs.SelectedIndex = _model.CurrentHop - 1;
                }
                hopTabs.ResumeLayout();
            }
            finally
            {
                _hopTabsUpdating = false;
            }
        }

        private void AddHopMenuItems()
        {
            var next = new ToolStripMenuItem("Next &Hop", null, (_, _) => StepHop(1))
            {
                ShortcutKeys = Keys.Control | Keys.Shift | Keys.PageDown
            };
            var prev = new ToolStripMenuItem("Pre&vious Hop", null, (_, _) => StepHop(-1))
            {
                ShortcutKeys = Keys.Control | Keys.Shift | Keys.PageUp
            };
            viewToolStripMenuItem.DropDownItems.Add(new ToolStripSeparator());
            viewToolStripMenuItem.DropDownItems.Add(prev);
            viewToolStripMenuItem.DropDownItems.Add(next);
        }

        /// <summary>SQ addresses a single phext. On a chain, say which hop is meant before talking to it.</summary>
        private bool ConfirmRemoteOnChain()
        {
            if (!_model.IsChain) { return true; }
            var answer = MessageBox.Show(
                $"This file is a chain of {_model.HopCount} time hops, and SQ addresses a single phext. " +
                $"Only hop {_model.CurrentHop} at {_model.Coords} will be used. Continue?",
                "Time hops", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            return answer == DialogResult.Yes;
        }

        private void UpdateUI(string action = "")
        {
            phextCoordinate.Text = _model.Address();

            textBox.Enabled = _checkout != null;

            status.Text = (_model.IsChain ? $"Hop {_model.CurrentHop} of {_model.HopCount} / " : "") + _model.Phext.EditorSummary(action);
            wordCountLabel.Text = $"Bytes: {_model.ByteCount}, Words (Total): {FormatNumber(_model.WordCount)}, Words (Page): {FormatNumber(_model.ScrollWordCount)}";
        }

        private bool ChooseSaveFilename()
        {
            var saver = new SaveFileDialog
            {
                Filter = PHEXT_FILTER,
                FileName = _settings.Filename
            };
            var result = saver.ShowDialog();
            if (result == DialogResult.OK)
            {
                _settings.Filename = saver.FileName;
                return true;
            }

            return false;
        }

        private void textBox_KeyUp(object sender, KeyEventArgs e)
        {
            Coordinate delta = new();
            delta.Library = 0;
            delta.Shelf = 0;
            delta.Series = 0;
            delta.Collection = 0;
            delta.Volume = 0;
            delta.Book = 0;
            delta.Chapter = 0;
            delta.Section = 0;
            delta.Scroll = 0;

            HandleHotkeys(sender, e);
            if (e.Handled)
            {
                return;
            }

            if (treeView.Visible == false)
            {
                // Scroll Lock
                // Do not allow dimension shifts when the treeView is invisible
                return;
            }

            // Library Shifts
            if (!e.Shift && e.KeyCode == Keys.F10)
            {
                delta.Library = 1;
                e.Handled = true;
            }
            if (e.Shift && e.KeyCode == Keys.F10)
            {
                delta.Library = -1;
                e.Handled = true;
            }

            // Shelf Shifts
            if (!e.Shift && e.KeyCode == Keys.F9)
            {
                delta.Shelf = 1;
                e.Handled = true;
            }
            if (e.Shift && e.KeyCode == Keys.F9)
            {
                delta.Shelf = -1;
                e.Handled = true;
            }

            // Series Shifts
            if (!e.Shift && e.KeyCode == Keys.F8)
            {
                delta.Series = 1;
                e.Handled = true;
            }
            if (e.Shift && e.KeyCode == Keys.F8)
            {
                delta.Series = -1;
                e.Handled = true;
            }

            // Collection Shifts
            if (!e.Shift && e.KeyCode == Keys.F7)
            {
                delta.Collection = 1;
                e.Handled = true;
            }
            if (e.Shift && e.KeyCode == Keys.F7)
            {
                delta.Collection = -1;
                e.Handled = true;
            }

            // Volume Shifts
            if (!e.Shift && e.KeyCode == Keys.F6)
            {
                delta.Volume = 1;
                e.Handled = true;
            }
            if (e.Shift && e.KeyCode == Keys.F6)
            {
                delta.Volume = -1;
                e.Handled = true;
            }

            // Book Shifts
            if (!e.Shift && e.KeyCode == Keys.F5)
            {
                delta.Book = 1;
                e.Handled = true;
            }
            if (e.Shift && e.KeyCode == Keys.F5)
            {
                delta.Book = -1;
                e.Handled = true;
            }

            // Chapter Shifts
            if (!e.Shift && e.KeyCode == Keys.F4)
            {
                delta.Chapter = 1;
                e.Handled = true;
            }
            if (e.Shift && e.KeyCode == Keys.F4)
            {
                delta.Chapter = -1;
                e.Handled = true;
            }
            if (e.Control && e.KeyCode == Keys.PageDown)
            {
                delta.Chapter = 1;
                e.Handled = true;
            }
            if (e.Control && e.KeyCode == Keys.PageUp)
            {
                delta.Chapter = -1;
                e.Handled = true;
            }

            // Section Shifts
            if (!e.Shift && e.KeyCode == Keys.F3)
            {
                delta.Section = 1;
                e.Handled = true;
            }
            if (e.Shift && e.KeyCode == Keys.F3)
            {
                delta.Section = -1;
                e.Handled = true;
            }
            if (e.Shift && e.KeyCode == Keys.PageDown)
            {
                delta.Section = 1;
                e.Handled = true;
            }
            if (e.Shift && e.KeyCode == Keys.PageUp)
            {
                delta.Section = -1;
                e.Handled = true;
            }

            // Scroll Shifts
            if (!e.Shift && e.KeyCode == Keys.F2)
            {
                delta.Scroll = 1;
                e.Handled = true;
            }
            if (e.Shift && e.KeyCode == Keys.F2)
            {
                delta.Scroll = -1;
                e.Handled = true;
            }
            if (e.Alt && e.KeyCode == Keys.PageDown)
            {
                delta.Scroll = 1;
                e.Handled = true;
            }
            if (e.Alt && e.KeyCode == Keys.PageUp)
            {
                delta.Scroll = -1;
                e.Handled = true;
            }

            if (delta.HasDelta())
            {
                collectScroll();
                _model.Phext.processDelta(delta);
                loadScroll();
            }
        }

        private void textBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (_priorLine != _model.Phext.Line)
            {
                _priorLine = _model.Phext.Line;
            }
            if (_priorColumn != _model.Phext.Column)
            {
                _priorColumn = _model.Phext.Column;
            }

            // Ctrl-V: Paste plain-text only
            if (e.Control && e.KeyCode == Keys.V)
            {
                textBox.SelectedText = Clipboard.GetText();
                e.Handled = true;
                return;
            }
        }

        private bool TryGetPhextCoordinate(out Coordinate result)
        {
            return EditorCoordinates.TryParseHopAddress(phextCoordinate.Text, out _, out result);
        }

        private Coordinate GetPhextCoordinate()
        {
            if (TryGetPhextCoordinate(out var result))
            {
                return result;
            }
            return _model.Phext.Coords;
        }

        private void jumpButton_Click(object sender, EventArgs e)
        {
            collectScroll();

            if (EditorCoordinates.TryParseHopAddress(phextCoordinate.Text, out var hop, out _) && hop > 0)
            {
                SwitchHopView(hop);
            }
            if (TryGetPhextCoordinate(out var next))
            {
                _model.Phext.Coords = next;
                loadScroll();
            }
        }

        private TreeNode? getTreeNode(Coordinate coordinates)
        {
            return _model.Find(coordinates);
        }

        private TreeNode? getParentTreeNode(Coordinate coords)
        {
            if (coords.Chapter == 0 || coords.Section == 0)
            {
                return null;
            }

            var section = _model.Find(coords.SectionRoot());
            if (section != null)
            {
                return section;
            }

            return _model.Find(coords.ChapterRoot());
        }

        // pre: the UI always shows the selected node...
        private void deleteNode(string coordinates, bool requestConfirmation = true)
        {
            if (!coordinates.Contains('-'))
            {
                return;
            }
            if (!EditorCoordinates.TryParseAddress(coordinates, out var test) || !test.IsAddressable())
            {
                return;
            }
            _checkout = test;
            _model.Phext.Coords = test;
            UpdateUI("Delete");
            var node = getTreeNode(_model.Phext.Coords);
            if (node == null) { return; }
            if (requestConfirmation)
            {
                var count = 1 + node.GetNodeCount(true);
                if (count > 1)
                {
                    var confirm = MessageBox.Show($"Are you sure you want to delete {count} nodes?", "Node Delete Confirmation", MessageBoxButtons.YesNo);
                    if (confirm == DialogResult.No)
                    {
                        return;
                    }
                }
            }

            textBox.Text = "";
            collectScroll();

            var deleteList = new List<string>();
            foreach (TreeNode child in node.Nodes)
            {
                deleteList.Add(child.Name);
            }
            foreach (var childCoordinates in deleteList)
            {
                deleteNode(childCoordinates, false);
            }
            node.Remove();
        }

        private void coordinateJump(string coordinates, bool storeFirst)
        {
            if (_checkout?.ToString() == coordinates)
            {
                return;
            }
            if (storeFirst)
            {
                _checkout = new Coordinate(_model.Coords);
                collectScroll();
            }
            if (!EditorCoordinates.TryParseHopAddress(coordinates, out var hop, out var test) || !test.IsAddressable())
            {
                return;
            }
            if (hop > 0)
            {
                SwitchHopView(hop);
            }
            _model.Coords = test.Clamp();
            phextCoordinate.Text = _model.Address();
            loadScroll();
            _checkout = new Coordinate(_model.Coords);
        }

        private void SyncEditorState()
        {
            SaveCurrentFile(false, false);
            _settings.Coords = _model.Address();
            _settings.ZoomFactor = textBox.ZoomFactor;
            _settings.WordWrap = textBox.WordWrap;
            if (!editorSplit.Panel1Collapsed)
            {
                RememberSplitterDistance();
            }
            _settings.TreeView = !editorSplit.Panel1Collapsed;
            _settings.TreeSplitDistance = _treeSplitDistance;
            _settings.Theme = darkModeMenuItem.Checked ? "Dark" : "Light";
            _settings.Save();
        }

        private void PhextForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            SyncEditorState();
        }

        private void preferencesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            LoadFile(_settings.IniFilePath, true);
        }

        private void defaultPhextToolStripMenuItem_Click(object sender, EventArgs e)
        {
            LoadDefaultPhext();
        }

        private void saveAsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SaveCurrentFile(true, false);
        }

        private void HandleHotkeys(object sender, KeyEventArgs e)
        {
            // Ctrl-Shift-S: Save As File
            if (e.Control && e.Shift && e.KeyCode == Keys.S)
            {
                ChooseSaveFilename();
                SaveCurrentFile(false, true);
                e.Handled = true;
                return;
            }
            // Ctrl-S: Save File
            if (e.Control && e.KeyCode == Keys.S)
            {
                SaveCurrentFile(false, true);
                e.Handled = true;
                return;
            }
            // Ctrl-O: Open File
            if (e.Control && e.KeyCode == Keys.O)
            {
                OpenNewFile();
                e.Handled = true;
                return;
            }
            // Ctrl-N: New File
            if (e.Control && e.KeyCode == Keys.N)
            {
                newToolStripMenuItem_Click(sender, e);
                e.Handled = true;
                return;
            }
            // Ctrl-,: Preferences
            if (e.Control && e.KeyCode == Keys.Oemcomma)
            {
                preferencesToolStripMenuItem_Click(sender, e);
                e.Handled = true;
                return;
            }
            // Ctrl-/: Reload
            if (e.Control && e.KeyCode == Keys.OemQuestion)
            {
                reloadMenuItem_Click(sender, e);
                e.Handled = true;
                return;
            }
            // Scroll Lock
            if (e.KeyCode == Keys.Scroll)
            {
                lockToScrollMenuItem.Checked = Control.IsKeyLocked(Keys.Scroll);
                e.Handled = true;
                return;
            }
        }

        private void treeView_KeyUp(object sender, KeyEventArgs e)
        {
            HandleHotkeys(sender, e);

            if (e.KeyCode == Keys.Delete ||
                e.KeyCode == Keys.Back)
            {
                var key = treeView?.SelectedNode?.Name;
                if (key != null && key.Length > 0)
                {
                    deleteNode(key);
                }
            }
        }

        private short GetSubCoordinate(char breakType)
        {
            var parts = phextCoordinate.Text.Split('/');
            if (parts.Length != 3)
            {
                return 1;
            }

            int primary = -1;
            if (breakType == PhextConstants.LIBRARY_BREAK ||
                breakType == PhextConstants.SHELF_BREAK ||
                breakType == PhextConstants.SERIES_BREAK)
            {
                primary = 0;
            }
            if (breakType == PhextConstants.COLLECTION_BREAK ||
                breakType == PhextConstants.VOLUME_BREAK ||
                breakType == PhextConstants.BOOK_BREAK)
            {
                primary = 1;
            }
            if (breakType == PhextConstants.CHAPTER_BREAK ||
                breakType == PhextConstants.SECTION_BREAK ||
                breakType == PhextConstants.SCROLL_BREAK)
            {
                primary = 2;
            }

            if (primary == -1)
            {
                return 1;
            }

            var subparts = parts[primary].Split('.');
            if (subparts.Length != 3)
            {
                return 1;
            }

            int subindex = -1;
            if (breakType == PhextConstants.LIBRARY_BREAK ||
                breakType == PhextConstants.COLLECTION_BREAK ||
                breakType == PhextConstants.CHAPTER_BREAK)
            {
                subindex = 0;
            }
            if (breakType == PhextConstants.SHELF_BREAK ||
                breakType == PhextConstants.VOLUME_BREAK ||
                breakType == PhextConstants.SECTION_BREAK)
            {
                subindex = 1;
            }
            if (breakType == PhextConstants.SERIES_BREAK ||
                breakType == PhextConstants.BOOK_BREAK ||
                breakType == PhextConstants.SCROLL_BREAK)
            {
                subindex = 2;
            }
            if (subindex == -1)
            {
                return 1;
            }

            return short.Parse(subparts[subindex]);
        }

        private string RebuildCoordinate(char breakType, short value)
        {
            Coordinate parts = GetPhextCoordinate();

            switch (breakType)
            {
                case PhextConstants.LIBRARY_BREAK:
                    parts.Library = value;
                    break;
                case PhextConstants.SHELF_BREAK:
                    parts.Shelf = value;
                    break;
                case PhextConstants.SERIES_BREAK:
                    parts.Series = value;
                    break;
                case PhextConstants.COLLECTION_BREAK:
                    parts.Collection = value;
                    break;
                case PhextConstants.VOLUME_BREAK:
                    parts.Volume = value;
                    break;
                case PhextConstants.BOOK_BREAK:
                    parts.Book = value;
                    break;
                case PhextConstants.CHAPTER_BREAK:
                    parts.Chapter = value;
                    break;
                case PhextConstants.SECTION_BREAK:
                    parts.Section = value;
                    break;
                case PhextConstants.SCROLL_BREAK:
                    parts.Scroll = value;
                    break;
            }

            return _model.Address(parts);
        }

        private void BumpCoordinate(char breakType, short amount)
        {
            short value = (short)(GetSubCoordinate(breakType) + amount);
            if (value < 1) { value = 1; }
            if (value > 999) { value = 999; }
            phextCoordinate.Text = RebuildCoordinate(breakType, value);
        }

        private void UpDownHandler(char breakType, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up)
            {
                BumpCoordinate(breakType, -1);
            }
            if (e.KeyCode == Keys.Down)
            {
                BumpCoordinate(breakType, 1);
            }
        }

        private void treeView_AfterSelect(object sender, TreeViewEventArgs e)
        {
            var coordinates = treeView?.SelectedNode?.Name;
            if (coordinates == null || coordinates.Length == 0)
            {
                return;
            }
            coordinateJump(coordinates, true);
        }

        private void wordWrapToolStripMenuItem_Click(object sender, EventArgs e)
        {
            textBox.WordWrap = wordWrapToolStripMenuItem.Checked;
            _settings.WordWrap = textBox.WordWrap;
        }

        private void SetEditorTheme()
        {
            bool mode = _settings.DarkMode;
            treeView.BackColor = mode ? _settings.Color1 : _settings.Color2;
            treeView.ForeColor = mode ? _settings.Color2 : _settings.Color1;
            textBox.BackColor = mode ? _settings.Color1 : _settings.Color2;
            textBox.ForeColor = mode ? _settings.Color2 : _settings.Color1;
            BackColor = mode ? _settings.Color3 : _settings.Color4;
            menuStrip.BackColor = BackColor;
            fileToolStripMenuItem.BackColor = BackColor;
        }

        private void darkModeMenuItem_Click(object sender, EventArgs e)
        {
            _settings.Theme = darkModeMenuItem.Checked ? "Dark" : "Light";
            _settings.Save();
            SetEditorTheme();
        }
        private void lockToScrollMenuItem_CheckedChanged(object sender, EventArgs e)
        {
            scrollLockUIUpdate();
        }

        private void scrollLockUIUpdate()
        {
            bool show = !lockToScrollMenuItem.Checked;
            if (!show)
            {
                RememberSplitterDistance();
            }
            SetTreeViewEnabled(show);
        }

        private void SetTreeViewEnabled(bool show)
        {
            // Collapse and restore both raise SplitterMoved. Hold the guard across
            // the whole change so that event cannot replace the saved distance.
            _applyingTreeView++;
            try
            {
                if (show)
                {
                    editorSplit.Panel1Collapsed = false;
                    treeView.Visible = true;
                    treeView.Enabled = true;
                    ApplySplitterDistance();
                }
                else
                {
                    treeView.Enabled = false;
                    editorSplit.Panel1Collapsed = true;
                    treeView.Visible = false;
                }
                _settings.TreeView = show;

                if (showTreeViewToolStripMenuItem.Checked != show)
                {
                    showTreeViewToolStripMenuItem.Checked = show;
                }
            }
            finally
            {
                _applyingTreeView--;
            }
        }

        private void RememberSplitterDistance()
        {
            // Before the first show, SplitterDistance is still the designer default.
            // Keep the value loaded from settings until the user actually moves it.
            if (!_splitterReady || editorSplit.Panel1Collapsed || editorSplit.Width <= 0)
            {
                return;
            }
            _treeSplitDistance = editorSplit.SplitterDistance;
        }

        private void ApplySplitterDistance()
        {
            if (editorSplit.Width <= editorSplit.SplitterWidth)
            {
                return;
            }
            try
            {
                if (editorSplit.Panel1MinSize < 120)
                {
                    editorSplit.Panel1MinSize = 120;
                }
                if (editorSplit.Panel2MinSize < 160)
                {
                    editorSplit.Panel2MinSize = 160;
                }
            }
            catch (ArgumentOutOfRangeException)
            {
                return;
            }
            catch (InvalidOperationException)
            {
                return;
            }
            if (editorSplit.Panel1Collapsed)
            {
                return;
            }
            int available = editorSplit.Width - editorSplit.SplitterWidth;
            int min = editorSplit.Panel1MinSize;
            int max = available - editorSplit.Panel2MinSize;
            if (max < min)
            {
                return;
            }
            int distance = _treeSplitDistance;
            if (distance < min)
            {
                distance = min;
            }
            if (distance > max)
            {
                distance = max;
            }
            if (editorSplit.SplitterDistance == distance)
            {
                return;
            }
            _applyingTreeView++;
            try
            {
                editorSplit.SplitterDistance = distance;
            }
            catch (InvalidOperationException)
            {
                // The split container is not wide enough yet; OnShown retries.
            }
            finally
            {
                _applyingTreeView--;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplySplitterDistance();
            _splitterReady = true;
        }

        private void editorSplit_SplitterMoved(object sender, SplitterEventArgs e)
        {
            if (_applyingTreeView > 0 || !_splitterReady || editorSplit.Panel1Collapsed)
            {
                return;
            }
            RememberSplitterDistance();
            _settings.TreeSplitDistance = _treeSplitDistance;
        }

        private void reloadMenuItem_Click(object sender, EventArgs e)
        {
            LoadFile(_settings.Filename, false);
            reloadMenuItem.Enabled = false;
        }

        private void treeView_DoubleClick(object sender, EventArgs e)
        {
            textBox.Focus();
            textBox.SelectionStart = textBox.Text.Length;
        }

        private void showCoordinatesToolStripMenuItem_CheckedChanged(object sender, EventArgs e)
        {
            _settings.ShowCoordinates = showCoordinatesToolStripMenuItem.Checked;
            _settings.Save();
            LoadFile(_settings.Filename, false);
        }

        private void phextCoordinate_TextChanged(object sender, EventArgs e)
        {
            var prior = _model.Phext.Coords;
            if (TryGetPhextCoordinate(out var test) && prior.ToString() != test.ToString())
            {
                jumpButton_Click(sender, e);
            }
        }

        private string computePhextHierarchicalChecksum()
        {
            return _model.getHierarchicalChecksum();
        }
        private string composeRemoteUrl(string action, string coordinate, string content = "")
        {
            // http://127.0.0.1:1337/api/v2/select?p=choose-your-own-adventure&c=1.1.1/1.1.1/1.1.2
            // http://127.0.0.1:1337/api/v2/update?p=choose-your-own-adventure&c=1.1.1/1.1.1/1.1.2&s=content
            var endpoint = sqHost.Text;
            var phext = Uri.EscapeDataString(sqPhext.Text);
            var url = $"{endpoint}/{action}?p={phext}&c={coordinate}";
            if (content.Length > 0)
            {
                url += $"&s={Uri.EscapeDataString(content)}";
            }
            return url;
        }

        private void applyApiKey(HttpRequestMessage request)
        {
            var key = sqApiKey.Text.Trim();
            if (key.Length > 0)
            {
                request.Headers.Add("X-SQ-API-Key", key);
            }
        }

        private async Task<string> remoteGet(string url)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            applyApiKey(request);
            var response = await _http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync();
        }

        private async Task<HttpResponseMessage> remotePost(string url, string body, string mediaType = "application/phext")
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url);
            applyApiKey(request);
            request.Content = new StringContent(body, System.Text.Encoding.UTF8, mediaType);
            return await _http.SendAsync(request);
        }

        private void syncFilenameFromRemote()
        {
            var phextName = sqPhext.Text.Trim();
            if (phextName.Length == 0) { return; }

            // If we have a current local file, update it to match the remote phext name
            var dir = _settings.Filename.Length > 0
                ? Path.GetDirectoryName(_settings.Filename) ?? ""
                : "";
            var newFilename = phextName.EndsWith(".phext") ? phextName : $"{phextName}.phext";
            if (dir.Length > 0)
            {
                newFilename = Path.Combine(dir, newFilename);
            }
            _settings.Filename = newFilename;
        }

        private void syncRemoteFromFilename(string filename)
        {
            if (filename == null || filename.Length == 0) { return; }
            var stem = Path.GetFileNameWithoutExtension(filename);
            if (stem.Length > 0)
            {
                sqPhext.Text = stem;
            }
        }

        private async void pullButton_Click(object sender, EventArgs e)
        {
            try
            {
                if (!ConfirmRemoteOnChain()) { return; }
                var coordinate = _model.Coords.ToString();
                var url = composeRemoteUrl("select", coordinate);
                if (url != null && url.Length > 0)
                {
                    UpdateUI("Pulling...");
                    var content = await remoteGet(url);
                    textBox.Text = content;
                    SyncEditorState();
                    syncFilenameFromRemote();
                    UpdateUI("Pull OK");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error pulling from remote: {ex.Message}", "Pull Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                UpdateUI("Pull Failure");
            }
        }

        private async void pushButton_Click(object sender, EventArgs e)
        {
            try
            {
                UpdateUI("Pushing...");
                if (!ConfirmRemoteOnChain()) { return; }
                var coordinate = _model.Coords.ToString();
                var worked = await pushScroll(coordinate, textBox.Text);
                if (worked)
                {
                    UpdateUI("Push OK");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error pushing to remote: {ex.Message}", "Push Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                UpdateUI("Push Failure");
            }
        }

        private async Task<bool> pushScroll(string coordinate, string scroll)
        {
            try
            {
                var url = composeRemoteUrl("update", coordinate);
                if (url != null && url.Length > 0)
                {
                    var ignored = await remotePost(url, scroll);
                    return true;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error pushing to remote: {ex.Message}", "Push Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return false;
        }

        private async void syncButton_Click(object sender, EventArgs e)
        {
            try
            {
                var hash = computePhextHierarchicalChecksum();
                if (!ConfirmRemoteOnChain()) { return; }
                var coordinate = _model.Coords.ToString();
                var url = composeRemoteUrl("delta", coordinate);
                if (url != null && url.Length > 0)
                {
                    UpdateUI("Syncing...");
                    _syncing = true;
                    var handle = await remotePost(url, hash);
                    var response = await handle.Content.ReadAsStringAsync();
                    LoadData(response, true, false);
                    _syncing = false;

                    // Hack to re-render the treeView
                    SaveCurrentFile(false, true);
                    syncFilenameFromRemote();
                    UpdateUI("Sync OK");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error pulling from remote: {ex.Message}", "Pull Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                UpdateUI("Sync Failure");
            }
        }

        private void labelApiKey_Click(object sender, EventArgs e)
        {
            MessageBox.Show("The API key is used to authenticate with the SQ API for remote synchronization. It should be kept secret and only shared with trusted parties. To generate an API key, use the 'Generate API Key' button in the SQ application. Once generated, copy the API key and paste it into this field to enable authenticated requests to the SQ API.", "API Key Information", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void showTreeViewToolStripMenuItem_CheckedChanged(object sender, EventArgs e)
        {
            if (_applyingTreeView > 0)
            {
                return;
            }

            if (!showTreeViewToolStripMenuItem.Checked)
            {
                RememberSplitterDistance();
            }
            SetTreeViewEnabled(showTreeViewToolStripMenuItem.Checked);
            _settings.TreeSplitDistance = _treeSplitDistance;
            _settings.Save();
        }
    }
}