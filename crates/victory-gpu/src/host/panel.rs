//! The run's numbers on the picture, in every build (`VICTORY_PANEL=1`; off
//! by default; F3 or the settings menu shows and hides it while our window
//! has the focus; the time spent recording is counted in diagnostics builds
//! only): a dark card in the upper left corner of what is shown, so that a
//! screenshot carries them: the frame rate large and coloured, a graph of the
//! last half minute of it, bars for the card's work and memory and the
//! machine's memory, the rest small below. Painted again twice a second from
//! the counters of the frame-rate line, memory and textures; a frame itself
//! only copies the card out of a buffer in the card's memory. Copied onto the swap chain's
//! buffer, behind the title's picture: saved frames and the frame recorder
//! see the title's own.

use std::collections::VecDeque;
use std::sync::OnceLock;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant};

use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{GetAsyncKeyState, VK_F3};
use windows_sys::Win32::UI::WindowsAndMessaging::{GetForegroundWindow, GetWindowThreadProcessId};

use super::font::{colours, encode, glyph};
use super::{Host, HostList, transition};

/// How often the numbers change.
const EVERY: Duration = Duration::from_millis(500);

/// A character's dots, and with the space beside and below it.
const GLYPH: (u32, u32) = (5, 7);
const CELL: (u32, u32) = (6, 9);
/// A text box's rim in dots.
const RIM: u32 = 3;

/// The pictures are put into one of these in turn: the card reads the
/// others, at most half a second old.
const UPLOADS: usize = 4;

fn asked() -> bool {
    static ON: OnceLock<bool> = OnceLock::new();
    *ON.get_or_init(|| crate::switch::on("VICTORY_PANEL"))
}

/// Whether it is shown now.
pub(super) fn shown() -> &'static AtomicBool {
    static SHOWN: OnceLock<AtomicBool> = OnceLock::new();
    SHOWN.get_or_init(|| AtomicBool::new(asked()))
}

/// F3 was pressed since the last call, with one of our windows in front.
fn pressed() -> bool {
    static DOWN: AtomicBool = AtomicBool::new(false);
    // SAFETY: a plain query.
    let down = unsafe { GetAsyncKeyState(i32::from(VK_F3)) } < 0;
    if DOWN.swap(down, Ordering::Relaxed) || !down {
        return false;
    }
    let mut process = 0;
    // SAFETY: plain queries; room for the answer.
    unsafe { GetWindowThreadProcessId(GetForegroundWindow(), &mut process) };
    process == std::process::id()
}

/// A box's characters in a line, and lines (the start's notice).
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub(super) struct Shape {
    columns: u32,
    lines: u32,
}

/// A text box's size in dots.
const fn dots(shape: Shape) -> (u32, u32) {
    (shape.columns * CELL.0 + 2 * RIM, shape.lines * CELL.1 + 2 * RIM)
}

/// Pixels to a dot for a picture that high: a 720-line screenshot of it
/// shows one and a third.
fn scale(height: u32) -> u32 {
    (height / 540).max(1)
}

/// Whether a dot of the picture of `lines` is white.
fn lit(lines: &[String], shape: Shape, x: u32, y: u32) -> bool {
    let (Some(x), Some(y)) = (x.checked_sub(RIM), y.checked_sub(RIM)) else {
        return false;
    };
    if x % CELL.0 >= GLYPH.0 || y % CELL.1 >= GLYPH.1 || x / CELL.0 >= shape.columns {
        return false;
    }
    let Some(&c) = lines.get((y / CELL.1) as usize).and_then(|l| l.as_bytes().get((x / CELL.0) as usize)) else {
        return false;
    };
    (glyph(c.to_ascii_uppercase())[(y % CELL.1) as usize] >> (GLYPH.0 - 1 - x % CELL.0)) & 1 != 0
}

/// A text box (white on black) as rows of `pitch` bytes.
fn painted(lines: &[String], shape: Shape, scale: u32, colours: [&[u8]; 2], pitch: usize) -> Vec<u8> {
    let (width, height) = dots(shape);
    let bytes = colours[0].len();
    let mut out = vec![0; pitch * (height * scale) as usize];
    for y in 0..height {
        let top = pitch * (y * scale) as usize;
        for x in 0..width {
            let colour = colours[usize::from(lit(lines, shape, x, y))];
            for i in 0..scale {
                let at = top + (x * scale + i) as usize * bytes;
                out[at..at + bytes].copy_from_slice(colour);
            }
        }
        for i in 1..scale as usize {
            out.copy_within(top..top + pitch, top + i * pitch);
        }
    }
    out
}

