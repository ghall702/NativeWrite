//! End-to-end tests of the C ABI against the real DeckCraft engine.
use std::ffi::{CStr, CString};

use nwdeck::*;
use serde_json::Value;

struct S(*mut Handle);
impl Drop for S {
    fn drop(&mut self) {
        unsafe { nwdeck_session_free(self.0) }
    }
}

fn take(p: *mut std::ffi::c_char) -> Value {
    assert!(!p.is_null());
    let v = serde_json::from_str(unsafe { CStr::from_ptr(p) }.to_str().unwrap()).unwrap();
    unsafe { nwdeck_free_string(p) };
    v
}

fn exec(s: &S, id: &str, params: &str) -> Value {
    let id = CString::new(id).unwrap();
    let p = CString::new(params).unwrap();
    take(unsafe { nwdeck_execute(s.0, id.as_ptr(), p.as_ptr()) })
}

fn ok(s: &S, id: &str, params: &str) -> Value {
    let r = exec(s, id, params);
    assert_eq!(r["ok"], true, "{id} {params} -> {r}");
    r["result"].clone()
}

fn state(s: &S) -> Value {
    take(unsafe { nwdeck_state(s.0) })
}

fn render(s: &S, index: u32, w: u32, h: u32) -> Vec<u8> {
    let snap = unsafe { nwdeck_snapshot(s.0) };
    assert!(!snap.is_null());
    let mut buf = vec![0u8; (w * h * 4) as usize];
    let ok = unsafe { nwdeck_render(snap, index, w, h, false, 0, buf.as_mut_ptr(), buf.len()) };
    unsafe { nwdeck_snapshot_free(snap) };
    assert!(ok);
    buf
}

fn distinct_colours(px: &[u8]) -> usize {
    let mut set = std::collections::HashSet::new();
    for c in px.chunks_exact(4).step_by(7) {
        set.insert([c[0], c[1], c[2]]);
    }
    set.len()
}

#[test]
fn abi_version_is_stable() {
    assert_eq!(nwdeck_abi_version(), ABI_VERSION);
}

