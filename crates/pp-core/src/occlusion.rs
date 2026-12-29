use crate::state::{Rect, WindowVisibility};
use alloc::vec::Vec;

pub const MAX_OCCLUSION_FRAGMENTS: usize = 512;

pub fn limit_fps(target: i32, background: i32, state: WindowVisibility) -> i32 {
    if state == WindowVisibility::NotVisible {
        target.min(background)
    } else {
        target
    }
}

/// Evaluates whether a target content rectangle is exposed on any screen,
/// subtracting opaque covering rectangles above it in Z-order.
/// Half-open physical pixel coordinates; gaps between monitors are not treated as visible.
pub fn evaluate_occlusion(content: Rect, screens: &[Rect], above: &[Rect]) -> WindowVisibility {
    if !content.is_valid() || screens.is_empty() {
        return WindowVisibility::Unknown;
    }
    let mut remaining = Vec::with_capacity(screens.len());
    for &screen in screens {
        if !screen.is_valid() {
            return WindowVisibility::Unknown;
        }
        if content.intersects(screen) {
            let clip = content.intersect(screen);
            if clip.is_valid() {
                remaining.push(clip);
            }
        }
    }

    for &cover in above {
        if !cover.is_valid() {
            return WindowVisibility::Unknown;
        }
        let mut i = remaining.len();
        while i > 0 {
            i -= 1;
            let r = remaining[i];
            if !cover.intersects(r) {
                continue;
            }
            let cut = cover.intersect(r);
            remaining.swap_remove(i);
            let r_right = r.right() as i32;
            let r_bottom = r.bottom() as i32;
            let c_right = cut.right() as i32;
            let c_bottom = cut.bottom() as i32;
            if cut.top() > r.top() {
                remaining.push(Rect::from_ltrb(r.left(), r.top(), r_right, cut.top()));
            }
            if c_bottom < r_bottom {
                remaining.push(Rect::from_ltrb(r.left(), c_bottom, r_right, r_bottom));
            }
            if cut.left() > r.left() {
                remaining.push(Rect::from_ltrb(r.left(), cut.top(), cut.left(), c_bottom));
            }
            if c_right < r_right {
                remaining.push(Rect::from_ltrb(c_right, cut.top(), r_right, c_bottom));
            }
            if remaining.len() > MAX_OCCLUSION_FRAGMENTS {
                return WindowVisibility::Unknown;
            }
        }
        if remaining.is_empty() {
            break;
        }
    }

    if remaining.is_empty() {
        WindowVisibility::NotVisible
    } else {
        WindowVisibility::Visible
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn occlusion_unions_gaps_and_partial() {
        let screens = [
            Rect::from_ltrb(-1920, 0, 0, 1080),
            Rect::from_ltrb(100, 0, 2020, 1080),
        ];
        // Window sits solely inside the gap [0, 100) -> NotVisible
        let in_gap = Rect::from_ltrb(10, 10, 90, 90);
        assert_eq!(
            evaluate_occlusion(in_gap, &screens, &[]),
            WindowVisibility::NotVisible
        );
        // Window spans both monitors, covered completely by two covers -> NotVisible
        let spans = Rect::from_ltrb(-100, 100, 200, 300);
        let covers = [
            Rect::from_ltrb(-200, 0, 0, 500),
            Rect::from_ltrb(100, 0, 300, 500),
        ];
        assert_eq!(
            evaluate_occlusion(spans, &screens, &covers),
            WindowVisibility::NotVisible
        );
        // Uncover 1 pixel -> Visible
        let partial = [
            Rect::from_ltrb(-200, 0, -1, 500),
            Rect::from_ltrb(100, 0, 300, 500),
        ];
        assert_eq!(
            evaluate_occlusion(spans, &screens, &partial),
            WindowVisibility::Visible
        );
    }

    #[test]
    fn occlusion_overflow_and_limit() {
        let bad = Rect::new(i32::MAX - 5, 0, 10, 10);
        assert!(!bad.is_valid());
        assert_eq!(
            evaluate_occlusion(bad, &[Rect::new(0, 0, 1920, 1080)], &[]),
            WindowVisibility::Unknown
        );
        assert_eq!(limit_fps(120, 30, WindowVisibility::NotVisible), 30);
        assert_eq!(limit_fps(24, 30, WindowVisibility::NotVisible), 24);
        assert_eq!(limit_fps(120, 30, WindowVisibility::Visible), 120);
        assert_eq!(limit_fps(120, 30, WindowVisibility::Unknown), 120);
    }
}