type Rgb = [u8; 3];

/// The panel's colours (sRGB): a dark card with the launcher's green.
mod ink {
    use super::Rgb;
    pub const CARD: Rgb = [13, 16, 22];
    pub const EDGE: Rgb = [40, 47, 60];
    pub const TRACK: Rgb = [28, 34, 45];
    pub const WELL: Rgb = [18, 22, 30];
    pub const ACCENT: Rgb = [140, 214, 58];
    pub const TEXT: Rgb = [232, 236, 242];
    pub const MUTED: Rgb = [118, 129, 148];
    pub const GOOD: Rgb = [120, 220, 90];
    pub const WARN: Rgb = [240, 196, 64];
    pub const BAD: Rgb = [240, 92, 80];
}

/// A picture in dots, each one colour.
struct Canvas {
    width: u32,
    height: u32,
    dots: Vec<Rgb>,
}

impl Canvas {
    fn new(width: u32, height: u32, colour: Rgb) -> Canvas {
        Canvas { width, height, dots: vec![colour; (width * height) as usize] }
    }

    fn fill(&mut self, x: u32, y: u32, w: u32, h: u32, colour: Rgb) {
        let (left, right) = (x.min(self.width) as usize, (x + w).min(self.width) as usize);
        for row in y.min(self.height)..(y + h).min(self.height) {
            let start = (row * self.width) as usize;
            self.dots[start + left..start + right].fill(colour);
        }
    }

    /// The width in dots of `text` written `size` dots to a glyph's dot.
    fn measure(text: &str, size: u32) -> u32 {
        (text.len() as u32 * CELL.0).saturating_sub(CELL.0 - GLYPH.0) * size
    }

    /// Writes `text` with its upper left corner at `x`, `y`.
    fn text(&mut self, x: u32, y: u32, text: &str, colour: Rgb, size: u32) {
        for (i, c) in text.bytes().enumerate() {
            let left = x + i as u32 * CELL.0 * size;
            for (row, bits) in glyph(c.to_ascii_uppercase()).iter().enumerate() {
                for column in 0..GLYPH.0 {
                    if (bits >> (GLYPH.0 - 1 - column)) & 1 != 0 {
                        self.fill(left + column * size, y + row as u32 * size, size, size, colour);
                    }
                }
            }
        }
    }

    /// Writes `text` ending at `right`.
    fn text_right(&mut self, right: u32, y: u32, text: &str, colour: Rgb, size: u32) {
        self.text(right.saturating_sub(Self::measure(text, size)), y, text, colour, size);
    }

    /// The colour of a dot.
    #[cfg(test)]
    fn at(&self, x: u32, y: u32) -> Rgb {
        self.dots[(y * self.width + x) as usize]
    }

    /// The picture, `scale` pixels to a dot, as rows of `pitch` bytes.
    fn bytes(&self, format: DXGI_FORMAT, scale: u32, pitch: usize) -> Option<Vec<u8>> {
        let mut palette: Vec<(Rgb, Vec<u8>)> = Vec::new();
        let bytes = encode(format, [0; 3])?.len();
        let mut out = vec![0; pitch * (self.height * scale) as usize];
        for y in 0..self.height {
            let top = pitch * (y * scale) as usize;
            for x in 0..self.width {
                let colour = self.dots[(y * self.width + x) as usize];
                let index = match palette.iter().position(|(c, _)| *c == colour) {
                    Some(i) => i,
                    None => {
                        palette.push((colour, encode(format, colour)?));
                        palette.len() - 1
                    }
                };
                let pixel = &palette[index].1;
                for i in 0..scale {
                    let at = top + (x * scale + i) as usize * bytes;
                    out[at..at + bytes].copy_from_slice(pixel);
                }
            }
            for i in 1..scale as usize {
                out.copy_within(top..top + pitch, top + i * pitch);
            }
        }
        Some(out)
    }
}

/// The counters read for it. They grow, and go back to 0 with the frame-rate
/// line (right behind a look of ours).
#[derive(Clone, Copy, Default)]
struct Counters([u64; COUNTERS]);

const COUNTERS: usize = 11;

impl Counters {
    fn now() -> Counters {
        use super::{CARD_CLOCK_US, COPY_BACK, PREPARING};
        #[cfg(feature = "diagnostics")]
        let recording = crate::copystat::peek(crate::copystat::C::RecordNs);
        #[cfg(not(feature = "diagnostics"))]
        let recording = 0;
        let get = |a: &std::sync::atomic::AtomicU64| a.load(Ordering::Relaxed);
        Counters([
            super::worked(),
            get(&CARD_CLOCK_US[0]),
            get(&CARD_CLOCK_US[1]),
            get(&CARD_CLOCK_US[2]),
            get(&PREPARING[3]),
            get(&COPY_BACK[0]),
            get(&COPY_BACK[1]),
            get(&crate::shadow::CARD_STATS[0]),
            crate::draw::dropped_now(),
            recording,
            crate::draw::drawn(),
        ])
    }

