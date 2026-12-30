//! farsimp shadow <in> <out>: the shadow casters of the world (DescentShadowTiles.cs). All still things of a square of the
//! ground become one mesh of places and normals. It is simplified, then everything the sun does not reach first is left
//! out: the back of a wall, the inside of a house, a chair under an awning. The sun of this world never moves, and what
//! lies behind another caster adds nothing to the shadow map.
//!
//! in : u32 triangles, u32 tiles, sun: right, up, forward (3 f32 each), f32 pixel of the view from the sun in metres,
//!      u32 levels, f32 allowed error of each level in metres; then per triangle u32 tile, 9 f32.
//!      Bits of the tile number: 31 = both sides cast, 24 + level = the triangle does not belong to this level.
//! out: for each tile, for each level: u32 vertices, u32 indices, per vertex place and normal (6 f32), indices.
use meshopt::{simplify_with_locks, SimplifyOptions, VertexDataAdapter};
use std::{collections::HashMap, fs, thread};

type V3 = [f32; 3];
const BLOCK: usize = 1024;
/// Behind the first surface by no more than this still counts as reached: metres.
const DEPTH: f32 = 0.01;

fn sub(a: V3, b: V3) -> V3 { [a[0] - b[0], a[1] - b[1], a[2] - b[2]] }
fn dot(a: V3, b: V3) -> f32 { a[0] * b[0] + a[1] * b[1] + a[2] * b[2] }
fn cross(a: V3, b: V3) -> V3 { [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]] }
fn key(p: V3) -> [i32; 3] { p.map(|x| (x * 1000.0).round() as i32) }

#[derive(Default, Clone)]
struct Shell { pos: Vec<V3>, nor: Vec<V3>, idx: Vec<u32> }

/// One mesh of the triangles, joined at the corners. shared: corners that belong to other tiles as well stay where they are.
fn weld(tris: &[[V3; 3]], shared: &HashMap<[i32; 3], u32>) -> (Vec<V3>, Vec<u32>, Vec<bool>) {
    let (mut at, mut pos, mut idx, mut lock) = (HashMap::new(), Vec::new(), Vec::with_capacity(tris.len() * 3), Vec::new());
    for t in tris {
        let v = t.map(|p| *at.entry(key(p)).or_insert_with(|| { pos.push(p); lock.push(shared.get(&key(p)) == Some(&u32::MAX)); pos.len() as u32 - 1 }));
        if v[0] != v[1] && v[1] != v[2] && v[0] != v[2] { idx.extend_from_slice(&v); }
    }
    (pos, idx, lock)
}

fn shell(pos: &[V3], idx: &[u32], lock: &[bool], error: f32, both: bool) -> Shell {
    if idx.is_empty() { return Shell::default(); }
    let bytes: &[u8] = unsafe { std::slice::from_raw_parts(pos.as_ptr().cast(), pos.len() * 12) };
    let out = simplify_with_locks(idx, &VertexDataAdapter::new(bytes, 12, 0).expect("vertices"), lock, 0, error, SimplifyOptions::ErrorAbsolute | SimplifyOptions::Prune, None);
    let mut nor = vec![[0f32; 3]; pos.len()];
    for t in out.chunks_exact(3) {
        let p = [0, 1, 2].map(|k| pos[t[k] as usize]);
        let n = cross(sub(p[1], p[0]), sub(p[2], p[0]));
        for k in 0..3 { for j in 0..3 { nor[t[k] as usize][j] += n[j]; } }
    }
    for n in &mut nor { let l = dot(*n, *n).sqrt().max(1e-12); *n = n.map(|x| x / l); }
    let mut s = Shell { pos: pos.to_vec(), nor, idx: out };
    if both {
        let n = pos.len() as u32;
        s.pos.extend_from_slice(pos);
        let back: Vec<V3> = s.nor.iter().map(|n| n.map(|x| -x)).collect();
        s.nor.extend(back);
        let turned: Vec<u32> = s.idx.chunks_exact(3).flat_map(|t| [t[0] + n, t[2] + n, t[1] + n]).collect();
        s.idx.extend(turned);
    }
    s
}

