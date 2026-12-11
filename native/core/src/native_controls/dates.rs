//! Date and time picker state: wire constants, ranges and conversions.

/// `DateTime.MaxValue.Ticks`.
pub const MAX_TICKS: i64 = 3_155_378_975_999_999_999;
/// .NET ticks at the Unix epoch.
pub const UNIX_EPOCH_TICKS: i64 = 621_355_968_000_000_000;
pub const TICKS_PER_MILLISECOND: i64 = 10_000;
pub const TICKS_PER_DAY: i64 = 864_000_000_000;

pub const DATE_MODE_DATE: u8 = 0;
pub const DATE_MODE_TIME: u8 = 1;
pub const DATE_MODE_DATE_TIME: u8 = 2;

pub const DATE_STYLE_AUTOMATIC: u8 = 0;
pub const DATE_STYLE_INLINE: u8 = 1;
pub const DATE_STYLE_WHEELS: u8 = 2;

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct DateSpec {
    pub mode: u8,
    pub style: u8,
    /// UTC ticks (date: UTC midnight; dateTime: instant) or minutes after midnight (time).
    pub value: i64,
    pub min: Option<i64>,
    pub max: Option<i64>,
}
impl Default for DateSpec {
    fn default() -> Self {
        Self {
            mode: DATE_MODE_DATE,
            style: DATE_STYLE_AUTOMATIC,
            value: UNIX_EPOCH_TICKS,
            min: None,
            max: None,
        }
    }
}
impl DateSpec {
    /// Milliseconds since the Unix epoch for date/dateTime values. For time mode
    /// the value is the minute offset applied to 1970-01-01 UTC.
    pub fn unix_millis(&self, value: i64) -> f64 {
        if self.mode == DATE_MODE_TIME {
            value as f64 * 60_000.
        } else {
            ((value - UNIX_EPOCH_TICKS) / TICKS_PER_MILLISECOND) as f64
        }
    }
    /// Converts a native Unix-millisecond selection back to wire units,
    /// normalized for the mode (date: UTC midnight, time: minutes) and clamped.
    // Float-to-int `as` saturates, NaN and infinities are handled above, and the result is
    // clamped to the representable tick range afterwards.
    #[allow(clippy::cast_possible_truncation)]
    pub fn from_unix_millis(&self, millis: f64) -> i64 {
        let value = if !millis.is_finite() {
            self.value
        } else if self.mode == DATE_MODE_TIME {
            let minutes = (millis / 60_000.).floor() as i64;
            minutes.rem_euclid(1440)
        } else {
            let ticks = (millis.floor() as i64)
                .saturating_mul(TICKS_PER_MILLISECOND)
                .saturating_add(UNIX_EPOCH_TICKS)
                .clamp(0, MAX_TICKS);
            if self.mode == DATE_MODE_DATE {
                ticks - ticks.rem_euclid(TICKS_PER_DAY)
            } else {
                ticks
            }
        };
        value
            .max(self.min.unwrap_or(i64::MIN))
            .min(self.max.unwrap_or(i64::MAX))
    }
}

impl DateSpec {
    /// Invariant ISO-like text for renderers without a native picker:
    /// `yyyy-MM-dd`, `HH:mm` or `yyyy-MM-dd HH:mm UTC`.
    pub fn display_text(&self) -> String {
        if self.mode == DATE_MODE_TIME {
            return format!("{:02}:{:02}", self.value / 60, self.value % 60);
        }
        // Days since 0001-01-01 → civil date (Howard Hinnant's algorithm,
        // shifted to the 0000-03-01 era base).
        let days = self.value.div_euclid(TICKS_PER_DAY);
        let minutes = self.value.rem_euclid(TICKS_PER_DAY) / 600_000_000;
        let z = days + 306;
        let era = z.div_euclid(146_097);
        let doe = z - era * 146_097;
        let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
        let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        let mp = (5 * doy + 2) / 153;
        let day = doy - (153 * mp + 2) / 5 + 1;
        let month = if mp < 10 { mp + 3 } else { mp - 9 };
        let year = yoe + era * 400 + i64::from(month <= 2);
        if self.mode == DATE_MODE_DATE {
            format!("{year:04}-{month:02}-{day:02}")
        } else {
            format!(
                "{year:04}-{month:02}-{day:02} {:02}:{:02} UTC",
                minutes / 60,
                minutes % 60
            )
        }
    }
}