    /// What came since `before`, per frame.
    fn since(self, before: Counters, frames: f64) -> [f64; COUNTERS] {
        let mut out = [0.0; COUNTERS];
        for (i, out) in out.iter_mut().enumerate() {
            let (was, is) = (before.0[i], self.0[i]);
            *out = if is >= was { is - was } else { is } as f64 / frames;
        }
        out
    }
}

/// The process's committed memory (private bytes).
fn process_memory() -> u64 {
    use windows_sys::Win32::System::ProcessStatus::{K32GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS};
    use windows_sys::Win32::System::Threading::GetCurrentProcess;
    let mut c = PROCESS_MEMORY_COUNTERS {
        cb: size_of::<PROCESS_MEMORY_COUNTERS>() as u32,
        ..Default::default()
    };
    // SAFETY: our own process and a sized structure.
    unsafe { K32GetProcessMemoryInfo(GetCurrentProcess(), &mut c, c.cb) };
    c.PagefileUsage as u64
}

/// The machine's physical memory in bytes.
fn physical_memory() -> u64 {
    use windows_sys::Win32::System::SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX};
    // SAFETY: plain data the call fills in.
    let mut m: MEMORYSTATUSEX = unsafe { std::mem::zeroed() };
    m.dwLength = size_of::<MEMORYSTATUSEX>() as u32;
    // SAFETY: a sized structure.
    if unsafe { GlobalMemoryStatusEx(&mut m) } != 0 { m.ullTotalPhys } else { 0 }
}

/// The frame generation badge: `per` frames shown for each one rendered.
fn generated(fps: f64, per: u32) -> String {
    match per {
        0 | 1 => "FG OFF".to_owned(),
        per => format!("FG {per}X  {:.0} FPS", fps * f64::from(per)),
    }
}

/// What the panel shows.
#[derive(Clone, Copy, Default, Debug)]
struct Stats {
    fps: f64,
    ms: f64,
    worst: f64,
    per: u32,
    draws: f64,
    dropped: f64,
    submit: f64,
    waits: f64,
    /// The card's share of a frame spent busy, 0 to 1.
    busy: f64,
    behind: f64,
    copy_back: f64,
    up_mb: f64,
    textures_mb: f64,
    recording_ms: f64,
    ram: u64,
    ram_total: u64,
    vram: u64,
    vram_budget: u64,
    shared: u64,
}

/// The numbers. `c`: [`Counters`] per frame, `ms` a frame's time, `worst` the
/// longest frame's.
fn stats(c: &[f64; COUNTERS], ms: f64, worst: f64, host: &Host) -> Stats {
    let [budget, used, _, shared] = host.video_memory().unwrap_or_default();
    let idle = (c[1] / 1e3).min(ms);
    Stats {
        fps: 1e3 / ms.max(0.001),
        ms,
        worst,
        per: crate::streamline::shown_per_frame(),
        draws: c[10],
        dropped: c[8],
        submit: c[0] / 1e3,
        waits: c[3] / 1e3,
        busy: if ms > 0.0 { ((ms - idle) / ms).clamp(0.0, 1.0) } else { 0.0 },
        behind: c[2] / 1e3,
        copy_back: c[5] / 1e3,
        up_mb: c[7] / 1e6,
        textures_mb: c[4] / 1e6,
        recording_ms: c[9] / 1e6,
        ram: process_memory(),
        ram_total: physical_memory(),
        vram: used,
        vram_budget: budget,
        shared,
    }
}

/// Frame rates in the graph, oldest first: 29 seconds of them.
const HISTORY: usize = 58;

/// The card's size in dots, and its inner margin.
const CARD: (u32, u32) = (248, 164);
const PAD: u32 = 8;

/// The colour of a frame rate: green from 30, yellow from 15, red below.
fn rate_colour(fps: f64) -> Rgb {
    if fps >= 30.0 {
        ink::GOOD
    } else if fps >= 15.0 {
        ink::WARN
    } else {
        ink::BAD
    }
}

/// The colour of a memory bar `full` of 1.
fn fill_colour(full: f64) -> Rgb {
    if full >= 0.92 {
        ink::BAD
    } else if full >= 0.8 {
        ink::WARN
    } else {
        ink::ACCENT
    }
}

