//! Phext Notepad window.
//!
//! FLTK draws the tree, the editor, and the native open/save dialogs. The
//! phext itself stays in `phext-notepad-core` (libphext for the bytes). No
//! web view and no extra crates.

#![cfg_attr(target_os = "windows", windows_subsystem = "windows")]

use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;

use fltk::enums::{Align, Color, Event, Font, FrameType, Key, Shortcut};
use fltk::prelude::*;
use fltk::{app, button, dialog, frame, input, menu, text, tree, window};
use phext_notepad_core::sync::{
    pull_all, pull_scroll, push_all, DesktopSso, EditClient, LoopbackCatch, SessionInfo,
    StoredSession, SyncBook, SyncReport,
};
use phext_notepad_core::zoom::OutlineNode;
use phext_notepad_core::{parse_coordinate, Document, Prefs, Theme, ZoomLevel};

const MENU_H: i32 = 28;
const COORD_H: i32 = 100;
const STEP_H: i32 = 32;
const STATUS_H: i32 = 24;
const GRIP: i32 = 6;

const LEVELS: [ZoomLevel; 3] = [ZoomLevel::Outer, ZoomLevel::Middle, ZoomLevel::Inner];
const ARM_RGB: [(u8, u8, u8); 3] = [(0, 168, 176), (196, 64, 168), (36, 150, 72)];
/// Emise — the bundled text face: Will's handwriting (Willbot) redrawn as a
/// designed monospace, a Will–Emise collaboration. It ships inside the
/// binary so the default editor font needs no system install.
/// `Font::load_font` registers the file with FLTK for this process only.
static EMISE_TTF: &[u8] = include_bytes!("../assets/Emise.ttf");

/// Love — the bundled brush face (love.ttf, Phext, Inc.): the
/// handwriting programme's display hand, with GPOS kerning and
/// whole-word GSUB ligatures. Ships inside the binary exactly as
/// Emise does, so the face needs no system install; font=Love
/// selects it.
static LOVE_TTF: &[u8] = include_bytes!("../assets/Love.ttf");

/// Penny — the bundled hand face (Penny V7S, Phext, Inc.): the
/// handwriting programme's current hand (v7.100 spacing pass).
/// Ships inside the binary exactly as Emise and Love do, so the
/// face needs no system install; font=Penny selects it. Penny is
/// proportional — it joins purely as a selectable face; the
/// default stays the fixed-advance Emise.
static PENNY_TTF: &[u8] = include_bytes!("../assets/Penny-v7s.ttf");

fn bundled_emise() -> Option<String> {
    stage_bundled("Emise.ttf", EMISE_TTF)
}

fn bundled_love() -> Option<String> {
    stage_bundled("Love.ttf", LOVE_TTF)
}

fn bundled_penny() -> Option<String> {
    stage_bundled("Penny-v7s.ttf", PENNY_TTF)
}

fn stage_bundled(file_name: &str, bytes: &[u8]) -> Option<String> {
    // load_font needs a real path: stage the embedded bytes beside the
    // prefs file, refreshed when the bundled size changes.
    let path = prefs_path().with_file_name(file_name);
    // The prefs directory may not exist yet on a first run — create it,
    // exactly as Prefs::store does for the settings file itself, or the
    // staging write fails and the default silently falls back to Courier.
    if let Some(parent) = path.parent() {
        if !parent.as_os_str().is_empty() {
            let _ = std::fs::create_dir_all(parent);
        }
    }
    let stale = std::fs::metadata(&path)
        .map(|m| m.len() as usize != bytes.len())
        .unwrap_or(true);
    if stale && std::fs::write(&path, bytes).is_err() {
        return None;
    }
    Font::load_font(&path).ok()
}

/// Resolve the text font for the editor, the coordinate box, and the
/// outline. "Emise" (the default) binds the bundled face over the Courier
/// slot — the fltk crate's documented load-then-bind pattern — so the
/// existing Courier call sites render Emise. Any other configured name is
/// used when FLTK knows it; an unknown name keeps Courier rather than
/// silently landing on a proportional face.
fn text_font(want: &str) -> Font {
    if want.eq_ignore_ascii_case("Emise") {
        if let Some(family) = bundled_emise() {
            Font::set_font(Font::Courier, &family);
        }
        return Font::Courier;
    }
    if want.eq_ignore_ascii_case("Love") {
        if let Some(family) = bundled_love() {
            Font::set_font(Font::Courier, &family);
        }
        return Font::Courier;
    }
    if want.eq_ignore_ascii_case("Penny") {
        if let Some(family) = bundled_penny() {
            Font::set_font(Font::Courier, &family);
        }
        return Font::Courier;
    }
    if app::get_font_names()
        .iter()
        .any(|name| name.eq_ignore_ascii_case(want))
    {
        Font::by_name(want)
    } else {
        Font::Courier
    }
}


#[derive(Clone)]
enum Ui {
    New,
    Open,
    Save,
    SaveAs,
    Baseline,
    Close,
    Recent(usize),
    ToggleTree,
    ToggleWrap,
    Zoom(ZoomLevel),
    ZoomIn,
    ZoomOut,
    Theme(Theme),
    About,
    SyncConnect,
    SyncPull,
    SyncPullScroll,
    SyncPush,
    SyncDisconnect,
    TreePick { clicks: i32 },
    Buffer,
    CoordCommit,
    Nudge(usize, i32),
    UniverseStep(i32),
    Splitter { x: i32, release: bool },
    Relayout,
}

struct Palette {
    window: Color,
    paper: Color,
    ink: Color,
    muted: Color,
    grip: Color,
    select: Color,
}

fn palette(dark: bool) -> Palette {
    if dark {
        Palette {
            window: Color::from_rgb(23, 23, 23),
            paper: Color::from_rgb(28, 28, 28),
            ink: Color::from_rgb(230, 230, 230),
            muted: Color::from_rgb(160, 160, 160),
            grip: Color::from_rgb(55, 55, 55),
            select: Color::from_rgb(36, 92, 140),
        }
    } else {
        Palette {
            window: Color::from_rgb(247, 244, 238),
            paper: Color::from_rgb(255, 253, 248),
            ink: Color::from_rgb(28, 25, 21),
            muted: Color::from_rgb(90, 84, 74),
            grip: Color::from_rgb(210, 204, 192),
            select: Color::from_rgb(186, 210, 236),
        }
    }
}

fn system_dark() -> bool {
    #[cfg(target_os = "macos")]
    {
        let output = std::process::Command::new("defaults")
            .args(["read", "-g", "AppleInterfaceStyle"])
            .output();
        return output
            .ok()
            .map(|out| {
                String::from_utf8_lossy(&out.stdout)
                    .to_ascii_lowercase()
                    .contains("dark")
            })
            .unwrap_or(false);
    }
    #[cfg(target_os = "windows")]
    {
        let output = std::process::Command::new("reg")
            .args([
                "query",
                r"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "/v",
                "AppsUseLightTheme",
            ])
            .output();
        if let Ok(output) = output {
            let text = String::from_utf8_lossy(&output.stdout);
            if text.contains("0x0") {
                return true;
            }
            if text.contains("0x1") {
                return false;
            }
        }
        return false;
    }
    #[cfg(not(any(target_os = "macos", target_os = "windows")))]
    {
        if std::env::var("GTK_THEME")
            .map(|theme| theme.to_ascii_lowercase().contains("dark"))
            .unwrap_or(false)
        {
            return true;
        }
        let output = std::process::Command::new("gsettings")
            .args(["get", "org.gnome.desktop.interface", "color-scheme"])
            .output();
        if let Ok(output) = output {
            let text = String::from_utf8_lossy(&output.stdout).to_ascii_lowercase();
            if text.contains("dark") {
                return true;
            }
        }
        false
    }
}

