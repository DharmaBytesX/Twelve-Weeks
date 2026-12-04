#pragma once

#include "lms-core.hpp"

#include <cstdint>

// Native `lms.c`: 2013 Last One Standing / Sudden Death.
// t2r-no-lms, t2r-no-survived-bonus, t2r-idle-pays-old, t2r-lms-sd-pool0.
namespace net::match::lms {

    void Reset();
    void Tick(uint64_t now);

    // called on our kills / participation
    void NoteParticipated();
    bool TookPart();

    float HlAlpha();                 // enemy highlight 0..1
    int   State();                   // core::State
    bool  UberBox();                 // next box holds uber set
    bool  TakeUberBox();             // consume once
    bool  LastStandingCounted();     // g_lms_chal_counted

    // supplybox FGC + late join seams
    int   TeamDiff();
    int   FgcAdjust(int* teamOut, int* lateOut);   // returns raw diff
    void  NoteLateFgcUsed();
    void  NoteLateJoin(float elapsedSecs, int diff); // first spawn; pays parts
    bool  LateFgcDone();
    int   LateApply(int fgc, int late);

} // namespace net::match::lms
