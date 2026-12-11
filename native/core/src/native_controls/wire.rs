//! Wire parsing and validation of opcodes 65-74.
use super::*;

const MAX_PICKER_ITEMS: usize = 10_000;
const MAX_HOSTS: usize = 256;
const MAX_URL: usize = 8 * 1024;
const MAX_SCRIPT: usize = 1024 * 1024;
const MAX_DIALOG_BUTTONS: usize = 16;
const MAX_ALERT_BUTTONS: usize = 8;

struct Bytes<'a> {
    bytes: &'a [u8],
    cursor: usize,
}
impl<'a> Bytes<'a> {
    fn take(&mut self, count: usize) -> Result<&'a [u8]> {
        let end = self
            .cursor
            .checked_add(count)
            .ok_or(Error::Wire("length overflow"))?;
        let value = self
            .bytes
            .get(self.cursor..end)
            .ok_or(Error::Wire("truncated field"))?;
        self.cursor = end;
        Ok(value)
    }
    fn u8(&mut self) -> Result<u8> {
        Ok(self.take(1)?[0])
    }
    fn u32(&mut self) -> Result<u32> {
        Ok(u32::from_le_bytes(self.take(4)?.try_into().unwrap()))
    }
    fn i64(&mut self) -> Result<i64> {
        Ok(i64::from_le_bytes(self.take(8)?.try_into().unwrap()))
    }
    fn id(&mut self) -> Result<u32> {
        match self.u32()? {
            0 => Err(Error::Wire("zero node ID")),
            id => Ok(id),
        }
    }
    fn str(&mut self) -> Result<&'a str> {
        let len = self.u32()? as usize;
        std::str::from_utf8(self.take(len)?).map_err(|_| Error::Wire("invalid UTF-8"))
    }
    fn done(&self) -> Result<()> {
        if self.cursor == self.bytes.len() {
            Ok(())
        } else {
            Err(Error::Wire("trailing bytes"))
        }
    }
}

fn valid_web_url(url: &str) -> bool {
    if url.len() > MAX_URL || url.chars().any(|c| c.is_control() || c == ' ') {
        return false;
    }
    if url == "about:blank" {
        return true;
    }
    let lower = url.to_ascii_lowercase();
    (lower.starts_with("https://") || lower.starts_with("http://")) && host(url).is_some()
}

fn valid_host_pattern(pattern: &str) -> bool {
    if pattern == "*" {
        return true;
    }
    let name = pattern.strip_prefix("*.").unwrap_or(pattern);
    !name.is_empty()
        && name.len() <= 253
        && name.split('.').all(|label| {
            !label.is_empty()
                && label.len() <= 63
                && label
                    .bytes()
                    .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'-')
        })
}

fn valid_bridge(name: &str) -> bool {
    name.is_empty()
        || (name.len() <= 64
            && name
                .bytes()
                .next()
                .is_some_and(|b| b.is_ascii_alphabetic() || b == b'_' || b == b'$')
            && name
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || b == b'_' || b == b'$'))
}

