mod ffi;
#[cfg(feature = "live")]
pub mod live;
mod workload;
use std::{
    sync::{Arc, Mutex, mpsc},
    thread,
    time::Duration,
};

#[derive(Clone, Copy, Debug, PartialEq)]
#[repr(u32)]
pub enum Connection {
    Connecting,
    Online,
    Offline,
}

pub struct Message {
    pub mine: bool,
    pub body: String,
}
pub struct Conversation {
    pub name: &'static str,
    pub messages: Vec<Message>,
    pub unread: u32,
}
pub struct State {
    pub connection: Connection,
    pub selected: Option<usize>,
    pub chats: Vec<Conversation>,
    filter: String,
    sequence: usize,
    live_total: Option<usize>,
}

impl State {
    fn new() -> Self {
        let chats = [
            (
                "Mira Chen",
                "I found a quiet cove just past the lighthouse.",
                "That sounds perfect for Saturday.",
                "Meet at the ferry at nine?",
                0,
            ),
            (
                "Jon Bell",
                "Back in the darkroom today.",
                "How did the film turn out?",
                "The blue hour shots are ready.",
                2,
            ),
            (
                "Lea Santos",
                "What should I bring?",
                "Something for the boat ride?",
                "I’ll pack some peaches.",
                1,
            ),
            (
                "Eli Park",
                "Do you still need a tripod?",
                "Yes, if it fits in your bag.",
                "Already packed!",
                0,
            ),
            (
                "Nora West",
                "The tide charts are in.",
                "Any luck for the weekend?",
                "Low tide is at noon.",
                0,
            ),
        ]
        .into_iter()
        .map(|(name, a, b, c, unread)| Conversation {
            name,
            unread,
            messages: [a, b, c]
                .into_iter()
                .enumerate()
                .map(|(i, s)| Message {
                    mine: i == 1,
                    body: s.into(),
                })
                .collect(),
        })
        .collect();
        Self {
            connection: Connection::Connecting,
            selected: None,
            chats,
            filter: String::new(),
            sequence: 0,
            live_total: None,
        }
    }
    /// Total in the selected conversation, including older live messages
    /// outside the snapshot window. Zero when no conversation is selected.
    pub fn message_count(&self) -> usize {
        self.selected.map_or(0, |id| {
            self.live_total.unwrap_or(self.chats[id].messages.len())
        })
    }

    pub fn visible(&self) -> impl Iterator<Item = (usize, &Conversation)> {
        self.chats
            .iter()
            .enumerate()
            .filter(|(_, c)| c.name.to_lowercase().contains(&self.filter))
    }
    fn receive(&mut self) -> usize {
        let replies = [
            "The ferry is running on time.",
            "I’ll bring my camera.",
            "Just checked the forecast. Clear skies!",
            "See you on the pier.",
            "Save me a seat by the window.",
            "Coffee before we head out?",
        ];
        let index = self.sequence % self.chats.len();
        let chat = &mut self.chats[index];
        chat.messages.push(Message {
            mine: false,
            body: replies[self.sequence % replies.len()].into(),
        });
        self.sequence = self.sequence.wrapping_add(1);
        if Some(index) != self.selected {
            chat.unread = chat.unread.saturating_add(1);
        }
        index
    }
    fn validate(&self, text: &str) -> Result<usize, Error> {
        let id = self.selected.ok_or(Error::NoChat)?;
        if self.connection != Connection::Online {
            return Err(Error::Offline);
        }
        let body = text.trim();
        if body.is_empty() {
            return Err(Error::Empty);
        }
        if body.chars().count() > 280 {
            return Err(Error::Long);
        }
        Ok(id)
    }
    fn send(&mut self, text: &str) -> Result<(), Error> {
        let id = self.validate(text)?;
        let body = text.trim();
        self.chats[id].messages.push(Message {
            mine: true,
            body: body.into(),
        });
        Ok(())
    }
}
#[derive(Debug, PartialEq)]
#[repr(i32)]
pub enum Error {
    NoChat = 1,
    Offline,
    Empty,
    Long,
    InvalidInput,
}
pub enum Event {
    Connection,
    Incoming(usize),
    Changed,
}
type Observer = Box<dyn Fn(&State, Event) + Send>;
struct Store {
    state: State,
    observer: Option<Observer>,
}
impl Store {
    fn notify(&self, event: Event) {
        if let Some(call) = &self.observer {
            call(&self.state, event)
        }
    }
}

