use axum::{
    Json, Router,
    extract::{
        State,
        ws::{Message, WebSocket, WebSocketUpgrade},
    },
    http::{HeaderMap, StatusCode},
    response::{IntoResponse, Response},
    routing::get,
};
use cove::live::{Delivery, HISTORY, Post};
use std::{
    collections::VecDeque,
    sync::{Arc, Mutex},
    time::Duration,
};
use tokio::{net::TcpListener, sync::broadcast};

struct Room {
    authorization: String,
    history: Mutex<VecDeque<Delivery>>,
    events: broadcast::Sender<Delivery>,
}
type Shared = Arc<Room>;

impl Room {
    fn allowed(&self, headers: &HeaderMap) -> bool {
        headers
            .get("authorization")
            .is_some_and(|v| v.as_bytes() == self.authorization.as_bytes())
    }

    fn publish(&self, post: Post) -> bool {
        if !post.valid() {
            return false;
        }
        let mut log = self.history.lock().unwrap();
        if let Some(old) = log.iter().find(|d| d.post.id == post.id) {
            return old.post == post;
        }
        let seq = log.back().map_or(1, |last| last.seq + 1);
        if log.len() == HISTORY {
            log.pop_front();
        }
        let delivery = Delivery { seq, post };
        println!("{} {}", seq, delivery.post.author);
        log.push_back(delivery.clone());
        // Publish under the same lock so concurrent senders see one total order.
        let _ = self.events.send(delivery);
        true
    }
}

async fn history(State(room): State<Shared>, headers: HeaderMap) -> Response {
    if !room.allowed(&headers) {
        return StatusCode::UNAUTHORIZED.into_response();
    }
    Json(room.history.lock().unwrap().clone()).into_response()
}

async fn upgrade(State(room): State<Shared>, headers: HeaderMap, ws: WebSocketUpgrade) -> Response {
    if !room.allowed(&headers) {
        return StatusCode::UNAUTHORIZED.into_response();
    }
    let events = room.events.subscribe();
    ws.max_message_size(4096)
        .max_frame_size(4096)
        .on_upgrade(move |socket| chat(room, socket, events))
}

async fn chat(room: Shared, mut socket: WebSocket, mut events: broadcast::Receiver<Delivery>) {
    let mut heartbeat = tokio::time::interval(Duration::from_secs(5));
    let mut missed = 0;
    // Echoed heartbeat payloads mark how far a WebSocket peer has read.
    // Only the isolated benchmark enables these diagnostics.
    let trace = std::env::var_os("COVE_TRACE").is_some();
    let mut delivered = 0u64;
    let peer = if trace {
        use std::sync::atomic::{AtomicUsize, Ordering};
        static NEXT: AtomicUsize = AtomicUsize::new(1);
        let id = NEXT.fetch_add(1, Ordering::Relaxed);
        println!("connected {id}");
        id
    } else {
        0
    };
    loop {
        let outgoing = tokio::select! {
            incoming = socket.recv() => match incoming {
                Some(Ok(Message::Text(text))) => {
                    let Ok(post) = serde_json::from_str(&text) else { break };
                    if !room.publish(post) { break; }
                    continue;
                }
                Some(Ok(Message::Pong(payload))) => {
                    if trace && payload.len() == 8 {
                        let sequence = u64::from_be_bytes(payload[..].try_into().unwrap());
                        println!("pong {peer} {sequence}");
                    }
                    missed = 0;
                    continue;
                }
                Some(Ok(Message::Ping(_))) => continue,
                _ => break,
            },
            event = events.recv() => {
                // A lagged receiver reconnects and fetches a new snapshot.
                let Ok(delivery) = event else { break };
                delivered = delivery.seq;
                Message::Text(serde_json::to_string(&delivery).unwrap().into())
            }
            _ = heartbeat.tick() => {
                if missed >= 3 { break; }
                missed += 1;
                Message::Ping(if trace { delivered.to_be_bytes().to_vec().into() } else { Default::default() })
            }
        };
        if !matches!(
            tokio::time::timeout(Duration::from_secs(3), socket.send(outgoing)).await,
            Ok(Ok(()))
        ) {
            break;
        }
    }
}

