//! NativeWrite presentation bridge.
//!
//! A small, stable C ABI over the DeckCraft engine (https://github.com/storytold/deckcraft,
//! MIT OR Apache-2.0). NativeWrite's WinUI front end calls it through P/Invoke:
//!
//! * a [`Session`](deckcraft_engine::Session) per open presentation: every edit is a DeckCraft
//!   command (`slide.new`, `format.bold`, `animation.add`, `file.save`…) with JSON parameters,
//!   plus pointer and key routing for direct manipulation and in-place text editing;
//! * immutable presentation snapshots that render on any thread (thumbnails, editor canvas);
//! * a slide-show player that produces animated frames and transitions at a given clock time.
//!
//! Every export catches panics, so a bug in the engine never unwinds into .NET. Strings returned
//! to the caller are UTF-8, NUL-terminated and must be released with [`nwdeck_free_string`].

use std::ffi::{CStr, CString, c_char};
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::Arc;

use deckcraft_anim::{ShowAction, ShowState, Timeline};
use deckcraft_engine::model::{Presentation, ShapeId};
use deckcraft_engine::{Mods, PointerEvent, PointerKind, Session};
use deckcraft_render::{ParaState, RenderOpts, ShapeState};
use serde_json::{Value, json};

pub const ABI_VERSION: u32 = 1;

/// One open presentation (engine session) plus an optional running slide show.
pub struct Handle {
    session: Session,
    show: Option<ShowPlayer>,
}

/// An immutable presentation snapshot that can be rendered from any thread.
pub struct Snapshot(Arc<Presentation>);

fn guard<T>(fallback: T, f: impl FnOnce() -> T) -> T {
    catch_unwind(AssertUnwindSafe(f)).unwrap_or(fallback)
}

fn to_c(s: String) -> *mut c_char {
    CString::new(s.replace('\0', " ")).map(CString::into_raw).unwrap_or(std::ptr::null_mut())
}

fn result_json(r: deckcraft_engine::Result<Value>) -> *mut c_char {
    to_c(match r {
        Ok(v) => json!({ "ok": true, "result": v }).to_string(),
        Err(e) => json!({ "ok": false, "error": e.to_string() }).to_string(),
    })
}

/// # Safety
/// `p` must be null or a valid NUL-terminated string.
unsafe fn str_arg<'a>(p: *const c_char) -> &'a str {
    if p.is_null() {
        return "";
    }
    // SAFETY: caller guarantees a valid C string.
    unsafe { CStr::from_ptr(p) }.to_str().unwrap_or("")
}

/// # Safety
/// `h` must be null or a pointer returned by [`nwdeck_session_new`] not yet freed.
unsafe fn handle<'a>(h: *mut Handle) -> Option<&'a mut Handle> {
    // SAFETY: caller guarantees validity and exclusive access for the call.
    unsafe { h.as_mut() }
}

#[unsafe(no_mangle)]
pub extern "C" fn nwdeck_abi_version() -> u32 {
    ABI_VERSION
}

/// # Safety
/// `s` must be null or a string returned by this library.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_free_string(s: *mut c_char) {
    if !s.is_null() {
        // SAFETY: produced by CString::into_raw in this library.
        drop(unsafe { CString::from_raw(s) });
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn nwdeck_session_new() -> *mut Handle {
    guard(std::ptr::null_mut(), || Box::into_raw(Box::new(Handle { session: Session::new(), show: None })))
}

/// # Safety
/// `h` must be a pointer from [`nwdeck_session_new`]; it is invalid afterwards.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_session_free(h: *mut Handle) {
    if !h.is_null() {
        // SAFETY: created by Box::into_raw above.
        let _ = catch_unwind(AssertUnwindSafe(|| drop(unsafe { Box::from_raw(h) })));
    }
}

