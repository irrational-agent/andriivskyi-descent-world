//! farsimp second <in> <out>: a coarser copy of a far copy, for places still farther away (DescentFarSecond.cs).
//! The first copy uses the vertices of the houses as they are, so every edge of a texture and of a lightmap keeps its triangles:
//! the church had 312 thousand of them where the shape alone needs a quarter. Here the coordinates of the first copy do not
//! matter any more: its surface is simplified as a shape, cut into flat pieces anew (chart.rs), and every texel of the new
//! picture asks what the first copy shows at its place.
//!
//! in : u32 vertices, indices, eyes, width and height of the picture; f32 allowed error and wanted texel in metres; u32 limit for the sides of the new picture;
//!      places, normals (3 f32 each), constants of the shader (4 bytes: smoothness, metal, brightness, occlusion), texture coordinates (2 f32), indices,
//!      eyes (3 f32 each); the picture (4 bytes a texel, lowest row first, RGB in sRGB).
//! out: u32 vertices, indices, width, height; f32 texel; places, normals, constants, texture coordinates, indices, picture as above.
use crate::{chart, near::*};
use meshopt::{simplify_with_update, SimplifyOptions, SimplifyVertex};
use std::{collections::{HashMap, HashSet}, fs, sync::atomic::{AtomicUsize, Ordering}, thread, time::Instant};

const THREADS: usize = 8;
/// Side of the view that finds out what shows, in pixels.
const VIEW: usize = 2048;
/// So many square metres with a normal that is off by 60 degrees count as much as the whole allowed error.
const TURNED: f32 = 0.2;
/// Crosses, bars and pipes: a shell whose larger part is thinner than SLIM times the allowed error and that is longer than LONG times. They get a finer error.
const SLIM: f32 = 3.0;
const LONG: f32 = 12.0;
const FINER: f32 = 0.4;
/// What lies farther than this from the new surface, times the allowed error, is lost and comes back with a quarter of the error.
const LOST: f32 = 1.2;
/// Sample points in a texel, along each side.
const DOTS: usize = 4;

/// Runs f for 0..n on all threads and gives the results in order.
fn each<T: Send>(n: usize, f: impl Fn(usize) -> T + Sync) -> Vec<T> {
    let next = AtomicUsize::new(0);
    let mut all: Vec<(usize, T)> = thread::scope(|s| {
        let hands: Vec<_> = (0..THREADS).map(|_| s.spawn(|| { let mut own = Vec::new(); loop { let i = next.fetch_add(1, Ordering::Relaxed); if i >= n { return own; } own.push((i, f(i))); } })).collect();
        hands.into_iter().flat_map(|h| h.join().expect("thread")).collect()
    });
    all.sort_unstable_by_key(|x| x.0);
    all.into_iter().map(|x| x.1).collect()
}

struct Mesh { pos: Vec<V3>, nor: Vec<V3>, col: Vec<[u8; 4]>, uv: Vec<[f32; 2]>, idx: Vec<u32> }
impl Mesh {
    fn corners(&self, t: usize) -> [V3; 3] { [0, 1, 2].map(|k| self.pos[self.idx[3 * t + k] as usize]) }
    /// Gold (metal above 0.6): the picture holds its colour instead of its light, see the shader Descent/Far. A face must be all gold or not at all.
    fn gold(&self, t: usize) -> bool { (0..3).map(|k| self.col[self.idx[3 * t + k] as usize][1] as u32).sum::<u32>() > 459 }
}

struct Input { a: Mesh, eyes: Vec<V3>, w: usize, h: usize, error: f32, texel: f32, limit: usize, pic: Vec<u8> }

