//! Fixed-point height sampling for a single collision surface.
//! Coordinates use eight fractional bits. Match the rounding of GetHeight.
mod blockers;
mod navigation;
mod projectiles;
mod regions;
use std::slice;

#[repr(C)]
pub struct Patch {
    width: i32,
    height: i32,
    x0: i32,
    x1: i32,
    y0: i32,
    y1: i32,
    origin_x: i32,
    origin_y: i32,
    step: i32,
    pos_x: i32,
    pos_y: i32,
    pos_z: i32,
    cos: i32,
    sin: i32,
    walk_x: i32,
    walk_y: i32,
    cell: i32,
    columns: i32,
    rows: i32,
}

#[inline]
fn coordinate(value: i32, origin: i32, cell: i32, count: i32) -> Option<(usize, i32)> {
    let mut v = value - origin * 256;
    if v < 0 {
        v += 256;
    }
    if cell * (count - 1) * 256 <= v {
        v -= 256;
    }
    if v < 0 {
        return None;
    }
    let i = (v >> 8) / cell;
    if i >= count - 1 {
        return None;
    }
    let size = cell * 256;
    let fraction = ((v - ((i * 256 * size) >> 8)) * 256) / size;
    Some((i as usize, fraction))
}

#[inline]
fn height(p: &Patch, samples: &[i16], dx: i32, dy: i32) -> Option<i32> {
    let mul = |a: i32, b: i32| ((a as i64 * b as i64) >> 8) as i32;
    let (x, fx) = coordinate(mul(p.cos, dx) + mul(p.sin, dy), p.walk_x, p.cell, p.columns)?;
    let (y, fy) = coordinate(mul(-p.sin, dx) + mul(p.cos, dy), p.walk_y, p.cell, p.rows)?;
    let stride = p.columns as usize;
    let i = y * stride + x;
    let a = samples[i] as i32;
    let b = samples[i + 1] as i32;
    let c = samples[i + stride] as i32;
    let d = samples[i + stride + 1] as i32;
    if [a, b, c, d].contains(&-32767)
        || (a - b).abs() >= 51
        || (a - c).abs() >= 51
        || (a - d).abs() >= 51
    {
        return None;
    }
    let blend = |l: i32, r: i32| ((l * 256 * (256 - fx)) >> 8) + ((r * 256 * fx) >> 8);
    let z = ((blend(c, d) * fy) >> 8) + (((256 - fy) * blend(a, b)) >> 8);
    Some(p.pos_z + (z * 256) / 2560)
}

/// # Safety
/// Caller pins a patch, length samples, and three disjoint width * height
/// grids for the duration of this call. Grid storage uses X-major order.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dr_terrain_v1(
    p: &Patch,
    data: *const i16,
    length: i32,
    mask: *const u8,
    output: *mut i32,
    touched: *mut u8,
) -> i32 {
    if p.columns < 2
        || p.rows < 2
        || p.cell < 1
        || p.cell > i32::MAX / 256
        || p.columns.checked_mul(p.rows) != Some(length)
        || p.x0 < 0
        || p.y0 < 0
        || p.x1 <= p.x0
        || p.y1 <= p.y0
        || p.x1 > p.width
        || p.y1 > p.height
        || data.is_null()
        || mask.is_null()
        || output.is_null()
        || touched.is_null()
    {
        return 0;
    }
    let Some(count) = p.width.checked_mul(p.height) else {
        return 0;
    };
    let n = count as usize;
    let samples = unsafe { slice::from_raw_parts(data, length as usize) };
    let footprint = unsafe { slice::from_raw_parts(mask, n) };
    let heights = unsafe { slice::from_raw_parts_mut(output, n) };
    let seen = unsafe { slice::from_raw_parts_mut(touched, n) };
    for x in p.x0..p.x1 {
        let dx = p.origin_x + x * p.step - p.pos_x;
        for y in p.y0..p.y1 {
            let i = (x * p.height + y) as usize;
            if footprint[i] == 0 {
                continue;
            }
            let dy = p.origin_y + y * p.step - p.pos_y;
            if let Some(h) = height(p, samples, dx, dy) {
                if seen[i] == 0 || heights[i] < h {
                    heights[i] = h;
                }
                seen[i] = 1;
            }
        }
    }
    1
}

/// # Safety
/// Caller pins two disjoint buffers of at least len bytes for this call.
/// Each byte represents a boolean. Return zero without writing on fallback.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dr_merge_known_v1(dst: *mut u8, src: *const u8, len: usize) -> i32 {
    if dst.is_null() || src.is_null() || len > isize::MAX as usize {
        return 0;
    }
    #[cfg(target_arch = "x86_64")]
    if std::is_x86_feature_detected!("avx2") {
        unsafe { merge_avx2(dst, src, len) };
        return 1;
    }
    0
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn merge_avx2(dst: *mut u8, src: *const u8, len: usize) {
    use std::arch::x86_64::*;
    let mut i = 0;
    // Unaligned loads stay within the pinned grids, including partial rows.
    unsafe {
        while i + 32 <= len {
            let out = dst.add(i).cast();
            let a = _mm256_loadu_si256(out);
            let b = _mm256_loadu_si256(src.add(i).cast());
            _mm256_storeu_si256(out, _mm256_or_si256(a, b));
            i += 32;
        }
        while i < len {
            *dst.add(i) |= *src.add(i);
            i += 1;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn merge_preserves_edges_and_tail() {
        for len in (0..=96).chain([257 * 257, 257 * 321, 321 * 321]) {
            let mut a: Vec<_> = (0..len + 2).map(|i| u8::from(i % 3 == 0)).collect();
            let b: Vec<_> = (0..len).map(|i| u8::from(i % 7 == 0)).collect();
            let mut expected = a.clone();
            let used = unsafe { dr_merge_known_v1(a[1..].as_mut_ptr(), b.as_ptr(), len) };
            #[cfg(target_arch = "x86_64")]
            assert_eq!(used, i32::from(std::is_x86_feature_detected!("avx2")));
            if used == 1 {
                for (x, y) in expected[1..].iter_mut().zip(b) {
                    *x |= y;
                }
            }
            assert_eq!(a, expected);
        }
    }
}