pub struct Core {
    store: Arc<Mutex<Store>>,
    stop: mpsc::Sender<()>,
    worker: Option<thread::JoinHandle<()>>,
    #[cfg(feature = "live")]
    outbox: Option<mpsc::SyncSender<String>>,
}
impl Core {
    pub fn start() -> std::io::Result<Self> {
        #[cfg(feature = "live")]
        if let Some(config) = live::Config::embedded() {
            return live::start(config);
        }
        let store = Arc::new(Mutex::new(Store {
            state: State::new(),
            observer: None,
        }));
        let shared = store.clone();
        let (stop, rx) = mpsc::channel();
        let worker = thread::Builder::new()
            .name("cove-network".into())
            .spawn(move || {
                if option_env!("COVE_WORKLOAD") == Some("1") {
                    return workload::run(shared, rx);
                }
                let mut delay = Duration::from_millis(600);
                let mut ticks = 0;
                while let Err(mpsc::RecvTimeoutError::Timeout) = rx.recv_timeout(delay) {
                    let mut data = shared.lock().unwrap();
                    let event = if data.state.connection != Connection::Online {
                        data.state.connection = Connection::Online;
                        delay = Duration::from_secs(6);
                        Event::Connection
                    } else if ticks == 7 {
                        ticks = 0;
                        data.state.connection = Connection::Offline;
                        delay = Duration::from_secs(4);
                        Event::Connection
                    } else {
                        ticks += 1;
                        Event::Incoming(data.state.receive())
                    };
                    data.notify(event);
                }
            })?;
        Ok(Self {
            store,
            stop,
            worker: Some(worker),
            #[cfg(feature = "live")]
            outbox: None,
        })
    }
    /// Observers and readers run under the store lock. Never reenter the core.
    /// Replacing or clearing an observer waits for any active callback to return.
    pub fn observe(&self, observer: Option<Observer>) {
        self.store.lock().unwrap().observer = observer;
    }
    pub fn read<T>(&self, f: impl FnOnce(&State) -> T) -> T {
        f(&self.store.lock().unwrap().state)
    }
    pub fn select(&self, id: Option<usize>) -> Result<(), Error> {
        let mut data = self.store.lock().unwrap();
        if let Some(i) = id {
            data.state.chats.get_mut(i).ok_or(Error::NoChat)?.unread = 0;
        }
        data.state.selected = id;
        data.notify(Event::Changed);
        Ok(())
    }
    pub fn filter(&self, query: &str) {
        let mut data = self.store.lock().unwrap();
        data.state.filter = query.trim().to_lowercase();
        data.notify(Event::Changed);
    }
    pub fn send(&self, body: &str) -> Result<(), Error> {
        let mut data = self.store.lock().unwrap();
        #[cfg(feature = "live")]
        if let Some(outbox) = &self.outbox {
            data.state.validate(body)?;
            return outbox
                .try_send(body.trim().to_owned())
                .map_err(|_| Error::Offline);
        }
        data.state.send(body)?;
        data.notify(Event::Changed);
        Ok(())
    }
}
impl Drop for Core {
    fn drop(&mut self) {
        let _ = self.stop.send(());
        if let Some(worker) = self.worker.take() {
            let _ = worker.join();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn message_total_uses_the_live_cursor_only_with_a_selection() {
        let mut state = State::new();
        assert_eq!(state.message_count(), 0);
        state.selected = Some(0);
        assert_eq!(state.message_count(), 3);
        state.live_total = Some(18000);
        assert_eq!(state.message_count(), 18000);
        state.selected = None;
        assert_eq!(state.message_count(), 0);
    }

    #[test]
    fn validation_and_unicode() {
        let mut s = State::new();
        assert_eq!(s.send("x"), Err(Error::NoChat));
        s.selected = Some(0);
        assert_eq!(s.send("x"), Err(Error::Offline));
        s.connection = Connection::Online;
        assert_eq!(s.send("   "), Err(Error::Empty));
        assert_eq!(s.send(&"ž".repeat(281)), Err(Error::Long));
        s.send(&"ž".repeat(280)).unwrap();
        s.send("  ćao 🏝  ").unwrap();
        assert_eq!(s.chats[0].messages.len(), 5);
        assert_eq!(s.chats[0].messages.last().unwrap().body, "ćao 🏝");
    }
    #[test]
    fn stable_ids_and_reads() {
        let c = Core::start().unwrap();
        c.filter("  BELL ");
        c.read(|s| assert_eq!(s.visible().map(|(id, _)| id).collect::<Vec<_>>(), vec![1]));
        c.select(Some(1)).unwrap();
        assert_eq!(c.select(Some(99)), Err(Error::NoChat));
        ffi::cove_burst(&c, 2);
        c.read(|s| {
            assert_eq!(s.selected, Some(1));
            assert_eq!(s.chats[0].unread, 1);
            assert_eq!(s.chats[1].unread, 0);
        });
        c.select(None).unwrap();
        ffi::cove_burst(&c, 5);
        c.read(|s| assert_eq!(s.chats[1].unread, 1));
    }
    #[test]
    fn unsubscribe_waits_for_callback() {
        let c = Arc::new(Core::start().unwrap());
        let (tx, rx) = mpsc::channel();
        let (resume, wait) = mpsc::channel();
        c.observe(Some(Box::new(move |_, event| {
            if !matches!(event, Event::Incoming(_)) {
                return;
            }
            tx.send(()).unwrap();
            wait.recv().unwrap();
        })));
        let sender = c.clone();
        let task = thread::spawn(move || ffi::cove_burst(&sender, 1));
        rx.recv_timeout(Duration::from_secs(2)).unwrap();
        let other = c.clone();
        let stop = thread::spawn(move || other.observe(None));
        thread::sleep(Duration::from_millis(20));
        assert!(!stop.is_finished());
        resume.send(()).unwrap();
        stop.join().unwrap();
        task.join().unwrap();
        ffi::cove_burst(&c, 1);
        assert!(rx.try_recv().is_err());
    }
}
