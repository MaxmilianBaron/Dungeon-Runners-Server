//! Cut edges around doors and chests without losing disconnected rooms.
use std::slice;

const REMOVED: u16 = 256;

fn cut(grid: &[u16], stride: usize, i: usize) -> u8 {
    let edges = grid[i] as u8;
    if edges == 0 || grid[i] & REMOVED != 0 {
        return 0;
    }
    let s = stride as isize;
    let offsets = [1, s + 1, s, s - 1, -1, -s - 1, -s, 1 - s];
    let at = |d: usize| grid[i.wrapping_add_signed(offsets[d])];
    let mut result = edges;
    for d in 0..8 {
        if edges & (1 << d) == 0 {
            continue;
        }
        let target = at(d);
        let open = |a: usize, b: usize| {
            edges & (1 << a) != 0 && target & (1 << (b ^ 4)) != 0 && at(a) & REMOVED == 0
        };
        let a = (d + 7) & 7;
        let b = (d + 1) & 7;
        if target & REMOVED != 0 || (d & 1 != 0 && !open(a, b) && !open(b, a)) {
            result &= !(1 << d);
        }
    }
    result
}

/// # Safety
/// Caller pins a padded width*height grid, count interior indices, and
/// a disjoint count-byte output buffer for the duration of this call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dr_blockers_v1(
    grid: *const u16,
    width: i32,
    height: i32,
    indices: *const i32,
    count: i32,
    out: *mut u8,
) -> i32 {
    let Some(n) = width.checked_mul(height) else {
        return 0;
    };
    if width < 3
        || height < 3
        || count < 1
        || count > n
        || grid.is_null()
        || indices.is_null()
        || out.is_null()
    {
        return 0;
    }
    let data = unsafe { slice::from_raw_parts(grid, n as usize) };
    let indices = unsafe { slice::from_raw_parts(indices, count as usize) };
    let results = unsafe { slice::from_raw_parts_mut(out, count as usize) };
    for (&i, result) in indices.iter().zip(results) {
        if i < height || i >= n - height || i % height == 0 || i % height == height - 1 {
            return 0;
        }
        *result = cut(data, height as usize, i as usize);
    }
    1
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn diagonal_requires_a_surviving_corner() {
        let mut grid = [0u16; 25];
        grid[12] = 7;
        grid[18] = 112;
        assert_eq!(cut(&grid, 5, 12), 7);
        grid[13] = REMOVED;
        assert_eq!(cut(&grid, 5, 12), 6);
        grid[17] = REMOVED;
        assert_eq!(cut(&grid, 5, 12), 0);
    }
}
