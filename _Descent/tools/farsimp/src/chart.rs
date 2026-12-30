//! Cuts a mesh into flat pieces and lays them out in a picture. Every piece is a patch of the surface seen straight from the
//! front, so a texel has the same size everywhere and nothing needs an unwrapper.
use crate::near::*;
use std::{cmp::Ordering, collections::{BinaryHeap, HashMap, HashSet}};

/// Empty texels between two pieces.
const GAP: usize = 3;
/// A face may lean away from the front of its piece by this much (cosine): large faces, faces of a few texels.
const LEAN: f32 = 0.6;
const LEAN_SMALL: f32 = 0.2;

pub struct Piece { pub tri: Vec<u32>, pub group: i32, min: [f32; 2], w: f32, h: f32, x: usize, y: usize, pw: usize, ph: usize, turned: bool, dir: [f32; 2] }
/// uv: corners of the faces in texels; piece: the number of the piece a face lies in; full: share of the picture that is used.
pub struct Layout { pub uv: Vec<[[f32; 2]; 3]>, pub piece: Vec<u32>, pub pieces: Vec<Piece>, pub w: usize, pub h: usize, pub texel: f32, pub full: f32 }
impl Piece {
    fn new(tri: Vec<u32>) -> Piece { Piece { tri, group: 0, min: [0.0; 2], w: 0.0, h: 0.0, x: 0, y: 0, pw: 0, ph: 0, turned: false, dir: [1.0, 0.0] } }
    /// Texels it takes.
    fn cost(&self, t: f32) -> f64 { (self.w / t + 1.5 + GAP as f32) as f64 * (self.h / t + 1.5 + GAP as f32) as f64 }
    /// Corner of its box in the picture and size, in texels.
    pub fn area(&self) -> (usize, usize, usize, usize) { (self.x, self.y, self.pw - GAP, self.ph - GAP) }
}

struct Next { cost: f32, tri: u32 }
impl PartialEq for Next { fn eq(&self, o: &Self) -> bool { self.cost == o.cost && self.tri == o.tri } }
impl Eq for Next {}
impl PartialOrd for Next { fn partial_cmp(&self, o: &Self) -> Option<Ordering> { Some(self.cmp(o)) } }
impl Ord for Next { fn cmp(&self, o: &Self) -> Ordering { o.cost.total_cmp(&self.cost).then(o.tri.cmp(&self.tri)) } }