fn read(file: &str) -> Input {
    let b = fs::read(file).expect("read");
    let u = |i: usize| u32::from_le_bytes([b[4 * i], b[4 * i + 1], b[4 * i + 2], b[4 * i + 3]]);
    let f = |i: usize| f32::from_bits(u(i));
    let v3 = |at: usize, n: usize| -> Vec<V3> { (0..n).map(|i| [f(at + 3 * i), f(at + 3 * i + 1), f(at + 3 * i + 2)]).collect() };
    let (v, n, e, w, h) = (u(0) as usize, u(1) as usize, u(2) as usize, u(3) as usize, u(4) as usize);
    let pos = 8;
    let (nor, col) = (pos + 3 * v, pos + 6 * v);
    let uv = col + v;
    let idx = uv + 2 * v;
    let eye = idx + n;
    let pic = 4 * (eye + 3 * e);
    let a = Mesh { pos: v3(pos, v), nor: v3(nor, v), col: (0..v).map(|i| u(col + i).to_le_bytes()).collect(), uv: (0..v).map(|i| [f(uv + 2 * i), f(uv + 2 * i + 1)]).collect(), idx: (0..n).map(|i| u(idx + i)).collect() };
    Input { a, eyes: v3(eye, e), w, h, error: f(5), texel: f(6), limit: u(7) as usize, pic: b[pic..pic + 4 * w * h].to_vec() }
}

/// The normal of a face, as long as twice its area.
fn face(t: &[V3; 3]) -> V3 { cross(sub(t[1], t[0]), sub(t[2], t[0])) }
fn long(a: V3) -> f32 { dot(a, a).sqrt() }
/// Places that are the same to a millimetre.
fn mm(p: V3) -> [i32; 3] { p.map(|x| (x * 1000.0).round() as i32) }
const MID: V3 = [1.0 / 3.0; 3];

// ------------------------------------------------------------------ what shows
/// Which triangles show from one of the eyes? Only the copy itself hides. Of the church a quarter shows only from nearer by.
fn visible(m: &Mesh, eyes: &[V3]) -> Vec<bool> {
    let n = m.idx.len() / 3;
    let (mut lo, mut hi) = ([f32::MAX; 3], [f32::MIN; 3]);
    for p in &m.pos { for k in 0..3 { lo[k] = lo[k].min(p[k]); hi[k] = hi[k].max(p[k]); } }
    let c = mul(add(lo, hi), 0.5);
    let r = m.pos.iter().map(|p| long(sub(*p, c))).fold(0f32, f32::max);
    let next = AtomicUsize::new(0);
    let lists: Vec<Vec<bool>> = thread::scope(|s| {
        let hands: Vec<_> = (0..THREADS).map(|_| s.spawn(|| {
            let mut own = vec![false; n];
            let (mut z, mut id) = (vec![0f32; VIEW * VIEW], vec![u32::MAX; VIEW * VIEW]);
            loop {
                let k = next.fetch_add(1, Ordering::Relaxed);
                if k >= eyes.len() { return own; }
                let e = eyes[k];
                let d = sub(c, e);
                let (f, l) = (unit(d), long(d));
                let right = unit(cross([0.0, 1.0, 0.0], f));
                let up = cross(f, right);
                let half = VIEW as f32 * 0.5;
                let scale = half * (l * l - r * r).max(0.01 * l * l).sqrt() / r;
                let q: Vec<V3> = m.pos.iter().map(|p| { let v = sub(*p, e); let w = 1.0 / dot(v, f).max(0.1); [dot(v, right) * w * scale + half, dot(v, up) * w * scale + half, w] }).collect();
                z.fill(0.0); id.fill(u32::MAX);
                for i in 0..n {
                    let t = m.corners(i);
                    if dot(face(&t), sub(e, t[0])) <= 0.0 { continue; }
                    let t = [0, 1, 2].map(|k| q[m.idx[3 * i + k] as usize]);
                    raster(&t, VIEW, VIEW, |x, y, w| { let d = t[0][2] * w[0] + t[1][2] * w[1] + t[2][2] * w[2]; let o = y * VIEW + x; if d > z[o] { z[o] = d; id[o] = i as u32; } });
                }
                for &i in &id { if i != u32::MAX { own[i as usize] = true; } }
            }
        })).collect();
        hands.into_iter().map(|h| h.join().expect("thread")).collect()
    });
    let mut seen: Vec<bool> = (0..n).map(|i| lists.iter().any(|l| l[i])).collect();
    // splinters thinner than a pixel can fall between the pixels: they stay if a neighbour in the same plane shows
    let weld = |p: V3| p.map(|x| (x * 500.0).round() as i32);
    let mut at: HashMap<[i32; 3], Vec<V3>> = HashMap::new();
    for i in 0..n { if seen[i] { let t = m.corners(i); let q = unit(face(&t)); for p in t { let l = at.entry(weld(p)).or_default(); if l.len() < 8 { l.push(q); } } } }
    for i in 0..n {
        if seen[i] { continue; }
        let t = m.corners(i);
        let q = face(&t);
        if long(q) / (0..3).map(|k| long(sub(t[k], t[(k + 1) % 3]))).fold(1e-5f32, f32::max) > 0.08 { continue; }
        let q = unit(q);
        seen[i] = t.iter().any(|p| at.get(&weld(*p)).is_some_and(|l| l.iter().any(|o| dot(*o, q) > 0.7)));
    }
    seen
}

