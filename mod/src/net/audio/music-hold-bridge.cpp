// ported from tools/ext/t2r-ext.c's MusicPlay / MusicCurrent DC calls

#include "music-hold-bridge.hpp"

#include "log.hpp"          // TO1_LOG must precede engine/script.hpp
#include "engine/script.hpp"
#include "music-hold.hpp"

namespace net::audio::music_hold_bridge {

    namespace {

        struct DcSink final : music_hold::Sink {
            uint64_t PlayMusic(uint64_t sid) override
            {
                // AUDIO::PLAY_MUSIC_PLAYLIST wraps DC::Call<
                // "play-music-stinger">(playlistId, 0), whose return is always 0.
                // The ext's MusicPlay returns the sid it asked for.
                AUDIO::PLAY_MUSIC_PLAYLIST(static_cast<StringId64>(sid));
                return sid;
            }

            uint64_t CurrentMusic() override
            {
                // Missing native answers ~0ULL; music_hold maps that to kNoPlaylist.
                return DC::Call<"get-current-music-playlist">();
            }

            void Log(const char* line) override
            {
                TO1_LOG("[MUSIC-HOLD] %s\n", line ? line : "?");
            }
        };

        DcSink g_sink;

    }

    void Init()
    {
        music_hold::SetSink(&g_sink);
    }

} // namespace net::audio::music_hold_bridge
