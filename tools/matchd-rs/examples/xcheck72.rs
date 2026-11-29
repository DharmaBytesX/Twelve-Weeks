//! Cross-check helper for tests/xcheck72.py: reads State3 bodies ([u32 length][body] records), writes what the Rust parser
//! makes of each one, the carrier, and the Bundles it packs from them, so the Python hub's wire_s3 can compare byte for byte.
//!   cargo run --release --example xcheck72 -- in.bin out.bin

use matchd::wire_s3 as S3;

fn blob(out: &mut Vec<u8>, b: &[u8]) {
    out.extend_from_slice(&(b.len() as u32).to_le_bytes());
    out.extend_from_slice(b);
}

fn main() {
    let a: Vec<String> = std::env::args().collect();
    let data = std::fs::read(&a[1]).expect("input");
    let mut bodies: Vec<Vec<u8>> = Vec::new();
    let mut o = 0;
    while o + 4 <= data.len() {
        let n = u32::from_le_bytes(data[o..o + 4].try_into().unwrap()) as usize;
        bodies.push(data[o + 4..o + 4 + n].to_vec());
        o += 4 + n;
    }
    let mut out = Vec::new();
    out.extend_from_slice(&(bodies.len() as u32).to_le_bytes());
    for b in &bodies {
        match (S3::parts(b), S3::parse(b)) {
            (Some(p), Some(q)) => {
                out.push(1);
                for v in p.pos {
                    out.extend_from_slice(&(v as f32).to_le_bytes());
                }
                out.extend_from_slice(&(p.hp as f32).to_le_bytes());
                out.push(q.inmelee);
                blob(&mut out, &p.fixed);
                blob(&mut out, &p.carry);
                blob(&mut out, &p.events);
                blob(&mut out, S3::state_anim(b));
                blob(&mut out, &S3::state_with_block(&p.fixed, &p.events));
            }
            (None, None) => out.push(0),
            _ => out.push(2), // parts and parse disagree
        }
    }
    blob(&mut out, &S3::server_state(&[1, 2, 3]));
    for cap in [S3::BUNDLE_CAP, 300, 60] {
        let ents: Vec<(u8, u32, Vec<u8>)> = bodies.iter().take(2000).enumerate().map(|(i, b)| ((i % 8) as u8, 1000 + i as u32, b.clone())).collect();
        let items = S3::bundle_pack(ents, cap, true);
        out.extend_from_slice(&(items.len() as u32).to_le_bytes());
        for it in items {
            match it {
                S3::Out::Bundle(p, n) => {
                    out.push(1);
                    out.extend_from_slice(&n.to_le_bytes());
                    blob(&mut out, &p);
                }
                S3::Out::State(s, q, b) => {
                    out.push(2);
                    out.push(s);
                    out.extend_from_slice(&q.to_le_bytes());
                    blob(&mut out, &b);
                }
            }
        }
    }
    std::fs::write(&a[2], out).expect("output");
}