fn ratio(part: u64, whole: u64) -> f64 {
    if whole == 0 { 0.0 } else { part as f64 / whole as f64 }
}

/// The panel's picture.
fn card(s: &Stats, history: &VecDeque<f32>) -> Canvas {
    let gb = |bytes: u64| bytes as f64 / (1u64 << 30) as f64;
    let (w, h) = CARD;
    let right = w - PAD;
    let mut c = Canvas::new(w, h, ink::CARD);
    // Rim, and the green band on top.
    c.fill(0, h - 1, w, 1, ink::EDGE);
    c.fill(0, 0, 1, h, ink::EDGE);
    c.fill(w - 1, 0, 1, h, ink::EDGE);
    c.fill(0, 0, w, 2, ink::ACCENT);

    // Title, and the frame generation badge.
    c.text(PAD, 8, "VICTORY NVIDIA", ink::MUTED, 1);
    let badge = generated(s.fps, s.per);
    let badge_width = Canvas::measure(&badge, 1) + 8;
    c.fill(right - badge_width, 6, badge_width, 11, ink::TRACK);
    c.text_right(right - 4, 8, &badge, if s.per > 1 { ink::ACCENT } else { ink::MUTED }, 1);

    // The frame rate, large, and the frame's times beside it.
    let fps = format!("{:.1}", s.fps);
    c.text(PAD, 24, &fps, rate_colour(s.fps), 3);
    c.text(PAD + Canvas::measure(&fps, 3) + 5, 38, "FPS", ink::MUTED, 1);
    c.text_right(right, 26, &format!("{:.1} MS", s.ms), ink::TEXT, 1);
    c.text_right(right, 37, &format!("MAX {:.0} MS", s.worst), ink::MUTED, 1);

    // The last half minute of frame rates, a column each, the 30 line dashed.
    let (gx, gy, gw, gh) = (PAD, 52, w - 2 * PAD, 26);
    c.fill(gx, gy, gw, gh, ink::WELL);
    let top = (history.iter().copied().fold(30.0f32, f32::max) / 10.0).ceil() * 10.0;
    let column = gw / HISTORY as u32;
    let start = gx + gw - column * history.len().min(HISTORY) as u32;
    for (i, &rate) in history.iter().take(HISTORY).enumerate() {
        let tall = (((rate / top).clamp(0.0, 1.0) * (gh - 2) as f32).round() as u32).max(1);
        let colour = rate_colour(f64::from(rate));
        let dim = colour.map(|v| (u32::from(v) * 2 / 7) as u8);
        let x = start + i as u32 * column;
        c.fill(x, gy + gh - tall, column - 1, tall, dim);
        c.fill(x, gy + gh - tall, column - 1, 1, colour);
    }
    let thirty = gy + gh - ((30.0 / top) * (gh - 2) as f32).round() as u32;
    for x in (gx..gx + gw).step_by(4) {
        c.fill(x, thirty, 2, 1, ink::EDGE);
    }
    c.text_right(gx + gw - 2, gy + 2, &format!("{top:.0}"), ink::MUTED, 1);

    // Bars: the card's work, its memory and the machine's.
    let (vram, ram) = (ratio(s.vram, s.vram_budget), ratio(s.ram, s.ram_total));
    let bars = [
        ("GPU", s.busy, format!("{:.0}%", s.busy * 100.0), ink::ACCENT),
        ("VRAM", vram, format!("{:.1}/{:.1} GB", gb(s.vram), gb(s.vram_budget)), fill_colour(vram)),
        ("RAM", ram, format!("{:.1}/{:.0} GB", gb(s.ram), gb(s.ram_total)), fill_colour(ram)),
    ];
    let (bx, bar) = (PAD + 30, w - 2 * PAD - 30 - 72);
    for (i, (label, full, value, colour)) in bars.iter().enumerate() {
        let y = 86 + i as u32 * 12;
        c.text(PAD, y, label, ink::MUTED, 1);
        c.fill(bx, y + 1, bar, 5, ink::TRACK);
        c.fill(bx, y + 1, (f64::from(bar) * full.clamp(0.0, 1.0)).round() as u32, 5, *colour);
        c.text_right(right, y, value, ink::TEXT, 1);
    }

    // The rest, smaller.
    c.fill(PAD, 123, w - 2 * PAD, 1, ink::EDGE);
    c.text(PAD, 129, &format!("DRAWS {:.0}", s.draws), ink::TEXT, 1);
    let dropped = if s.dropped >= 1.0 { ink::WARN } else { ink::MUTED };
    c.text_right(right, 129, &format!("DROPPED {:.0}", s.dropped), dropped, 1);
    c.text(PAD, 140, &format!("SUBMIT {:.1}  WAITS {:.1}  IDLE {:.1}", s.submit, s.waits, s.behind), ink::MUTED, 1);
    let last = if cfg!(feature = "diagnostics") {
        format!("REC {:.0} MS  BACK {:.1} MS  SH {:.1} GB", s.recording_ms, s.copy_back, gb(s.shared))
    } else {
        format!("BACK {:.1} MS  UP {:.0} MB  TEX {:.0} MB", s.copy_back, s.up_mb, s.textures_mb)
    };
    c.text(PAD, 151, &last, ink::MUTED, 1);
    c
}