/// kind: faces of different kinds never share a piece. place: the point of the space a corner lies at (corners with split normals meet there).
pub fn cut(tri: &[[V3; 3]], place: &[[u32; 3]], kind: &[bool], texel: f32) -> (Vec<Piece>, Vec<[[f32; 2]; 3]>) {
    let n = tri.len();
    let raw: Vec<V3> = tri.iter().map(|t| cross(sub(t[1], t[0]), sub(t[2], t[0]))).collect();
    let nor: Vec<V3> = raw.iter().map(|q| unit(*q)).collect();
    let mut edge: HashMap<(u32, u32), Vec<u32>> = HashMap::with_capacity(n * 2);
    for (i, p) in place.iter().enumerate() { for k in 0..3 { edge.entry((p[k], p[(k + 1) % 3])).or_default().push(i as u32); } }
    let size: Vec<f32> = tri.iter().map(|t| (0..3).map(|k| { let d = sub(t[k], t[(k + 1) % 3]); dot(d, d) }).fold(0f32, f32::max).sqrt()).collect();
    let mut order: Vec<u32> = (0..n as u32).collect();
    order.sort_by(|a, b| { let q = |i: &u32| dot(raw[*i as usize], raw[*i as usize]); q(b).total_cmp(&q(a)) });
    let (mut done, mut uv, mut pieces) = (vec![false; n], vec![[[0f32; 2]; 3]; n], Vec::new());
    let grid = texel * 0.5;
    for &seed in &order {
        if done[seed as usize] { continue; }
        // twice: first to find which way the patch faces as a whole, then for good
        let mut front = nor[seed as usize];
        let mut best: Vec<u32> = Vec::new();
        for pass in 0..2 {
            let side = if front[1].abs() > 0.9 { unit(cross([1.0, 0.0, 0.0], front)) } else { unit(cross([0.0, 1.0, 0.0], front)) };
            let up = cross(front, side);
            let flat = |i: usize| tri[i].map(|p| [dot(p, side), dot(p, up)]);
            let (mut taken, mut cells, mut own, mut heap, mut looked) = (Vec::new(), HashSet::new(), Vec::new(), BinaryHeap::new(), HashSet::new());
            heap.push(Next { cost: 0.0, tri: seed }); looked.insert(seed);
            while let Some(Next { tri: i, .. }) = heap.pop() {
                let i = i as usize;
                // two parts of a patch may lie one behind the other as seen from the front: the second one starts a piece of its own
                let q = flat(i);
                own.clear();
                let (e1, e2) = ([q[1][0] - q[0][0], q[1][1] - q[0][1]], [q[2][0] - q[0][0], q[2][1] - q[0][1]]);
                let area = e1[0] * e2[1] - e1[1] * e2[0];
                let mut free = true;
                if area.abs() > 1e-10 {
                    let r = |k: usize| ((q[0][k].min(q[1][k]).min(q[2][k]) / grid - 0.5).ceil() as i32, (q[0][k].max(q[1][k]).max(q[2][k]) / grid - 0.5).floor() as i32);
                    let ((x0, x1), (y0, y1)) = (r(0), r(1));
                    'all: for y in y0..=y1 { for x in x0..=x1 {
                        let (dx, dy) = ((x as f32 + 0.5) * grid - q[0][0], (y as f32 + 0.5) * grid - q[0][1]);
                        let (u, v) = ((dx * e2[1] - dy * e2[0]) / area, (e1[0] * dy - e1[1] * dx) / area);
                        if u < 0.0 || v < 0.0 || u + v > 1.0 { continue; }
                        let inside = u > 0.02 && v > 0.02 && u + v < 0.98;
                        if inside && cells.contains(&(x, y)) { free = false; break 'all; }
                        own.push((x, y));
                    } }
                }
                if !free { continue; }
                cells.extend(own.iter().copied());
                taken.push(i as u32);
                for k in 0..3 {
                    let Some(l) = edge.get(&(place[i][(k + 1) % 3], place[i][k])) else { continue };
                    for &j in l {
                        let o = j as usize;
                        if done[o] || kind[o] != kind[i] || looked.contains(&j) { continue; }
                        let lean = dot(nor[o], front);
                        if lean < if size[o] > 3.0 * texel { LEAN } else { LEAN_SMALL } { continue; }
                        looked.insert(j); heap.push(Next { cost: 1.0 - lean, tri: j });
                    }
                }
            }
            if pass == 0 {
                let mut s = [0f32; 3];
                for &i in &taken { s = add(s, raw[i as usize]); }
                let s = unit(s);
                if taken.len() > 1 && dot(s, nor[seed as usize]) > 0.8 { front = s; }
                continue;
            }
            for &i in &taken { uv[i as usize] = flat(i as usize); }
            best = taken;
        }
        for &i in &best { done[i as usize] = true; }
        pieces.push(Piece::new(best));
    }
    // a cornice that runs round a house is a ring with nothing in it: pieces are cut as long as that makes their boxes smaller
    let mut all = Vec::with_capacity(pieces.len());
    let mut todo = pieces;
    for p in &mut todo { fit(p, &uv); }
    while let Some(p) = todo.pop() {
        let mut best = p.cost(texel) * 0.85;
        let mut parts = None;
        if p.tri.len() > 1 && p.w > 6.0 * texel {
            for axis in 0..2 { for cut in [0.5, 0.25, 0.75, 0.08, 0.92f32] {
                let at = p.min[axis] + cut * if (axis == 0) == p.turned { p.h } else { p.w };
                let (l, r): (Vec<u32>, Vec<u32>) = p.tri.iter().partition(|&&i| { let q = &uv[i as usize]; let c = [(q[0][0] + q[1][0] + q[2][0]) / 3.0, (q[0][1] + q[1][1] + q[2][1]) / 3.0]; turn(c, p.dir)[axis] < at });
                if l.is_empty() || r.is_empty() { continue; }
                let (mut l, mut r) = (Piece::new(l), Piece::new(r));
                fit(&mut l, &uv); fit(&mut r, &uv);
                let c = l.cost(texel) + r.cost(texel);
                if c < best { best = c; parts = Some((l, r)); }
            } }
        }
        match parts { Some((l, r)) => { todo.push(l); todo.push(r); } None => all.push(p) }
    }
    (all, uv)
}

fn turn(q: [f32; 2], d: [f32; 2]) -> [f32; 2] { [q[0] * d[0] + q[1] * d[1], -q[0] * d[1] + q[1] * d[0]] }

