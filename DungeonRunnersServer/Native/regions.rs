//! Directed flood fill in row-major seed order. The zero border is not walkable.
//! Negative inputs encode -(edge_mask+1), positive outputs encode region+1.
use std::slice;

fn label(grid: &mut [i32], width: usize, work: &mut [i32]) -> bool {
    if width < 3
        || grid.len() / width < 3
        || !grid.len().is_multiple_of(width)
        || grid.len() > i32::MAX as usize
    {
        return false;
    }
    let mut region = 0;
    let w = width as isize;
    let delta = [w, w + 1, 1, 1 - w, -w, -w - 1, -1, w - 1];
    let mut tail = 0;
    let mut head = 0;
    for root in 0..grid.len() {
        if grid[root] >= 0 {
            continue;
        }
        region += 1;
        if tail == work.len() {
            return false;
        }
        work[tail] = root as i32;
        grid[root] -= 256;
        tail += 1;
        while head < tail {
            let i = work[head] as usize;
            head += 1;
            if i < width
                || i >= grid.len() - width
                || i.is_multiple_of(width)
                || i % width == width - 1
            {
                return false;
            }
            let edges = -257 - grid[i];
            grid[i] = region;
            for (d, step) in delta.iter().enumerate() {
                if edges & (1 << d) == 0 {
                    continue;
                }
                let next = (i as isize + step) as usize;
                if (-256..0).contains(&grid[next]) {
                    if tail == work.len() {
                        return false;
                    }
                    grid[next] -= 256;
                    work[tail] = next as i32;
                    tail += 1;
                }
            }
        }
    }
    true
}

/// # Safety
/// Caller pins disjoint writable buffers for cells and capacity i32 values.
/// Scratch is unused after the call. Discard both buffers on failure.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dr_regions_v1(
    grid: *mut i32,
    cells: i32,
    width: i32,
    queue: *mut i32,
    capacity: i32,
) -> i32 {
    if grid.is_null()
        || queue.is_null()
        || width < 3
        || cells < 9
        || capacity < 1
        || capacity > cells
        || (cells as usize) > isize::MAX as usize / 4
    {
        return 0;
    }
    let grid = unsafe { slice::from_raw_parts_mut(grid, cells as usize) };
    let queue = unsafe { slice::from_raw_parts_mut(queue, capacity as usize) };
    if !grid.iter().all(|v| (-256..=0).contains(v)) {
        return 0;
    }
    label(grid, width as usize, queue) as i32
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn directed_components() {
        let mut a = [0; 25];
        a[6] = -5;
        a[7] = -65;
        a[11] = -17;
        a[18] = -1;
        assert!(label(&mut a, 5, &mut [0; 4]));
        assert_eq!([a[6], a[7], a[11], a[18]], [1, 1, 2, 3]);
    }
    #[test]
    fn invalid_bounds() {
        let mut cells = [0; 16];
        cells[0] = -1;
        assert!(!label(&mut cells, 4, &mut [0]));
        cells[0] = 0;
        cells[5] = -256;
        cells[10] = -1;
        assert!(!label(&mut cells, 4, &mut [0]));
        assert!(!label(&mut cells, 5, &mut [0; 2]));
        assert!(label(&mut [0; 9], 3, &mut []));
    }
}