/// Runs a DeckCraft command. Returns `{"ok":true,"result":…}` or `{"ok":false,"error":"…"}`.
///
/// # Safety
/// Pointers must be valid; `params_json` may be null (no parameters).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_execute(h: *mut Handle, id: *const c_char, params_json: *const c_char) -> *mut c_char {
    guard(to_c(r#"{"ok":false,"error":"internal error"}"#.into()), || {
        // SAFETY: forwarded caller guarantees.
        let (Some(h), id, params) = (unsafe { handle(h) }, unsafe { str_arg(id) }, unsafe { str_arg(params_json) }) else {
            return to_c(r#"{"ok":false,"error":"no session"}"#.into());
        };
        let params: Value = if params.trim().is_empty() { json!({}) } else { serde_json::from_str(params).unwrap_or(json!({})) };
        result_json(h.session.execute(id, &params))
    })
}

/// The command registry as JSON: id, label, params doc, enabled now (with the reason when not).
///
/// # Safety
/// `h` must be valid.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_commands(h: *mut Handle) -> *mut c_char {
    guard(std::ptr::null_mut(), || {
        // SAFETY: forwarded caller guarantee.
        let Some(h) = (unsafe { handle(h) }) else { return std::ptr::null_mut() };
        to_c(serde_json::to_string(&h.session.commands()).unwrap_or_else(|_| "[]".into()))
    })
}

/// Pointer gesture on the current slide, in slide points. `kind`: 0 down, 1 drag, 2 up, 3 move,
/// 4 double click, 5 triple click, 6 context click. `pressure` < 0 means none (mouse/touch).
///
/// # Safety
/// `h` must be valid.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_pointer(h: *mut Handle, kind: i32, x: f64, y: f64, mods: u32, tol: f64, pressure: f32) -> *mut c_char {
    guard(std::ptr::null_mut(), || {
        // SAFETY: forwarded caller guarantee.
        let Some(h) = (unsafe { handle(h) }) else { return std::ptr::null_mut() };
        let kind = match kind {
            1 => PointerKind::Drag,
            2 => PointerKind::Up,
            3 => PointerKind::Move,
            4 => PointerKind::DoubleClick,
            5 => PointerKind::TripleClick,
            6 => PointerKind::ContextClick,
            _ => PointerKind::Down,
        };
        let ev = PointerEvent {
            kind,
            x,
            y,
            mods: mods_of(mods),
            tol,
            pressure: (pressure >= 0.0).then_some(pressure),
        };
        result_json(h.session.pointer(ev))
    })
}

fn mods_of(m: u32) -> Mods {
    Mods { shift: m & 1 != 0, alt: m & 2 != 0, cmd: m & 4 != 0 }
}

/// Key press in DeckCraft's key naming (`ArrowLeft`, `Enter`, `Backspace`, `a`…). Bits: 1 shift,
/// 2 alt, 4 ctrl.
///
/// # Safety
/// Pointers must be valid.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_key(h: *mut Handle, key: *const c_char, mods: u32) -> *mut c_char {
    guard(std::ptr::null_mut(), || {
        // SAFETY: forwarded caller guarantees.
        let (Some(h), key) = (unsafe { handle(h) }, unsafe { str_arg(key) }) else { return std::ptr::null_mut() };
        result_json(h.session.key(key, mods_of(mods)))
    })
}

/// Types text at the caret (in-place text editing).
///
/// # Safety
/// Pointers must be valid.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_type_text(h: *mut Handle, text: *const c_char) -> *mut c_char {
    guard(std::ptr::null_mut(), || {
        // SAFETY: forwarded caller guarantees.
        let (Some(h), text) = (unsafe { handle(h) }, unsafe { str_arg(text) }) else { return std::ptr::null_mut() };
        result_json(h.session.type_text(text))
    })
}

/// Selects the pointer tool: `{"kind":"select"}`, `{"kind":"textBox"}`, `{"kind":"shape","preset":"rect"}`.
///
/// # Safety
/// Pointers must be valid.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_set_tool(h: *mut Handle, tool_json: *const c_char) -> bool {
    guard(false, || {
        // SAFETY: forwarded caller guarantees.
        let (Some(h), tool) = (unsafe { handle(h) }, unsafe { str_arg(tool_json) }) else { return false };
        match serde_json::from_str(tool) {
            Ok(t) => {
                h.session.set_tool(t);
                true
            }
            Err(_) => false,
        }
    })
}

