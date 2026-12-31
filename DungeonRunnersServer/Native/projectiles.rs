//! SpellBurstEffect walks the arc in whole degrees. Truncate the step once,
//! even when the last ray will fall short of the far end of the arc.

/// All arguments are passed by value. Angles use 8 fractional bits per degree.
/// A zero-based ray in a burst of 1..=16 returns a heading in [0, 360) degrees.
/// Invalid counts and indices return -1. No buffers cross the ABI.
#[unsafe(no_mangle)]
pub extern "C" fn dr_projectile_direction_v1(
    heading: i32,
    arc: i32,
    count: i32,
    index: i32,
) -> i32 {
    if !(1..=16).contains(&count) || !(0..count).contains(&index) {
        return -1;
    }
    let degrees = (arc >> 8).clamp(0, 360);
    let offset = if count == 1 {
        0
    } else {
        degrees / (count - 1) * index - degrees / 2
    };
    ((heading >> 8) + offset).rem_euclid(360) << 8
}

#[cfg(test)]
mod tests {
    use super::dr_projectile_direction_v1 as direction;

    fn headings<const N: usize>(heading: i32, arc: i32) -> [i32; N] {
        std::array::from_fn(|i| direction(heading << 8, arc << 8, N as i32, i as i32) >> 8)
    }

    #[test]
    fn seer_bolt_preserves_cast_order_through_north() {
        assert_eq!(headings(0, 30), [345, 352, 359, 6, 13]);
        assert_eq!(headings(270, 30), [255, 262, 269, 276, 283]);
        assert_eq!(headings(355, 25), [343, 355, 7]);
    }

    #[test]
    fn single_shot_and_ring_use_the_same_heading_scale() {
        assert_eq!(headings(10, 90), [10]);
        assert_eq!(
            headings(0, 350),
            [185, 216, 247, 278, 309, 340, 11, 42, 73, 104, 135, 166]
        );
        assert_eq!(direction(-1, 0, 1, 0), 359 << 8);
        assert_eq!(direction(0, 30 << 8, 5, 5), -1);
        assert_eq!(direction(0, 30 << 8, 0, 0), -1);
    }
}