/// Which triangles does the sun reach first? p: places in the view from the sun (pixels, pixels, metres away).
fn reached(p: &[[V3; 3]], threads: usize) -> Vec<bool> {
    let b = BLOCK as f32;
    let mut bins: HashMap<(i32, i32), Vec<u32>> = HashMap::new();
    for (i, t) in p.iter().enumerate() {
        let r = |k: usize| { let (a, z) = (t[0][k].min(t[1][k]).min(t[2][k]), t[0][k].max(t[1][k]).max(t[2][k])); ((a / b).floor() as i32, (z / b).floor() as i32) };
        let ((x0, x1), (y0, y1)) = (r(0), r(1));
        for y in y0..=y1 { for x in x0..=x1 { bins.entry((x, y)).or_default().push(i as u32); } }
    }
    let bins: Vec<_> = bins.into_iter().collect();
    let next = std::sync::atomic::AtomicUsize::new(0);
    let mut seen = vec![false; p.len()];
    let lists: Vec<Vec<u32>> = thread::scope(|s| {
        let hands: Vec<_> = (0..threads).map(|_| s.spawn(|| {
            let mut found = Vec::new();
            let mut z = vec![f32::MAX; BLOCK * BLOCK];
            loop {
                let k = next.fetch_add(1, std::sync::atomic::Ordering::Relaxed);
                if k >= bins.len() { return found; }
                let ((bx, by), list) = (&bins[k].0, &bins[k].1);
                let (ox, oy) = (*bx as f32 * b, *by as f32 * b);
                z.fill(f32::MAX);
                for pass in 0..2 {
                    for &i in list {
                        let t = p[i as usize].map(|q| [q[0] - ox, q[1] - oy, q[2]]);
                        let (e1, e2) = (sub(t[1], t[0]), sub(t[2], t[0]));
                        let area = e1[0] * e2[1] - e1[1] * e2[0];
                        let (x0, x1) = (t[0][0].min(t[1][0]).min(t[2][0]).floor().max(0.0) as usize, t[0][0].max(t[1][0]).max(t[2][0]).ceil().min(b) as usize);
                        let (y0, y1) = (t[0][1].min(t[1][1]).min(t[2][1]).floor().max(0.0) as usize, t[0][1].max(t[1][1]).max(t[2][1]).ceil().min(b) as usize);
                        let mut hit = false;
                        if area.abs() > 1e-6 {
                            'rows: for y in y0..y1 { for x in x0..x1 {
                                let (dx, dy) = (x as f32 + 0.5 - t[0][0], y as f32 + 0.5 - t[0][1]);
                                let (u, v) = ((dx * e2[1] - dy * e2[0]) / area, (e1[0] * dy - e1[1] * dx) / area);
                                if u < 0.0 || v < 0.0 || u + v > 1.0 { continue; }
                                let d = t[0][2] + u * e1[2] + v * e2[2];
                                let c = &mut z[y * BLOCK + x];
                                if pass == 0 { if d < *c { *c = d; } } else if d <= *c + DEPTH { hit = true; break 'rows; }
                            } }
                        }
                        // splinters fall between the pixels: their corners, middles of the sides and centre count too
                        if pass == 1 && !hit && area.abs() < 400.0 {
                            let at = |a: f32, b: f32, c: f32| [0, 1, 2].map(|k| t[0][k] * a + t[1][k] * b + t[2][k] * c);
                            for q in [at(0.34, 0.33, 0.33), at(0.5, 0.5, 0.0), at(0.5, 0.0, 0.5), at(0.0, 0.5, 0.5)] {
                                if q[0] < 0.0 || q[1] < 0.0 || q[0] >= b || q[1] >= b { continue; }
                                if q[2] <= z[q[1] as usize * BLOCK + q[0] as usize] + 2.0 * DEPTH { hit = true; break; }
                            }
                        }
                        if hit { found.push(i); }
                    }
                }
            }
        })).collect();
        hands.into_iter().map(|h| h.join().expect("thread")).collect()
    });
    for l in lists { for i in l { seen[i as usize] = true; } }
    seen
}

