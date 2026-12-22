// Compile-time opt-in.
use super::*;
use std::time::{Instant, SystemTime, UNIX_EPOCH};

fn now() -> Duration {
    SystemTime::now().duration_since(UNIX_EPOCH).unwrap()
}

pub(super) fn run(store: Arc<Mutex<Store>>, stop: mpsc::Receiver<()>) {
    let first = now().as_secs() + 4;
    let wait = |delay| {
        matches!(
            stop.recv_timeout(delay),
            Err(mpsc::RecvTimeoutError::Timeout)
        )
    };
    if !wait(Duration::from_millis(600)) {
        return;
    }
    {
        let mut data = store.lock().unwrap();
        data.state.connection = Connection::Online;
        data.notify(Event::Connection);
    }
    // Alternate the side and color of the newest bubble. Show actual callback
    // offsets in the final bubble so the harness needs no platform log API.
    let mut offsets = Vec::new();
    for i in 0..10 {
        let target = Duration::from_secs(first + i);
        if !wait(target.saturating_sub(now())) {
            return;
        }
        let mut data = store.lock().unwrap();
        data.state.chats[0].messages.push(Message {
            mine: i % 2 == 0,
            body: format!("Delivery {}", i + 1),
        });
        let stamp = now();
        data.notify(Event::Incoming(0));
        offsets.push(stamp.as_micros() as i64 - target.as_micros() as i64);
    }
    if !wait(Duration::from_secs(first + 10).saturating_sub(now())) {
        return;
    }
    {
        let mut data = store.lock().unwrap();
        data.state.chats[0].messages.push(Message {
            mine: false,
            body: format!("{first} {offsets:?}"),
        });
        data.notify(Event::Incoming(0));
    }
    if !wait(Duration::from_secs(first + 15).saturating_sub(now())) {
        return;
    }
    {
        let mut data = store.lock().unwrap();
        for _ in 0..200 {
            data.state.receive();
        }
        data.notify(Event::Changed);
    }
    // Leave 20 seconds with stable content for the scrolling trace.
    if !wait(Duration::from_secs(first + 35).saturating_sub(now())) {
        return;
    }
    let start = Instant::now();
    for tick in 0..3600 {
        if !wait(Duration::from_millis(tick * 50).saturating_sub(start.elapsed())) {
            return;
        }
        for _ in 0..5 {
            let mut data = store.lock().unwrap();
            let id = data.state.receive();
            data.notify(Event::Incoming(id));
        }
    }
    // Keep the store alive for the recovery sample, without further deliveries.
    let _ = stop.recv();
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn stop_interrupts_workload_before_delivery() {
        let store = Arc::new(Mutex::new(Store {
            state: State::new(),
            observer: None,
        }));
        let (stop, rx) = mpsc::channel();
        stop.send(()).unwrap();
        run(store.clone(), rx);
        assert_eq!(
            store.lock().unwrap().state.connection,
            Connection::Connecting
        );
    }
}