/// The buffers of a picture that size (in dots) and format.
struct Buffers {
    dots: (u32, u32),
    format: DXGI_FORMAT,
    scale: u32,
    pitch: u32,
    uploads: Vec<(ID3D12Resource, *mut u8)>,
    card: ID3D12Resource,
    /// The upload written last.
    turn: usize,
    /// It is not in the card's buffer yet.
    fresh: bool,
}

// SAFETY: free-threaded resources, and memory only written under the presenter's lock.
unsafe impl Send for Buffers {}

impl Buffers {
    fn new(host: &Host, dots: (u32, u32), format: DXGI_FORMAT, scale: u32) -> Option<Buffers> {
        let (width, height) = (dots.0 * scale, dots.1 * scale);
        let pitch = (width * encode(format, [0; 3])?.len() as u32).next_multiple_of(256);
        let bytes = u64::from(pitch) * u64::from(height);
        let uploads = (0..UPLOADS).map(|_| host.upload_buffer(bytes)).collect::<Option<Vec<_>>>()?;
        let heap = D3D12_HEAP_PROPERTIES {
            Type: D3D12_HEAP_TYPE_DEFAULT,
            ..Default::default()
        };
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
            Width: bytes,
            Height: 1,
            DepthOrArraySize: 1,
            MipLevels: 1,
            SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 },
            Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            ..Default::default()
        };
        let mut card: Option<ID3D12Resource> = None;
        // SAFETY: plain creation of a buffer.
        unsafe {
            host.device
                .CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, D3D12_RESOURCE_STATE_COMMON, None, &mut card)
                .ok()?;
        }
        Some(Buffers { dots, format, scale, pitch, uploads, card: card?, turn: 0, fresh: false })
    }

    /// Puts a picture (rows of the buffers' pitch) into the next upload.
    fn put(&mut self, picture: &[u8]) {
        self.turn = (self.turn + 1) % UPLOADS;
        let len = picture.len().min(self.pitch as usize * (self.dots.1 * self.scale) as usize);
        // SAFETY: a mapped upload buffer of the picture's size, which the card read a second or more ago.
        unsafe { std::ptr::copy_nonoverlapping(picture.as_ptr(), self.uploads[self.turn].1, len) };
        self.fresh = true;
    }

    /// Records the copy of the picture onto `back` (of `width` x `height`, in
    /// the state to be copied into), its upper left corner at `at`.
    fn copy(&mut self, list: &ID3D12GraphicsCommandList, back: &ID3D12Resource, at: (u32, u32), (width, height): (u32, u32)) {
        let (w, h) = (self.dots.0 * self.scale, self.dots.1 * self.scale);
        if at.0 >= width || at.1 >= height {
            return;
        }
        // SAFETY: an open list and live resources; the box lies within both.
        unsafe {
            if std::mem::take(&mut self.fresh) {
                list.CopyResource(&self.card, &self.uploads[self.turn].0);
                list.ResourceBarrier(&[transition(&self.card, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COPY_SOURCE)]);
            }
            let from = D3D12_TEXTURE_COPY_LOCATION {
                pResource: std::mem::transmute_copy(&self.card),
                Type: D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
                Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
                    PlacedFootprint: D3D12_PLACED_SUBRESOURCE_FOOTPRINT {
                        Offset: 0,
                        Footprint: D3D12_SUBRESOURCE_FOOTPRINT {
                            Format: self.format,
                            Width: w,
                            Height: h,
                            Depth: 1,
                            RowPitch: self.pitch,
                        },
                    },
                },
            };
            let to = D3D12_TEXTURE_COPY_LOCATION {
                pResource: std::mem::transmute_copy(back),
                Type: D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
                Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 { SubresourceIndex: 0 },
            };
            let part = D3D12_BOX { left: 0, top: 0, front: 0, right: w.min(width - at.0), bottom: h.min(height - at.1), back: 1 };
            list.CopyTextureRegion(&to, at.0, at.1, 0, &from, Some(&part));
        }
    }
}