/// Permanently inserts handwriting into slide `slide` as DeckCraft ink shapes (saved to PPTX as
/// ink). `strokes_json`: `[{"mode":"pen"|"highlighter","color":[r,g,b,a],"width":pt,"points":[[x,y,p],…]}]`
/// in slide points; `p` < 0 means no pressure. The previous tool is restored afterwards.
/// Returns `{"ok":true,"result":{"strokes":n}}`.
///
/// # Safety
/// Pointers must be valid.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_commit_ink(h: *mut Handle, slide: u32, strokes_json: *const c_char) -> *mut c_char {
    guard(std::ptr::null_mut(), || {
        // SAFETY: forwarded caller guarantees.
        let (Some(h), js) = (unsafe { handle(h) }, unsafe { str_arg(strokes_json) }) else { return std::ptr::null_mut() };
        let strokes: Value = serde_json::from_str(js).unwrap_or(json!([]));
        let Some(list) = strokes.as_array() else { return result_json(Err(deckcraft_engine::EngineError::Other("strokes must be an array".into()))) };
        if let Err(e) = h.session.execute("slide.go", &json!({ "index": slide })) {
            return result_json(Err(e));
        }
        let previous = h.session.tool.kind.clone();
        let mut n = 0;
        for st in list {
            let c = st["color"].as_array().cloned().unwrap_or_default();
            let ch = |i: usize, d: u64| c.get(i).and_then(Value::as_u64).unwrap_or(d).min(255) as u8;
            let color = deckcraft_engine::model::Rgba { r: ch(0, 0), g: ch(1, 0), b: ch(2, 0), a: ch(3, 255) };
            let mode = st["mode"].as_str().unwrap_or("pen").to_string();
            let width = st["width"].as_f64().unwrap_or(2.0).clamp(0.25, 100.0);
            h.session.set_tool(deckcraft_engine::ToolKind::Ink { mode, color, width });
            let pts: Vec<(f64, f64, f32)> = st["points"]
                .as_array()
                .map(|a| {
                    a.iter()
                        .filter_map(|p| Some((p.get(0)?.as_f64()?, p.get(1)?.as_f64()?, p.get(2).and_then(Value::as_f64).unwrap_or(-1.0) as f32)))
                        .collect()
                })
                .unwrap_or_default();
            if pts.is_empty() {
                continue;
            }
            let ev = |kind, (x, y, p): (f64, f64, f32)| PointerEvent { kind, x, y, mods: Mods::default(), tol: 3.0, pressure: (p >= 0.0).then_some(p) };
            let _ = h.session.pointer(ev(PointerKind::Down, pts[0]));
            for &p in &pts[1..] {
                let _ = h.session.pointer(ev(PointerKind::Drag, p));
            }
            let _ = h.session.pointer(ev(PointerKind::Up, *pts.last().unwrap_or(&pts[0])));
            n += 1;
        }
        h.session.set_tool(previous);
        result_json(Ok(json!({ "strokes": n })))
    })
}

/// Editor state for the front end: document, current slide, selection boxes, caret, undo state.
///
/// # Safety
/// `h` must be valid.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_state(h: *mut Handle) -> *mut c_char {
    guard(std::ptr::null_mut(), || {
        // SAFETY: forwarded caller guarantee.
        let Some(h) = (unsafe { handle(h) }) else { return std::ptr::null_mut() };
        to_c(state_json(&h.session).to_string())
    })
}

