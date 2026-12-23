//! Where a virtual list stays when its rows change. Pure arithmetic, so it is tested on the host.
//! The Android host has the same rules in `ListPosition` and `RowLayout`.

/// Whether the user is reading at the end of the list.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub(crate) struct Follow {
    pub following: bool,
    offset: f64,
    leaving: bool,
}
impl Follow {
    /// Call after each scroll movement. `by_user` covers a drag and the fling after it.
    pub fn scrolled(&mut self, offset: f64, end: f64, tolerance: f32, by_user: bool) {
        // The first points of a drag away from the end are still within the tolerance. Following
        // there would pull the list back from under the finger.
        if offset != self.offset {
            self.leaving = offset < self.offset;
        }
        self.presented(offset, end, tolerance, by_user);
    }
    /// Call after each presented change, which may have moved the list itself.
    pub fn presented(&mut self, offset: f64, end: f64, tolerance: f32, by_user: bool) {
        self.leaving &= by_user;
        self.offset = offset;
        let distance = end - offset;
        self.following =
            distance <= 0.5 || (distance <= f64::from(tolerance.max(1.)) && !self.leaving);
    }
}

/// Row geometry before a change: node id, top and height.
pub(crate) struct Rows(Vec<(u32, f64, f64)>);
impl Rows {
    pub fn new(ids: &[u32], frames: impl Iterator<Item = (f64, f64)>) -> Self {
        Self(
            ids.iter()
                .zip(frames)
                .map(|(id, (y, h))| (*id, y, h))
                .collect(),
        )
    }
    /// The offset that keeps the first visible row that still exists where it is. The first and
    /// last entries are the spacers for rows outside the window, not rows.
    pub fn hold(
        &self,
        offset: f64,
        ids: &[u32],
        frames: impl Iterator<Item = (f64, f64)>,
    ) -> Option<f64> {
        let next: std::collections::HashMap<u32, (f64, f64)> =
            ids.iter().copied().zip(frames).collect();
        let rows = self.0.get(1..self.0.len().checked_sub(1)?)?;
        // An offset above or below the window has no row to hold.
        if offset < rows.first()?.1 {
            return None;
        }
        rows.iter()
            .filter(|(_, y, h)| y + h > offset)
            .find_map(|(id, y, _)| next.get(id).map(|n| n.0 + (offset - y).min(n.1)))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn frames(heights: &[f64]) -> Vec<(f64, f64)> {
        let mut top = 0.;
        heights
            .iter()
            .map(|h| {
                let frame = (top, *h);
                top += h;
                frame
            })
            .collect()
    }

    #[test]
    fn a_drag_away_from_the_end_stops_following_at_once() {
        let mut follow = Follow::default();
        follow.presented(1000., 1000., 40., false);
        assert!(follow.following);
        follow.scrolled(996., 1000., 40., true);
        assert!(!follow.following, "four points into the drag");
        // A row arrives, and another is removed above, while the finger is down.
        follow.presented(996., 1010., 40., true);
        assert!(!follow.following);
        follow.presented(980., 994., 40., true);
        assert!(!follow.following);
        // Turning back towards the end follows again within the tolerance.
        follow.scrolled(983., 994., 40., true);
        assert!(follow.following);
        // So does letting go there.
        follow.scrolled(980., 994., 40., true);
        assert!(!follow.following);
        follow.presented(980., 994., 40., false);
        assert!(follow.following);
    }

    #[test]
    fn a_bounce_at_the_end_keeps_following() {
        let mut follow = Follow::default();
        for offset in [1000., 1030., 1015., 1000.] {
            follow.scrolled(offset, 1000., 1., true);
            assert!(follow.following, "{offset}");
        }
        follow.scrolled(500., 1000., 1., true);
        assert!(!follow.following);
    }

    #[test]
    fn rows_above_keep_the_visible_row_in_place() {
        // spacer 1, rows 2 3 4, spacer 5; the user is 10 into row 3
        let old = Rows::new(
            &[1, 2, 3, 4, 5],
            frames(&[100., 50., 50., 50., 0.]).into_iter(),
        );
        let hold = |ids: &[u32], heights: &[f64]| old.hold(160., ids, frames(heights).into_iter());
        assert_eq!(
            hold(&[1, 2, 3, 4, 5], &[100., 80., 50., 50., 0.]),
            Some(190.)
        );
        assert_eq!(
            hold(&[1, 9, 2, 3, 4, 5], &[100., 56., 50., 50., 50., 0.]),
            Some(216.)
        );
        // Row 3 is gone: hold the next visible row.
        assert_eq!(hold(&[1, 2, 4, 5], &[100., 50., 50., 0.]), Some(110.));
        // Nothing visible survived.
        assert_eq!(hold(&[1, 7, 5], &[100., 50., 0.]), None);
        // The window did not reach the user yet.
        assert_eq!(
            old.hold(20., &[1, 2, 5], frames(&[0., 50., 0.]).into_iter()),
            None
        );
    }
}