/// The panel of a presenter.
pub(super) struct Panel {
    since: Instant,
    frames: u32,
    last: Instant,
    worst: f64,
    before: Counters,
    stats: Option<Stats>,
    history: VecDeque<f32>,
    changed: bool,
    buffers: Option<Buffers>,
    failed: bool,
}

impl Panel {
    pub(super) fn new() -> Panel {
        let now = Instant::now();
        Panel {
            since: now,
            frames: 0,
            last: now,
            worst: 0.0,
            before: Counters::default(),
            stats: None,
            history: VecDeque::with_capacity(HISTORY),
            changed: false,
            buffers: None,
            failed: false,
        }
    }

    /// A frame was presented; `line`: the counters go back to 0 right behind
    /// this call. (Not shown it asks for the key's state and no more.)
    pub(super) fn frame(&mut self, line: bool) {
        if pressed() {
            shown().fetch_xor(true, Ordering::Relaxed);
        }
        if !shown().load(Ordering::Relaxed) {
            self.frames = 0;
            return;
        }
        let now = Instant::now();
        if self.frames == 0 && now - self.last > 2 * EVERY {
            // (Shown from here on.)
            (self.since, self.last, self.worst, self.before) = (now, now, 0.0, Counters::now());
            self.frames = 0;
        }
        self.frames += 1;
        self.worst = self.worst.max((now - self.last).as_secs_f64() * 1e3);
        self.last = now;
        let elapsed = now - self.since;
        if elapsed < EVERY && !(line && elapsed * 2 >= EVERY) {
            return;
        }
        let Some(host) = super::host() else { return };
        let frames = f64::from(self.frames);
        let counters = Counters::now();
        let c = counters.since(self.before, frames);
        self.before = counters;
        let stats = stats(&c, elapsed.as_secs_f64() * 1e3 / frames, self.worst, host);
        if self.history.len() >= HISTORY {
            self.history.pop_front();
        }
        self.history.push_back(stats.fps as f32);
        self.stats = Some(stats);
        self.changed = true;
        (self.since, self.frames, self.worst) = (now, 0, 0.0);
    }

    /// Records the copy of the card onto `back`, a buffer of the swap chain of
    /// that size and format in the state to be copied into.
    pub(super) fn draw(
        &mut self,
        host: &Host,
        list: &HostList,
        back: &ID3D12Resource,
        (width, height): (u32, u32),
        format: DXGI_FORMAT,
    ) {
        if !shown().load(Ordering::Relaxed) || self.failed {
            return;
        }
        let Some(stats) = self.stats else { return };
        // Not the title's: the frame recorder leaves it out.
        #[cfg(feature = "diagnostics")]
        let _ours = crate::replay::record::unrecorded();
        let scale = scale(height);
        if self.buffers.as_ref().is_none_or(|b| (b.format, b.scale) != (format, scale)) {
            // (What the card may still read stays: a picture's size changes once or twice in a run.)
            std::mem::forget(self.buffers.take());
            self.buffers = Buffers::new(host, CARD, format, scale);
            self.failed = self.buffers.is_none();
            self.changed = true;
        }
        let Some(buffers) = &mut self.buffers else { return };
        if std::mem::take(&mut self.changed) {
            match card(&stats, &self.history).bytes(format, scale, buffers.pitch as usize) {
                Some(picture) => buffers.put(&picture),
                None => {
                    self.failed = true;
                    return;
                }
            }
        }
        buffers.copy(&list.list, back, (12 * scale, 12 * scale), (width, height));
    }
}

/// How long the start's notice stays.
const NOTICE_FOR: Duration = Duration::from_secs(30);
/// The longest notice line, in characters.
const NOTICE_COLUMNS: u32 = 52;

/// What this card does for frame generation, said at the top of the picture
/// for the first [`NOTICE_FOR`] of a run (`crate::streamline::notice`); in
/// every build, nothing without a notice.
pub(super) struct Notice {
    lines: Vec<String>,
    shape: Shape,
    since: Option<Instant>,
    buffers: Option<Buffers>,
    written: bool,
    done: bool,
}

