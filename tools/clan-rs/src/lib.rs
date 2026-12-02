mod admin;
mod alife;
mod data;
mod pyrand;
pub mod rules;
mod story;
mod text;
mod view;

pub use rules::{booster_next, event_name, event_today, event_window, mission_goals, needed, token_id, week_day};
pub use rules::{ALIVE, DEAD, NONE, SERAPHITES, WEEKS, WIN_DAY, WLF, WON};
pub use admin::{admin_feed, read_people};
pub use story::{feed_pl_texts, norm_lang, slot_of};
pub use view::{clan_view, clanfeed, resolve_key, valid_player};

pub fn menu_lines(conn: &rusqlite::Connection, key: &str, limit: usize, lang: &str, now: f64) -> Vec<(String, String)> {
    let Some(code) = loc_lang(lang) else { return story::menu_lines(conn, key, limit, lang, now) };
    let rows = text::with_full_text(true, || story::menu_lines(conn, key, limit, "en", now));
    let one = |t: String| t2r_clanloc::widget(code, &t, text::WIDGET_MAX, 470).unwrap_or_else(|| text::widget_text(&t));
    rows.into_iter().map(|(id, t)| (id, one(t))).collect()
}

/// a language of t2r-clanloc (not English, not the clan code's own Polish)
pub fn loc_lang(lang: &str) -> Option<&'static str> {
    t2r_clanloc::code(lang).filter(|c| t2r_clanloc::has(c))
}

pub fn warm() -> bool {
    data::data().is_some()
}