/// Calls put(x, y, weights of the corners) for every pixel whose middle lies in the triangle (in pixels, either way round).
fn raster(t: &[V3; 3], w: usize, h: usize, mut put: impl FnMut(usize, usize, V3)) {
    let (e1, e2) = ([t[1][0] - t[0][0], t[1][1] - t[0][1]], [t[2][0] - t[0][0], t[2][1] - t[0][1]]);
    let area = e1[0] * e2[1] - e1[1] * e2[0];
    if area.abs() < 1e-9 { return; }
    let r = |k: usize, m: usize| { let (a, b) = (t[0][k].min(t[1][k]).min(t[2][k]), t[0][k].max(t[1][k]).max(t[2][k])); ((a - 0.5).ceil().max(0.0) as usize, ((b - 0.5).floor() + 1.0).clamp(0.0, m as f32) as usize) };
    let ((x0, x1), (y0, y1)) = (r(0, w), r(1, h));
    for y in y0..y1 { for x in x0..x1 {
        let (dx, dy) = (x as f32 + 0.5 - t[0][0], y as f32 + 0.5 - t[0][1]);
        let (u, v) = ((dx * e2[1] - dy * e2[0]) / area, (e1[0] * dy - e1[1] * dx) / area);
        if u >= 0.0 && v >= 0.0 && u + v <= 1.0 { put(x, y, [1.0 - u - v, u, v]); }
    } }
}

// ------------------------------------------------------------------ shape
/// A face of the new mesh and whether it is gold.
type Face = ([V3; 3], bool);

/// These triangles of m with fewer of them. held: places that must not move.
fn simpler(m: &Mesh, list: &[usize], error: f32, held: &HashSet<[i32; 3]>) -> Vec<Face> {
    let mut at: HashMap<([i32; 3], bool, [i32; 3]), u32> = HashMap::new();
    let (mut pos, mut nor, mut idx, mut gold): (Vec<V3>, Vec<f32>, Vec<u32>, Vec<bool>) = (vec![], vec![], vec![], vec![]);
    let mut kinds: HashMap<[i32; 3], u8> = HashMap::new();
    for &i in list {
        let g = m.gold(i);
        let v = [0, 1, 2].map(|k| {
            let v = m.idx[3 * i + k] as usize;
            let (p, n) = (m.pos[v], m.nor[v]);
            *kinds.entry(mm(p)).or_default() |= 1 << g as u8;
            *at.entry((mm(p), g, n.map(|x| (x * 20.0).round() as i32))).or_insert_with(|| { pos.push(p); nor.extend_from_slice(&n); gold.push(g); pos.len() as u32 - 1 })
        });
        if v[0] != v[1] && v[1] != v[2] && v[0] != v[2] { idx.extend_from_slice(&v); }
    }
    if idx.is_empty() { return Vec::new(); }
    // meshopt weighs an error of a normal with the area it covers
    let w = error / TURNED.sqrt();
    // where gold meets something else the line between them stays
    let lock: Vec<SimplifyVertex> = pos.iter().map(|p| if held.contains(&mm(*p)) { SimplifyVertex::Lock } else if kinds[&mm(*p)] == 3 { SimplifyVertex::Protect } else { SimplifyVertex::None }).collect();
    let n = simplify_with_update(&mut idx, &mut pos, &mut nor, &[w, w, w], 12, Some(&lock), 0, error, SimplifyOptions::ErrorAbsolute | SimplifyOptions::Permissive | SimplifyOptions::Prune, None);
    idx[..n].chunks_exact(3).map(|t| ([0, 1, 2].map(|k| pos[t[k] as usize]), gold[t[0] as usize])).filter(|t| long(face(&t.0)) > 1e-6).collect()
}

