//! Single-seed traversal. Coordinates are column-major as in bool[x,y] in .NET.
use std::slice;

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Cell {
    solid: u8,
    edges: u8,
    visited: u8,
}

const BLOCKED: u8 = 0xfe;
const UNLINKED: u8 = 0xff;

struct Grid<'a> {
    width: usize,
    height: usize,
    step: u32,
    known: &'a [u8],
    blocked: &'a [u8],
    footprint: &'a [u8],
    z: &'a [i32],
    cells: &'a mut [Cell],
}

fn corner(a: u8, b: u8, d: usize) -> bool {
    let left = (d + 7) & 7;
    let right = (d + 1) & 7;
    (a & (1 << left) != 0 && b & (1 << (right ^ 4)) != 0)
        || (a & (1 << right) != 0 && b & (1 << (left ^ 4)) != 0)
}

impl Grid<'_> {
    fn discover(&mut self, i: usize) {
        if self.cells[i].solid == 0 {
            self.cells[i].solid =
                if self.known[i] == 0 || self.blocked[i] != 0 || self.footprint[i] == 0 {
                    BLOCKED
                } else {
                    UNLINKED
                };
        }
    }
    fn neighbor(&self, i: usize, d: usize) -> Option<usize> {
        const DELTA: [(isize, isize); 8] = [
            (0, 1),
            (1, 1),
            (1, 0),
            (1, -1),
            (0, -1),
            (-1, -1),
            (-1, 0),
            (-1, 1),
        ];
        let (dx, dy) = DELTA[d];
        let x = (i / self.height).wrapping_add_signed(dx);
        let y = (i % self.height).wrapping_add_signed(dy);
        if x < self.width && y < self.height {
            Some(x * self.height + y)
        } else {
            None
        }
    }
    fn connect(&mut self, i: usize, j: usize, d: usize) -> bool {
        let a = self.cells[i];
        let b = self.cells[j];
        self.cells[i].visited |= 1 << d;
        self.cells[j].visited |= 1 << (d ^ 4);
        if b.solid == BLOCKED
            || self.z[i].abs_diff(self.z[j]) > self.step
            || (d & 1 != 0 && !corner(a.edges, b.edges, d))
        {
            return false;
        }
        // Only the seed is enqueued before its first link. All links share its space.
        self.cells[i].solid = 1;
        self.cells[j].solid = 1;
        self.cells[i].edges |= 1 << d;
        self.cells[j].edges |= 1 << (d ^ 4);
        true
    }
    fn diagonals(&mut self, i: usize, cardinal: usize) {
        for d in [cardinal + 1, (cardinal + 7) & 7] {
            let a = self.cells[i];
            if a.visited & (1 << d) != 0 {
                continue;
            }
            let Some(j) = self.neighbor(i, d) else {
                continue;
            };
            let b = self.cells[j];
            if b.solid == 1 && corner(a.visited, b.visited, d) {
                self.connect(i, j, d);
            }
        }
    }
    fn build(&mut self, seed: usize, queue: &mut [i32]) -> i32 {
        self.discover(seed);
        if self.cells[seed].solid == BLOCKED {
            return 0;
        }
        queue[0] = seed as i32;
        let (mut front, mut tail) = (0, 1);
        while front < tail {
            let i = queue[front] as usize;
            front += 1;
            for d in [0, 2, 4, 6] {
                if self.cells[i].visited & (1 << d) != 0 {
                    continue;
                }
                let Some(j) = self.neighbor(i, d) else {
                    continue;
                };
                self.discover(j);
                let fresh = self.cells[j].visited == 0;
                if self.connect(i, j, d) {
                    if fresh {
                        queue[tail] = j as i32;
                        tail += 1;
                    }
                    self.diagonals(i, d);
                    self.diagonals(j, d ^ 4);
                }
            }
        }
        (tail - 1) as i32
    }
}

/// # Safety
/// Caller pins width*height elements of each buffer. The zeroed cell grid
/// and queue are exclusive and disjoint from all four read-only inputs.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dr_navigation_v1(
    width: i32,
    height: i32,
    seed: i32,
    step: u32,
    known: *const u8,
    blocked: *const u8,
    footprint: *const u8,
    z: *const i32,
    cells: *mut Cell,
    queue: *mut i32,
) -> i32 {
    let Some(n) = width.checked_mul(height) else {
        return -1;
    };
    if width <= 0
        || height <= 0
        || seed < 0
        || seed >= n
        || known.is_null()
        || blocked.is_null()
        || footprint.is_null()
        || z.is_null()
        || cells.is_null()
        || queue.is_null()
    {
        return -1;
    }
    let n = n as usize;
    unsafe {
        Grid {
            width: width as usize,
            height: height as usize,
            step,
            known: slice::from_raw_parts(known, n),
            blocked: slice::from_raw_parts(blocked, n),
            footprint: slice::from_raw_parts(footprint, n),
            z: slice::from_raw_parts(z, n),
            cells: slice::from_raw_parts_mut(cells, n),
        }
        .build(seed as usize, slice::from_raw_parts_mut(queue, n))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn corners_need_an_open_route() {
        for mask in 0..4 {
            let blocked = [0, mask & 1, mask >> 1, 0];
            let mut cells = [Cell::default(); 4];
            let mut g = Grid {
                width: 2,
                height: 2,
                step: 2560,
                known: &[1; 4],
                footprint: &[1; 4],
                blocked: &blocked,
                z: &[0; 4],
                cells: &mut cells,
            };
            g.build(0, &mut [0; 4]);
            assert_eq!(cells[0].edges & 2 != 0, mask != 3);
            assert_eq!(cells[3].edges & 32 != 0, mask != 3);
        }
    }
}