fn prefs_path() -> PathBuf {
    if cfg!(target_os = "windows") {
        if let Ok(appdata) = std::env::var("APPDATA") {
            return PathBuf::from(appdata)
                .join("phext-notepad")
                .join("settings.txt");
        }
    }
    if cfg!(target_os = "macos") {
        if let Ok(home) = std::env::var("HOME") {
            return PathBuf::from(home)
                .join("Library")
                .join("Application Support")
                .join("phext-notepad")
                .join("settings.txt");
        }
    }
    let base = std::env::var("XDG_CONFIG_HOME")
        .ok()
        .filter(|value| !value.is_empty())
        .map(PathBuf::from)
        .or_else(|| {
            std::env::var("HOME")
                .ok()
                .map(|home| PathBuf::from(home).join(".config"))
        })
        .unwrap_or_else(|| PathBuf::from("."));
    base.join("phext-notepad").join("settings.txt")
}

fn menu_label(name: &str) -> String {
    name.chars()
        .map(|ch| match ch {
            '/' | '\\' => ' ',
            '&' | '_' => ' ',
            other => other,
        })
        .collect()
}

fn with_phext(mut path: PathBuf) -> PathBuf {
    let missing = path
        .extension()
        .and_then(|ext| ext.to_str())
        .map(|ext| ext.is_empty())
        .unwrap_or(true);
    if missing {
        path.set_extension("phext");
    }
    path
}

fn suggested_name(doc: &Document) -> String {
    if let Some(path) = doc.path() {
        if let Some(name) = path.file_name() {
            let name = name.to_string_lossy();
            if name != "baseline.phext" {
                return name.into_owned();
            }
        }
    }
    "notes.phext".to_string()
}

/// A live sync link to one phext on one phext-edit server. The book
/// is the base-hash ledger for that phext; it is persisted next to
/// the settings file after every sync operation.
struct SyncLink {
    client: EditClient,
    remote_name: String,
    book: SyncBook,
    book_path: PathBuf,
}

struct Notepad {
    app: app::App,
    wind: window::Window,
    menu: menu::MenuBar,
    crumbs: frame::Frame,
    zoom_out: button::Button,
    zoom_in: button::Button,
    level_buttons: [button::Button; 3],
    coord_label: frame::Frame,
    coordinate: input::Input,
    coord_error: frame::Frame,
    arm_labels: [frame::Frame; 3],
    minus: [button::Button; 3],
    plus: [button::Button; 3],
    dim_labels: [frame::Frame; 3],
    universe_prev: button::Button,
    universe_label: frame::Frame,
    universe_next: button::Button,
    outline_title: frame::Frame,
    tree: tree::Tree,
    grip: frame::Frame,
    editor: text::TextEditor,
    buffer: text::TextBuffer,
    status: frame::Frame,
    doc: Document,
    sync: Option<SyncLink>,
    prefs: Prefs,
    prefs_path: PathBuf,
    tree_coords: HashMap<String, String>,
    recent_labels: Vec<String>,
    applying: Arc<AtomicBool>,
    filling: Arc<AtomicBool>,
    tree_key: String,
    tx: app::Sender<Ui>,
    last_caret: i32,
    coord_was_focused: bool,
    coord_select_pending: bool,
    dark: bool,
    quitting: bool,
}

impl Notepad {
    fn new(running: app::App, tx: app::Sender<Ui>) -> Self {
        let prefs_path = prefs_path();
        let mut prefs = Prefs::load(&prefs_path);
        let text_font = text_font(&prefs.font);
        let (doc, open_note) = open_initial(&prefs);
        prefs.zoom = doc.zoom();
        prefs.coordinate = format!("{}", doc.coordinate());

        let mut wind = window::Window::default().with_size(1100, 720);
        wind.set_label("Phext Notepad");
        wind.size_range(720, 480, 0, 0);
        wind.make_resizable(true);

        let mut menu_bar = menu::MenuBar::new(0, 0, 1100, MENU_H, "");
        menu_bar.end();
        add_menus(&mut menu_bar, &tx, &prefs);

        let mut crumbs = frame::Frame::new(8, 32, 700, 22, "");
        crumbs.set_align(Align::Left | Align::Inside);
        crumbs.set_frame(FrameType::NoBox);

        let mut zoom_out = button::Button::new(0, 30, 72, 26, "Zoom out");
        let mut level_buttons = [
            button::Button::new(0, 30, 52, 26, "11D"),
            button::Button::new(0, 30, 52, 26, "7D"),
            button::Button::new(0, 30, 52, 26, "4D"),
        ];
        let mut zoom_in = button::Button::new(0, 30, 72, 26, "Zoom in");
        wire(&mut zoom_out, &tx, Ui::ZoomOut);
        wire(&mut zoom_in, &tx, Ui::ZoomIn);
        for (index, button) in level_buttons.iter_mut().enumerate() {
            wire(button, &tx, Ui::Zoom(LEVELS[index]));
            button.set_tooltip(LEVELS[index].arm_title());
        }

        let mut coord_label = frame::Frame::new(0, 0, 100, 26, "Coordinate");
        coord_label.set_align(Align::Left | Align::Inside);
        coord_label.set_frame(FrameType::NoBox);
        coord_label.set_label_size(14);

        let mut coordinate = input::Input::new(0, 0, 10, 28, "");
        coordinate.set_text_font(text_font);
        coordinate.set_text_size(16);
        coordinate.set_maximum_size(128);
        coordinate.set_tooltip(
            "Type or paste a coordinate such as 1.2.3/4.5.6/7.8.9, then press Enter. \
             In a chain, $N:1.2.3/4.5.6/7.8.9 jumps to universe N.",
        );
        // set_callback keeps FLTK's own key handling. A custom handle()
        // would replace it, and the coordinate box would ignore typing and paste.
        coordinate.set_trigger(enums_trigger());
        let tx_field = tx.clone();
        coordinate.set_callback(move |_| {
            let _ = tx_field.send(Ui::CoordCommit);
        });

        let mut coord_error = frame::Frame::new(0, 0, 10, 18, "");
        coord_error.set_align(Align::Left | Align::Inside);
        coord_error.set_frame(FrameType::NoBox);
        coord_error.set_label_size(12);

        let mut arm_labels = [
            frame::Frame::new(0, 0, 10, 16, "library.shelf.series"),
            frame::Frame::new(0, 0, 10, 16, "collection.volume.book"),
            frame::Frame::new(0, 0, 10, 16, "chapter.section.scroll"),
        ];
        for (index, label) in arm_labels.iter_mut().enumerate() {
            label.set_align(Align::Left | Align::Inside);
            label.set_frame(FrameType::NoBox);
            label.set_label_size(12);
            label.set_label_color(Color::from_rgb(
                ARM_RGB[index].0,
                ARM_RGB[index].1,
                ARM_RGB[index].2,
            ));
        }

        let mut minus = [
            button::Button::new(0, 0, 28, 24, "-"),
            button::Button::new(0, 0, 28, 24, "-"),
            button::Button::new(0, 0, 28, 24, "-"),
        ];
        let mut plus = [
            button::Button::new(0, 0, 28, 24, "+"),
            button::Button::new(0, 0, 28, 24, "+"),
            button::Button::new(0, 0, 28, 24, "+"),
        ];
        let mut dim_labels = [
            frame::Frame::new(0, 0, 88, 24, ""),
            frame::Frame::new(0, 0, 88, 24, ""),
            frame::Frame::new(0, 0, 88, 24, ""),
        ];
        for (index, button) in minus.iter_mut().enumerate() {
            wire(button, &tx, Ui::Nudge(index, -1));
        }
        for (index, button) in plus.iter_mut().enumerate() {
            wire(button, &tx, Ui::Nudge(index, 1));
        }
        for label in &mut dim_labels {
            label.set_align(Align::Center | Align::Inside);
            label.set_frame(FrameType::NoBox);
            label.set_label_size(13);
        }

        // Multiverse traversal, on the same step row as the dimension
        // steppers: previous / next universe, with the current $N in
        // between. Hidden unless the document is a chain.
        let mut universe_prev = button::Button::new(0, 0, 28, 24, "<");
        let mut universe_next = button::Button::new(0, 0, 28, 24, ">");
        universe_prev.set_tooltip("Previous universe");
        universe_next.set_tooltip("Next universe");
        wire(&mut universe_prev, &tx, Ui::UniverseStep(-1));
        wire(&mut universe_next, &tx, Ui::UniverseStep(1));
        let mut universe_label = frame::Frame::new(0, 0, 88, 24, "");
        universe_label.set_align(Align::Center | Align::Inside);
        universe_label.set_frame(FrameType::NoBox);
        universe_label.set_label_size(13);
        universe_prev.hide();
        universe_next.hide();
        universe_label.hide();

        let mut outline_title = frame::Frame::new(0, 0, 10, 22, "");
        outline_title.set_align(Align::Left | Align::Inside);
        outline_title.set_frame(FrameType::NoBox);
        outline_title.set_label_size(13);

        let mut tree = tree::Tree::new(0, 0, 10, 10, "");
        tree.set_select_mode(tree::TreeSelect::Single);
        tree.set_show_root(false);
        tree.set_item_label_font(text_font);
        let filling = Arc::new(AtomicBool::new(false));
        {
            let tx = tx.clone();
            let filling = Arc::clone(&filling);
            tree.set_callback(move |widget| {
                if filling.load(Ordering::Relaxed) {
                    return;
                }
                let reason = widget.callback_reason();
                if reason == tree::TreeReason::Selected || reason == tree::TreeReason::Reselected {
                    let _ = tx.send(Ui::TreePick {
                        clicks: app::event_clicks_num(),
                    });
                }
            });
        }

        let mut grip = frame::Frame::new(0, 0, GRIP, 10, "");
        grip.set_frame(FrameType::FlatBox);
        {
            let tx = tx.clone();
            grip.handle(move |_, event| {
                if event == Event::Push || event == Event::Drag || event == Event::Released {
                    let _ = tx.send(Ui::Splitter {
                        x: app::event_x(),
                        release: event == Event::Released,
                    });
                    return true;
                }
                false
            });
        }

        let mut buffer = text::TextBuffer::default();
        let applying = Arc::new(AtomicBool::new(false));
        {
            let tx = tx.clone();
            let applying = Arc::clone(&applying);
            buffer.add_modify_callback(move |_, _, _, _, _| {
                if !applying.load(Ordering::Relaxed) {
                    let _ = tx.send(Ui::Buffer);
                }
            });
        }
        let mut editor = text::TextEditor::new(0, 0, 10, 10, "");
        editor.set_buffer(buffer.clone());
        editor.set_text_font(text_font);
        editor.set_text_size(15);
        editor.set_linenumber_width(46);
        editor.wrap_mode(
            if prefs.word_wrap {
                text::WrapMode::AtBounds
            } else {
                text::WrapMode::None
            },
            0,
        );
        let mut status = frame::Frame::new(0, 0, 1100, STATUS_H, "");
        status.set_align(Align::Left | Align::Inside);
        status.set_frame(FrameType::FlatBox);
        status.set_label_size(12);

        {
            let tx = tx.clone();
            // FLTK calls this when the user closes the window. The event is
            // already finished by then, so there is nothing else to match.
            wind.set_callback(move |_| {
                let _ = tx.send(Ui::Close);
            });
        }
        {
            let tx = tx.clone();
            wind.resize_callback(move |_, _, _, _, _| {
                let _ = tx.send(Ui::Relayout);
            });
        }

        wind.end();

        let mut notepad = Self {
            app: running,
            wind,
            menu: menu_bar,
            crumbs,
            zoom_out,
            zoom_in,
            level_buttons,
            coord_label,
            coordinate,
            coord_error,
            arm_labels,
            minus,
            plus,
            dim_labels,
            universe_prev,
            universe_label,
            universe_next,
            outline_title,
            tree,
            grip,
            editor,
            buffer,
            status,
            doc,
            sync: None,
            prefs,
            prefs_path,
            tree_coords: HashMap::new(),
            recent_labels: Vec::new(),
            applying,
            filling,
            tree_key: String::new(),
            tx,
            last_caret: -1,
            coord_was_focused: false,
            coord_select_pending: false,
            dark: false,
            quitting: false,
        };
        if let Some(note) = open_note {
            notepad.doc.set_message(note);
        }
        notepad.apply_theme();
        notepad.sync_recent();
        notepad
    }