/// A number for each triangle of the list: the same for those that hang together.
fn shells(m: &Mesh, list: &[usize]) -> Vec<u32> {
    fn top(up: &mut [u32], mut i: u32) -> u32 { while up[i as usize] != i { up[i as usize] = up[up[i as usize] as usize]; i = up[i as usize]; } i }
    let (mut at, mut up): (HashMap<[i32; 3], u32>, Vec<u32>) = (HashMap::new(), Vec::new());
    let own: Vec<u32> = list.iter().map(|&i| {
        let v = m.corners(i).map(|p| *at.entry(mm(p)).or_insert_with(|| { up.push(up.len() as u32); up.len() as u32 - 1 }));
        let a = top(&mut up, v[0]);
        for j in &v[1..] { let b = top(&mut up, *j); up[b as usize] = a; }
        a
    }).collect();
    own.iter().map(|&i| top(&mut up, i)).collect()
}

/// Crosses, bars and pipes: true for the triangles of the list that belong to one. An error of half a pixel on either side is nothing
/// for a wall, but it takes half of a cross that is two pixels wide.
fn slender(m: &Mesh, list: &[usize], error: f32) -> Vec<bool> {
    let n = m.idx.len() / 3;
    let whole = Tree::new((0..n).map(|i| m.corners(i)).collect(), vec![false; n]);
    let thin = each(list.len(), |i| { let t = m.corners(list[i]); let n = unit(face(&t)); whole.first(sub(mix(&t, MID), mul(n, 0.001)), mul(n, -1.0), SLIM * error, None).is_some() });
    let shell = shells(m, list);
    let mut sum: HashMap<u32, (f32, f32, V3, V3)> = HashMap::new();   // area, thin area, box
    for (k, &i) in list.iter().enumerate() {
        let t = m.corners(i);
        let a = long(face(&t));
        let e = sum.entry(shell[k]).or_insert((0.0, 0.0, [f32::MAX; 3], [f32::MIN; 3]));
        e.0 += a;
        if thin[k] { e.1 += a; }
        for p in t { for j in 0..3 { e.2[j] = e.2[j].min(p[j]); e.3[j] = e.3[j].max(p[j]); } }
    }
    shell.iter().map(|s| { let e = &sum[s]; e.1 > 0.6 * e.0 && long(sub(e.3, e.2)) > LONG * error }).collect()
}

/// How far is the old surface from the new one? Four points of every triangle of the list, the farthest counts. Gold and the rest are looked at apart.
fn off(m: &Mesh, list: &[usize], new: &[Face]) -> Vec<f32> {
    let tree = Tree::new(new.iter().map(|t| t.0).collect(), new.iter().map(|t| t.1).collect());
    each(list.len(), |i| { let t = m.corners(list[i]); let n = unit(face(&t)); [MID, [0.8, 0.1, 0.1], [0.1, 0.8, 0.1], [0.1, 0.1, 0.8]].iter().map(|w| tree.near(mix(&t, *w), n, 0.0, m.gold(list[i])).dist).fold(0f32, f32::max) })
}

// ------------------------------------------------------------------ picture
fn linear(c: u8) -> f32 { let c = c as f32 / 255.0; if c <= 0.04045 { c / 12.92 } else { ((c + 0.055) / 1.055).powf(2.4) } }
fn byte(c: f32) -> u8 { (c.clamp(0.0, 1.0) * 255.0).round() as u8 }
fn srgb(c: f32) -> u8 { let c = c.clamp(0.0, 1.0); byte(if c <= 0.0031308 { c * 12.92 } else { 1.055 * c.powf(1.0 / 2.4) - 0.055 }) }

