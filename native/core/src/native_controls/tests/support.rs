use super::*;

fn s(out: &mut Vec<u8>, value: &str) {
    out.extend((value.len() as u32).to_le_bytes());
    out.extend(value.as_bytes());
}
impl BatchBuilder {
    pub(super) fn picker(&mut self, id: u32, selected: i32, items: &[&str]) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend(selected.to_le_bytes());
        p.push(0);
        p.extend((items.len() as u32).to_le_bytes());
        s(&mut p, "Choose");
        for item in items {
            s(&mut p, item);
        }
        self.op(OP_PICKER, &p)
    }
    pub(super) fn date(
        &mut self,
        id: u32,
        mode: u8,
        value: i64,
        min: Option<i64>,
        max: Option<i64>,
    ) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend([mode, 0, min.is_some() as u8 | (max.is_some() as u8) << 1]);
        p.extend(value.to_le_bytes());
        p.extend(min.unwrap_or(0).to_le_bytes());
        p.extend(max.unwrap_or(0).to_le_bytes());
        self.op(OP_DATE_PICKER, &p)
    }
    pub(super) fn source(&mut self, id: u32, revision: u32, kind: u8, content: &str) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend(revision.to_le_bytes());
        p.push(kind);
        s(&mut p, content);
        s(&mut p, "");
        self.op(OP_WEB_SOURCE, &p)
    }
    pub(super) fn policy(&mut self, id: u32, flags: u8, hosts: &[&str]) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.push(flags);
        p.extend((hosts.len() as u32).to_le_bytes());
        for host in hosts {
            s(&mut p, host);
        }
        self.op(OP_WEB_POLICY, &p)
    }
    pub(super) fn evaluate(&mut self, id: u32, request: u32, script: &str) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend(request.to_le_bytes());
        s(&mut p, script);
        self.op(OP_WEB_EVALUATE, &p)
    }
    pub(super) fn bridge(&mut self, id: u32, name: &str) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        s(&mut p, name);
        self.op(OP_WEB_BRIDGE, &p)
    }
    pub(super) fn dialog(
        &mut self,
        request: u32,
        style: u8,
        flags: u8,
        anchor: u32,
        buttons: &[(u8, &str)],
    ) -> &mut Self {
        let mut p = request.to_le_bytes().to_vec();
        p.extend([style, flags]);
        p.extend(anchor.to_le_bytes());
        for text in ["Title", "Message", "Name", "Ada"] {
            s(&mut p, text);
        }
        p.extend((buttons.len() as u32).to_le_bytes());
        for (role, label) in buttons {
            p.push(*role);
            s(&mut p, label);
        }
        self.op(OP_SHOW_DIALOG, &p)
    }
    pub(super) fn dismiss(&mut self, request: u32) -> &mut Self {
        self.op(OP_DISMISS_DIALOG, &request.to_le_bytes())
    }
    pub(super) fn command(&mut self, id: u32, command: u8, argument: &str) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.push(command);
        s(&mut p, argument);
        self.op(OP_WEB_COMMAND, &p)
    }
}
pub(super) fn mounted() -> crate::Engine {
    let mut engine = crate::tests::engine();
    engine
        .flush(
            &BatchBuilder::default()
                .viewport(320., 480.)
                .create(1, 1)
                .create(2, 18)
                .create(3, 19)
                .create(4, 20)
                .children(1, &[2, 3, 4])
                .root(1)
                .finish(),
        )
        .unwrap();
    engine
}

pub(super) const DAY: i64 = TICKS_PER_DAY;
pub(super) const JAN_2024: i64 = 638_396_640_000_000_000;