    fn apply_theme(&mut self) {
        self.dark = match self.prefs.theme {
            Theme::Dark => true,
            Theme::Light => false,
            Theme::System => system_dark(),
        };
        let colors = palette(self.dark);
        if self.dark {
            app::foreground(230, 230, 230);
            app::background(23, 23, 23);
            app::background2(28, 28, 28);
        } else {
            app::foreground(28, 25, 21);
            app::background(247, 244, 238);
            app::background2(255, 253, 248);
        }
        self.wind.set_color(colors.window);
        self.crumbs.set_label_color(colors.ink);
        self.outline_title.set_label_color(colors.ink);
        for label in &mut self.dim_labels {
            label.set_label_color(colors.ink);
        }
        self.tree.set_color(colors.paper);
        self.tree.set_item_label_fgcolor(colors.ink);
        self.tree.set_item_label_bgcolor(colors.paper);
        self.grip.set_color(colors.grip);
        self.editor.set_color(colors.paper);
        self.editor.set_text_color(colors.ink);
        self.editor.set_cursor_color(colors.ink);
        self.editor.set_selection_color(colors.select);
        self.status.set_color(colors.window);
        self.status.set_label_color(colors.muted);
        self.coord_label.set_label_color(colors.ink);
        self.coordinate.set_color(colors.paper);
        self.coordinate.set_text_color(colors.ink);
        self.coordinate.set_cursor_color(colors.ink);
        self.coordinate.set_selection_color(colors.select);
        self.coord_error.set_label_color(if self.dark {
            Color::from_rgb(255, 140, 130)
        } else {
            Color::from_rgb(176, 32, 32)
        });
        self.wind.redraw();
    }

    fn layout(&mut self) {
        let width = self.wind.w();
        let height = self.wind.h();
        self.menu.resize(0, 0, width, MENU_H);

        let button_w = 52;
        let zoom_in_x = width - 8 - 72;
        let levels_x = zoom_in_x - 8 - button_w * 3;
        let zoom_out_x = levels_x - 8 - 72;
        self.zoom_out.resize(zoom_out_x, MENU_H + 2, 72, 26);
        for (index, button) in self.level_buttons.iter_mut().enumerate() {
            button.resize(levels_x + index as i32 * button_w, MENU_H + 2, button_w, 26);
        }
        self.zoom_in.resize(zoom_in_x, MENU_H + 2, 72, 26);
        self.crumbs.resize(8, MENU_H + 4, (zoom_out_x - 16).max(40), 22);

        let coord_y = MENU_H + 32;
        self.coord_label.resize(8, coord_y, 100, 28);
        self.coordinate
            .resize(112, coord_y, (width - 124).max(160), 28);

        let legend_y = coord_y + 30;
        let legend_w = ((width - 24) / 3).max(40);
        for index in 0..3 {
            self.arm_labels[index].resize(8 + index as i32 * legend_w, legend_y, legend_w - 8, 16);
        }
        self.coord_error
            .resize(8, legend_y + 16, (width - 16).max(40), 20);

        let step_y = MENU_H + COORD_H;
        let mut x = 8;
        for index in 0..3 {
            self.minus[index].resize(x, step_y + 4, 28, 24);
            x += 28;
            self.dim_labels[index].resize(x, step_y + 4, 96, 24);
            x += 100;
            self.plus[index].resize(x, step_y + 4, 28, 24);
            x += 40;
        }
        // The universe stepper follows the same rhythm, after a gap.
        x += 8;
        self.universe_prev.resize(x, step_y + 4, 28, 24);
        x += 28;
        self.universe_label.resize(x, step_y + 4, 132, 24);
        x += 136;
        self.universe_next.resize(x, step_y + 4, 28, 24);

        let body_y = step_y + STEP_H;
        let body_h = (height - body_y - STATUS_H).max(40);
        let tree_limit = (width - 200).max(120);
        let tree_w = if self.prefs.tree_visible {
            (self.prefs.splitter as i32).clamp(120, tree_limit)
        } else {
            0
        };
        if self.prefs.tree_visible {
            self.outline_title.show();
            self.tree.show();
            self.grip.show();
            self.outline_title.resize(8, body_y, (tree_w - 8).max(8), 22);
            self.tree.resize(0, body_y + 22, tree_w, (body_h - 22).max(20));
            self.grip.resize(tree_w, body_y, GRIP, body_h);
            let editor_x = tree_w + GRIP;
            self.editor.resize(editor_x, body_y, (width - editor_x).max(80), body_h);
        } else {
            self.outline_title.hide();
            self.tree.hide();
            self.grip.hide();
            self.editor.resize(0, body_y, width, body_h);
        }
        self.status.resize(0, height - STATUS_H, width, STATUS_H);
        self.wind.redraw();
    }