struct Picture<'a> { w: usize, h: usize, px: &'a [u8], lin: [f32; 256] }
impl Picture<'_> {
    /// Between the four nearest texels, in linear light; the fourth number is the share of the sun.
    fn at(&self, u: f32, v: f32) -> [f32; 4] {
        let (x, y) = (u * self.w as f32 - 0.5, v * self.h as f32 - 0.5);
        let (x0, y0) = (x.floor(), y.floor());
        let (fx, fy) = (x - x0, y - y0);
        let mut s = [0f32; 4];
        for (dy, wy) in [(0, 1.0 - fy), (1, fy)] { for (dx, wx) in [(0, 1.0 - fx), (1, fx)] {
            let (a, b) = ((x0 as i64 + dx).clamp(0, self.w as i64 - 1) as usize, (y0 as i64 + dy).clamp(0, self.h as i64 - 1) as usize);
            let c = &self.px[4 * (b * self.w + a)..];
            for k in 0..3 { s[k] += self.lin[c[k] as usize] * wx * wy; }
            s[3] += c[3] as f32 / 255.0 * wx * wy;
        } }
        s
    }
}

/// A number for a colour: pieces with the same number lie side by side in the picture. From far away the card reads smaller and smaller
/// versions of it, where neighbours flow into each other.
fn hue(c: V3) -> i32 {
    let c = c.map(|x| srgb(x) as f32 / 255.0);
    let (hi, lo) = (c[0].max(c[1]).max(c[2]), c[0].min(c[1]).min(c[2]));
    let d = hi - lo;
    if d < 0.3 * hi || hi < 0.12 { return (hi * 4.0) as i32; }
    let h = (if hi == c[0] { (c[1] - c[2]) / d } else if hi == c[1] { 2.0 + (c[2] - c[0]) / d } else { 4.0 + (c[0] - c[1]) / d }) / 6.0;
    10 + ((h + 0.04).rem_euclid(1.0) * 7.0) as i32 * 10 + (hi * 2.4) as i32
}

/// Empty texels take the colour of what lies nearest: first the mean of ever larger squares, then back down. The last number of a texel is 1 if it is full.
fn fill(px: &mut [[f32; 5]], w: usize, h: usize) {
    if w <= 1 && h <= 1 { return; }
    let (w2, h2) = ((w / 2).max(1), (h / 2).max(1));
    let mut half = vec![[0f32; 5]; w2 * h2];
    for y in 0..h { for x in 0..w { let s = px[y * w + x]; if s[4] > 0.0 { let o = &mut half[(y * h2 / h) * w2 + x * w2 / w]; for k in 0..5 { o[k] += s[k]; } } } }
    for o in &mut half { if o[4] > 0.0 { let k = 1.0 / o[4]; for x in o.iter_mut() { *x *= k; } } }
    if half.iter().any(|o| o[4] == 0.0) { fill(&mut half, w2, h2); }
    for y in 0..h { for x in 0..w { if px[y * w + x][4] == 0.0 { px[y * w + x] = half[(y * h2 / h) * w2 + x * w2 / w]; } } }
}

