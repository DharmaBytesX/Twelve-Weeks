//! The clan page (op 0xB6) and the menu ticker (op 0xB4) in the languages the clan code has no texts for: the finished English goes through t2r-clanloc.
//! A text it cannot say stays English, the rest of the reply is in the language.
use crate::clan::clan_story;

pub use t2r_clanloc::has;

/// the client's line buffer is 480 bytes
pub const FEED_BYTES: usize = 470;

/// one ticker line (English, not cut yet)
pub fn widget(code: &str, text: &str) -> String {
    t2r_clanloc::widget(code, text, clan_story::WIDGET_MAX, FEED_BYTES).unwrap_or_else(|| clan_story::widget_text(text))
}

enum As {
    Text,
    Label,
    Title,
}
use As::*;

/// row letter -> (field, what it is, bytes the client has room for)
fn fields(row: &str) -> &'static [(usize, As, usize)] {
    match row {
        "H" => &[(5, Label, 70)],
        "P" => &[(2, Label, 70), (4, Label, 62), (8, Label, 62), (9, Text, 478), (10, Text, 478)],
        "J" => &[(2, Label, 158), (3, Title, 286), (4, Text, 5190)],
        "D" => &[(5, Label, 238), (7, Label, 94)],
        "G" => &[(2, Label, 118), (3, Text, 2290)],
        "U" => &[(2, Label, 70), (4, Label, 62), (6, Text, 478)],
        "S" => &[(1, Label, 62)],
        "M" | "X" => &[(2, Label, 94)],
        "T" => &[(3, Label, 190)],
        _ => &[],
    }
}

fn say(code: &str, kind: &As, s: &str) -> Option<String> {
    match kind {
        Text => t2r_clanloc::translate_cut(code, s),
        Title => t2r_clanloc::title(code, s),
        Label => t2r_clanloc::label(code, s).or_else(|| t2r_clanloc::translate(code, s)),
    }
}

/// the reply text of the clan page
pub fn page(code: &str, text: &str) -> String {
    let row = |l: &str| {
        let mut f: Vec<String> = l.split('\t').map(str::to_string).collect();
        for (i, kind, room) in fields(l.split('\t').next().unwrap_or("")) {
            let Some(s) = f.get(*i).filter(|s| !s.is_empty()) else { continue };
            let t = say(code, kind, s).unwrap_or_else(|| s.clone());
            f[*i] = t2r_clanloc::fit(t.replace(['\t', '\n'], " "), *room);
        }
        f.join("\t")
    };
    text.split('\n').map(row).collect::<Vec<_>>().join("\n")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_page_keeps_its_rows_and_its_numbers() {
        // "en" = the English itself: every field goes through the matcher and comes back
        let p = "H\t1\t2\tW\t50\tSTEADY\t9\t0\t3\nS\tFood\t3\t2\t5\nZ\tx\ty\nJ\t7\tno such caption\tNO SUCH TITLE\tNo such text at all here.\t\t0";
        assert_eq!(page("xx", p), p);
        let q = page("en", p);
        assert_eq!(q.lines().count(), 4);
        assert_eq!(q.lines().map(|l| l.split('\t').count()).collect::<Vec<_>>(), p.lines().map(|l| l.split('\t').count()).collect::<Vec<_>>());
        assert_eq!(q.lines().nth(3), p.lines().nth(3));
    }
}