impl Notice {
    pub(super) fn new() -> Notice {
        // The first start of a new victory.exe says first that it restarts by itself (menu.rs).
        let warmup = super::menu::warmup_seconds().map(super::menu::warmup_notice).unwrap_or_default();
        let lines: Vec<String> =
            warmup.into_iter().chain(crate::streamline::notice()).map(|l| l.to_ascii_uppercase()).collect();
        let columns = lines.iter().map(|l| l.len() as u32).max().unwrap_or(0).min(NOTICE_COLUMNS);
        let shape = Shape { columns, lines: lines.len() as u32 };
        Notice { done: lines.is_empty(), lines, shape, since: None, buffers: None, written: false }
    }

    /// Records the copy of the notice onto `back` (as [`Panel::draw`]), at
    /// the top in the middle, while it is due.
    pub(super) fn draw(&mut self, host: &Host, list: &HostList, back: &ID3D12Resource, (width, height): (u32, u32), format: DXGI_FORMAT) {
        if self.done {
            return;
        }
        let since = *self.since.get_or_insert_with(Instant::now);
        if since.elapsed() > NOTICE_FOR {
            // (Its buffers stay: the card may still read them.)
            std::mem::forget(self.buffers.take());
            self.done = true;
            return;
        }
        #[cfg(feature = "diagnostics")]
        let _ours = crate::replay::record::unrecorded();
        let scale = scale(height);
        if self.buffers.as_ref().is_none_or(|b| (b.format, b.scale) != (format, scale)) {
            std::mem::forget(self.buffers.take());
            self.buffers = Buffers::new(host, dots(self.shape), format, scale);
            self.written = false;
            if self.buffers.is_none() {
                self.done = true;
                return;
            }
        }
        let Some(buffers) = &mut self.buffers else { return };
        if !std::mem::replace(&mut self.written, true) {
            let Some(colours) = colours(format) else { return };
            buffers.put(&painted(&self.lines, self.shape, scale, colours, buffers.pitch as usize));
        }
        let w = dots(self.shape).0 * scale;
        let at = (width.saturating_sub(w) / 2, 24 * scale);
        buffers.copy(&list.list, back, at, (width, height));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Every character the lines use has its own picture, and no two look
    /// alike.
    #[test]
    fn characters_differ() {
        let used: Vec<u8> = (b'0'..=b'9').chain(b'A'..=b'Z').chain(*b"./-% ").collect();
        for (i, a) in used.iter().enumerate() {
            assert_ne!(glyph(*a), glyph(b'#'), "{} has a picture", *a as char);
            assert!(glyph(*a).iter().all(|row| row >> GLYPH.0 == 0));
            for b in &used[i + 1..] {
                assert_ne!(glyph(*a), glyph(*b), "{} {}", *a as char, *b as char);
            }
        }
    }

    /// The frame generation badge says what is shown, and fits beside the title.
    #[test]
    fn generated_frames_are_told() {
        assert_eq!(generated(27.5, 1), "FG OFF");
        assert_eq!(generated(27.5, 6), "FG 6X  165 FPS");
        let title = Canvas::measure("VICTORY NVIDIA", 1);
        assert!(PAD + title + 4 + Canvas::measure(&generated(999.9, 6), 1) + 8 + PAD <= CARD.0);
    }

    fn busy() -> Stats {
        Stats {
            fps: 9999.9,
            ms: 9999.9,
            worst: 99999.0,
            per: 4,
            draws: 99999.0,
            dropped: 9999.0,
            submit: 999.9,
            waits: 999.9,
            busy: 1.0,
            behind: 999.9,
            copy_back: 999.9,
            up_mb: 9999.0,
            textures_mb: 9999.0,
            recording_ms: 9999.0,
            ram: 99 << 30,
            ram_total: 128 << 30,
            vram: 31 << 30,
            vram_budget: 32 << 30,
            shared: 99 << 30,
        }
    }

    /// The card has its band, rim and colours; big numbers stay on it.
    #[test]
    fn the_card_is_painted() {
        let history: VecDeque<f32> = (0..HISTORY + 5).map(|i| i as f32).collect();
        let c = card(&busy(), &history);
        assert_eq!((c.width, c.height), CARD);
        assert_eq!(c.at(CARD.0 / 2, 0), ink::ACCENT);
        assert_eq!(c.at(0, CARD.1 / 2), ink::EDGE);
        assert_eq!(c.at(CARD.0 / 2, CARD.1 - 1), ink::EDGE);
        // The widest lines end inside the card's margin.
        for line in [
            "SUBMIT 999.9  WAITS 999.9  IDLE 999.9",
            "BACK 999.9 MS  UP 9999 MB  TEX 9999 MB",
            "REC 9999 MS  BACK 999.9 MS  SH 99.0 GB",
        ] {
            assert!(PAD + Canvas::measure(line, 1) <= CARD.0 - PAD, "{line}");
        }
        // A fast frame rate is green, a slow one red.
        assert_eq!(rate_colour(60.0), ink::GOOD);
        assert_eq!(rate_colour(9.0), ink::BAD);
        let slow = card(&Stats { fps: 8.0, ..busy() }, &VecDeque::new());
        let digit = (0..CARD.1).flat_map(|y| (PAD..PAD + 15).map(move |x| (x, y))).any(|(x, y)| slow.at(x, y) == ink::BAD);
        assert!(digit);
    }

    /// Writes a picture of the card with made-up numbers to the file
    /// `VICTORY_PANEL_PICTURE` names (a PPM), to look at it without the game.
    #[test]
    #[ignore = "writes a file; run by hand"]
    fn picture_of_the_card() {
        let Some(path) = std::env::var_os("VICTORY_PANEL_PICTURE") else { return };
        let history: VecDeque<f32> = (0..HISTORY).map(|i| 22.0 + 9.0 * ((i as f32) / 6.0).sin() + (i % 7) as f32 * 0.8).collect();
        let s = Stats {
            fps: 29.4, ms: 34.0, worst: 36.0, per: 2, draws: 8412.0, dropped: 0.0, submit: 0.8, waits: 0.0,
            busy: 0.47, behind: 0.7, copy_back: 0.0, up_mb: 0.0, textures_mb: 3.0, recording_ms: 0.0,
            ram: 10_400 << 20, ram_total: 40 << 30, vram: 9_800 << 20, vram_budget: 10_900 << 20, shared: 1_300 << 20,
        };
        let c = card(&s, &history);
        let mut out = format!("P6 {} {} 255
", c.width, c.height).into_bytes();
        out.extend(c.dots.iter().flatten());
        std::fs::write(path, out).unwrap();
    }

    /// A card turns into pixels of the format, each dot `scale` of them.
    #[test]
    fn the_card_becomes_pixels() {
        let c = card(&busy(), &VecDeque::new());
        for scale in [1, 2, 3] {
            let pitch = (CARD.0 * scale * 4).next_multiple_of(256) as usize;
            let picture = c.bytes(DXGI_FORMAT_B8G8R8A8_UNORM, scale, pitch).unwrap();
            assert_eq!(picture.len(), pitch * (CARD.1 * scale) as usize);
            let at = |x: u32, y: u32| &picture[y as usize * pitch + x as usize * 4..][..4];
            let [r, g, b] = ink::ACCENT;
            assert_eq!(at(CARD.0 * scale / 2, scale - 1), [b, g, r, 0xFF]);
            let [r, g, b] = ink::CARD;
            assert_eq!(at(PAD * scale - 1, 20 * scale), [b, g, r, 0xFF]);
        }
    }

    #[test]
    fn a_box_is_painted() {
        let lines = vec!["I".to_owned(), " i".to_owned()];
        for scale in [1, 2, 4] {
            let shape = Shape { columns: 40, lines: 10 };
            let (width, height) = dots(shape);
            let pitch = (width * scale * 4).next_multiple_of(256) as usize;
            let colours = colours(DXGI_FORMAT_R10G10B10A2_UNORM).unwrap();
            let picture = painted(&lines, shape, scale, colours, pitch);
            assert_eq!(picture.len(), pitch * (height * scale) as usize);
            let at = |x: u32, y: u32| &picture[y as usize * pitch + x as usize * 4..][..4];
            // The rim is black, the first letter's top row lit in its middle.
            assert_eq!(at(0, 0), colours[0]);
            assert_eq!(at((RIM + 2) * scale, RIM * scale), colours[1]);
            assert_eq!(at((RIM + 2) * scale + scale - 1, RIM * scale + scale - 1), colours[1]);
            assert_eq!(at(RIM * scale, RIM * scale), colours[0]);
            // Small letters are shown as capitals, a line and a cell on.
            assert_eq!(at((RIM + CELL.0 + 2) * scale, (RIM + CELL.1) * scale), colours[1]);
            // Nothing past a line's end.
            assert_eq!(at((RIM + CELL.0 * 2 + 2) * scale, (RIM + CELL.1) * scale), colours[0]);
        }
    }

    #[test]
    fn counters_that_went_back_to_nothing_count_from_there() {
        let (mut a, mut b) = (Counters::default(), Counters::default());
        (a.0[0], b.0[0]) = (10, 30);
        (a.0[1], b.0[1]) = (50, 20);
        let c = b.since(a, 10.0);
        assert_eq!((c[0], c[1]), (2.0, 2.0));
    }
}