// ------------------------------------------------------------------ all of it
pub fn run(a: &str, b: &str) {
    let clock = Instant::now();
    let q = read(a);
    let seen = visible(&q.a, &q.eyes);
    let show: Vec<usize> = (0..seen.len()).filter(|&i| seen[i]).collect();
    if show.is_empty() { eprintln!("nothing shows"); std::process::exit(3); }

    // ---- shape
    let slim = slender(&q.a, &show, q.error);
    let part = |want: bool| -> Vec<usize> { show.iter().zip(&slim).filter(|x| *x.1 == want).map(|x| *x.0).collect() };
    let (rods, walls) = (part(true), part(false));
    let spots = |l: &[usize]| -> HashSet<[i32; 3]> { l.iter().flat_map(|&i| q.a.corners(i).map(mm)).collect() };
    let held: HashSet<[i32; 3]> = spots(&rods).intersection(&spots(&walls)).copied().collect();
    let mut new = simpler(&q.a, &walls, q.error, &held);
    new.extend(simpler(&q.a, &rods, q.error * FINER, &held));
    // Strips narrower than the allowed error have closed up now, and the bars of a window have sunk into the glass behind them, which is "gold" for the shader: these come back.
    let gone: Vec<usize> = off(&q.a, &show, &new).iter().zip(&show).filter(|x| *x.0 > LOST * q.error).map(|x| *x.1).collect();
    new.extend(simpler(&q.a, &gone, q.error * 0.25, &HashSet::new()));
    let mut far: Vec<(f32, f32)> = off(&q.a, &show, &new).into_iter().zip(show.iter().map(|&i| long(face(&q.a.corners(i))))).collect();
    far.sort_unstable_by(|a, b| a.0.total_cmp(&b.0));
    let all: f32 = far.iter().map(|x| x.1).sum();
    let within = |share: f32| { let mut s = 0.0; far.iter().find(|x| { s += x.1; s >= share * all }).map_or(0.0, |x| x.0) * 100.0 };
    let said = format!("{} -> {} triangles ({} of the old ones show from there), allowed {:.1} cm, half of the surface is off by {:.1} cm, 99 % by less than {:.1}, 99.9 % by less than {:.1}", seen.len(), new.len(), show.len(), q.error * 100.0, within(0.5), within(0.99), within(0.999));

    let tri: Vec<[V3; 3]> = new.iter().map(|t| t.0).collect();
    let gold: Vec<bool> = new.iter().map(|t| t.1).collect();
    let nor: Vec<V3> = tri.iter().map(|t| unit(face(t))).collect();
    let mut spot: HashMap<[u32; 3], u32> = HashMap::new();
    let place: Vec<[u32; 3]> = tri.iter().map(|t| t.map(|p| { let n = spot.len() as u32; *spot.entry(p.map(f32::to_bits)).or_insert(n) })).collect();

    // ---- what the old copy looks like at a place of the new one
    let old = Tree::new(show.iter().map(|&i| q.a.corners(i)).collect(), show.iter().map(|&i| q.a.gold(i)).collect());
    let mut lin = [0f32; 256];
    for (i, t) in lin.iter_mut().enumerate() { *t = linear(i as u8); }
    let pic = Picture { w: q.w, h: q.h, px: &q.pic, lin };
    // the outermost surface counts, not the nearest: what stands out from a wall by less than the error is flat now and has to be in the picture
    let find = |p: V3, i: usize| old.first(add(p, mul(nor[i], q.error)), mul(nor[i], -1.0), 2.0 * q.error, Some(gold[i])).unwrap_or_else(|| old.near(p, nor[i], 2.0 * q.error, gold[i]));
    let colour = |h: &Hit| { let t = 3 * show[h.tri as usize]; let mut uv = [0f32; 2]; for k in 0..3 { let c = q.a.uv[q.a.idx[t + k] as usize]; uv[0] += c[0] * h.at[k]; uv[1] += c[1] * h.at[k]; } pic.at(uv[0], uv[1]) };
    // normal and constants of the shader
    let look = |h: &Hit| -> (V3, [f32; 4]) { let t = 3 * show[h.tri as usize]; let (mut n, mut c) = ([0f32; 3], [0f32; 4]); for k in 0..3 { let v = q.a.idx[t + k] as usize; n = add(n, mul(q.a.nor[v], h.at[k])); for j in 0..4 { c[j] += q.a.col[v][j] as f32 / 255.0 * h.at[k]; } } (unit(n), c) };

    // ---- pieces and picture
    let (mut pieces, flat) = chart::cut(&tri, &place, &gold, q.texel);
    let tone = each(pieces.len(), |k| {
        let p = &pieces[k];
        let (mut s, mut n) = ([0f32; 3], 1e-12);
        for &i in p.tri.iter().take(24) { let i = i as usize; let a = long(face(&tri[i])); let c = colour(&find(mix(&tri[i], MID), i)); s = add(s, mul([c[0], c[1], c[2]], a)); n += a; }
        if gold[p.tri[0] as usize] { 1000 } else { hue(mul(s, 1.0 / n)) }
    });
    for (p, t) in pieces.iter_mut().zip(tone) { p.group = t; }
    let l = chart::lay(pieces, flat, q.texel, q.limit);
    let baked = each(l.pieces.len(), |k| {
        let p = &l.pieces[k];
        let (x0, y0, w, h) = p.area();
        let mut sum = vec![[0f32; 5]; w * h];
        for &i in &p.tri {
            let i = i as usize;
            let t = l.uv[i].map(|c| [(c[0] - x0 as f32) * DOTS as f32, (c[1] - y0 as f32) * DOTS as f32, 0.0]);
            raster(&t, w * DOTS, h * DOTS, |x, y, at| { let c = colour(&find(mix(&tri[i], at), i)); let s = &mut sum[y / DOTS * w + x / DOTS]; for j in 0..4 { s[j] += c[j]; } s[4] += 1.0; });
        }
        // splinters fall between the sample points
        for &i in &p.tri { let i = i as usize; for at in [MID, [0.8, 0.1, 0.1], [0.1, 0.8, 0.1], [0.1, 0.1, 0.8]] {
            let c = [0, 1].map(|j| l.uv[i][0][j] * at[0] + l.uv[i][1][j] * at[1] + l.uv[i][2][j] * at[2]);
            let s = &mut sum[(c[1] as usize - y0) * w + (c[0] as usize - x0)];
            if s[4] < 1.0 { let c = colour(&find(mix(&tri[i], at), i)); for j in 0..4 { s[j] += c[j] * 0.1; } s[4] += 0.1; }
        } }
        sum
    });
    let mut px = vec![[0f32; 5]; l.w * l.h];
    for (p, s) in l.pieces.iter().zip(&baked) { let (x0, y0, w, h) = p.area(); for y in 0..h { for x in 0..w { let s = s[y * w + x]; if s[4] > 0.0 { px[(y0 + y) * l.w + x0 + x] = s.map(|c| c / s[4]); } } } }
    fill(&mut px, l.w, l.h);

    // ---- normals and constants of the corners
    // Between the corners the shader mixes: the corners get the normals with which the mix comes closest to the old copy all over the faces. The
    // constants are those of the largest part of a face, for the mean of a pane and its bars is a material that shines like neither of them.
    let parts: Vec<([V3; 3], [V3; 3], [f32; 4])> = each(tri.len(), |i| {
        let area = long(face(&tri[i])) * 0.5;
        let n = ((area.sqrt() / (1.5 * q.texel)).ceil() as usize).clamp(2, 12);
        let (mut m, mut r, mut all) = ([[0f32; 3]; 3], [[0f32; 3]; 3], Vec::with_capacity(n * n));
        let k = area / (n * n) as f32;
        for a in 0..n { for b in 0..n - a { for up in 0..2 {
            if up == 1 && a + b + 1 >= n { continue; }
            let o = if up == 1 { 2.0 / 3.0 } else { 1.0 / 3.0 };
            let (u, v) = ((a as f32 + o) / n as f32, (b as f32 + o) / n as f32);
            let w = [1.0 - u - v, u, v];
            let (s, c) = look(&find(mix(&tri[i], w), i));
            all.push(c);
            for x in 0..3 { m[x] = add(m[x], mul(w, w[x] * k)); r[x] = add(r[x], mul(s, w[x] * k)); }
        } } }
        all.sort_unstable_by(|a, b| a[0].total_cmp(&b[0]));
        let mid = all[all.len() / 2];
        let (mut s, mut n) = ([0f32; 4], 0.0);
        for c in &all { if (0..3).all(|k| (c[k] - mid[k]).abs() < 0.1) { for k in 0..4 { s[k] += c[k]; } n += 1.0; } }
        (m, r, s.map(|x| x / n))
    });
    let start: Vec<[V3; 3]> = each(tri.len(), |i| [[0.8, 0.1, 0.1], [0.1, 0.8, 0.1], [0.1, 0.1, 0.8]].map(|w| look(&find(mix(&tri[i], w), i)).0));
    // corners that meet at a place share a normal unless there is an edge or another material between them
    let mut meet: HashMap<u32, Vec<usize>> = HashMap::new();
    let (mut knot, mut shine, mut count, mut of) = (Vec::<V3>::new(), Vec::<[f32; 4]>::new(), Vec::<f32>::new(), vec![[0usize; 3]; tri.len()]);
    for i in 0..tri.len() { for k in 0..3 {
        let l = meet.entry(place[i][k]).or_default();
        let (n, c) = (start[i][k], parts[i].2);
        let j = match l.iter().find(|&&j| dot(unit(knot[j]), n) > 0.9 && (0..4).all(|k| (shine[j][k] / count[j] - c[k]).abs() < 0.15)) { Some(j) => *j, None => { knot.push([0.0; 3]); shine.push([0.0; 4]); count.push(0.0); l.push(knot.len() - 1); knot.len() - 1 } };
        knot[j] = add(knot[j], n); for k in 0..4 { shine[j][k] += c[k]; } count[j] += 1.0; of[i][k] = j;
    } }
    for j in 0..knot.len() { knot[j] = unit(knot[j]); shine[j] = shine[j].map(|x| x / count[j]); }
    let first = knot.clone();
    let mut around: Vec<Vec<(usize, usize)>> = vec![Vec::new(); knot.len()];
    for (i, o) in of.iter().enumerate() { for k in 0..3 { around[o[k]].push((i, k)); } }
    for _ in 0..30 { for j in 0..knot.len() {
        let (mut m, mut r, mut all) = (0f32, [0f32; 3], 0f32);
        for &(i, k) in &around[j] { let (pm, pr, _) = &parts[i]; for x in 0..3 { all += pm[k][x]; let o = of[i][x]; if o == j { m += pm[k][x]; } else { r = sub(r, mul(knot[o], pm[k][x])); } } r = add(r, pr[k]); }
        let h = all * 0.05 + 1e-9;   // where the faces say little the corner keeps what lies right under it
        knot[j] = mul(add(r, mul(first[j], h)), 1.0 / (m + h));
    } }

    // ---- a corner is split where its normal, its constants or its place in the picture part
    let mut vert: HashMap<(usize, u32), u32> = HashMap::new();
    let (mut pos, mut nrm, mut col, mut uv, mut idx) = (Vec::<V3>::new(), Vec::<V3>::new(), Vec::<[u8; 4]>::new(), Vec::<[f32; 2]>::new(), Vec::<u32>::new());
    for i in 0..tri.len() { for k in 0..3 {
        let j = of[i][k];
        idx.push(*vert.entry((j, l.piece[i])).or_insert_with(|| {
            let s = shine[j].map(byte);
            pos.push(tri[i][k]); nrm.push(unit(knot[j])); uv.push([l.uv[i][k][0] / l.w as f32, l.uv[i][k][1] / l.h as f32]);
            col.push([s[0], if gold[i] { s[1].max(158) } else { s[1].min(148) }, s[2], s[3]]);
            pos.len() as u32 - 1
        }));
    } }
    let mut out: Vec<u8> = Vec::with_capacity(20 + pos.len() * 36 + idx.len() * 4 + px.len() * 4);
    let mut put = |x: u32| out.extend_from_slice(&x.to_le_bytes());
    for x in [pos.len() as u32, idx.len() as u32, l.w as u32, l.h as u32, l.texel.to_bits()] { put(x); }
    for p in pos.iter().chain(&nrm) { for x in p { put(x.to_bits()); } }
    for c in &col { put(u32::from_le_bytes(*c)); }
    for c in &uv { for x in c { put(x.to_bits()); } }
    for i in &idx { put(*i); }
    for c in &px { out.extend_from_slice(&[srgb(c[0]), srgb(c[1]), srgb(c[2]), byte(c[3])]); }
    fs::write(b, out).expect("write");
    println!("{said}; {} vertices; {} pieces, layout {:.0} % full, {} x {}, texel {:.1} cm; {:.1} s", pos.len(), l.pieces.len(), l.full * 100.0, l.w, l.h, l.texel * 100.0, clock.elapsed().as_secs_f32());
}