    fn refresh(&mut self) {
        let view = self.doc.view("show", &self.prefs);
        let star = if view.dirty { "*" } else { "" };
        self.wind.set_label(&format!("{star}{} - Phext Notepad", view.filename));

        let mut crumb = view.outline_title.clone();
        if !view.crumbs.is_empty() {
            crumb.push_str("    ");
            for (index, item) in view.crumbs.iter().enumerate() {
                if index > 0 {
                    crumb.push_str("   /   ");
                }
                crumb.push_str(&item.label);
            }
        }
        self.crumbs.set_label(&crumb);

        self.sync_coordinate_field(&view.coordinate);
        for (index, arm) in view.arms.iter().enumerate() {
            let (red, green, blue) = ARM_RGB[index];
            let color = if arm.active {
                Color::from_rgb(red, green, blue)
            } else {
                palette(self.dark).muted
            };
            self.arm_labels[index].set_label_color(color);
            let button_color = if arm.active {
                Color::from_rgb(red, green, blue)
            } else {
                palette(self.dark).ink
            };
            self.level_buttons[index].set_label_color(button_color);
        }

        if let Some(arm) = view.arms.iter().find(|arm| arm.active) {
            for (index, dim) in arm.dimensions.iter().enumerate() {
                self.dim_labels[index].set_label(&format!("{} {}", dim.label, dim.value));
                self.minus[index].set_tooltip(&format!("Previous {}", dim.label.to_lowercase()));
                self.plus[index].set_tooltip(&format!("Next {}", dim.label.to_lowercase()));
            }
        }
        if view.can_zoom_in {
            self.zoom_in.activate();
        } else {
            self.zoom_in.deactivate();
        }
        if view.can_zoom_out {
            self.zoom_out.activate();
        } else {
            self.zoom_out.deactivate();
        }
        if view.is_chain {
            self.universe_prev.show();
            self.universe_next.show();
            self.universe_label.show();
            let closed = if view.chain_closed { "" } else { " · unclosed" };
            self.universe_label.set_label(&format!(
                "${} of {}{}",
                view.universe, view.universe_count, closed
            ));
            if view.can_prev_universe {
                self.universe_prev.activate();
            } else {
                self.universe_prev.deactivate();
            }
            if view.can_next_universe {
                self.universe_next.activate();
            } else {
                self.universe_next.deactivate();
            }
        } else {
            self.universe_prev.hide();
            self.universe_next.hide();
            self.universe_label.hide();
        }

        let scroll = view.scroll.clone();
        if self.buffer.text() != scroll {
            self.applying.store(true, Ordering::Relaxed);
            self.buffer.set_text(&scroll);
            self.applying.store(false, Ordering::Relaxed);
            self.editor.redraw();
        }
        self.editor.wrap_mode(
            if self.prefs.word_wrap {
                text::WrapMode::AtBounds
            } else {
                text::WrapMode::None
            },
            0,
        );
        let key = tree_key(&view.outline, &view.outline_title);
        if key != self.tree_key {
            self.tree_key = key;
            self.fill_tree(&view.outline, &view.outline_title);
        }
        self.sync_checks();
        self.update_status();
        self.layout();
    }

    fn fill_tree(&mut self, nodes: &[OutlineNode], title: &str) {
        self.filling.store(true, Ordering::Relaxed);
        self.tree.clear();
        self.tree_coords.clear();
        self.tree.set_root_label(title);
        let current = add_nodes(&mut self.tree, &mut self.tree_coords, nodes, "");
        self.tree.set_show_root(nodes.is_empty());
        if let Some(path) = current {
            let _ = self.tree.select(&path, false);
        }
        self.outline_title.set_label(title);
        self.filling.store(false, Ordering::Relaxed);
    }

    fn sync_coordinate_field(&mut self, canonical: &str) {
        let typed = self.coordinate.value();
        if self.coordinate.has_focus() && typed != canonical {
            match parse_coordinate(&typed) {
                Some(parsed) if format!("{parsed}") == canonical => {}
                _ => return,
            }
        }
        if typed != canonical {
            self.coordinate.set_value(canonical);
            if self.coordinate.has_focus() {
                self.select_coordinate_text();
            }
        }
        self.coord_error.set_label("");
    }

    fn select_coordinate_text(&mut self) {
        let len = self.coordinate.value().len() as i32;
        // The one-argument position call also moves the mark. Place the
        // cursor at the end, then the mark at the start, so the whole
        // address is selected and a paste replaces it.
        let _ = self.coordinate.set_position(len);
        let _ = self.coordinate.set_mark(0);
    }

    fn note_coordinate_focus(&mut self) {
        let focused = self.coordinate.has_focus();
        let event = app::event();
        if focused && !self.coord_was_focused {
            // A click focuses on mouse-down and then places the caret. Wait
            // for mouse-up before selecting, so that click does not undo it.
            // Tab and other focus changes select immediately.
            self.coord_select_pending = event == Event::Push || event == Event::Released;
            if !self.coord_select_pending {
                self.select_coordinate_text();
            }
        }
        if focused && self.coord_select_pending && event == Event::Released {
            self.select_coordinate_text();
            self.coord_select_pending = false;
        }
        if !focused {
            self.coord_select_pending = false;
        }
        self.coord_was_focused = focused;
        let draft_ok = focused && parse_coordinate(&self.coordinate.value()).is_some();
        if draft_ok && !self.coord_error.label().is_empty() {
            self.coord_error.set_label("");
            self.coord_error.redraw();
        }
    }

    fn note_caret(&mut self) {
        let pos = self.editor.insert_position();
        if pos == self.last_caret {
            return;
        }
        self.last_caret = pos;
        self.update_status();
    }

    fn update_status(&mut self) {
        let view = self.doc.view("status", &self.prefs);
        let pos = self.editor.insert_position();
        let line = self.buffer.count_lines(0, pos) + 1;
        let column = pos - self.buffer.line_start(pos) + 1;
        let message = if view.message.is_empty() {
            String::new()
        } else {
            format!("    {}", view.message)
        };
        self.status.set_label(&format!(
            "  {}    Line {}  Col {}{}",
            view.summary, line, column, message
        ));
        let star = if view.dirty { "*" } else { "" };
        self.wind.set_label(&format!("{star}{} - Phext Notepad", view.filename));
        self.status.redraw();
    }

    fn sync_checks(&mut self) {
        set_check(&mut self.menu, "View/Show Tree", self.prefs.tree_visible);
        set_check(&mut self.menu, "View/Word Wrap", self.prefs.word_wrap);
        set_radio(
            &mut self.menu,
            &[
                ("View/Zoom/11D Library", ZoomLevel::Outer),
                ("View/Zoom/7D Collection", ZoomLevel::Middle),
                ("View/Zoom/4D Chapter", ZoomLevel::Inner),
            ],
            self.doc.zoom(),
        );
        set_radio(
            &mut self.menu,
            &[
                ("View/Theme/System", Theme::System),
                ("View/Theme/Dark", Theme::Dark),
                ("View/Theme/Light", Theme::Light),
            ],
            self.prefs.theme,
        );
    }