fn state_json(s: &Session) -> Value {
    let Some(st) = s.active() else { return json!({ "open": false }) };
    let doc = &st.doc;
    let sel = &st.selection;
    let caret = sel.text.as_ref().and_then(|t| deckcraft_engine::cmd::text::caret_line(st, t));
    let ctx = st.current_slide().and_then(|slide| deckcraft_model::resolve::Ctx::for_slide(doc, slide));
    let boxes: Vec<Value> = st
        .selected_shapes()
        .iter()
        .filter_map(|sh| {
            let x = match &ctx { Some(c) => deckcraft_model::resolve::xfrm(c, sh), None => sh.xfrm? };
            Some(json!({ "id": sh.id.0, "x": x.x, "y": x.y, "w": x.w, "h": x.h, "rot": x.rot, "locked": sh.locked, "name": sh.name }))
        })
        .collect();
    json!({
        "open": true,
        "title": st.title(),
        "path": st.path,
        "dirty": st.is_dirty(),
        "revision": st.revision,
        "slideCount": doc.slides.len(),
        "slide": sel.slide,
        "slideWidth": doc.slide_size.width,
        "slideHeight": doc.slide_size.height,
        "selection": boxes,
        "editingText": sel.text.as_ref().map(|t| t.shape.0),
        "caret": caret.map(|(a, b)| json!([a.x, a.y, b.x, b.y])),
        "canUndo": !st.history.undo.is_empty(),
        "canRedo": !st.history.redo.is_empty(),
        "missingFonts": st.missing_fonts,
        "hidden": doc.slides.iter().map(|sl| sl.hidden).collect::<Vec<_>>(),
        "slideKeys": doc.slides.iter().map(|sl| Arc::as_ptr(sl) as usize as u64).collect::<Vec<_>>(),
        "slideIds": doc.slides.iter().map(|sl| sl.id.0).collect::<Vec<_>>(),
    })
}

/// Takes an immutable snapshot of the active presentation (null when none is open).
///
/// # Safety
/// `h` must be valid.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_snapshot(h: *mut Handle) -> *mut Snapshot {
    guard(std::ptr::null_mut(), || {
        // SAFETY: forwarded caller guarantee.
        let Some(h) = (unsafe { handle(h) }) else { return std::ptr::null_mut() };
        h.session.active().map(|d| Box::into_raw(Box::new(Snapshot(d.doc.clone())))).unwrap_or(std::ptr::null_mut())
    })
}

/// # Safety
/// `s` must be a pointer from [`nwdeck_snapshot`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_snapshot_free(s: *mut Snapshot) {
    if !s.is_null() {
        // SAFETY: created by Box::into_raw.
        let _ = catch_unwind(AssertUnwindSafe(|| drop(unsafe { Box::from_raw(s) })));
    }
}

/// Renders slide `index` of a snapshot to premultiplied RGBA (`width*height*4` bytes at `out`).
/// `edit` draws placeholder prompts and outlines (editor canvas). Thread-safe per snapshot.
///
/// # Safety
/// `s` must be valid and `out` must point to at least `out_len` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_render(s: *const Snapshot, index: u32, width: u32, height: u32, edit: bool, threads: u16, out: *mut u8, out_len: usize) -> bool {
    guard(false, || {
        // SAFETY: caller guarantees validity.
        let Some(snap) = (unsafe { s.as_ref() }) else { return false };
        let pres = &snap.0;
        if index as usize >= pres.slides.len() || width == 0 || height == 0 {
            return false;
        }
        let opts = RenderOpts {
            scale: width as f64 / pres.slide_size.width.max(1.0),
            size: Some((width, height)),
            edit,
            threads,
            ..Default::default()
        };
        let img = deckcraft_render::render_slide(pres, index as usize, &opts);
        // SAFETY: caller provides the buffer.
        unsafe { copy_out(&img, out, out_len) }
    })
}

/// # Safety
/// `out` must point to `out_len` writable bytes.
unsafe fn copy_out(img: &deckcraft_render::Image, out: *mut u8, out_len: usize) -> bool {
    let n = img.pixels.len().min(out_len);
    if out.is_null() || n == 0 {
        return false;
    }
    // SAFETY: bounds checked above; buffers don't overlap.
    unsafe { std::ptr::copy_nonoverlapping(img.pixels.as_ptr(), out, n) };
    true
}

/// Slide size in points and slide count of a snapshot: writes [w, h] and returns the count.
///
/// # Safety
/// `s` must be valid; `size` must point to two doubles.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_snapshot_info(s: *const Snapshot, size: *mut f64) -> u32 {
    guard(0, || {
        // SAFETY: caller guarantees validity.
        let Some(snap) = (unsafe { s.as_ref() }) else { return 0 };
        if !size.is_null() {
            // SAFETY: caller provides two doubles.
            unsafe {
                *size = snap.0.slide_size.width;
                *size.add(1) = snap.0.slide_size.height;
            }
        }
        snap.0.slides.len() as u32
    })
}

