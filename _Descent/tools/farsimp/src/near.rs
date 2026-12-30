//! The nearest place on a mesh: a tree of boxes over its triangles.
pub type V3 = [f32; 3];
pub fn sub(a: V3, b: V3) -> V3 { [a[0] - b[0], a[1] - b[1], a[2] - b[2]] }
pub fn add(a: V3, b: V3) -> V3 { [a[0] + b[0], a[1] + b[1], a[2] + b[2]] }
pub fn mul(a: V3, k: f32) -> V3 { [a[0] * k, a[1] * k, a[2] * k] }
pub fn dot(a: V3, b: V3) -> f32 { a[0] * b[0] + a[1] * b[1] + a[2] * b[2] }
pub fn cross(a: V3, b: V3) -> V3 { [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]] }
pub fn unit(a: V3) -> V3 { mul(a, 1.0 / dot(a, a).sqrt().max(1e-20)) }
/// Three corners at once: the place with the weights w.
pub fn mix(t: &[V3; 3], w: V3) -> V3 { [0, 1, 2].map(|k| t[0][k] * w[0] + t[1][k] * w[1] + t[2][k] * w[2]) }

/// The point of a triangle nearest to p, as weights of its corners.
fn closest(p: V3, t: &[V3; 3]) -> V3 {
    let (ab, ac, ap) = (sub(t[1], t[0]), sub(t[2], t[0]), sub(p, t[0]));
    let (d1, d2) = (dot(ab, ap), dot(ac, ap));
    if d1 <= 0.0 && d2 <= 0.0 { return [1.0, 0.0, 0.0]; }
    let bp = sub(p, t[1]);
    let (d3, d4) = (dot(ab, bp), dot(ac, bp));
    if d3 >= 0.0 && d4 <= d3 { return [0.0, 1.0, 0.0]; }
    let vc = d1 * d4 - d3 * d2;
    if vc <= 0.0 && d1 >= 0.0 && d3 <= 0.0 { let v = d1 / (d1 - d3).max(1e-20); return [1.0 - v, v, 0.0]; }
    let cp = sub(p, t[2]);
    let (d5, d6) = (dot(ab, cp), dot(ac, cp));
    if d6 >= 0.0 && d5 <= d6 { return [0.0, 0.0, 1.0]; }
    let vb = d5 * d2 - d1 * d6;
    if vb <= 0.0 && d2 >= 0.0 && d6 <= 0.0 { let w = d2 / (d2 - d6).max(1e-20); return [1.0 - w, 0.0, w]; }
    let va = d3 * d6 - d5 * d4;
    if va <= 0.0 && d4 - d3 >= 0.0 && d5 - d6 >= 0.0 { let w = (d4 - d3) / ((d4 - d3) + (d5 - d6)).max(1e-20); return [0.0, 1.0 - w, w]; }
    let n = va + vb + vc;
    if n.abs() < 1e-24 { return [1.0, 0.0, 0.0]; }
    [va / n, vb / n, vc / n]
}

struct Node { lo: V3, hi: V3, from: u32, count: u32 }   // count 0: the children are from and from + 1

/// What a search returns: triangle (number in the list the tree was made from), weights of its corners, distance.
#[derive(Clone, Copy)]
pub struct Hit { pub tri: u32, pub at: V3, pub dist: f32 }

pub struct Tree { nodes: Vec<Node>, order: Vec<u32>, tri: Vec<[V3; 3]>, nor: Vec<V3>, kind: Vec<bool> }

impl Tree {
    /// kind: a mark for each triangle; a search keeps to triangles of its own mark as far as there are any near by (gold beside plaster).
    pub fn new(tri: Vec<[V3; 3]>, kind: Vec<bool>) -> Tree {
        let mid: Vec<V3> = tri.iter().map(|t| mix(t, [1.0 / 3.0; 3])).collect();
        let nor = tri.iter().map(|t| unit(cross(sub(t[1], t[0]), sub(t[2], t[0])))).collect();
        let mut s = Tree { nodes: vec![Node { lo: [0.0; 3], hi: [0.0; 3], from: 0, count: tri.len() as u32 }], order: (0..tri.len() as u32).collect(), tri, nor, kind };
        let mut todo = vec![0usize];
        while let Some(k) = todo.pop() {
            let (from, count) = (s.nodes[k].from as usize, s.nodes[k].count as usize);
            let (mut lo, mut hi, mut a, mut b) = ([f32::MAX; 3], [f32::MIN; 3], [f32::MAX; 3], [f32::MIN; 3]);
            for &i in &s.order[from..from + count] {
                for q in &s.tri[i as usize] { for j in 0..3 { lo[j] = lo[j].min(q[j]); hi[j] = hi[j].max(q[j]); } }
                for j in 0..3 { a[j] = a[j].min(mid[i as usize][j]); b[j] = b[j].max(mid[i as usize][j]); }
            }
            s.nodes[k].lo = lo; s.nodes[k].hi = hi;
            if count <= 4 { continue; }
            let e = sub(b, a);
            let axis = if e[0] >= e[1] && e[0] >= e[2] { 0 } else if e[1] >= e[2] { 1 } else { 2 };
            let half = count / 2;
            s.order[from..from + count].select_nth_unstable_by(half, |x, y| mid[*x as usize][axis].total_cmp(&mid[*y as usize][axis]));
            let at = s.nodes.len() as u32;
            for (f, c) in [(from, half), (from + half, count - half)] { s.nodes.push(Node { lo: [0.0; 3], hi: [0.0; 3], from: f as u32, count: c as u32 }); }
            s.nodes[k].from = at; s.nodes[k].count = 0;
            todo.push(at as usize); todo.push(at as usize + 1);
        }
        s
    }

