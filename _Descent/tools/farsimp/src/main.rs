//! farsimp <in> <out> [factor for the error]: leaves out the triangles that nobody can tell apart from afar.
//! DescentFar.cs (editor) calls it for the far copies of houses. The result uses the vertices of the input, so texture and
//! lightmap coordinates stay valid.
//! in : u32 groups, u32 vertices, f32 allowed error in metres, positions (3 f32 each), normals (3 f32 each), texture and
//!      lightmap coordinates (4 f32 each), then for each group u32 count and the indices. A group is what shares one material and one object. out: for each group u32 count, indices.
mod chart;
mod near;
mod second;
mod shadow;
use meshopt::{simplify_scale, simplify_with_attributes_and_locks, SimplifyOptions, SimplifyVertex, VertexDataAdapter};
use std::{collections::HashMap, env, fs, thread};

/// A turn of the normal by a third counts as much as the whole allowed error.
const NORMAL: f32 = 3.0;
/// A shift of the texture on the surface counts a third of a shift of the surface itself.
const SHIFT: f32 = 0.3;

struct Part<'a> {
    pos: &'a [[f32; 3]],
    nor: &'a [[f32; 3]],
    /// texture and lightmap coordinates
    uv: &'a [[f32; 4]],
    error: f32,
}

fn words(b: &[u8]) -> Vec<u32> {
    b.chunks_exact(4).map(|c| u32::from_le_bytes([c[0], c[1], c[2], c[3]])).collect()
}

fn len(a: [f32; 3]) -> f32 {
    (a[0] * a[0] + a[1] * a[1] + a[2] * a[2]).sqrt()
}

/// Metres on the surface for one unit of the coordinates k, k + 1.
fn density(l: &[u32], p: &[[f32; 3]], t: &[[f32; 4]], k: usize) -> f32 {
    let (mut real, mut flat) = (0f64, 0f64);
    for f in l.chunks_exact(3) {
        let (a, b, c) = (f[0] as usize, f[1] as usize, f[2] as usize);
        let e = |x: usize, y: usize| [p[y][0] - p[x][0], p[y][1] - p[x][1], p[y][2] - p[x][2]];
        let (u, v) = (e(a, b), e(a, c));
        real += len([u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0]]) as f64;
        flat += ((t[b][k] - t[a][k]) * (t[c][k + 1] - t[a][k + 1]) - (t[b][k + 1] - t[a][k + 1]) * (t[c][k] - t[a][k])).abs() as f64;
    }
    if flat < 1e-12 { 0.0 } else { (real / flat).sqrt() as f32 }
}

fn group(idx: &[u32], q: &Part) -> Vec<u32> {
    // the vertices of this group alone, so that the scale of the error is that of the thing
    let mut used: Vec<u32> = idx.to_vec();
    used.sort_unstable();
    used.dedup();
    let local: Vec<u32> = idx.iter().map(|i| used.binary_search(i).unwrap() as u32).collect();
    let p: Vec<[f32; 3]> = used.iter().map(|&i| q.pos[i as usize]).collect();
    let t: Vec<[f32; 4]> = used.iter().map(|&i| q.uv[i as usize]).collect();
    let bytes: &[u8] = unsafe { std::slice::from_raw_parts(p.as_ptr().cast(), p.len() * 12) };
    let adapter = VertexDataAdapter::new(bytes, 12, 0).expect("vertices");
    let scale = simplify_scale(&adapter).max(1e-6);
    let mut attr = Vec::with_capacity(p.len() * 7);
    for (i, &v) in used.iter().enumerate() {
        attr.extend_from_slice(&q.nor[v as usize]);
        attr.extend_from_slice(&t[i]);
    }
    let w = q.error * NORMAL / scale;
    let (a, b) = (SHIFT * density(&local, &p, &t, 0) / scale, SHIFT * density(&local, &p, &t, 2) / scale);
    // Hard edges may be crossed, edges of the textures may not: the picture would be smeared over the face.
    let mut first: HashMap<[u32; 3], usize> = HashMap::new();
    let mut seam: Vec<bool> = vec![false; p.len()];
    for i in 0..p.len() {
        let f = *first.entry(p[i].map(|x| x.to_bits())).or_insert(i);
        if (0..4).any(|k| (t[i][k] - t[f][k]).abs() > 1e-4) {
            seam[f] = true;
        }
    }
    let lock: Vec<SimplifyVertex> = (0..p.len())
        .map(|i| if seam[first[&p[i].map(|x| x.to_bits())]] { SimplifyVertex::Protect } else { SimplifyVertex::None })
        .collect();
    let options = SimplifyOptions::ErrorAbsolute | SimplifyOptions::Prune | SimplifyOptions::Permissive;
    let out = simplify_with_attributes_and_locks(&local, &adapter, &attr, &[w, w, w, a, a, b, b], 28, &lock, 0, q.error, options, None);
    out.iter().map(|&i| used[i as usize]).collect()
}

fn main() {
    let a: Vec<String> = env::args().collect();
    if a.len() < 3 {
        eprintln!("usage: farsimp <in> <out> [factor], farsimp second <in> <out>, farsimp shadow <in> <out>");
        std::process::exit(2);
    }
    if a[1] == "second" && a.len() > 3 {
        return second::run(&a[2], &a[3]);
    }
    if a[1] == "shadow" && a.len() > 3 {
        return shadow::run(&a[2], &a[3]);
    }
    let w = words(&fs::read(&a[1]).expect("read"));
    let (groups, verts, error) = (w[0] as usize, w[1] as usize, f32::from_bits(w[2]));
    let floats: Vec<f32> = w[3..3 + 10 * verts].iter().map(|&x| f32::from_bits(x)).collect();
    let vec3 = |k: usize| -> Vec<[f32; 3]> { floats[3 * verts * k..3 * verts * (k + 1)].chunks_exact(3).map(|c| [c[0], c[1], c[2]]).collect() };
    let (pos, nor) = (vec3(0), vec3(1));
    let uv: Vec<[f32; 4]> = floats[6 * verts..].chunks_exact(4).map(|c| [c[0], c[1], c[2], c[3]]).collect();
    let error = error * a.get(3).map_or(1.0, |x| x.parse::<f32>().expect("factor"));
    let part = Part { pos: &pos, nor: &nor, uv: &uv, error };
    let mut at = 3 + 10 * verts;
    let mut lists = Vec::with_capacity(groups);
    for _ in 0..groups {
        let n = w[at] as usize;
        lists.push(&w[at + 1..at + 1 + n]);
        at += 1 + n;
    }
    let threads = 6.min(groups.max(1));
    let mut done: Vec<(usize, Vec<u32>)> = thread::scope(|s| {
        let hands: Vec<_> = (0..threads)
            .map(|t| {
                let (lists, part) = (&lists, &part);
                s.spawn(move || (t..groups).step_by(threads).map(|g| (g, group(lists[g], part))).collect::<Vec<_>>())
            })
            .collect();
        hands.into_iter().flat_map(|h| h.join().expect("thread")).collect()
    });
    done.sort_by_key(|d| d.0);
    let mut out = Vec::new();
    for (_, l) in &done {
        out.extend_from_slice(&(l.len() as u32).to_le_bytes());
        for i in l {
            out.extend_from_slice(&i.to_le_bytes());
        }
    }
    fs::write(&a[2], out).expect("write");
    println!("{} -> {} triangles", lists.iter().map(|l| l.len()).sum::<usize>() / 3, done.iter().map(|d| d.1.len()).sum::<usize>() / 3);
}
