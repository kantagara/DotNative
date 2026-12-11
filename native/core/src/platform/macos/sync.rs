//! `Registry::sync`: brings the native view tree in line with the committed
//! engine tree. Each phase lives in its own file under `sync/` and runs in the
//! order listed here; the order is load-bearing.
mod children;
mod chrome;
mod configure;
mod create;
mod delete;
mod frames;
mod rebind;
mod visual;
use super::*;
use children::RowHosts;

impl Registry {
    pub(super) fn sync(&mut self, engine: &Engine) -> Result<()> {
        let frames: Vec<_> = engine
            .nodes()
            .map(|(id, _)| engine.frame(id).map(|f| (id, f)))
            .collect::<Result<_>>()?;
        autoreleasepool(|_| -> Result<()> {
            let _transaction = NoAnimations::new();
            self.rebind(engine);
            self.delete(engine);
            for (id, n) in engine.nodes() {
                if !self.create_entry(id, n) {
                    continue;
                }
                self.configure_entry(id, n);
            }
            let row_hosts = self.attach_row_cells(engine)?;
            self.detach_removed_children(engine, &row_hosts);
            self.attach_children(engine, &row_hosts);
            self.order_children(engine, &row_hosts);
            self.attach_root(engine);
            let moved = self.apply_frames(engine, frames, &row_hosts);
            self.sync_window_chrome(engine);
            self.root = engine.root();
            self.sync_enabled_and_visibility(engine, &moved);
            self.sync_layers(engine, &moved);
            self.sync_gestures(engine);
            self.applied = engine.presentation_nodes();
            Ok(())
        })?;
        self.sync_navigation(engine);
        modal::sync(
            &mut self.sheets,
            engine,
            &self.entries,
            &self.host,
            self.mtm,
        );
        Ok(())
    }
}