    fn sync_recent(&mut self) {
        let mut indexes = Vec::new();
        for label in &self.recent_labels {
            let index = self.menu.find_index(label);
            if index >= 0 {
                indexes.push(index);
            }
        }
        indexes.sort_unstable();
        for index in indexes.into_iter().rev() {
            self.menu.remove(index);
        }
        self.recent_labels.clear();

        if self.prefs.recent.is_empty() {
            let path = "File/Open Recent/(none)".to_string();
            self.menu.add(&path, Shortcut::None, menu::MenuFlag::Inactive, |_| {});
            self.recent_labels.push(path);
            return;
        }
        for (index, full) in self.prefs.recent.iter().enumerate() {
            let name = Path::new(full)
                .file_name()
                .map(|name| name.to_string_lossy().into_owned())
                .unwrap_or_else(|| full.clone());
            let mut safe = menu_label(&name);
            if self.recent_labels.iter().any(|label| label.ends_with(&safe)) {
                safe = format!("{safe}  {}", index + 1);
            }
            let path = format!("File/Open Recent/{safe}");
            let tx = self.tx.clone();
            self.menu.add(
                &path,
                Shortcut::None,
                menu::MenuFlag::Normal,
                move |_| {
                    let _ = tx.send(Ui::Recent(index));
                },
            );
            self.recent_labels.push(path);
        }
    }

    fn commit_buffer(&mut self) {
        let text = self.buffer.text();
        self.doc.set_scroll(&text);
    }

    fn persist(&mut self) {
        self.prefs.zoom = self.doc.zoom();
        self.prefs.coordinate = format!("{}", self.doc.coordinate());
        if let Err(err) = self.prefs.store(&self.prefs_path) {
            self.doc.set_message(err);
        }
    }

    fn confirm_discard(&mut self) -> bool {
        self.commit_buffer();
        if !self.doc.dirty() {
            return true;
        }
        match dialog::choice2_default(
            "Save changes to this phext?",
            "Save",
            "Don't Save",
            "Cancel",
        ) {
            Some(0) => self.save(false),
            Some(1) => true,
            _ => false,
        }
    }

    fn save(&mut self, save_as: bool) -> bool {
        self.commit_buffer();
        let existing = if save_as {
            None
        } else {
            self.doc.path().map(Path::to_path_buf)
        };
        let Some(path) = existing.or_else(|| choose_save(&self.doc, &self.prefs)) else {
            return false;
        };
        match self.doc.save_to(&path) {
            Ok(()) => {
                self.prefs.remember(&path);
                self.persist();
                self.sync_recent();
                self.refresh();
                true
            }
            Err(err) => {
                self.doc.set_message(err);
                self.update_status();
                false
            }
        }
    }

    fn open_path(&mut self, path: &Path) {
        // A local file replaces the synced document; the link would
        // otherwise push this file's scrolls at the remote phext.
        self.sync = None;
        match self.doc.load_path(path) {
            Ok(()) => {
                self.prefs.remember(path);
                self.doc.set_zoom(self.prefs.zoom);
                self.persist();
                self.sync_recent();
            }
            Err(err) => self.doc.set_message(err),
        }
        self.refresh();
    }

    fn close_requested(&mut self) {
        if self.quitting {
            return;
        }
        if !self.confirm_discard() {
            return;
        }
        self.persist();
        self.quitting = true;
        self.wind.hide();
        self.app.quit();
    }

    fn handle(&mut self, message: Ui) {
        if self.quitting {
            return;
        }
        match message {
            Ui::Relayout => self.layout(),
            Ui::Buffer => {
                let previous = leaf_preview(self.doc.scroll_text());
                self.commit_buffer();
                if leaf_preview(self.doc.scroll_text()) == previous {
                    self.update_status();
                } else {
                    self.refresh();
                }
            }
            Ui::New => {
                if !self.confirm_discard() {
                    return;
                }
                self.sync = None;
                let zoom = self.doc.zoom();
                self.doc = Document::empty();
                self.doc.set_zoom(zoom);
                self.doc.set_message("New phext");
                self.refresh();
            }
            Ui::Open => {
                if !self.confirm_discard() {
                    return;
                }
                if let Some(path) = choose_open(&self.doc, &self.prefs) {
                    self.open_path(&path);
                }
            }
            Ui::Baseline => {
                if !self.confirm_discard() {
                    return;
                }
                self.sync = None;
                let zoom = self.doc.zoom();
                self.doc = Document::baseline();
                self.doc.set_zoom(zoom);
                self.doc.set_message("Loaded baseline.phext");
                self.refresh();
            }
            Ui::Save => {
                self.save(false);
            }
            Ui::SaveAs => {
                self.save(true);
            }
            Ui::Close => self.close_requested(),
            Ui::Recent(index) => {
                let Some(path) = self.prefs.recent.get(index).cloned() else {
                    return;
                };
                if !self.confirm_discard() {
                    return;
                }
                self.open_path(Path::new(&path));
            }
            Ui::ToggleTree => {
                self.prefs.tree_visible = !self.prefs.tree_visible;
                self.persist();
                self.refresh();
            }
            Ui::ToggleWrap => {
                self.prefs.word_wrap = !self.prefs.word_wrap;
                self.persist();
                self.refresh();
            }
            Ui::Zoom(level) => {
                self.doc.set_zoom(level);
                self.prefs.zoom = level;
                self.persist();
                self.refresh();
            }
            Ui::ZoomIn => {
                if self.doc.zoom_in() {
                    self.prefs.zoom = self.doc.zoom();
                    self.persist();
                    self.refresh();
                }
            }
            Ui::ZoomOut => {
                if self.doc.zoom_out() {
                    self.prefs.zoom = self.doc.zoom();
                    self.persist();
                    self.refresh();
                }
            }
            Ui::Theme(theme) => {
                self.prefs.theme = theme;
                self.persist();
                self.apply_theme();
                self.refresh();
            }
            Ui::About => {
                dialog::message_default(&format!(
                    "Phext Notepad {}\n\nA plain-text editor for 11-dimensional phext.\n\n11D  library.shelf.series\n7D   collection.volume.book\n4D   chapter.section.scroll\n\nFiles open and save through libphext.",
                    env!("CARGO_PKG_VERSION")
                ));
            }
            Ui::SyncConnect => self.sync_connect(),
            Ui::SyncPull => self.sync_pull(false),
            Ui::SyncPullScroll => self.sync_pull(true),
            Ui::SyncPush => self.sync_push(),
            Ui::SyncDisconnect => {
                if let Some(link) = self.sync.take() {
                    self.doc.set_message(format!(
                        "Disconnected from {} on {} (sign-in kept for next time)",
                        link.remote_name,
                        link.client.base()
                    ));
                }
                self.refresh();
            }
            Ui::CoordCommit => self.commit_coordinate(),
            Ui::UniverseStep(delta) => {
                let moved = if delta < 0 {
                    self.doc.prev_universe()
                } else {
                    self.doc.next_universe()
                };
                if moved {
                    self.refresh();
                }
            }
            Ui::Nudge(index, delta) => {
                let name = self
                    .doc
                    .view("nudge", &self.prefs)
                    .arms
                    .into_iter()
                    .find(|arm| arm.active)
                    .and_then(|arm| arm.dimensions.get(index).map(|dim| dim.name.clone()));
                if let Some(name) = name {
                    let _ = self.doc.nudge(&name, delta);
                    self.persist();
                    self.refresh();
                }
            }
            Ui::TreePick { clicks } => {
                let Some(item) = self.tree.callback_item() else {
                    return;
                };
                let Ok(path) = self.tree.item_pathname(&item) else {
                    return;
                };
                let Some(coordinate) = self.tree_coords.get(&path).cloned() else {
                    return;
                };
                if self.doc.jump(&coordinate).is_ok() {
                    if clicks >= 2 {
                        self.doc.zoom_in();
                    }
                    self.prefs.zoom = self.doc.zoom();
                    self.persist();
                    self.refresh();
                }
            }
            Ui::Splitter { x, release } => {
                if !self.prefs.tree_visible {
                    return;
                }
                let limit = (self.wind.w() - 200).max(120);
                let width = x.clamp(120, limit) as u32;
                self.prefs.set_splitter(width);
                if release {
                    self.persist();
                }
                self.layout();
            }
        }
    }

