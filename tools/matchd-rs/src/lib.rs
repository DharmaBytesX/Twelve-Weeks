//! matchd: the Twelve Weeks dedicated match server (one process per region box). Rust port of tools/matchd (Python):
//! same UDP relay framing, same winmm session protocol, same daemon control link, same match rules.
//! See server.rs for the protocol, game.rs for the rules and the State rate cap.

pub mod channel;
pub mod game;
pub mod json;
pub mod log;
pub mod loot;
pub mod rec;
pub mod replay;
pub mod rng;
pub mod server;
pub mod spawns;
pub mod thin;
pub mod weather;
pub mod wire;
pub mod wire_s2;
pub mod wire_s3;