fn router(key: String) -> Router {
    let room = Arc::new(Room {
        authorization: format!("Bearer {key}"),
        history: Mutex::new(VecDeque::new()),
        events: broadcast::channel(256).0,
    });
    Router::new()
        .route("/history", get(history))
        .route("/live", get(upgrade))
        .with_state(room)
}

#[tokio::main]
async fn main() -> std::io::Result<()> {
    let key = std::env::var("COVE_KEY").expect("set COVE_KEY");
    assert!(
        (24..=128).contains(&key.len())
            && key
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || b"-_".contains(&b)),
        "invalid COVE_KEY"
    );
    let addr = std::env::var("COVE_SERVER").unwrap_or_else(|_| "127.0.0.1:8787".into());
    let listener = TcpListener::bind(&addr).await?;
    println!("Cove listening on {}", listener.local_addr()?);
    axum::serve(listener, router(key)).await
}

#[cfg(test)]
mod tests {
    use super::*;
    use cove::{
        Connection, Core, Error,
        live::{self, Config},
    };
    use std::net::SocketAddr;

    fn client(server: SocketAddr, name: &str, key: &str) -> Core {
        let core = live::start(Config {
            server,
            key: key.into(),
            name: name.into(),
        })
        .unwrap();
        core.select(Some(0)).unwrap();
        core
    }

    async fn wait(condition: impl Fn() -> bool) {
        tokio::time::timeout(Duration::from_secs(6), async {
            while !condition() {
                tokio::time::sleep(Duration::from_millis(20)).await;
            }
        })
        .await
        .expect("timed out waiting for the chat worker");
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 2)]
    async fn offline_reconnect_history_and_bidirectional_delivery() {
        let addr = TcpListener::bind("127.0.0.1:0")
            .await
            .unwrap()
            .local_addr()
            .unwrap();
        let a = client(addr, "One", "test");
        wait(|| a.read(|s| s.connection == Connection::Offline)).await;
        assert_eq!(a.send("offline"), Err(Error::Offline));
        let listener = TcpListener::bind(addr).await.unwrap();
        let server =
            tokio::spawn(
                async move { axum::serve(listener, router("test".into())).await.unwrap() },
            );
        let wrong = client(addr, "Three", "wrong");
        wait(|| wrong.read(|s| s.connection == Connection::Offline)).await;
        wait(|| a.read(|s| s.connection == Connection::Online)).await;
        assert_eq!(a.send(" "), Err(Error::Empty));
        a.send("  Ćao 😄  ").unwrap();
        wait(|| a.read(|s| s.chats[0].messages.len() == 1)).await;
        let b = client(addr, "Two", "test");
        wait(|| b.read(|s| s.connection == Connection::Online)).await;
        b.read(|s| {
            assert_eq!(s.chats[0].messages[0].body, "One · Ćao 😄");
            assert!(!s.chats[0].messages[0].mine);
        });
        a.select(None).unwrap();
        b.send("reply").unwrap();
        wait(|| a.read(|s| s.chats[0].messages.len() == 2)).await;
        a.read(|s| {
            assert_eq!(s.chats[0].unread, 1);
            assert!(s.chats[0].messages[0].mine);
            assert_eq!(s.chats[0].messages[1].body, "Two · reply");
        });
        assert_eq!(wrong.read(|s| s.chats[0].messages.len()), 0);
        server.abort();
    }

    #[test]
    fn room_limits_and_replay() {
        let room = Room {
            authorization: "Bearer test".into(),
            history: Mutex::new(VecDeque::new()),
            events: broadcast::channel(8).0,
        };
        let mut post = Post {
            id: 0,
            author: "a".into(),
            body: " ".into(),
        };
        assert!(!room.publish(post.clone()));
        post.body = "x".repeat(281);
        assert!(!room.publish(post.clone()));
        post.body = "hello".into();
        for i in 0..=HISTORY {
            post.id = i as u64;
            assert!(room.publish(post.clone()));
            assert!(room.publish(post.clone()));
        }
        post.author = "b".into();
        assert!(!room.publish(post));
        let history = room.history.lock().unwrap();
        assert_eq!(history.len(), HISTORY);
        assert_eq!(history.front().unwrap().seq, 2);
        assert_eq!(history.back().unwrap().seq, HISTORY as u64 + 1);
    }
}