    fn commit_coordinate(&mut self) {
        let address = self.coordinate.value();
        match self.doc.jump(&address) {
            Ok(()) => {
                self.coord_error.set_label("");
                self.persist();
                self.refresh();
            }
            Err(err) => {
                self.coord_error.set_label(&err);
                self.coord_error.redraw();
            }
        }
    }

    fn session_file(&self) -> PathBuf {
        self.prefs_path.with_file_name("edit-session.txt")
    }

    fn book_file(&self, remote_name: &str) -> PathBuf {
        let safe: String = remote_name
            .chars()
            .map(|ch| {
                if ch.is_ascii_alphanumeric() || ch == '.' || ch == '-' {
                    ch
                } else {
                    '-'
                }
            })
            .collect();
        self.prefs_path.with_file_name(format!("sync-book-{safe}.txt"))
    }

    /// Connect to a phext-edit server, sign in through its OAuth
    /// providers when it is locked, pick a library phext, and pull
    /// it into a fresh document.
    ///
    /// Sign-in runs in the system browser. When the server has the
    /// desktop SSO audience armed, it is the automated loopback flow
    /// ([`Self::desktop_sign_in`]): the browser is redirected back to
    /// the app's own listener with a sealed assertion, and the app
    /// trades it at the server's exchange endpoint for the session —
    /// no paste, and no secret ever ships in the app (the server
    /// verifies its own assertion). Servers that answer the desktop
    /// endpoint 404 (unarmed, or older than the flow) fall back to
    /// the paste ([`Self::paste_sign_in`]): the user hands the app
    /// the `phext_session` value once per 14 days. Either way the
    /// session is verified against `/api/session`, kept in the
    /// owner-only session file, and reused until it expires.
    fn sync_connect(&mut self) {
        if !self.confirm_discard() {
            return;
        }
        let session_file = self.session_file();
        let stored = StoredSession::load(&session_file);
        let default_url = stored
            .as_ref()
            .map(|s| s.base_url.clone())
            .unwrap_or_else(|| "https://edit.phext.io".to_string());
        let Some(url) = dialog::input_default("phext-edit server:", &default_url) else {
            return;
        };
        let mut client = EditClient::new(&url);

        // Reuse the stored session for this server while it lasts.
        let mut info: Option<SessionInfo> = None;
        if let Some(stored) = &stored {
            if stored.base_url == client.base() && !stored.cookie.is_empty() {
                client.set_cookie(stored.cookie.clone());
                client.set_csrf(stored.csrf.clone());
                match client.session() {
                    Ok(found) if found.signed_in => info = Some(found),
                    _ => {
                        client.set_cookie("");
                        client.set_csrf("");
                    }
                }
            }
        }
        let info = match info {
            Some(info) => info,
            None => {
                let probe = match client.session() {
                    Ok(info) => info,
                    Err(err) => {
                        dialog::alert_default(&err.0);
                        return;
                    }
                };
                if !probe.locked {
                    // An open or --local server: nothing to sign into.
                    probe
                } else {
                    match client.desktop_sso_probe() {
                        Ok(DesktopSso::Armed) => match self.desktop_sign_in(&mut client) {
                            Ok(info) => info,
                            Err(message) => {
                                dialog::alert_default(&message);
                                return;
                            }
                        },
                        Ok(DesktopSso::Unavailable) => {
                            match self.paste_sign_in(&mut client, &probe) {
                                Some(info) => info,
                                None => return,
                            }
                        }
                        Err(err) => {
                            dialog::alert_default(&err.0);
                            return;
                        }
                    }
                }
            }
        };
        if info.locked && !info.signed_in {
            dialog::alert_default("Sign-in did not complete — the server reports no session.");
            return;
        }
        if info.signed_in && info.locked && !info.editor {
            // The server's own refusal, in its words (oauth.rs admit).
            dialog::alert_default(&format!(
                "Signed in as {}, but: This account is not on the editor list.",
                info.who
            ));
            return;
        }
        if info.signed_in {
            client.set_csrf(info.csrf.clone());
            if let Some(cookie) = client.cookie_value() {
                let _ = StoredSession {
                    base_url: client.base().to_string(),
                    cookie,
                    csrf: info.csrf.clone(),
                    who: info.who.clone(),
                }
                .store(&session_file);
            }
        }

        let files = match client.list_phexts() {
            Ok(files) => files,
            Err(err) => {
                dialog::alert_default(&err.0);
                return;
            }
        };
        if files.is_empty() {
            dialog::alert_default("The server's library is empty.");
            return;
        }
        let listing = files
            .iter()
            .enumerate()
            .map(|(i, f)| format!("{}) {} ({} bytes)", i + 1, f.name, f.bytes))
            .collect::<Vec<_>>()
            .join("\n");
        let Some(choice) = dialog::input_default(
            &format!("Open which phext?\n{listing}\nEnter a number or name:"),
            "1",
        ) else {
            return;
        };
        let chosen = choice.trim();
        let file = files
            .iter()
            .find(|f| f.name == chosen)
            .or_else(|| {
                chosen
                    .parse::<usize>()
                    .ok()
                    .and_then(|n| files.get(n.wrapping_sub(1)))
            });
        let Some(file) = file else {
            dialog::alert_default("No phext by that number or name.");
            return;
        };

        let book_path = self.book_file(&file.name);
        let mut book = match SyncBook::load(&book_path) {
            Some(book) if book.server == client.base() && book.remote_path == file.path => book,
            _ => SyncBook::new(client.base(), &file.path),
        };
        let zoom = self.doc.zoom();
        let mut doc = Document::empty();
        doc.set_zoom(zoom);
        match pull_all(&client, &mut doc, &mut book) {
            Ok(report) => {
                let _ = book.store(&book_path);
                doc.set_message(format!(
                    "Synced with {} on {} — {}",
                    file.name,
                    client.base(),
                    report.summary()
                ));
                self.doc = doc;
                self.sync = Some(SyncLink {
                    client,
                    remote_name: file.name.clone(),
                    book,
                    book_path,
                });
                self.show_conflicts(&report);
                self.refresh();
            }
            Err(err) => dialog::alert_default(&err.0),
        }
    }

    /// The desktop SSO sign-in: open a loopback catch, send the
    /// browser to the server's desktop endpoint, wait for the
    /// assertion to land (pumping the UI so the window stays alive
    /// while the user signs in), and trade it at the exchange
    /// endpoint. On success the client holds the exchanged session
    /// and the server's view of it is returned. A failure is a
    /// message for the user — there is deliberately no silent slide
    /// into the paste here; the paste is only for servers where the
    /// desktop endpoint does not exist (the probe's 404).
    fn desktop_sign_in(&self, client: &mut EditClient) -> Result<SessionInfo, String> {
        let catch = LoopbackCatch::start().map_err(|e| e.0)?;
        let state = catch.state().to_string();
        let url = client.desktop_sso_url(catch.return_url(), catch.state());
        if !open_url(&url) {
            return Err("Could not open a browser for sign-in.".to_string());
        }
        let (tx, rx) = std::sync::mpsc::channel();
        std::thread::spawn(move || {
            let _ = tx.send(catch.wait(std::time::Duration::from_secs(300)));
        });
        let assertion = loop {
            match rx.try_recv() {
                Ok(result) => break result.map_err(|e| e.0)?,
                Err(std::sync::mpsc::TryRecvError::Empty) => {
                    let _ = app::wait_for(0.05);
                }
                Err(std::sync::mpsc::TryRecvError::Disconnected) => {
                    return Err("The sign-in listener stopped unexpectedly.".to_string());
                }
            }
        };
        client.desktop_exchange(&assertion, &state).map_err(|e| e.0)?;
        client.session().map_err(|e| e.0)
    }

