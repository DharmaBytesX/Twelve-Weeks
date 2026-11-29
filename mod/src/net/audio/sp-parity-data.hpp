#pragma once

// Guarded sink for the PRIVATE generated mesh-audio / sound-bank table that
// accompanies re/sp-parity.md (tools/features/dc_data_patches.py:
// SP_BAG_FOLEY_MESHES / SP_BAG_FOLEY_PREFIX and the NPC foley mix). The owner
// never needs it to work: the config pointers are read live from the engine's
// EffectControl and the prefix copies are made in-process. This header only
// gives a private build a place to expose the overlay table for diagnostics.
//
// Build with -DTO1_SP_PARITY_DATA and supply a private
// net/audio/sp-parity-generated-data.hpp declaring these UNQUALIFIED names
// inside the already-open net::audio::sp_parity::data namespace (do NOT wrap
// them in another namespace):
//   extern const uint64_t kMeshSid[];       // fnv64 of each mesh-audio-config mesh
//   inline constexpr int kMeshCount = ...;  // entries in kMeshSid
//   extern const uint64_t kBankSid[];       // fnv64 of the srf-* / fol-* bank names
//   inline constexpr int kBankCount = ...;  // entries in kBankSid
//   extern const char* const kPrefix[];     // NUL-terminated prefixes, e.g. "abby-"
//   inline constexpr int kPrefixCount = ...;// entries in kPrefix
//
// With the macro (or the private header) absent the sink is inert: Have is
// false, Count() is 0 and every accessor returns 0. No feature depends on it.

#include <cstdint>

namespace net::audio::sp_parity::data {

#if defined(TO1_SP_PARITY_DATA) && __has_include("sp-parity-generated-data.hpp")
#  include "sp-parity-generated-data.hpp"

    inline constexpr bool Have = true;

#else

    inline constexpr bool Have = false;
    inline constexpr int kMeshCount = 0;
    inline constexpr int kBankCount = 0;
    inline constexpr int kPrefixCount = 0;
    // The guarded accessors below must still parse when the private table is
    // absent; these inert declarations keep their identifiers valid while the
    // zero counts make every lookup return 0 / nullptr.
    inline constexpr uint64_t kMeshSid[1] = { 0 };
    inline constexpr uint64_t kBankSid[1] = { 0 };
    inline constexpr const char* const kPrefix[1] = { nullptr };

#endif

    inline int MeshCount() noexcept { return Have ? kMeshCount : 0; }
    inline int BankCount() noexcept { return Have ? kBankCount : 0; }
    inline int PrefixCount() noexcept { return Have ? kPrefixCount : 0; }

    inline uint64_t Mesh(int i) noexcept
    {
        return Have && i >= 0 && i < kMeshCount ? kMeshSid[i] : 0;
    }

    inline uint64_t Bank(int i) noexcept
    {
        return Have && i >= 0 && i < kBankCount ? kBankSid[i] : 0;
    }

    inline const char* Prefix(int i) noexcept
    {
        return Have && i >= 0 && i < kPrefixCount ? kPrefix[i] : nullptr;
    }

} // namespace net::audio::sp_parity::data
