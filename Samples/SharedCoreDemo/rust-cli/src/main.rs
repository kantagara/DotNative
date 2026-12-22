use cove::{Core, Event};
use std::io::{self, BufRead};

fn list(core: &Core) {
    core.read(|s| {
        println!("{:?}", s.connection);
        for (i, c) in s.visible() {
            println!(
                "{i}  {} ({})  {}",
                c.name,
                c.unread,
                c.messages.last().map_or("No messages", |m| &m.body)
            );
        }
    });
}
fn main() -> io::Result<()> {
    let core = Core::start()?;
    core.observe(Some(Box::new(|s, event| match event {
        Event::Incoming(i) => {
            let c = &s.chats[i];
            println!(
                "{}: {}",
                c.name,
                c.messages.last().map_or("No messages", |m| &m.body)
            );
        }
        Event::Connection => println!("{:?}", s.connection),
        Event::Changed => {}
    })));
    println!("list | status | send ID TEXT | quit");
    list(&core);
    for line in io::stdin().lock().lines() {
        let input = line?;
        match input.trim() {
            "list" => list(&core),
            "status" => core.read(|s| println!("{:?}", s.connection)),
            "quit" => break,
            cmd => {
                let Some((id, text)) = cmd
                    .strip_prefix("send ")
                    .and_then(|s| s.split_once(' '))
                    .and_then(|(id, text)| Some((id.parse().ok()?, text)))
                else {
                    println!("Use send ID TEXT");
                    continue;
                };
                match core.select(Some(id)).and_then(|_| core.send(text)) {
                    Ok(()) => println!("Accepted"),
                    Err(e) => println!("Cannot send: {e:?}"),
                }
            }
        }
    }
    Ok(())
}