/// The turn with the smallest box: the directions of the longest edges are tried.
fn fit(p: &mut Piece, uv: &[[[f32; 2]; 3]]) {
    let mut edges = [0f32; 180];
    for &i in &p.tri { let q = &uv[i as usize]; for k in 0..3 { let (a, b) = (q[k], q[(k + 1) % 3]); let d = [b[0] - a[0], b[1] - a[1]]; let l = (d[0] * d[0] + d[1] * d[1]).sqrt(); if l > 1e-6 { edges[(d[1].atan2(d[0]).to_degrees().rem_euclid(90.0) * 2.0).round() as usize % 180] += l; } } }
    let mut best = f32::MAX;
    for _ in 0..4 {
        let deg = (0..180).max_by(|a, b| edges[*a].total_cmp(&edges[*b])).unwrap();
        if edges[deg] <= 0.0 && best < f32::MAX { break; }
        edges[deg] = 0.0;
        let r = (deg as f32 * 0.5).to_radians();
        let dir = [r.cos(), r.sin()];
        let (mut lo, mut hi) = ([f32::MAX; 2], [f32::MIN; 2]);
        for &i in &p.tri { for c in uv[i as usize] { let q = turn(c, dir); for k in 0..2 { lo[k] = lo[k].min(q[k]); hi[k] = hi[k].max(q[k]); } } }
        let a = (hi[0] - lo[0] + 0.05) * (hi[1] - lo[1] + 0.05);
        if a < best { best = a; p.dir = dir; p.min = lo; p.w = hi[0] - lo[0]; p.h = hi[1] - lo[1]; }
    }
    p.turned = p.h > p.w;
    if p.turned { std::mem::swap(&mut p.w, &mut p.h); }
}

/// texel: the wanted size in metres. The picture is the smallest one with sides of powers of two that has room for it; what is left over makes the texels finer.
pub fn lay(mut pieces: Vec<Piece>, flat: Vec<[[f32; 2]; 3]>, texel: f32, limit: usize) -> Layout {
    let need: f64 = pieces.iter().map(|p| p.cost(texel)).sum::<f64>() * 1.06;
    let mut bits = 16;
    while ((1u64 << bits) as f64) < need && bits < 26 { bits += 1; }
    let (w, h) = loop { let q = (1usize << ((bits + 1) / 2), 1usize << (bits / 2)); if q.0 <= limit { break q; } bits -= 1; };
    let mut t = texel * 0.35;
    while pieces.iter().map(|p| p.cost(t)).sum::<f64>() > (w * h) as f64 { t *= 1.02; }
    while !place(&mut pieces, w, h, t) { t *= 1.015; }
    let (mut piece, mut uv, mut sum) = (vec![0u32; flat.len()], flat, 0f64);
    for (k, p) in pieces.iter().enumerate() {
        let o = [p.x as f32 + 0.5, p.y as f32 + 0.5];
        for &i in &p.tri {
            piece[i as usize] = k as u32;
            let q = uv[i as usize].map(|c| { let c = turn(c, p.dir); let c = [(c[0] - p.min[0]) / t, (c[1] - p.min[1]) / t]; if p.turned { [c[1] + o[0], c[0] + o[1]] } else { [c[0] + o[0], c[1] + o[1]] } });
            sum += (((q[1][0] - q[0][0]) * (q[2][1] - q[0][1]) - (q[1][1] - q[0][1]) * (q[2][0] - q[0][0])) * 0.5).abs() as f64;
            uv[i as usize] = q;
        }
    }
    Layout { uv, piece, pieces, w, h, texel: t, full: (sum / (w * h) as f64) as f32 }
}

fn place(all: &mut [Piece], side: usize, high: usize, t: f32) -> bool {
    for p in all.iter_mut() { p.pw = (p.w / t).ceil() as usize + 1 + GAP; p.ph = (p.h / t).ceil() as usize + 1 + GAP; if p.pw > side || p.ph > high { return false; } }
    all.sort_by(|a, b| a.group.cmp(&b.group).then(b.ph.cmp(&a.ph)).then(b.pw.cmp(&a.pw)));
    let mut sky: Vec<(usize, usize, usize)> = vec![(0, 0, side)];   // x, height, width
    for p in all.iter_mut() {
        let (mut best, mut by, mut waste) = (usize::MAX, usize::MAX, usize::MAX);
        for i in 0..sky.len() {
            if sky[i].0 + p.pw > side { break; }
            let (mut y, mut left, mut j) = (0, p.pw as isize, i);
            while left > 0 { y = y.max(sky[j].1); left -= sky[j].2 as isize; j += 1; if y > by { break; } }
            if y > by || y + p.ph > high { continue; }
            let (mut left, mut j, mut w) = (p.pw, i, 0);
            while left > 0 && j < sky.len() { let k = left.min(sky[j].2); w += (y - sky[j].1) * k; left -= k; j += 1; }
            if y < by || w < waste { by = y; best = i; waste = w; }
        }
        if best == usize::MAX { return false; }
        p.x = sky[best].0; p.y = by;
        let end = p.x + p.pw;
        sky.insert(best, (p.x, by + p.ph, p.pw));
        let k = best + 1;
        while k < sky.len() && sky[k].0 < end { let over = end - sky[k].0; if over >= sky[k].2 { sky.remove(k); } else { sky[k] = (end, sky[k].1, sky[k].2 - over); break; } }
        let mut i = best.saturating_sub(1);
        while i + 1 < sky.len() && i < best + 2 { if sky[i].1 == sky[i + 1].1 { sky[i].2 += sky[i + 1].2; sky.remove(i + 1); } else { i += 1; } }
    }
    true
}