    /// The paste sign-in, kept as the fallback for servers without
    /// the desktop SSO audience: phext-edit clamps the post-sign-in
    /// redirect to its own site (`safe_next` in its oauth.rs), so no
    /// loopback return exists there for the app to catch, and the
    /// session cookie is HttpOnly in the browser's jar. The user
    /// therefore hands the app the `phext_session` value once; the
    /// app verifies it against `/api/session` before keeping it.
    /// `None` means the attempt was abandoned (already reported, or
    /// the dialog was dismissed).
    fn paste_sign_in(&self, client: &mut EditClient, probe: &SessionInfo) -> Option<SessionInfo> {
        let providers: Vec<&str> = ["github", "google", "x"]
            .into_iter()
            .filter(|p| probe.providers.iter().any(|have| have == p))
            .collect();
        let Some(&provider) = providers.first() else {
            dialog::alert_default("This server requires sign-in but offers no providers.");
            return None;
        };
        let provider = if providers.len() > 1 {
            let names: Vec<String> = providers.iter().map(|p| provider_label(p)).collect();
            match dialog::choice2_default(
                "Sign in with:",
                &names[0],
                names.get(1).map(String::as_str).unwrap_or(""),
                names.get(2).map(String::as_str).unwrap_or("Cancel"),
            ) {
                Some(index) if (index as usize) < providers.len() => providers[index as usize],
                _ => return None,
            }
        } else {
            provider
        };
        if !open_url(&client.auth_start_url(provider)) {
            dialog::alert_default("Could not open a browser for sign-in.");
            return None;
        }
        let cookie = dialog::password_default(
            "Sign in in your browser, then paste the phext_session cookie value\n(from the browser's developer tools: Application/Storage → Cookies → edit site):",
            "",
        )?;
        if cookie.trim().is_empty() {
            return None;
        }
        client.set_cookie(cookie);
        match client.session() {
            Ok(info) => Some(info),
            Err(err) => {
                dialog::alert_default(&err.0);
                None
            }
        }
    }

    fn sync_pull(&mut self, current_only: bool) {
        self.commit_buffer();
        let Some(link) = self.sync.as_mut() else {
            self.doc.set_message("Not connected — Sync ▸ Connect first");
            self.refresh();
            return;
        };
        let coordinate = format!("{}", self.doc.coordinate());
        let result = if current_only {
            pull_scroll(&link.client, &mut self.doc, &mut link.book, &coordinate)
        } else {
            pull_all(&link.client, &mut self.doc, &mut link.book)
        };
        match result {
            Ok(report) => {
                let _ = link.book.store(&link.book_path);
                let name = link.remote_name.clone();
                self.doc.set_message(format!(
                    "Pulled from {name} — {}",
                    report.summary()
                ));
                self.show_conflicts(&report);
            }
            Err(err) => dialog::alert_default(&err.0),
        }
        self.refresh();
    }

    fn sync_push(&mut self) {
        self.commit_buffer();
        let Some(link) = self.sync.as_mut() else {
            self.doc.set_message("Not connected — Sync ▸ Connect first");
            self.refresh();
            return;
        };
        match push_all(&link.client, &mut self.doc, &mut link.book) {
            Ok(report) => {
                let _ = link.book.store(&link.book_path);
                let name = link.remote_name.clone();
                self.doc.set_message(format!(
                    "Pushed to {name} — {}",
                    report.summary()
                ));
                self.show_conflicts(&report);
            }
            Err(err) => dialog::alert_default(&err.0),
        }
        self.refresh();
    }

    /// Conflicts are never resolved silently: the local text stays
    /// in the document, and the user sees what the server holds.
    fn show_conflicts(&self, report: &SyncReport) {
        if report.conflicts.is_empty() {
            return;
        }
        let mut text = format!(
            "{} scroll(s) changed on both sides. Your text was kept; nothing was overwritten.\n",
            report.conflicts.len()
        );
        for conflict in &report.conflicts {
            text.push_str(&format!(
                "\n{}\n  server: {}\n  yours:  {}",
                conflict.coordinate,
                leaf_preview(&conflict.remote),
                leaf_preview(&conflict.local),
            ));
        }
        dialog::message_default(&text);
    }
}

fn provider_label(provider: &str) -> String {
    match provider {
        "github" => "GitHub".to_string(),
        "google" => "Google".to_string(),
        "x" => "X".to_string(),
        other => other.to_string(),
    }
}

/// Open a URL in the system browser.
fn open_url(url: &str) -> bool {
    #[cfg(target_os = "windows")]
    let attempt = std::process::Command::new("rundll32")
        .args(["url.dll,FileProtocolHandler", url])
        .spawn();
    #[cfg(target_os = "macos")]
    let attempt = std::process::Command::new("open").arg(url).spawn();
    #[cfg(not(any(target_os = "windows", target_os = "macos")))]
    let attempt = std::process::Command::new("xdg-open").arg(url).spawn();
    attempt.is_ok()
}

fn add_menus(menu_bar: &mut menu::MenuBar, tx: &app::Sender<Ui>, prefs: &Prefs) {
    let entries: [(&str, Shortcut, menu::MenuFlag, Ui); 16] = [
        ("File/New", Shortcut::Command | 'n', menu::MenuFlag::Normal, Ui::New),
        ("File/Open...", Shortcut::Command | 'o', menu::MenuFlag::Normal, Ui::Open),
        ("File/Open Baseline", Shortcut::None, menu::MenuFlag::Normal, Ui::Baseline),
        ("File/Save", Shortcut::Command | 's', menu::MenuFlag::Normal, Ui::Save),
        (
            "File/Save As...",
            Shortcut::Command | Shortcut::Shift | 's',
            menu::MenuFlag::Normal,
            Ui::SaveAs,
        ),
        ("File/Exit", Shortcut::Command | 'q', menu::MenuFlag::Normal, Ui::Close),
        (
            "View/Show Tree",
            Shortcut::None,
            if prefs.tree_visible {
                menu::MenuFlag::Toggle | menu::MenuFlag::Value
            } else {
                menu::MenuFlag::Toggle
            },
            Ui::ToggleTree,
        ),
        (
            "View/Word Wrap",
            Shortcut::None,
            if prefs.word_wrap {
                menu::MenuFlag::Toggle | menu::MenuFlag::Value
            } else {
                menu::MenuFlag::Toggle
            },
            Ui::ToggleWrap,
        ),
        (
            "View/Zoom/11D Library",
            Shortcut::Alt | '1',
            menu::MenuFlag::Radio,
            Ui::Zoom(ZoomLevel::Outer),
        ),
        (
            "View/Zoom/7D Collection",
            Shortcut::Alt | '2',
            menu::MenuFlag::Radio,
            Ui::Zoom(ZoomLevel::Middle),
        ),
        (
            "View/Zoom/4D Chapter",
            Shortcut::Alt | '3',
            menu::MenuFlag::Radio,
            Ui::Zoom(ZoomLevel::Inner),
        ),
        ("View/Zoom In", Shortcut::Alt | Key::Down, menu::MenuFlag::Normal, Ui::ZoomIn),
        ("View/Zoom Out", Shortcut::Alt | Key::Up, menu::MenuFlag::Normal, Ui::ZoomOut),
        ("View/Theme/System", Shortcut::None, menu::MenuFlag::Radio, Ui::Theme(Theme::System)),
        ("View/Theme/Dark", Shortcut::None, menu::MenuFlag::Radio, Ui::Theme(Theme::Dark)),
        ("View/Theme/Light", Shortcut::None, menu::MenuFlag::Radio, Ui::Theme(Theme::Light)),
    ];
    for (path, shortcut, flag, message) in entries {
        let tx = tx.clone();
        menu_bar.add(path, shortcut, flag, move |_| {
            let _ = tx.send(message.clone());
        });
    }
    for (path, message) in [
        ("Sync/Connect to edit.phext.io...", Ui::SyncConnect),
        ("Sync/Pull from Server", Ui::SyncPull),
        ("Sync/Pull Current Scroll", Ui::SyncPullScroll),
        ("Sync/Push to Server", Ui::SyncPush),
        ("Sync/Disconnect", Ui::SyncDisconnect),
    ] {
        let tx = tx.clone();
        menu_bar.add(path, Shortcut::None, menu::MenuFlag::Normal, move |_| {
            let _ = tx.send(message.clone());
        });
    }
    let tx = tx.clone();
    menu_bar.add("Help/About", Shortcut::None, menu::MenuFlag::Normal, move |_| {
        let _ = tx.send(Ui::About);
    });
}