/// Parses one complete payload of opcodes 65–74.
pub(crate) fn parse(opcode: u8, payload: &[u8]) -> Result<ControlCommand<'_>> {
    let mut p = Bytes {
        bytes: payload,
        cursor: 0,
    };
    let command = match opcode {
        OP_PICKER => {
            let id = p.id()?;
            let selected = p.u32()? as i32;
            let style = p.u8()?;
            let count = p.u32()? as usize;
            if style > PICKER_WHEEL || count > MAX_PICKER_ITEMS {
                return Err(Error::Wire("invalid picker options"));
            }
            if selected < -1 || selected >= count as i32 {
                return Err(Error::Wire("invalid picker selection"));
            }
            let placeholder = Arc::from(p.str()?);
            // Each item needs at least its 4-byte length; bound the allocation.
            if count > (payload.len() - p.cursor) / 4 {
                return Err(Error::Wire("truncated field"));
            }
            let mut items = Vec::with_capacity(count);
            for _ in 0..count {
                items.push(Arc::<str>::from(p.str()?));
            }
            ControlCommand::Picker(
                id,
                PickerSpec {
                    selected,
                    style,
                    placeholder,
                    items: Arc::from(items),
                },
            )
        }
        OP_DATE_PICKER => {
            let id = p.id()?;
            let mode = p.u8()?;
            let style = p.u8()?;
            let flags = p.u8()?;
            let value = p.i64()?;
            let min = p.i64()?;
            let max = p.i64()?;
            if mode > DATE_MODE_DATE_TIME || style > DATE_STYLE_WHEELS || flags > 3 {
                return Err(Error::Wire("invalid date picker options"));
            }
            let limit = if mode == DATE_MODE_TIME {
                1439
            } else {
                MAX_TICKS
            };
            let in_range = |v: i64| (0..=limit).contains(&v);
            let min = (flags & 1 != 0).then_some(min);
            let max = (flags & 2 != 0).then_some(max);
            let unused_zero = (flags & 1 != 0 || p.bytes[15..23] == [0; 8])
                && (flags & 2 != 0 || p.bytes[23..31] == [0; 8]);
            if !in_range(value)
                || !min.is_none_or(in_range)
                || !max.is_none_or(in_range)
                || !unused_zero
                || min.zip(max).is_some_and(|(a, b)| a > b)
                || min.is_some_and(|m| value < m)
                || max.is_some_and(|m| value > m)
                || (mode == DATE_MODE_DATE
                    && [Some(value), min, max]
                        .into_iter()
                        .flatten()
                        .any(|v| v % TICKS_PER_DAY != 0))
            {
                return Err(Error::Wire("invalid date picker value"));
            }
            ControlCommand::Date(
                id,
                DateSpec {
                    mode,
                    style,
                    value,
                    min,
                    max,
                },
            )
        }
        OP_WEB_SOURCE => {
            let id = p.id()?;
            let revision = p.u32()?;
            let source = p.u8()?;
            let content = p.str()?;
            let base = p.str()?;
            let valid = match source {
                SOURCE_NONE => content.is_empty() && base.is_empty(),
                SOURCE_URL => valid_web_url(content) && base.is_empty(),
                SOURCE_HTML => base.is_empty() || valid_web_url(base),
                _ => false,
            };
            if !valid {
                return Err(Error::Wire("invalid web view source"));
            }
            ControlCommand::WebSource(id, revision, source, content, base)
        }
        OP_WEB_POLICY => {
            let id = p.id()?;
            let flags = p.u8()?;
            let count = p.u32()? as usize;
            if flags > 3 || count > MAX_HOSTS {
                return Err(Error::Wire("invalid web view policy"));
            }
            let mut hosts = Vec::with_capacity(count);
            for _ in 0..count {
                let host = p.str()?;
                if !valid_host_pattern(host) {
                    return Err(Error::Wire("invalid web view host pattern"));
                }
                hosts.push(Arc::from(host));
            }
            // Bit 0: restrict navigation to the hosts; bit 1: disable JavaScript.
            ControlCommand::WebPolicy(id, flags & 1 != 0, flags & 2 == 0, hosts)
        }
        OP_WEB_EVALUATE => {
            let id = p.id()?;
            let request = p.u32()?;
            let script = p.str()?;
            if request == 0 || script.len() > MAX_SCRIPT {
                return Err(Error::Wire("invalid script evaluation"));
            }
            ControlCommand::WebEvaluate(id, request, script)
        }
        OP_WEB_BRIDGE => {
            let id = p.id()?;
            let name = p.str()?;
            if !valid_bridge(name) {
                return Err(Error::Wire("invalid web bridge name"));
            }
            ControlCommand::WebBridge(id, name)
        }
        OP_SHOW_DIALOG => {
            let request = p.u32()?;
            let style = p.u8()?;
            let flags = p.u8()?;
            let anchor = p.u32()?;
            let title = p.str()?.to_owned();
            let message = p.str()?.to_owned();
            let placeholder = p.str()?.to_owned();
            let initial = p.str()?.to_owned();
            let count = p.u32()? as usize;
            let limit = if style == 0 {
                MAX_ALERT_BUTTONS
            } else {
                MAX_DIALOG_BUTTONS
            };
            if request == 0
                || style > 1
                || flags > 3
                || (flags & 2 != 0 && flags & 1 == 0)
                || (style == 1 && flags != 0)
                || !(1..=limit).contains(&count)
            {
                return Err(Error::Wire("invalid dialog"));
            }
            let mut buttons = Vec::with_capacity(count);
            for _ in 0..count {
                let role = p.u8()?;
                let label = p.str()?;
                if role > ROLE_DESTRUCTIVE || label.trim().is_empty() {
                    return Err(Error::Wire("invalid dialog button"));
                }
                buttons.push(DialogButton {
                    role,
                    label: label.to_owned(),
                });
            }
            if buttons.iter().filter(|b| b.role == ROLE_CANCEL).count() > 1 {
                return Err(Error::Wire("dialog has more than one cancel button"));
            }
            ControlCommand::ShowDialog(Dialog {
                request,
                style,
                input: flags & 1 != 0,
                secure: flags & 2 != 0,
                anchor,
                title,
                message,
                placeholder,
                initial,
                buttons,
            })
        }
        OP_DISMISS_DIALOG => {
            let request = p.u32()?;
            if request == 0 {
                return Err(Error::Wire("invalid dialog request"));
            }
            ControlCommand::DismissDialog(request)
        }
        OP_WEB_COMMAND => {
            let id = p.id()?;
            let command = p.u8()?;
            let argument = p.str()?;
            let valid = match command {
                WEB_BACK..=WEB_STOP => argument.is_empty(),
                WEB_LOAD_APPROVED => valid_web_url(argument) && argument != "about:blank",
                _ => false,
            };
            if !valid {
                return Err(Error::Wire("invalid web view command"));
            }
            ControlCommand::WebCommand(id, command, argument)
        }
        _ => return Err(Error::Wire("unknown opcode")),
    };
    p.done()?;
    Ok(command)
}