// ---- Slide show -----------------------------------------------------------------------------

/// Plays a presentation: steps, animation clocks and transitions over a fixed snapshot.
struct ShowPlayer {
    pres: Arc<Presentation>,
    state: ShowState,
    timeline: Timeline,
    timeline_slide: usize,
    /// Clock time the current step started playing.
    step_start: f64,
    /// Clock time the current slide's transition started (None = no transition running).
    transition_start: Option<f64>,
    /// Clock time the slide was entered (auto-advance).
    entered: f64,
    now: f64,
}

impl ShowPlayer {
    fn new(pres: Arc<Presentation>, from: usize, now: f64) -> ShowPlayer {
        let state = ShowState::start_at(&pres, from);
        let timeline = ShowState::timeline(&pres, state.slide);
        let mut p = ShowPlayer { timeline_slide: state.slide, pres, state, timeline, step_start: now, transition_start: Some(now), entered: now, now };
        p.enter_slide(now);
        p
    }

    fn enter_slide(&mut self, now: f64) {
        self.timeline = ShowState::timeline(&self.pres, self.state.slide);
        self.timeline_slide = self.state.slide;
        self.entered = now;
        self.step_start = now;
        let has_transition = self.pres.slides.get(self.state.slide).and_then(|s| s.transition.as_ref()).is_some_and(|t| t.kind != "none" && t.duration_ms > 0);
        self.transition_start = has_transition.then_some(now);
    }

    fn transition_ms(&self) -> f64 {
        self.pres.slides.get(self.state.slide).and_then(|s| s.transition.as_ref()).map(|t| t.duration_ms as f64).unwrap_or(0.0)
    }

    fn apply(&mut self, a: ShowAction, now: f64) {
        match a {
            ShowAction::Slide(_) => self.enter_slide(now),
            ShowAction::PlayStep(_) => self.step_start = now,
            _ => {}
        }
    }

    /// Advances clocks; returns true while something is moving (caller keeps rendering frames).
    fn tick(&mut self, now: f64) -> bool {
        self.now = now;
        if self.state.ended {
            return false;
        }
        if let Some(ts) = self.transition_start {
            if (now - ts) * 1000.0 < self.transition_ms() {
                return true;
            }
            self.transition_start = None;
            self.step_start = now;
        }
        if self.state.playing {
            let dur = self.timeline.step_duration(self.state.step);
            if now - self.step_start >= dur {
                let a = self.state.step_done(&self.pres);
                self.apply(a, now);
                return self.state.playing || matches!(a, ShowAction::Slide(_));
            }
            return true;
        }
        if self.state.auto_advance_due(&self.pres, now - self.entered) {
            let a = self.state.next(&self.pres);
            self.apply(a, now);
            return true;
        }
        self.state.advance_after(&self.pres).is_some()
    }

    fn render(&self, width: u32, height: u32, threads: u16) -> deckcraft_render::Image {
        let pres = &self.pres;
        let size = Some((width, height));
        let scale = width as f64 / pres.slide_size.width.max(1.0);
        if self.state.ended {
            return deckcraft_render::Image { width, height, pixels: [0u8, 0, 0, 255].repeat((width * height) as usize) };
        }
        if let Some(ts) = self.transition_start {
            let ms = self.transition_ms().max(1.0);
            let t = ((self.now - ts) * 1000.0 / ms).clamp(0.0, 1.0);
            let opts = RenderOpts { scale, size, threads, ..Default::default() };
            return deckcraft_render::render_transition(pres, self.state.slide, t, &opts);
        }
        let step = self.state.step;
        let t = if self.state.playing { self.now - self.step_start } else { 0.0 };
        let tl = &self.timeline;
        let f = |id: ShapeId| {
            let a = tl.state_ordered(id, None, step, t, &[], &[]);
            ShapeState {
                visible: a.visible,
                opacity: a.opacity,
                offset: deckcraft_geom::Vec2::new(a.offset_x, a.offset_y),
                scale: (a.scale_x, a.scale_y),
                rotate: a.rotate,
                clip: a.clip,
                tint: a.tint,
                paras: tl
                    .paragraph_targets(id)
                    .into_iter()
                    .map(|p| {
                        let a = tl.state(id, Some(p), step, t);
                        (p, ParaState { visible: a.visible, opacity: a.opacity, offset: deckcraft_geom::Vec2::new(a.offset_x, a.offset_y) })
                    })
                    .collect(),
            }
        };
        let opts = RenderOpts { scale, size, state: Some(&f), threads, ..Default::default() };
        deckcraft_render::render_slide(pres, self.state.slide, &opts)
    }

