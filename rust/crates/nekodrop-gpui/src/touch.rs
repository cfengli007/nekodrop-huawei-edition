// SPDX-License-Identifier: GPL-2.0-only
//! GPUI 0.2.2 handles Win32 mouse messages, not touch contacts. Translate
//! only the primary finger, within the target window (never system input).
use std::cell::Cell;
use windows_sys::Win32::{
    Foundation::HWND,
    UI::{
        Input::Pointer::GetPointerType,
        Shell::{DefSubclassProc, SetWindowSubclass},
        WindowsAndMessaging::*,
    },
};

#[derive(Clone, Copy, PartialEq, Debug)]
enum Gesture {
    Tap,
    Scroll,
    Drag,
}

#[derive(Clone, Copy)]
struct Contact {
    hwnd: isize,
    id: u32,
    scale: f32,
    origin: (i32, i32),
    last_y: i32,
    mode: Gesture,
}

impl Contact {
    // Lock direction once per contact. Slop is in logical pixels; a few
    // pixels of finger jitter should not cancel a small switch or button.
    fn advance(&mut self, x: i32, y: i32) -> f32 {
        if self.mode == Gesture::Tap {
            let dx = (x - self.origin.0) as f32;
            let dy = (y - self.origin.1) as f32;
            if dx.hypot(dy) < 8. * self.scale {
                return 0.;
            }
            self.mode = Gesture::Scroll;
        }
        let dy = (y - self.last_y) as f32 / self.scale;
        self.last_y = y;
        dy
    }
}

thread_local! {
    static ACTIVE: Cell<Option<Contact>> = const { Cell::new(None) };
    static PAN: Cell<Option<f32>> = const { Cell::new(None) };
}

pub fn install(hwnd: isize) {
    unsafe {
        SetWindowSubclass(hwnd as HWND, Some(pointer), 0x4e4454, 0);
    }
}

// GPUI dispatches the synthetic press synchronously. Only actual drag
// targets opt out of panning, no duplicated layout or hit-test geometry.
pub fn claim_drag() {
    if let Some(mut c) = ACTIVE.get() {
        c.mode = Gesture::Drag;
        ACTIVE.set(Some(c));
    }
}

pub fn pan_delta() -> Option<f32> {
    PAN.get()
}

fn pack(x: i32, y: i32) -> isize {
    (x as u16 as u32 | ((y as u16 as u32) << 16)) as isize
}

fn send(hwnd: HWND, msg: u32, wp: usize, lp: isize) {
    unsafe {
        SendMessageW(hwnd, msg, wp, lp);
    }
}

fn cancel(c: Contact) {
    ACTIVE.set(None);
    if c.mode != Gesture::Scroll {
        // GPUI clears pending buttons on release outside their hit boxes.
        send(c.hwnd as HWND, WM_LBUTTONUP, 0, pack(-1, -1));
    }
}

unsafe extern "system" fn pointer(
    hwnd: HWND,
    msg: u32,
    wp: usize,
    lp: isize,
    _: usize,
    _: usize,
) -> isize {
    let next = || unsafe { DefSubclassProc(hwnd, msg, wp, lp) };
    let id = wp as u16 as u32;
    let current = ACTIVE.get().filter(|c| c.hwnd == hwnd as isize);
    match msg {
        WM_NCDESTROY => {
            if current.is_some() {
                ACTIVE.set(None);
            }
            return next();
        }
        WM_CANCELMODE | WM_POINTERCAPTURECHANGED => {
            if let Some(c) = current.filter(|c| msg == WM_CANCELMODE || c.id == id) {
                cancel(c);
            }
            return next();
        }
        WM_POINTERDOWN | WM_POINTERUPDATE | WM_POINTERUP => {}
        _ => return next(),
    }
    let flags = (wp >> 16) as u32;
    let mut kind = 0;
    if unsafe { GetPointerType(id, &mut kind) } == 0 || kind != PT_TOUCH {
        return next();
    }
    if flags & POINTER_MESSAGE_FLAG_PRIMARY == 0 {
        return 0;
    }
    let x = lp as i16 as i32;
    let y = (lp >> 16) as i16 as i32;
    if flags & POINTER_MESSAGE_FLAG_CANCELED != 0 {
        if let Some(c) = current.filter(|c| c.id == id) {
            cancel(c);
        }
        return 0;
    }
    let Some(bounds) = nekodrop_win_shell::chrome::client_rect(hwnd as isize) else {
        if let Some(c) = current {
            cancel(c);
        }
        return next();
    };
    let local = |x, y| pack(x - bounds.left, y - bounds.top);
    if msg == WM_POINTERDOWN {
        if let Some(c) = ACTIVE.get() {
            cancel(c);
        }
        let scale = unsafe { GetDpiForWindow(hwnd as isize) }.max(96) as f32 / 96.;
        ACTIVE.set(Some(Contact {
            hwnd: hwnd as isize,
            id,
            scale,
            origin: (x, y),
            last_y: y,
            mode: Gesture::Tap,
        }));
        send(hwnd, WM_MOUSEMOVE, 0, local(x, y));
        send(hwnd, WM_LBUTTONDOWN, 1, local(x, y));
        return 0;
    }
    let Some(mut c) = current.filter(|c| c.id == id) else {
        return 0;
    };
    let old = c.mode;
    let dy = c.advance(x, y);
    let up = msg == WM_POINTERUP;
    ACTIVE.set((!up).then_some(c));
    match c.mode {
        Gesture::Tap if up => send(hwnd, WM_LBUTTONUP, 0, local(c.origin.0, c.origin.1)),
        Gesture::Tap => {}
        Gesture::Drag => {
            send(hwnd, WM_MOUSEMOVE, 1, local(x, y));
            if up {
                send(hwnd, WM_LBUTTONUP, 0, local(x, y));
            }
        }
        Gesture::Scroll => {
            if old == Gesture::Tap {
                send(hwnd, WM_LBUTTONUP, 0, pack(-1, -1));
            }
            if dy != 0. {
                // Keep routing to the scroll area under the original press.
                // Preserve fractional DIPs independent of wheel line settings.
                let prev = PAN.replace(Some(dy));
                let delta = (dy * 3.).round().clamp(-32767., 32767.) as i16;
                send(
                    hwnd,
                    WM_MOUSEWHEEL,
                    (delta as u16 as usize) << 16,
                    pack(c.origin.0, c.origin.1),
                );
                PAN.set(prev);
            }
        }
    }
    0
}

#[link(name = "user32")]
unsafe extern "system" {
    fn GetDpiForWindow(hwnd: isize) -> u32;
}

#[test]
fn jitter_swipe_reversal_and_direct_drag() {
    let mut contact = Contact {
        hwnd: 1,
        id: 1,
        scale: 1.25,
        origin: (-30, -50),
        last_y: -50,
        mode: Gesture::Tap,
    };
    assert_eq!(contact.advance(-28, -55), 0.);
    assert_eq!(contact.mode, Gesture::Tap);
    assert_eq!(contact.advance(-30, -65), -12.);
    assert_eq!(contact.mode, Gesture::Scroll);
    assert_eq!(contact.advance(-30, -50), 12.);
    assert_eq!(contact.mode, Gesture::Scroll);
    contact.mode = Gesture::Drag;
    contact.advance(500, 500);
    assert_eq!(contact.mode, Gesture::Drag);
    assert_eq!((pack(-30, -50) >> 16) as i16, -50);
}