#[test]
fn create_edit_save_reopen_render_pptx() {
    let s = S(nwdeck_session_new());
    ok(&s, "file.new", "{}");
    ok(&s, "slide.new", r#"{"layout":"titleOnly","title":"Photosynthesis"}"#);
    ok(&s, "slide.new", r#"{"layout":"titleOnly","title":"Second slide"}"#);
    let st = state(&s);
    assert!(st["slideCount"].as_u64().unwrap() >= 2, "{st}");
    assert!(st["slideWidth"].as_f64().unwrap() > st["slideHeight"].as_f64().unwrap(), "default deck is landscape");

    // Undo/redo through the engine history.
    assert_eq!(st["canUndo"], true);
    let before = st["slideCount"].as_u64().unwrap();
    ok(&s, "edit.undo", "{}");
    assert_eq!(state(&s)["slideCount"].as_u64().unwrap(), before - 1);
    ok(&s, "edit.redo", "{}");

    let dir = std::env::temp_dir().join(format!("nwdeck-{}", std::process::id()));
    std::fs::create_dir_all(&dir).unwrap();
    let path = dir.join("lesson.pptx");
    let path_s = path.to_string_lossy().replace('\\', "\\\\");
    ok(&s, "file.saveAs", &format!(r#"{{"path":"{path_s}"}}"#));
    assert!(std::fs::metadata(&path).unwrap().len() > 1000);
    let bytes = std::fs::read(&path).unwrap();
    assert_eq!(&bytes[..2], b"PK", "PPTX is a zip package");

    // Reopen in a fresh session.
    let t = S(nwdeck_session_new());
    ok(&t, "file.open", &format!(r#"{{"path":"{path_s}"}}"#));
    let st2 = state(&t);
    assert_eq!(st2["slideCount"], st["slideCount"], "round trip keeps the slides: {st2}");
    let px = render(&t, 1, 320, 180);
    assert!(distinct_colours(&px) > 2, "the slide renders content (title text)");
}

#[test]
fn slideshow_runs_transitions_and_steps() {
    let s = S(nwdeck_session_new());
    ok(&s, "file.new", "{}");
    ok(&s, "slide.new", r#"{"layout":"titleOnly","title":"One"}"#);
    ok(&s, "slide.new", r#"{"layout":"titleOnly","title":"Two"}"#);
    let r = exec(&s, "transition.set", r#"{"kind":"fade","duration":500}"#);
    assert_eq!(r["ok"], true, "{r}");
    let n = state(&s)["slideCount"].as_u64().unwrap() as u32;
    assert!(unsafe { nwdeck_show_start(s.0, 0, 0.0) });
    let mut buf = vec![0u8; 160 * 90 * 4];
    let flags = unsafe { nwdeck_show_frame(s.0, 0.01, 160, 90, 0, buf.as_mut_ptr(), buf.len()) };
    assert!(flags & 4 != 0, "frame rendered");
    // Walk to the end of the show.
    let mut t = 1.0;
    let mut last = Value::Null;
    for _ in 0..(n * 4) {
        last = take(unsafe { nwdeck_show_nav(s.0, 0, 0, t) });
        unsafe { nwdeck_show_frame(s.0, t + 0.6, 160, 90, 0, buf.as_mut_ptr(), buf.len()) };
        t += 2.0;
        if last["ended"] == true {
            break;
        }
    }
    assert_eq!(last["ended"], true, "{last}");
    let closed = take(unsafe { nwdeck_show_nav(s.0, 3, 0, t) });
    assert_eq!(closed["closed"], true);
}

#[test]
fn pointer_creates_and_selects_a_shape() {
    let s = S(nwdeck_session_new());
    ok(&s, "file.new", "{}");
    ok(&s, "slide.new", r#"{"layout":"blank"}"#);
    let tool = CString::new(r#"{"kind":"shape","preset":"rect"}"#).unwrap();
    assert!(unsafe { nwdeck_set_tool(s.0, tool.as_ptr()) });
    unsafe {
        take(nwdeck_pointer(s.0, 0, 100.0, 100.0, 0, 4.0, -1.0));
        take(nwdeck_pointer(s.0, 1, 250.0, 200.0, 0, 4.0, -1.0));
        take(nwdeck_pointer(s.0, 2, 300.0, 220.0, 0, 4.0, -1.0));
    }
    let st = state(&s);
    let sel = st["selection"].as_array().unwrap();
    assert_eq!(sel.len(), 1, "the drawn shape is selected: {st}");
    assert!(sel[0]["w"].as_f64().unwrap() > 100.0);
}

#[test]
fn commands_registry_is_exposed() {
    let s = S(nwdeck_session_new());
    let cmds = take(unsafe { nwdeck_commands(s.0) });
    let arr = cmds.as_array().unwrap();
    assert!(arr.len() > 250, "{}", arr.len());
    assert!(arr.iter().any(|c| c.to_string().contains("animation.add")));
}

#[test]
fn hostile_inputs_do_not_crash() {
    let s = S(nwdeck_session_new());
    assert_eq!(exec(&s, "no.such.command", "{}")["ok"], false);
    assert_eq!(exec(&s, "file.open", r#"{"path":"/definitely/missing.pptx"}"#)["ok"], false);
    assert_eq!(exec(&s, "slide.new", "not json")["ok"], false); // no document open
    assert!(unsafe { nwdeck_snapshot(s.0) }.is_null());
    let mut buf = [0u8; 16];
    assert_eq!(unsafe { nwdeck_show_frame(s.0, 0.0, 2, 2, 0, buf.as_mut_ptr(), buf.len()) }, -1);
    unsafe { nwdeck_session_free(std::ptr::null_mut()) };
}

#[test]
fn annotations_commit_into_pptx_as_ink() {
    let s = S(nwdeck_session_new());
    ok(&s, "file.new", "{}");
    ok(&s, "slide.new", r#"{"layout":"blank"}"#);
    let strokes = CString::new(r#"[{"mode":"pen","color":[200,30,30,255],"width":3,"points":[[100,100,0.2],[150,120,0.9],[200,110,0.5]]},
                                  {"mode":"highlighter","color":[255,220,0,128],"width":12,"points":[[100,200,-1],[300,200,-1]]}]"#).unwrap();
    let r = take(unsafe { nwdeck_commit_ink(s.0, 1, strokes.as_ptr()) });
    assert_eq!(r["result"]["strokes"], 2, "{r}");
    let dir = std::env::temp_dir().join(format!("nwdeck-ink-{}", std::process::id()));
    std::fs::create_dir_all(&dir).unwrap();
    let path = dir.join("inked.pptx").to_string_lossy().replace('\\', "\\\\");
    ok(&s, "file.saveAs", &format!(r#"{{"path":"{path}"}}"#));
    let t = S(nwdeck_session_new());
    ok(&t, "file.open", &format!(r#"{{"path":"{path}"}}"#));
    ok(&t, "slide.go", r#"{"index":1}"#);
    let inspect = ok(&t, "slide.inspect", "{}").to_string();
    assert!(inspect.to_lowercase().contains("ink"), "ink survives the PPTX round trip: {inspect:.400}");
}