    fn info(&self) -> Value {
        json!({
            "slide": self.state.slide,
            "step": self.state.step,
            "steps": ShowState::steps(&self.pres, self.state.slide),
            "playing": self.state.playing,
            "ended": self.state.ended,
            "inTransition": self.transition_start.is_some(),
            "slideCount": self.pres.slides.len(),
            "next": self.state.peek_next(&self.pres),
        })
    }
}

/// Starts a slide show of the active presentation at slide `from` (clock `now` in seconds).
///
/// # Safety
/// `h` must be valid.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_show_start(h: *mut Handle, from: u32, now: f64) -> bool {
    guard(false, || {
        // SAFETY: forwarded caller guarantee.
        let Some(h) = (unsafe { handle(h) }) else { return false };
        let Some(doc) = h.session.active().map(|d| d.doc.clone()) else { return false };
        if doc.slides.is_empty() {
            return false;
        }
        let last = doc.slides.len() - 1;
        h.show = Some(ShowPlayer::new(doc, (from as usize).min(last), now));
        true
    })
}

/// Show navigation: 0 next (step or slide), 1 previous, 2 go to `arg`, 3 end show.
/// Returns the show state as JSON.
///
/// # Safety
/// `h` must be valid.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_show_nav(h: *mut Handle, op: i32, arg: u32, now: f64) -> *mut c_char {
    guard(std::ptr::null_mut(), || {
        // SAFETY: forwarded caller guarantee.
        let Some(h) = (unsafe { handle(h) }) else { return std::ptr::null_mut() };
        if op == 3 {
            h.show = None;
            return to_c(json!({ "ended": true, "closed": true }).to_string());
        }
        let Some(p) = h.show.as_mut() else { return to_c(json!({ "closed": true }).to_string()) };
        p.tick(now);
        let a = match op {
            0 if p.transition_start.is_some() => {
                // A click during a transition finishes it.
                p.transition_start = None;
                p.step_start = now;
                ShowAction::None
            }
            0 => p.state.next(&p.pres),
            1 => p.state.prev(&p.pres),
            2 => p.state.goto(&p.pres, arg as usize),
            _ => ShowAction::None,
        };
        p.apply(a, now);
        to_c(p.info().to_string())
    })
}

/// Advances the show clock to `now` and renders the frame. Returns bit 0 = keep animating,
/// bit 1 = show ended, bit 2 = rendered; -1 when no show is running.
///
/// # Safety
/// `h` must be valid; `out` must point to `out_len` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_show_frame(h: *mut Handle, now: f64, width: u32, height: u32, threads: u16, out: *mut u8, out_len: usize) -> i32 {
    guard(-1, || {
        // SAFETY: forwarded caller guarantee.
        let Some(h) = (unsafe { handle(h) }) else { return -1 };
        let Some(p) = h.show.as_mut() else { return -1 };
        let moving = p.tick(now);
        let img = p.render(width, height, threads);
        // SAFETY: caller provides the buffer.
        let ok = unsafe { copy_out(&img, out, out_len) };
        (moving as i32) | ((p.state.ended as i32) << 1) | ((ok as i32) << 2)
    })
}

/// Current show state as JSON (`{"closed":true}` when no show runs).
///
/// # Safety
/// `h` must be valid.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nwdeck_show_info(h: *mut Handle) -> *mut c_char {
    guard(std::ptr::null_mut(), || {
        // SAFETY: forwarded caller guarantee.
        let Some(h) = (unsafe { handle(h) }) else { return std::ptr::null_mut() };
        to_c(h.show.as_ref().map(|p| p.info()).unwrap_or(json!({ "closed": true })).to_string())
    })
}
