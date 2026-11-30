#pragma once

#include <cstdint>

namespace net::match::containers {

    // Registration is the only source of map geometry in this worktree: generated
    // containers.h data is absent. `name` is the OpenableObject spawner name the
    // drawer / cabinet follow path resolves through the script locator seams.
    struct ContainerDef {
        const char* name;
        float       p[3];
        float       lift;
    };

    // Copy and own a validated map table. The last successful registration stays
    // active across Reset(); a match snapshots it when it goes live.
    bool RegisterMap(const ContainerDef* defs, int n);

    void Tick();
    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size);
    void Reset();

} // namespace net::match::containers
