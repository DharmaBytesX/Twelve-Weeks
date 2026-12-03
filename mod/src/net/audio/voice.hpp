#pragma once

#include <cstdint>

// Native owner of tools/ext/voice.c: in-game voice chat. Capture is the default Windows
// recording device (waveIn, 16 kHz mono, 20 ms frames); push to talk or open mic. Codec is
// IMA ADPCM (net/audio/voice-core.hpp). Transport is netdirect kind 4 on the Steam helper
// (unreliable), a dedicated match's matchd voice socket ([05][sid][src][dst][pkt] / [06]
// bind/ack, kind 4 semantics), with reliable MSG_VOICE 0xD0 as the local fallback. Playback
// goes to engine::pcm. Mute list t2r-voice-mute.txt; voice bans from the server's S_MUTE
// reply; off via t2r-no-voice.txt or t2r-voice.txt `off` / `on=0`.
//
// Honest residuals (no native seam), documented in PHASE1.md:
//   - seamless streaming playback (voice.c's external-tone grain 0x38 + patched sfx-info +
//     spawn wrapper + callback) has no native callback; output is chunked through
//     engine::pcm::PlayRaw/PlayAtRange. Pure streaming logic is tested in voice-core.hpp;
//   - the matchd lobby helper voice (g_lob) is not ported;
//   - push-to-talk pad, test source, pan/distance debug tooling are not ported;
//   - death-cut uses native dead state, not the ext's phantom-corpse trade checks.
// Yields completely while t2r-ext.dll is loaded.

namespace net::voice {

    void Tick();      // once per frame from boot::FrameTick
    void Reset();

    bool Enabled();            // voice on (not off, not t2r-no-voice.txt)
    bool TalkingSelf();        // own mic currently sending
    bool InMatch();            // a live match with voice
    int  LevelSelf();          // own mic level * 1000 while sending (icon)
    bool Talking(uint32_t slot);
    int  Level(uint32_t slot); // 0 silent, 1..3 talking, see Icon()

    // nametag icon state (ext vc_icon): 0 silent, 1..3 talking, 4 muted+talking, 5 muted silent
    int  Icon(uint32_t slot);

    bool Muted(uint32_t slot);
    bool MutedName(const char* name);
    // toggle a name in t2r-voice-mute.txt; returns new state (1 muted)
    int  MuteToggleName(const char* name);
    int  MuteToggle(uint32_t slot);

    // voice ban (ext vc_vban_set; from the server S_MUTE reply): left 0 ok, -1 for good, else seconds
    void VbanSet(int left, const char* why, const char* const* names = nullptr, int nameCount = 0);
    int  VbanLeft();   // 0 not banned, -1 for good, else seconds left
    bool VoiceBannedSlot(uint32_t slot);

    // netdirect kind-4 sink (registered with net::direct::SetVoiceSink).
    void Receive(uint32_t src, const uint8_t* b, int n, int path);
    // reliable MSG_VOICE 0xD0 event sink (registered with net::replication).
    void ReceiveEvent(uint32_t slot, const uint8_t* buf, uint8_t size);

} // namespace net::voice