pub fn run(a: &str, b: &str) {
    let w = super::words(&fs::read(a).expect("read"));
    let f = |i: usize| f32::from_bits(w[i]);
    let (n, tiles) = (w[0] as usize, w[1] as usize);
    let (right, up, fwd) = ([f(2), f(3), f(4)], [f(5), f(6), f(7)], [f(8), f(9), f(10)]);
    let (pixel, levels) = (f(11), w[12] as usize);
    let errors: Vec<f32> = (0..levels).map(|k| f(13 + k)).collect();
    let at = 13 + levels;
    let mut sets: Vec<Vec<[Vec<[V3; 3]>; 2]>> = (0..tiles).map(|_| (0..levels).map(|_| [Vec::new(), Vec::new()]).collect()).collect();
    let mut shared: HashMap<[i32; 3], u32> = HashMap::with_capacity(n);
    for i in 0..n {
        let o = at + 10 * i;
        let (tile, both) = ((w[o] & 0x00ff_ffff) as usize, (w[o] >> 31) as usize);
        let t = [0, 1, 2].map(|k| [f(o + 1 + 3 * k), f(o + 2 + 3 * k), f(o + 3 + 3 * k)]);
        for p in t { let e = shared.entry(key(p)).or_insert(tile as u32); if *e != tile as u32 { *e = u32::MAX; } }
        for l in 0..levels { if (w[o] >> (24 + l)) & 1 == 0 { sets[tile][l][both].push(t); } }
    }
    let threads = 8.min(tiles.max(1));
    let next = std::sync::atomic::AtomicUsize::new(0);
    let mut shells: Vec<Vec<Shell>> = vec![Vec::new(); tiles];
    let made: Vec<Vec<(usize, Vec<Shell>)>> = thread::scope(|s| {
        let hands: Vec<_> = (0..threads).map(|_| s.spawn(|| {
            let mut own = Vec::new();
            loop {
                let k = next.fetch_add(1, std::sync::atomic::Ordering::Relaxed);
                if k >= tiles { return own; }
                own.push((k, errors.iter().enumerate().map(|(l, &e)| {
                    let joined = [weld(&sets[k][l][0], &shared), weld(&sets[k][l][1], &shared)];
                    let mut one = shell(&joined[0].0, &joined[0].1, &joined[0].2, e, false);
                    let two = shell(&joined[1].0, &joined[1].1, &joined[1].2, e, true);
                    let base = one.pos.len() as u32;
                    one.pos.extend(two.pos); one.nor.extend(two.nor); one.idx.extend(two.idx.iter().map(|i| i + base));
                    one
                }).collect()));
            }
        })).collect();
        hands.into_iter().map(|h| h.join().expect("thread")).collect()
    });
    for l in made { for (k, s) in l { shells[k] = s; } }
    let mut say = format!("{n} triangles in {tiles} tiles");
    for l in 0..levels {
        let (mut p, mut from) = (Vec::new(), Vec::new());
        let mut before = 0;
        for (k, s) in shells.iter().enumerate() {
            let s = &s[l]; before += s.idx.len() / 3;
            for (j, t) in s.idx.chunks_exact(3).enumerate() {
                let q = [0, 1, 2].map(|i| s.pos[t[i] as usize]);
                if dot(cross(sub(q[1], q[0]), sub(q[2], q[0])), fwd) >= 0.0 { continue; }   // turned away from the sun
                p.push(q.map(|x| [dot(x, right) / pixel, dot(x, up) / pixel, dot(x, fwd)])); from.push((k as u32, j as u32));
            }
        }
        let seen = reached(&p, threads);
        let mut keep: Vec<Vec<u32>> = vec![Vec::new(); tiles];
        for (i, &(k, j)) in from.iter().enumerate() { if seen[i] { let s = &shells[k as usize][l]; keep[k as usize].extend_from_slice(&s.idx[3 * j as usize..3 * j as usize + 3]); } }
        let mut left = 0;
        for (k, idx) in keep.into_iter().enumerate() { left += idx.len() / 3; shells[k][l].idx = idx; }
        say += &format!("; level {l} ({} mm): {before}, towards the sun {}, reached {left}", errors[l] * 1000.0, p.len());
    }
    let mut out: Vec<u8> = Vec::new();
    for s in &shells { for s in s {
        let mut to: HashMap<u32, u32> = HashMap::new();
        let mut order = Vec::new();
        let idx: Vec<u32> = s.idx.iter().map(|&i| *to.entry(i).or_insert_with(|| { order.push(i); order.len() as u32 - 1 })).collect();
        out.extend_from_slice(&(order.len() as u32).to_le_bytes()); out.extend_from_slice(&(idx.len() as u32).to_le_bytes());
        for i in order { for x in s.pos[i as usize].iter().chain(s.nor[i as usize].iter()) { out.extend_from_slice(&x.to_le_bytes()); } }
        for i in idx { out.extend_from_slice(&i.to_le_bytes()); }
    } }
    fs::write(b, out).expect("write");
    println!("{say}");
}
