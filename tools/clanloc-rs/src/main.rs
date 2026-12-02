//! clanloc <code> <file>: every line "where TAB English" of the file in the language; prints "where TAB English TAB translation TAB the unknown sentences" ("-" = stays English).
//! clanloc en <file> checks that every sentence is known.
use std::io::Write;

fn main() {
    let a: Vec<String> = std::env::args().collect();
    let text = std::fs::read_to_string(&a[2]).expect("file");
    let mut out = std::io::BufWriter::new(std::io::stdout());
    let (mut n, mut ok) = (0, 0);
    let t0 = std::time::Instant::now();
    for l in text.lines() {
        let (w, s) = l.split_once('\t').unwrap_or(("", l));
        let r = t2r_clanloc::translate(&a[1], s).or_else(|| t2r_clanloc::label(&a[1], s));
        n += 1;
        ok += r.is_some() as usize;
        let miss = if r.is_some() { String::new() } else { t2r_clanloc::unknown(&a[1], s).join(" // ") };
        let _ = writeln!(out, "{w}\t{s}\t{}\t{miss}", r.as_deref().unwrap_or("-"));
    }
    let _ = out.flush();
    eprintln!("clanloc: {} {ok}/{n} in {:?}", a[1], t0.elapsed());
}
