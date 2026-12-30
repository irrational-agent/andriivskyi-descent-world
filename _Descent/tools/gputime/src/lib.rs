//! Asks the graphics card how long each part of a frame takes (Direct3D 11 timestamps).
//!
//! Unity calls `gputime_event` on its render thread at the places where the editor script DescentGpuTime puts it
//! (CommandBuffer.IssuePluginEvent). Event 0 opens a frame, event 999 closes it, events 1..=31 are marks between.
//! A mark holds the moment when the card has finished everything that was sent before it.
//! `gputime_take` hands out one finished frame, five numbers for every mark: milliseconds from the start of the frame (-1 = mark
//! not met), and what the card did since the mark before: runs of the pixel shader, runs of the vertex shader, triangles sent,
//! triangles left after clipping and culling by the edges of the picture.

use std::collections::VecDeque;
use std::ffi::c_void;
use std::sync::Mutex;
use windows::core::Interface;
use windows::Win32::Graphics::Direct3D11::*;

const MARKS: usize = 33; // 0 = start, 1..=31 = marks, 32 = end
const RING: usize = 12;
const NUMBERS: usize = 5;
type Out = [f64; MARKS * NUMBERS];

struct Frame {
    disjoint: ID3D11Query,
    stamps: Vec<ID3D11Query>,
    stats: Vec<ID3D11Query>, // stats[k] runs from the mark before to mark k
    counting: usize,         // place in `order` of the running one
    order: Vec<usize>,       // marks in the order they came
    met: [bool; MARKS],
    sent: bool,
}

struct State {
    context: ID3D11DeviceContext,
    frames: Vec<Frame>,
    now: usize,
    open: bool,
    done: VecDeque<Out>,
}

// Used on the render thread only (the queries); the main thread touches nothing but `done`.
unsafe impl Send for State {}
static STATE: Mutex<Option<State>> = Mutex::new(None);

fn query(device: &ID3D11Device, kind: D3D11_QUERY) -> Option<ID3D11Query> {
    let desc = D3D11_QUERY_DESC { Query: kind, MiscFlags: 0 };
    let mut q = None;
    unsafe { device.CreateQuery(&desc, Some(&mut q)).ok()? };
    q
}

impl State {
    fn new(resource: *mut c_void) -> Option<State> {
        unsafe {
            let texture = ID3D11Resource::from_raw_borrowed(&resource)?;
            let device = texture.GetDevice().ok()?;
            let context = device.GetImmediateContext().ok()?;
            let mut frames = Vec::new();
            for _ in 0..RING {
                let stamps = (0..MARKS).map(|_| query(&device, D3D11_QUERY_TIMESTAMP)).collect::<Option<Vec<_>>>()?;
                let stats = (0..MARKS).map(|_| query(&device, D3D11_QUERY_PIPELINE_STATISTICS)).collect::<Option<Vec<_>>>()?;
                let disjoint = query(&device, D3D11_QUERY_TIMESTAMP_DISJOINT)?;
                frames.push(Frame { disjoint, stamps, stats, counting: 0, order: Vec::new(), met: [false; MARKS], sent: false });
            }
            Some(State { context, frames, now: 0, open: false, done: VecDeque::new() })
        }
    }

    fn data<T: Default>(&self, q: &ID3D11Query) -> Option<T> {
        let mut v = T::default();
        let hr = unsafe {
            (Interface::vtable(&self.context).GetData)(self.context.as_raw(), q.as_raw(), &mut v as *mut T as *mut c_void, size_of::<T>() as u32, D3D11_ASYNC_GETDATA_DONOTFLUSH.0 as u32)
        };
        (hr.0 == 0).then_some(v) // S_FALSE = not ready yet
    }

    fn collect(&mut self) {
        for i in 0..RING {
            if !self.frames[i].sent {
                continue;
            }
            let f = &self.frames[i];
            let Some(d) = self.data::<D3D11_QUERY_DATA_TIMESTAMP_DISJOINT>(&f.disjoint) else { continue };
            let mut at = [None; MARKS];
            for k in 0..MARKS {
                if f.met[k] {
                    at[k] = self.data::<u64>(&f.stamps[k]);
                }
            }
            if let (Some(start), false) = (at[0], d.Disjoint.as_bool()) {
                let mut out: Out = [0.0; MARKS * NUMBERS];
                for k in 0..MARKS {
                    out[k * NUMBERS] = at[k].map_or(-1.0, |t| (t as i64 - start as i64) as f64 * 1000.0 / d.Frequency as f64);
                }
                for (n, &k) in f.order.iter().enumerate() {
                    if let Some(s) = self.data::<D3D11_QUERY_DATA_PIPELINE_STATISTICS>(&f.stats[n]) {
                        out[k * NUMBERS + 1..(k + 1) * NUMBERS].copy_from_slice(&[s.PSInvocations as f64, s.VSInvocations as f64, s.CInvocations as f64, s.CPrimitives as f64]);
                    }
                }
                self.done.push_back(out);
                if self.done.len() > 4096 {
                    self.done.pop_front();
                }
            }
            self.frames[i].sent = false;
        }
    }

    fn event(&mut self, id: i32) {
        unsafe {
            if id == 0 {
                self.collect();
                if self.open || self.frames[self.now].sent {
                    return; // the card is a whole ring behind: this frame is not measured
                }
                let f = &mut self.frames[self.now];
                f.met = [false; MARKS];
                self.context.Begin(&f.disjoint);
                self.context.End(&f.stamps[0]);
                f.met[0] = true;
                f.order.clear();
                f.counting = 0;
                self.context.Begin(&f.stats[0]);
                self.open = true;
            } else if self.open {
                let k = if id == 999 { MARKS - 1 } else { id as usize };
                if k >= MARKS {
                    return;
                }
                let f = &mut self.frames[self.now];
                if f.met[k] {
                    return; // a mark counts once
                }
                self.context.End(&f.stats[f.counting]);
                self.context.End(&f.stamps[k]);
                f.met[k] = true;
                f.order.push(k);
                f.counting += 1;
                if id != 999 {
                    self.context.Begin(&f.stats[f.counting]);
                } else {
                    self.context.End(&f.disjoint);
                    f.sent = true;
                    self.open = false;
                    self.now = (self.now + 1) % RING;
                }
            }
        }
    }
}

/// `resource` = native pointer of any texture of the running program. 1 = ready.
#[no_mangle]
pub extern "system" fn gputime_start(resource: *mut c_void) -> i32 {
    let state = State::new(resource);
    let ok = state.is_some();
    *STATE.lock().unwrap() = state;
    ok as i32
}

#[no_mangle]
pub extern "system" fn gputime_stop() {
    *STATE.lock().unwrap() = None;
}

/// The function for CommandBuffer.IssuePluginEvent.
#[no_mangle]
pub extern "system" fn gputime_event(id: i32) {
    if let Some(s) = STATE.lock().unwrap().as_mut() {
        s.event(id);
    }
}

/// One finished frame into 33 * 5 numbers. 1 = there was one.
#[no_mangle]
pub unsafe extern "system" fn gputime_take(out: *mut f64) -> i32 {
    match STATE.lock().unwrap().as_mut().and_then(|s| s.done.pop_front()) {
        Some(f) => {
            std::ptr::copy_nonoverlapping(f.as_ptr(), out, MARKS * NUMBERS);
            1
        }
        None => 0,
    }
}
