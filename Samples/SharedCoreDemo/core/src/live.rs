//! Opt-in, single-room LAN client. Only the worker owns sockets.
use super::*;
use serde::{Deserialize, Serialize};
use std::{
    collections::VecDeque,
    io::ErrorKind,
    net::{SocketAddr, TcpStream},
    time::Instant,
};
use tungstenite::{Message as Frame, client::IntoClientRequest};

#[derive(Serialize, Deserialize, Clone, Debug, PartialEq)]
pub struct Post {
    pub id: u64,
    pub author: String,
    pub body: String,
}

impl Post {
    pub fn valid(&self) -> bool {
        !self.author.is_empty()
            && self.author.len() <= 24
            && self
                .author
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || b == b'-')
            && !self.body.trim().is_empty()
            && self.body.chars().count() <= 280
    }
}

#[derive(Serialize, Deserialize, Clone)]
pub struct Delivery {
    pub seq: u64,
    pub post: Post,
}

pub const HISTORY: usize = 200;
const TIMEOUT: Duration = Duration::from_secs(2);
type Result<T> = std::result::Result<T, Box<dyn std::error::Error>>;

pub struct Config {
    pub server: SocketAddr,
    pub key: String,
    pub name: String,
}

impl Config {
    pub fn embedded() -> Option<Self> {
        Some(Self {
            server: option_env!("COVE_SERVER")?.parse().ok()?,
            key: option_env!("COVE_KEY")?.into(),
            name: option_env!("COVE_NAME")?.into(),
        })
    }
}

/// Start a LAN session. Use a different ASCII name per device.
/// The in-memory queue retries until it sees the server echo or the core is dropped.
pub fn start(config: Config) -> std::io::Result<Core> {
    let mut state = State::new();
    state.chats = vec![Conversation {
        name: "Cove Live",
        messages: vec![],
        unread: 0,
    }];
    let store = Arc::new(Mutex::new(Store {
        state,
        observer: None,
    }));
    let (stop, rx) = mpsc::channel();
    let (outbox, posts) = mpsc::sync_channel(32);
    let shared = store.clone();
    let worker = thread::Builder::new()
        .name("cove-live".into())
        .spawn(move || {
            let mut pending = VecDeque::new();
            loop {
                if session(&config, &shared, &rx, &posts, &mut pending).is_ok() {
                    return;
                }
                {
                    let mut data = shared.lock().unwrap();
                    data.state.connection = Connection::Offline;
                    data.notify(Event::Connection);
                }
                if !matches!(
                    rx.recv_timeout(Duration::from_secs(1)),
                    Err(mpsc::RecvTimeoutError::Timeout)
                ) {
                    return;
                }
            }
        })?;
    Ok(Core {
        store,
        stop,
        worker: Some(worker),
        outbox: Some(outbox),
    })
}

fn render(post: &Post, name: &str) -> Message {
    Message {
        mine: post.author == name,
        body: format!("{} · {}", post.author, post.body),
    }
}

fn session(
    config: &Config,
    shared: &Mutex<Store>,
    stop: &mpsc::Receiver<()>,
    posts: &mpsc::Receiver<String>,
    pending: &mut VecDeque<Post>,
) -> Result<()> {
    let addr = config.server;
    let auth = format!("Bearer {}", config.key);
    let stream = TcpStream::connect_timeout(&addr, TIMEOUT)?;
    stream.set_read_timeout(Some(TIMEOUT))?;
    stream.set_write_timeout(Some(TIMEOUT))?;
    stream.set_nodelay(true)?;
    let mut request = format!("ws://{addr}/live").into_client_request()?;
    request.headers_mut().insert("authorization", auth.parse()?);
    let limits = tungstenite::protocol::WebSocketConfig::default()
        .max_message_size(Some(4096))
        .max_frame_size(Some(4096));
    let (mut socket, _) = tungstenite::client::client_with_config(request, stream, Some(limits))?;

    // Subscribe before fetching the snapshot. Ignore overlapping events by sequence.
    let agent = ureq::Agent::config_builder()
        .proxy(None)
        .max_redirects(0)
        .timeout_global(Some(TIMEOUT))
        .build()
        .new_agent();
    let bytes = agent
        .get(format!("http://{addr}/history"))
        .header("Authorization", &auth)
        .call()?
        .body_mut()
        .with_config()
        .limit(1024 * 1024)
        .read_to_vec()?;
    drop(agent);
    let history: Vec<Delivery> = serde_json::from_slice(&bytes)?;
    if history.len() > HISTORY || history.iter().any(|d| !d.post.valid() || d.seq == 0) {
        return Err("invalid room snapshot".into());
    }
    let mut cursor = history.last().map_or(0, |d| d.seq);
    pending.retain(|p| !history.iter().any(|d| d.post == *p));
    {
        let mut data = shared.lock().unwrap();
        data.state.chats[0].messages = history
            .iter()
            .map(|d| render(&d.post, &config.name))
            .collect();
        data.state.live_total = Some(cursor as usize);
        data.state.connection = Connection::Online;
        data.notify(Event::Connection);
    }
    socket
        .get_mut()
        .set_read_timeout(Some(Duration::from_millis(50)))?;
    let mut sent = 0;
    let mut last = Instant::now();
    loop {
        if stop.try_recv().is_ok() {
            return Ok(());
        }
        if last.elapsed() > Duration::from_secs(16) {
            return Err("heartbeat timeout".into());
        }
        while pending.len() < 32 {
            let Ok(body) = posts.try_recv() else { break };
            pending.push_back(Post {
                id: rand::random(),
                author: config.name.clone(),
                body,
            });
        }
        for p in pending.iter().skip(sent) {
            socket.send(Frame::Text(serde_json::to_string(p)?.into()))?;
            sent += 1;
        }
        // A runtime suspension signal can interrupt a blocking socket read.
        // Keep the WebSocket decoder and any partially received frame intact.
        let frame = match socket.read() {
            Err(tungstenite::Error::Io(e))
                if matches!(
                    e.kind(),
                    ErrorKind::WouldBlock | ErrorKind::TimedOut | ErrorKind::Interrupted
                ) =>
            {
                continue;
            }
            other => other?,
        };
        last = Instant::now();
        match frame {
            Frame::Text(text) => {
                let event: Delivery = serde_json::from_str(&text)?;
                if event.seq <= cursor {
                    continue;
                }
                if cursor.checked_add(1) != Some(event.seq) || !event.post.valid() {
                    return Err("missing delivery".into());
                }
                cursor = event.seq;
                if let Some(index) = pending.iter().position(|p| p == &event.post) {
                    pending.remove(index);
                    sent -= 1;
                }
                let mut data = shared.lock().unwrap();
                let state = &mut data.state;
                let chat = &mut state.chats[0];
                if chat.messages.len() == HISTORY {
                    chat.messages.remove(0);
                }
                chat.messages.push(render(&event.post, &config.name));
                if state.selected.is_none() {
                    chat.unread = chat.unread.saturating_add(1);
                }
                state.live_total = Some(cursor as usize);
                data.notify(Event::Incoming(0));
            }
            Frame::Ping(_) => socket.flush()?,
            Frame::Close(_) => return Err("closed".into()),
            _ => {}
        }
    }
}
