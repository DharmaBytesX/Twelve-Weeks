// ============================================================================
//  net-stats.hpp -- game packet counters (measurement only, no wire change).
//
//  Off unless the environment has T2R_NETSTATS=1 or a file t2r-netstats.on sits
//  next to the game exe. When on, every 10 s (and at session end) a block goes
//  to t2r-netstats.log next to the exe:
//    - tx / rx bytes and packets by packet type (own vs host re-forward)
//    - AnimCmd: frames, keyframes, raw fallbacks, bits per command group and
//      per field, shape repeat rate, phase residual against linear prediction
//    - AnimCmd sender self-check: our packet decoded back must equal the
//      quantized list we encoded (bit-exact)
//    - per sender: lost sequences, max arrival gap, frames with no new data
//      (held), receive rejects
//    - State: how often each field group changes, and the error a packed
//      State would have (pos at 1 mm, quats as smallest-three in 32 bits)
//  These numbers decide the packet size work; nothing here changes behaviour.
// ============================================================================
#pragma once

#include <cstdint>
#include <cstddef>

struct PlayerNetState;

namespace netstats {

    extern bool g_on;                 // read once at first use (Init)
    void Init();

    // packet level (net-session.cpp)
    void Tx(uint8_t type, bool forward, size_t datagramBytes);
    void Rx(uint8_t type, size_t datagramBytes);
    void RxSeq(int kind, int slot, uint32_t seq);   // kind 0 = State, 1 = AnimCmd (accepted by the seq gate)
    void StateTx(const PlayerNetState& s);
    // T2R_NET_STATE2: one packed State (bytes 0 = did not fit, not sent); the body is unpacked again here and compared
    // with the state it came from, so the log shows the real wire error
    // why: state2 CloseEnoughWhy bits of the compact form that was refused (0x80 = it did not unpack)
    void StatePack(const PlayerNetState& s, const uint8_t* body, size_t bytes, bool rawFallback, uint8_t why);
    // T2R_NET_PACK: a received State whose weapon / melee "same" could not be confirmed (the old copy was kept)
    void StateStale();
    void Tick(int role, int mySlot, int peers);     // once per send phase (one game update)
    void SessionEnd();

    // AnimCmd encoder (anim-codec.cpp / anim-tx.cpp)
    enum Group : int { G_CLIP, G_BLEND, G_FEATHER, G_HDRTERM, G_SLOTOP, G_RAWESC, G_COUNT };
    enum Field : int { F_REF, F_SLOT, F_PHASE, F_WEIGHT, F_COUNT };
    void AnimEncBegin();                            // start of one encode
    void AnimGroup(int group, uint32_t bits);
    void AnimField(int field, uint32_t bits);
    // the packet is final: the list that was encoded, the packet, and how it was made (raw fallback = dword dump)
    void AnimTxList(const uint32_t* list, uint32_t n, const uint8_t* packet, uint32_t bits, uint8_t epoch,
                    bool keyframe, bool rawFallback);

    // AnimCmd receiver (anim-rx.cpp)
    enum RxResult : int { R_OK, R_DECODE, R_RIG, R_INVALID, R_NOBASE, R_COUNT };   // R_NOBASE: a delta whose keyframe we lack
    // T2R_NET_PACK: one anim-codec2 section sent (kind 1 K, 2 D, 3 raw K); editTotal = the encoder's edit-delta count so far
    void Anim2Tx(const uint32_t* list, uint32_t n, uint8_t kind, uint32_t bytes, uint64_t editTotal);
    void AnimRx(int slot, int result);
    // T2R_NET_PACK: one Bundle (msg 8) sent / received with this many State entries
    void BundleTx(uint32_t entries);
    void BundleRx(uint32_t entries);
    // ANY THREAD (the anim job): one rendered puppet pose. kind 0 = blended between two received poses,
    // 1 = the newest pose alone (the clock caught up), 2 = the oldest stored pose alone (the clock is behind all)
    void PoseFrame(int kind);
}

// encoder helper: bits one field call wrote (BitW `w` in scope)
#define T2R_NS_FIELD(field, ...)                                                       \
    do {                                                                               \
        const uint32_t ns_p0_ = w.pos;                                                 \
        __VA_ARGS__;                                                                   \
        if (::netstats::g_on) ::netstats::AnimField((field), w.pos - ns_p0_);          \
    } while (0)