fn wire(button: &mut button::Button, tx: &app::Sender<Ui>, message: Ui) {
    let tx = tx.clone();
    button.set_callback(move |_| {
        let _ = tx.send(message.clone());
    });
}

fn set_check(menu_bar: &mut menu::MenuBar, path: &str, on: bool) {
    if let Some(mut item) = menu_bar.find_item(path) {
        if on {
            item.set();
        } else {
            item.clear();
        }
    }
}

fn set_radio<T: PartialEq>(menu_bar: &mut menu::MenuBar, items: &[(&str, T)], current: T) {
    for (path, value) in items {
        if let Some(mut item) = menu_bar.find_item(path) {
            if *value == current {
                item.set();
            } else {
                item.clear();
            }
        }
    }
}

fn add_nodes(
    tree: &mut tree::Tree,
    coords: &mut HashMap<String, String>,
    nodes: &[OutlineNode],
    parent: &str,
) -> Option<String> {
    let mut current = None;
    for node in nodes {
        let mut label = node.label.clone();
        if !node.preview.is_empty() {
            label.push_str("  ");
            label.push_str(&node.preview.replace(['/', '\\'], " "));
        } else if node.scroll_count > 1 && node.children.is_empty() {
            label.push_str(&format!("  ({})", node.scroll_count));
        } else if !node.children.is_empty() {
            label.push_str(&format!("  ({})", node.scroll_count));
        }
        let label = menu_label(&label);
        let path = if parent.is_empty() {
            label
        } else {
            format!("{parent}/{label}")
        };
        let Some(item) = tree.add(&path) else {
            continue;
        };
        coords.insert(path.clone(), node.coordinate.clone());
        if let Ok(canonical) = tree.item_pathname(&item) {
            coords.insert(canonical, node.coordinate.clone());
        }
        if node.on_path && !node.children.is_empty() {
            let _ = tree.open(&path, false);
        }
        if node.current {
            current = Some(path.clone());
        }
        if let Some(child) = add_nodes(tree, coords, &node.children, &path) {
            current = Some(child);
        }
    }
    current
}

fn choose_open(doc: &Document, prefs: &Prefs) -> Option<PathBuf> {
    let mut dialog = dialog::NativeFileChooser::new(dialog::FileDialogType::BrowseFile);
    dialog.set_title("Open phext");
    dialog.set_filter("Phext\t*.phext\nAll files\t*");
    if let Some(dir) = start_dir(doc, prefs) {
        let _ = dialog.set_directory(&dir);
    }
    match dialog.try_show() {
        Ok(dialog::FileDialogAction::Success) => {
            let path = dialog.filename();
            if path.as_os_str().is_empty() {
                None
            } else {
                Some(path)
            }
        }
        _ => None,
    }
}

fn choose_save(doc: &Document, prefs: &Prefs) -> Option<PathBuf> {
    let mut dialog = dialog::NativeFileChooser::new(dialog::FileDialogType::BrowseSaveFile);
    dialog.set_title("Save phext");
    dialog.set_filter("Phext\t*.phext\nAll files\t*");
    dialog.set_option(dialog::FileDialogOptions::SaveAsConfirm);
    dialog.set_preset_file(&suggested_name(doc));
    if let Some(dir) = start_dir(doc, prefs) {
        let _ = dialog.set_directory(&dir);
    }
    match dialog.try_show() {
        Ok(dialog::FileDialogAction::Success) => {
            let path = dialog.filename();
            if path.as_os_str().is_empty() {
                None
            } else {
                Some(with_phext(path))
            }
        }
        _ => None,
    }
}

fn start_dir(doc: &Document, prefs: &Prefs) -> Option<PathBuf> {
    if let Some(path) = doc.path() {
        if let Some(parent) = path.parent() {
            if !parent.as_os_str().is_empty() {
                return Some(parent.to_path_buf());
            }
        }
    }
    prefs
        .recent
        .first()
        .and_then(|path| Path::new(path).parent().map(Path::to_path_buf))
}

fn tree_key(nodes: &[OutlineNode], title: &str) -> String {
    fn walk(out: &mut String, nodes: &[OutlineNode]) {
        for node in nodes {
            out.push_str(&node.id);
            out.push('|');
            out.push_str(&node.preview);
            out.push('|');
            out.push(if node.current { '1' } else { '0' });
            out.push(if node.on_path { '1' } else { '0' });
            out.push(';');
            walk(out, &node.children);
        }
    }
    let mut out = title.to_string();
    walk(&mut out, nodes);
    out
}

fn leaf_preview(text: &str) -> String {
    let line = text.trim_start().lines().next().unwrap_or("");
    let mut short: String = line.chars().take(40).collect();
    if line.chars().count() > 40 {
        short.push('…');
    }
    short
}

fn open_initial(prefs: &Prefs) -> (Document, Option<String>) {
    let arg = std::env::args().skip(1).find(|arg| !arg.starts_with('-'));
    if let Some(arg) = arg {
        let path = PathBuf::from(&arg);
        if path.is_file() {
            let mut doc = Document::empty();
            doc.set_zoom(prefs.zoom);
            return match doc.load_path(&path) {
                Ok(()) => {
                    restore_coordinate(&mut doc, prefs);
                    (doc, None)
                }
                Err(err) => {
                    let mut doc = Document::baseline();
                    doc.set_zoom(prefs.zoom);
                    (doc, Some(err))
                }
            };
        }
        let mut doc = Document::baseline();
        doc.set_zoom(prefs.zoom);
        return (doc, Some(format!("Could not open {arg}")));
    }
    if let Some(last) = &prefs.last_path {
        let path = PathBuf::from(last);
        if path.is_file() {
            let mut doc = Document::empty();
            doc.set_zoom(prefs.zoom);
            if doc.load_path(&path).is_ok() {
                restore_coordinate(&mut doc, prefs);
                return (doc, None);
            }
        }
    }
    let mut doc = Document::baseline();
    doc.set_zoom(prefs.zoom);
    restore_coordinate(&mut doc, prefs);
    doc.set_message("Loaded baseline.phext");
    (doc, None)
}

fn restore_coordinate(doc: &mut Document, prefs: &Prefs) {
    if let Some(coordinate) = parse_coordinate(&prefs.coordinate) {
        doc.set_coordinate(coordinate);
    }
    doc.mark_clean();
}

fn main() {
    let running = app::App::default().with_scheme(app::Scheme::Oxy);
    let (tx, rx) = app::channel::<Ui>();
    let mut notepad = Notepad::new(running, tx);
    notepad.wind.show();
    notepad.layout();
    notepad.refresh();
    while running.wait() {
        notepad.note_coordinate_focus();
        notepad.note_caret();
        while let Some(message) = rx.recv() {
            notepad.handle(message);
        }
    }
}

fn enums_trigger() -> fltk::enums::CallbackTrigger {
    fltk::enums::CallbackTrigger::EnterKeyAlways
}