    /// The nearest place that faces the same way as n: a turn costs like a distance, `turn` metres for a surface at a right angle.
    /// A triangle of the other kind costs four times as much on top, or does not count at all if `turn` is 0 (the distance is then f32::MAX if there is nothing else).
    pub fn near(&self, p: V3, n: V3, turn: f32, kind: bool) -> Hit {
        let gap = |k: usize| { let b = &self.nodes[k]; let mut d = 0.0; for j in 0..3 { let q = (b.lo[j] - p[j]).max(p[j] - b.hi[j]).max(0.0); d += q * q; } d };
        let (mut best, mut hit) = (f32::MAX, Hit { tri: 0, at: [1.0, 0.0, 0.0], dist: f32::MAX });
        let mut todo = [(0u32, 0f32); 64];
        let mut n_todo = 1;
        while n_todo > 0 {
            n_todo -= 1;
            let (k, d) = todo[n_todo];
            if d >= best { continue; }
            let b = &self.nodes[k as usize];
            if b.count > 0 {
                for &i in &self.order[b.from as usize..(b.from + b.count) as usize] {
                    let t = &self.tri[i as usize];
                    let mut c = turn * (1.0 - dot(n, self.nor[i as usize]));
                    if self.kind[i as usize] != kind { if turn == 0.0 { continue; } c += 4.0 * turn; }
                    if c * c >= best { continue; }
                    let at = closest(p, t);
                    let q = sub(mix(t, at), p);
                    let d = dot(q, q);
                    if d + c * c < best { best = d + c * c; hit = Hit { tri: i, at, dist: d.sqrt() }; }
                }
                continue;
            }
            let (l, r) = (b.from as usize, b.from as usize + 1);
            let (dl, dr) = (gap(l), gap(r));
            let pair = if dl < dr { [(r, dr), (l, dl)] } else { [(l, dl), (r, dr)] };
            for (q, d) in pair { if d < best { todo[n_todo] = (q as u32, d); n_todo += 1; } }
        }
        hit
    }

    /// The first surface that a line from p meets within `len` metres in the direction d. kind: only surfaces of this kind, seen from the
    /// front; None: any surface seen from behind.
    pub fn first(&self, p: V3, d: V3, len: f32, kind: Option<bool>) -> Option<Hit> {
        let inv = d.map(|x| 1.0 / if x.abs() < 1e-9 { 1e-9f32.copysign(x) } else { x });
        let (mut best, mut hit) = (len, None);
        let mut todo = [0u32; 64];
        let mut n = 1;
        while n > 0 {
            n -= 1;
            let b = &self.nodes[todo[n] as usize];
            let (mut a, mut z) = (0f32, best);
            for j in 0..3 { let (x, y) = ((b.lo[j] - p[j]) * inv[j], (b.hi[j] - p[j]) * inv[j]); a = a.max(x.min(y)); z = z.min(x.max(y)); }
            if a > z + 1e-5 { continue; }
            if b.count == 0 { todo[n] = b.from; todo[n + 1] = b.from + 1; n += 2; continue; }
            for &i in &self.order[b.from as usize..(b.from + b.count) as usize] {
                let c = dot(self.nor[i as usize], d);
                if kind.map_or(c <= 0.05, |k| self.kind[i as usize] != k || c >= -0.05) { continue; }
                let t = &self.tri[i as usize];
                let (e1, e2, s) = (sub(t[1], t[0]), sub(t[2], t[0]), sub(p, t[0]));
                let h = cross(d, e2);
                let k = dot(e1, h);
                if k.abs() < 1e-14 { continue; }
                let u = dot(s, h) / k;
                let q = cross(s, e1);
                let v = dot(d, q) / k;
                let far = dot(e2, q) / k;
                if u < 0.0 || v < 0.0 || u + v > 1.0 || far < 0.0 || far >= best { continue; }
                best = far; hit = Some(Hit { tri: i, at: [1.0 - u - v, u, v], dist: far });
            }
        }
        hit
    }
}
