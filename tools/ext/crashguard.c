// crashguard.c - fail-soft recovery for engine crash sites that read a freed / not-built object (re/crashes-1127.md, crash pass).
//
// Every site here faulted in player reports on build 201. Each one is an access violation inside a small engine read of an object that is gone
// (a freed process, a dead puppet slot, an anim state object torn down mid-update). Our puppet respawns, corpse removal and the own respawn are
// the usual trigger (re/crashes-1127.md "shared trigger"). Root-cause work is safekill-1127 (kills at the compaction point). These guards are the
// second line: when one of these exact instructions faults, the engine does what it already does for a missing object (a getter returns 0 / -1,
// the relocator skips the slot, the history ring keeps its "no record" mark) and the game goes on, instead of the crash.
//
// Only the listed fault instructions are touched, and only for c0000005 (80000003 for the one CG_INT3 assert). Every site is found by its bytes: first at the 201 RVA, else by a
// unique search of the exe's .text (tlou-ii-l.exe has other addresses). A site whose bytes are missing or not unique is not armed (logged).
// Each recovery is counted per site; the first 6 per site are logged with the registers, the rest are summed from the tick (cg_tick).
// Opt-out: t2r-no-crash-guard.txt next to the exe (crash as before).
//
// Modes:
//   CG_RET  - leaf function (no frame at the fault, or `adj` bytes of frame): rax = ret value, return to the caller.
//   CG_SKIP - inside a function: rip = site + resume. Also covers a call through a garbage pointer that jumped (rip outside the exe, the
//             call's return address = site + cret on the stack): the return address is popped and rip = site + resume.
//   CG_INT3 - an engine assert whose int3 is not needed (80000003 at site + f[0].off): rip steps over it, the code after it is the normal path.

//   CG_SKIPZ - as CG_SKIP, and rax = ret (0) at the resume point: the engine's own "no object" branch had rax = 0 there.
//   CG_CALLEE - the fault is the signature's first instruction (a leaf getter shared by many callers) and the return address on the stack is
//              the one caller named in the entry (see "anim control caller"): rsp += 8, rip = that caller's own exit.
//   CG_COPY  - the fault is inside the CRT memcpy that the signature's two calls go to: the copy is skipped, rip = the call's return address
//              (only when that exact return address is on the stack; see "pose copy").

enum { CG_RET = 1, CG_SKIP = 2, CG_INT3 = 3, CG_SKIPZ = 4, CG_COPY = 5, CG_CALLEE = 6 };
typedef struct { int off, adj; } cg_fault;
typedef struct {
    const char *name;
    uint32_t rva;                     // 201 tlou-ii.exe address of sig[0]
    const uint8_t *sig; int siglen;
    cg_fault f[4]; int nf;            // off may be negative: an instruction before the signature (its bytes then go in g_cg_chk)
    int mode;
    int resume;                       // CG_SKIP: rip = site + resume
    int cret;                         // CG_SKIP: offset of the return address of the guarded call (0 = none)
    uint64_t ret;                     // CG_RET: rax
    const char *what;
} cg_site;

static const uint8_t cg_sig_reloc[] = {0x49,0x8b,0x0c,0x24, 0x49,0x03,0xcf, 0x48,0x8b,0x01, 0x4c,0x8b,0xcf, 0x4c,0x8b,0xc6, 0x49,0x8b,0xd6, 0xff,0x50,0x60, 0x48,0xff,0xc3, 0x4c,0x03,0xfd};
static const uint8_t cg_sig_reloc48[] = {0x48,0x8b,0x41,0x48, 0x48,0x83,0xc1,0x48, 0x48,0xff,0x60,0x08, 0xcc};
static const uint8_t cg_sig_animring[] = {0x49,0x8b,0xcf, 0x49,0x8b,0x07, 0xff,0x50,0x08, 0x8b,0x08, 0x89,0x8c,0xfd,0x90,0x05,0x00,0x00};
static const uint8_t cg_sig_parent[] = {0x48,0x8b,0x81,0x80,0x00,0x00,0x00, 0x48,0x85,0xc0, 0x74,0x0e, 0x48,0x8b,0x40,0x30, 0x48,0x85,0xc0, 0x74,0x05, 0x48,0x8b,0x40,0x08, 0xc3};
static const uint8_t cg_sig_statechk[] = {0x48,0x8b,0x81,0x98,0x00,0x00,0x00, 0x48,0x85,0xc0, 0x74,0x14, 0x48,0x8b,0x00, 0x48,0x85,0xc0, 0x74,0x0c,
                                          0x48,0x8b,0x40,0x10, 0x48,0x39,0x50,0x18, 0x0f,0x94,0xc0, 0xc3, 0x32,0xc0, 0xc3};
static const uint8_t cg_sig_legik[] = {0x48,0x8b,0x00, 0x48,0x83,0xc4,0x28, 0x48,0xff,0xa0,0x80,0x00,0x00,0x00, 0x33,0xc0, 0x48,0x83,0xc4,0x28, 0xc3};
static const uint8_t cg_sig_joint[] = {0x48,0x8b,0x89,0xc0,0x01,0x00,0x00, 0xb8,0xff,0xff,0xff,0xff, 0x48,0x85,0xc9, 0x74,0x08, 0x45,0x33,0xc0};
static const uint8_t cg_sig_animctl[] = {0x48,0x8b,0x81,0xc0,0x01,0x00,0x00, 0xc3, 0xcc,0xcc,0xcc,0xcc,0xcc,0xcc,0xcc,0xcc};
static const uint8_t cg_sig_cbody[] = {0x48,0x8b,0x81,0xb0,0x01,0x00,0x00, 0xc3, 0xcc,0xcc,0xcc,0xcc,0xcc,0xcc,0xcc,0xcc};
static const uint8_t cg_sig_legflag[] = {0x48,0x8b,0x81,0x98,0x08,0x00,0x00, 0x48,0x85,0xc0, 0x74,0x0c, 0x48,0x8b,0x80,0x40,0x01,0x00,0x00, 0x0f,0xb6,0x40,0x44, 0xc3, 0xc3};
static const uint8_t cg_sig_lyrreloc[] = {0x41,0x8b,0xcf, 0x4c,0x8b,0xce, 0x48,0xc1,0xe1,0x09, 0x4c,0x8b,0xc5, 0x48,0x03,0x8b,0x48,0x06,0x00,0x00, 0x49,0x8b,0xd6,
                                          0x48,0x8b,0x01, 0xff,0x50,0x50, 0x41,0xff,0xc7};
static const uint8_t cg_sig_photo[] = {0xcc, 0x48,0x85,0xdb, 0x74,0x04, 0x33,0xc9, 0xff,0xd3};      // from the int3 (the call before it has another offset in every exe)
static const uint8_t cg_sig_lyrlist[] = {0x49,0x8b,0xe8, 0x33,0xdb, 0x48,0x8b,0xf2, 0x48,0x8b,0xf9, 0x39,0x99,0x40,0x06,0x00,0x00, 0x76,0x2b};
static const uint8_t cg_sig_ctlbit[] = {0x39,0x88,0x94,0x00,0x00,0x00, 0x75,0x09, 0x4c,0x8b,0xf0, 0x90, 0xc6,0x40,0x32,0x01, 0x90,
                                        0x49,0x8b,0xae,0xa8,0x04,0x00,0x00};
static const uint8_t cg_sig_ctlarr[] = {0x48,0x8b,0x84,0xfc,0xa0,0x00,0x00,0x00, 0x48,0x8b,0xb0,0xa8,0x04,0x00,0x00, 0x48,0x8b,0xce, 0xe8};

// additions (re/openbugs-1129.md "Crashes"): each resume point is a branch the engine already takes for a missing object (null pointer).
static const uint8_t cg_sig_fgjoint[] = {0x48,0x81,0xc6,0x90,0x04,0x00,0x00, 0x0f,0x84,0xdb,0x00,0x00,0x00, 0x88,0x9e,0x80,0x00,0x00,0x00, 0x48,0x89,0x6c,0x24,0x78, 0x8b,0xeb, 0x41,0x39,0x18, 0x0f};
static const uint8_t cg_sig_fginst[] = {0x48,0x8b,0x5c,0x24,0x48, 0xeb,0x04, 0x4c,0x8d,0x77,0x30, 0x41,0xf6,0x06,0x03, 0x4c,0x8d,0x6f,0x30};
static const uint8_t cg_sig_keywalk[] = {0x49,0x8b,0x3c,0x24, 0x49,0x03,0xfe, 0x49,0x8b,0x07, 0x48,0x8d,0x55,0xb7, 0x49,0x8b,0xcf, 0xff,0x50,0x08, 0x8b,0x08, 0x39,0x4f};
static const uint8_t cg_sig_fseA[] = {0x49,0x8b,0x46,0x08, 0x48,0x8d,0x0c,0x76, 0x48,0xc1,0xe1,0x05, 0x40,0x88,0x7c,0x01,0x4d, 0xeb,0x31, 0x48};
static const uint8_t cg_sig_fseB[] = {0x44,0x89,0x3c,0xb0, 0x4d,0x85,0xf6, 0x74,0x11, 0x49,0x8b,0x46,0x08, 0x48,0x8d,0x0c,0x76, 0x48,0xc1,0xe1,0x05, 0x44,0x88,0x7c,0x01,0x4d};
static const uint8_t cg_sig_relmem[] = {0x48,0x8b,0x8b,0xb8,0x06,0x00,0x00, 0x48,0x85,0xc9, 0x74,0x30, 0x48,0x8b,0x01, 0x4c,0x8b,0xcf, 0x4c,0x8b,0xc6, 0x48,0x8b,0xd5, 0xff,0x50,0x08,
                                        0x48,0x8b,0x8b,0xb8,0x06,0x00,0x00, 0x48,0x85,0xc9, 0x74,0x15, 0x48};
static const uint8_t cg_sig_ctllis[] = {0x48,0x8b,0x8b,0xf0,0x00,0x00,0x00, 0x48,0x85,0xc9, 0x74,0x29, 0x48,0x8b,0x01, 0xff,0x50,0x08, 0xa8,0x01, 0x74,0x1f, 0x48};
static const uint8_t cg_sig_melee[] = {0x48,0x85,0xc0, 0x74,0x12, 0x48,0x8b,0x10, 0x48,0x8b,0xc8, 0xff,0x92,0x90,0x0e,0x00,0x00, 0x48,0x85,0xc0, 0x0f,0x95,0xc3, 0x48,0x89,0x1f, 0x48};
static const uint8_t cg_sig_animkey[] = {0x48,0x85,0xc0, 0x74,0x2e, 0x48,0x8b,0x08, 0x48,0x8d,0x54,0x24,0x60, 0x4c,0x8b,0x41,0x08, 0x48,0x8b,0xc8, 0x41,0xff,0xd0, 0x48,0x8b,0x0e,
                                          0x48,0x8d,0x54,0x24,0x68, 0x48,0x8b,0xd8, 0x4c,0x8b,0x41,0x08};
// the empty exit of the layer lookup at exe+16017d0 (rdi = 0, rbx = out): its object was gone. A twin follows, so it arms by address (tlou-ii.exe)
static const uint8_t cg_sig_lyrget[] = {0x33,0xff, 0x48,0x8b,0xda, 0x39,0xb9,0x40,0x06,0x00,0x00, 0x74,0x34, 0x48,0x8b,0x81,0x38,0x06,0x00,0x00, 0x48,0x8b,0x08, 0xe8};

static const uint8_t cg_sig_vread[] = {0x48,0x8b,0x4d,0x08, 0x48,0x85,0xc9, 0x0f,0x84,0x11,0x04,0x00,0x00, 0x48,0x8b,0x01, 0xff,0x50,0x18, 0x84,0xc0};
// PathfindManager::RemoveRequest(mgr, const PathfindRequestHandle &) at exe+1ce2320 takes the manager lock, looks the
// handle up (index word, generation word) and, when the lookup fails, goes on with a null request: the request lock at null+0x10 faults in the
// lock routine (exe+1247001, info 0 10), or a garbage index reads past the slot bitmap (exe+1ce239e). Caller: winmm's puppet re-place (0x180063600)
// removes the puppet NPC's path request (npc+0x74f8) before it moves the puppet, then sets the handle to -1. The handle there was stale (the request
// already gone). Seen in the frame of a respawn grant. A failed lookup means there is nothing to remove, so both
// faults resume at the function's own exit (exe+1ce23fe: the manager lock released, epilogue). The signature starts at exe+1ce237e.
#ifdef T2R_EXE_L
// tlou-ii-l.exe 1d066de: the bitmap read is mov rdx + shr rdx, cl (no shrx in the no-AVX2 build), so every offset after it moves
static const uint8_t cg_sig_pathrm[] = {0x48,0x0f,0xbf,0x06, 0x33,0xdb, 0x66,0x83,0xf8,0xff, 0x74,0x41, 0x4c,0x8b,0xc0, 0x48,0x8b,0xd0, 0x48,0xc1,0xea,0x06,
                                        0x48,0x8b,0x47,0x20, 0x41,0x0f,0xb6,0xc8, 0x80,0xe1,0x3f, 0x48,0x8b,0x14,0xd0, 0x48,0xd3,0xea};
#define CG_PATHRM_READ 0x21           // mov rdx, [rax + rdx * 8]
#define CG_PATHRM_LOCKCALL 0x60
#define CG_PATHRM_LOCKRET 0x65          // 1d06743
#define CG_PATHRM_EXIT 0x83             // 1d06761
#else
static const uint8_t cg_sig_pathrm[] = {0x48,0x0f,0xbf,0x06, 0x33,0xdb, 0x66,0x83,0xf8,0xff, 0x74,0x3e, 0x4c,0x8b,0xc0, 0x48,0x8b,0xd0, 0x48,0xc1,0xea,0x06,
                                        0x48,0x8b,0x47,0x20, 0x49,0x8b,0xc8, 0x83,0xe1,0x3f, 0xc4,0xe2,0xf3,0xf7,0x04,0xd0};
#define CG_PATHRM_READ 0x20           // shrx rax, [rax + rdx * 8], rcx
#define CG_PATHRM_LOCKCALL 0x5d       // call <lock routine> (e8 rel32) with rcx = request + 0x10
#define CG_PATHRM_LOCKRET 0x62        // its return address (exe+1ce23e0)
#define CG_PATHRM_EXIT 0x80           // test rdi, rdi: manager lock released, return (exe+1ce23fe)
#endif
#define CG_LOCK_READ 0x31             // lock routine: mov rax, [rbx] (exe+1247001)
// Havok bounds of a broken leaf block. UpdateVolatileTree (exe+24df056) reads a leaf block's entry count from the
// block's first dword (exe+24df78e, a third reader of the blocks the hk leaf guard covers at 24df28b / 24e11de) and calls this leaf function
// (exe+2938920) to build the bounds of that many 16-byte entries. A broken block has a huge count, so the walk runs off the heap and faults
// (exe+2938943, info 0 9086800000; 4 crashes from 4 players on 203, stack exe+24df7b1). The function only reads; on the fault it stores the bounds
// of the entries it has read so far (exe+2938963) and returns. Signature = the whole function up to that store.
static const uint8_t cg_sig_hkaabb[] = {0x66,0x0f,0x70,0x12,0xfe, 0x4c,0x8b,0xc9, 0x66,0x0f,0xdd,0x12, 0x66,0x0f,0x71,0xd2,0x01, 0x66,0x0f,0x6f,0xda,
                                        0x41,0x83,0xf8,0x01, 0x7e,0x28, 0x48,0x8d,0x4a,0x10, 0x41,0x8d,0x50,0xff, 0x66,0x0f,0x70,0x09,0xfe,
                                        0x66,0x0f,0xdd,0x09, 0x48,0x8d,0x49,0x10, 0x66,0x0f,0x71,0xd1,0x01, 0x66,0x0f,0xea,0xd1, 0x66,0x0f,0xee,0xd9,
                                        0x48,0x83,0xea,0x01, 0x75,0xe0};
// an entity update (exe+1b0d1e0) calls a virtual function of its sub-object at +0x4a8 and does not use the result.
// One frame after `corpse: slot N old body ... removed` the sub-object was freed (vtable -2: read of 0x1e at exe+1b0d231). Skip the call.
static const uint8_t cg_sig_entsub[] = {0x48,0x8b,0xb9,0xb0,0x01,0x00,0x00, 0x48,0x89,0x4d,0xe0, 0x48,0x8b,0x89,0xa8,0x04,0x00,0x00, 0x4d,0x89,0x63,0xf0,
                                        0x4d,0x89,0x73,0xe0, 0x48,0x85,0xc9, 0x74,0x06, 0x48,0x8b,0x01, 0xff,0x50,0x20};
// A corpse's Havok record read by a job after the body was freed. exe+1c912a0 reads [obj+0x10] (fault exe+1c912de,
// read of 0x43d60ba9: float data where the pointer was) and its caller exe+1c91550 reads the same field again (exe+1c9170e, re/crashes-1127
// group D, read of 0x14000000bd). Both resume at their function's own exit, the path taken when the field is null.
// The signature runs up to the je into exe+1c9152b, so the resume distance is part of what is matched.
static const uint8_t cg_sig_hkrec[] = {0x48,0x85,0xc0, 0x74,0x12, 0x48,0x83,0x78,0x10,0x00, 0x74,0x0b, 0xc5,0xfa,0x10,0x41,0x20, 0xc5,0xf8,0x2f,0xc1, 0x76,0x27,
                                       0x48,0x8b,0x41,0x18, 0x48,0x85,0xc0, 0x0f,0x84,0x2e,0x02,0x00,0x00};
static const uint8_t cg_sig_hkrec2[] = {0x48,0x8b,0x46,0x10, 0x48,0x85,0xc0, 0x0f,0x84,0xe1,0x01,0x00,0x00, 0x80,0xb8,0xbc,0x00,0x00,0x00,0x00,
                                        0x0f,0x84,0x08,0x02,0x00,0x00};
// player-jump-target-finder.cpp (exe+e17240) calls its sub-object at [this+0x160], whose vtable is gone (-0x11: read of
// -1 at exe+e17315). The function draws / probes and returns nothing: resume at its exit (exe+e17572, stack check + register restore).
static const uint8_t cg_sig_jumpfind[] = {0x41,0x8d,0x57,0x03, 0x45,0x8d,0x47,0x01, 0x48,0x8b,0xcb, 0xff,0x50,0x10, 0xc5,0xe0,0x57,0xdb, 0xc4,0xc1,0x78,0x28,0xd2,
                                          0xc4,0xe2,0x79,0x18,0xd2, 0xc5,0xe8};

// Reads of a process or component that was removed one frame earlier. Each recovery is the engine's own "nothing there" path or
// skips one virtual call whose result is not used.
// exe+1cee290: component [rcx+0x898] with no [+0x140]: the function's own exit.
static const uint8_t cg_sig_c898[] = {0x48,0x8b,0x81,0x98,0x08,0x00,0x00, 0x48,0x8b,0xf9, 0x48,0x85,0xc0, 0x0f,0x84,0x2c,0x04,0x00,0x00,
                                      0x48,0x8b,0x80,0x40,0x01,0x00,0x00, 0x80,0x78,0x44,0x00, 0x0f,0x84,0x1b,0x04,0x00,0x00};
// exe+2029c90: entry of a table by index; the caller takes 0 as "none" (2028380).
static const uint8_t cg_sig_tabent[] = {0x33,0xc0, 0x48,0x63,0xd2, 0x48,0xc1,0xe2,0x04, 0x48,0x03,0x91,0x20,0x01,0x00,0x00, 0x4c,0x8d,0x42,0xf8,
                                        0x4c,0x0f,0x44,0xc0, 0x4c,0x39,0x02, 0x48,0x0f,0x45,0x02, 0xc3};
// exe+1dfc1d3: a list of process handles; a handle of a removed process reads as null and was used anyway.
static const uint8_t cg_sig_hlist[] = {0x48,0x8b,0x43,0xf8, 0x48,0x85,0xc0, 0x74,0x1c, 0x8b,0x53,0x04, 0x85,0xd2, 0x74,0x15, 0x4c,0x8b,0x40,0x08,
                                       0x4d,0x85,0xc0, 0x74,0x0c, 0x8b,0x03, 0x49,0x03,0xc0, 0x39,0x50,0x78, 0x48,0x0f,0x44,0xc8,
                                       0x83,0xb9,0x80,0x00,0x00,0x00,0x02, 0x74,0x09, 0x48,0x8b,0x01, 0x48,0x8b,0xd5, 0xff,0x50,0x78, 0x48,0x83,0xc3,0x10};
// exe+17db931: the same with a counted list: the record counts as "not shown", next record.
static const uint8_t cg_sig_reclist[] = {0x48,0x8b,0x03, 0x49,0x8b,0xfe, 0x48,0x85,0xc0, 0x74,0x17, 0x8b,0x4b,0x08, 0x85,0xc9, 0x74,0x10, 0x48,0x8b,0x78,0x08,
                                         0x48,0x85,0xff, 0x74,0x07, 0x39,0x4f,0x20, 0x49,0x0f,0x45,0xfe, 0x48,0x8b,0x07, 0x48,0x8b,0xcf, 0xff,0x50,0x70};
// exe+1cd43c0 / 1cd43f0: "is this process of type X" of a process with no type info: no.. The two differ only in the global they
// read, so they are armed by address (tlou-ii.exe); elsewhere the bytes are not unique and the site stays unarmed.
static const uint8_t cg_sig_isproc[] = {0x48,0x8b,0x51,0x40, 0x45,0x8b,0xc1, 0x49,0xc1,0xe9,0x06, 0x41,0x83,0xe0,0x3f, 0xc4,0x22,0xbb,0xf7,0x44,0xca,0x28,
                                        0x41,0xf6,0xc0,0x01, 0x48,0x0f,0x45,0xc1, 0xc3};
// exe+14ccb85: the same test by a looked-up type bit.
static const uint8_t cg_sig_typebit[] = {0x48,0x85,0xc0, 0x74,0xf8, 0x8b,0x48,0x18, 0x8b,0xc1, 0x83,0xe1,0x3f, 0x48,0xc1,0xe8,0x06,
                                         0xc4,0xc2,0xf3,0xf7,0x44,0xc2,0x28, 0x24,0x01, 0xc3};
// exe+66a7b0: tail call of a sub-object's virtual bool; a missing sub-object is false there already.
static const uint8_t cg_sig_subbool[] = {0x48,0x8b,0x49,0x40, 0x48,0x85,0xc9, 0x74,0x07, 0x48,0x8b,0x01, 0x48,0xff,0x60,0x58, 0x32,0xc0, 0xc3};
// exe+1357750: first word of a lookup that can be null (exe+1356d60); the callers test for 0.
static const uint8_t cg_sig_look0[] = {0x48,0x83,0xec,0x28, 0xe8,0x07,0xf6,0xff,0xff, 0x48,0x8b,0x00, 0x48,0x83,0xc4,0x28, 0xc3};
// exe+e1c8d0: destructor loop over owned objects, one of them freed already: next one. Template code, armed by address only.
static const uint8_t cg_sig_dtor[] = {0x8b,0xc3, 0x48,0x03,0xc5, 0x48,0x8b,0x0c,0xc7, 0x48,0x85,0xc9, 0x74,0x0a, 0x48,0x8b,0x01, 0xba,0x01,0x00,0x00,0x00,
                                      0xff,0x10, 0xff,0xc3, 0x3b,0x1e, 0x72,0xe2};
// exe+144335c: notify of a removed listener, result not used. Template code, armed by address only.
static const uint8_t cg_sig_notify[] = {0xc6,0x40,0x14,0x01, 0x4c,0x8b,0x13, 0x4d,0x8b,0xcb, 0x44,0x8b,0x43,0x28, 0x48,0x8b,0xcb, 0x41,0xff,0x52,0x68,
                                        0x48,0x8b,0xc3, 0x48,0x83,0xc4,0x20, 0x5b, 0xc3};
// exe+15f8490: heap compaction moves an anim layer's element array (0xd0 each) and one element has no vtable (a weapon's element overwritten, see
// "weapon layer watch"): that element is skipped. A count over 64 is a
// broken array: the loop ends (cg_veh).
#define CG_LYRNODE_END 0x29
static const uint8_t cg_sig_lyrnode[] = {0x41,0x8b,0xc7, 0x4c,0x8b,0xce, 0x48,0x69,0xc8,0xd0,0x00,0x00,0x00, 0x4c,0x8b,0xc5, 0x49,0x8b,0xd6, 0x48,0x03,0x4b,0x50,
                                         0x48,0x8b,0x01, 0xff,0x50,0x50, 0x41,0xff,0xc7, 0x44,0x3b,0xbb,0x90,0x00,0x00,0x00, 0x72,0xd7};
// exe+15fe855: anim layer of a freed state (behind the "anim ring" guard): the function's own path for no layer.
static const uint8_t cg_sig_lyrplay[] = {0x48,0x8b,0x5e,0x68, 0x40,0x0f,0x97,0xc7, 0x48,0x8b,0x06, 0x48,0x8b,0xce, 0xc5,0xf8,0x77, 0xff,0x50,0x10,
                                         0xc5,0xfa,0x10,0x9e,0x9c,0x01,0x00,0x00};
// exe+1538879: engine assert "m_numDrivenInstances == oldNumDrivenInstance - 1" (FgDrawMgr::DetachInstanceFromAnimData): the mesh is not in the list
// it is taken out of. The code after the assert is the function's exit.
static const uint8_t cg_sig_fgdet[] = {0xcc, 0x48,0x85,0xdb, 0x74,0x05, 0x33,0xc9, 0xff,0xd3, 0x90, 0x48,0x8b,0x4c,0x24,0x78};

// Second crash pass over the live reports: sites with no guard in the 204 client.
// exe+20f5c4e: rope2-col.cpp TraverseBundle reads a cell index from an uninitialised stack slot when the edge search found nothing (fault
// exe+20f5c7c). Engine side, no link to our code. Resume = the function's own exit at exe+20f60b7 (stack cookie
// check, registers restored from the frame, ret); its caller does not use rax. The exit is outside the signature, so its bytes are checked too.
static const uint8_t cg_sig_rope[] = {0x0f,0xb7,0x4b,0x52, 0x48,0x63,0x44,0x24,0x64, 0x48,0xc1,0xe0,0x04, 0x48,0x03,0xc1, 0xc5,0xf8,0x10,0x7c,0x18,0x50,
                                      0xc5,0xf8,0x11,0xbd,0xc0,0x03,0x00,0x00, 0x48,0x63,0x44,0x24,0x44, 0x48,0x83,0xc0,0x05, 0x48,0xc1,0xe0,0x04,
                                      0x48,0x03,0xc1, 0xc5,0x78,0x10,0x14,0x18, 0xc5,0x78,0x11,0x95,0xd0,0x03,0x00,0x00, 0xc5,0x78,0x10,0x45,0x10,
                                      0xc5,0x78,0x10,0xa5,0xb0,0x03,0x00,0x00, 0x41,0x80,0xfb,0x03};
#define CG_ROPE_EXIT 0x469
static const uint8_t cg_rope_exit[] = {0x48,0x8b,0x8d,0xe0,0x03,0x00,0x00, 0x48,0x33,0xcc, 0xe8};   // mov rcx, [rbp+0x3e0]; xor rcx, rsp; call <cookie check>
// exe+1d16c00: leaf that marks a Targetable (the object at [obj+0x2d8]) as seen, called with a freed object one frame after our own Player
// was destroyed at the compaction point (fault exe+1d16c00). Its "not found" result is rax = 0 (exe+1d16c2e); both callers skip on 0.
static const uint8_t cg_sig_tgtmark[] = {0x48,0x8b,0x81,0xd8,0x02,0x00,0x00, 0x48,0x85,0xc0, 0x74,0x22, 0x8b,0x89,0xe0,0x02,0x00,0x00, 0x85,0xc9, 0x74,0x18,
                                         0x48,0x8b,0x40,0x08, 0x48,0x85,0xc0, 0x74,0x0f, 0x39,0x88,0x94,0x00,0x00,0x00, 0x75,0x07, 0x90,
                                         0xc6,0x40,0x32,0x01, 0x90, 0xc3, 0x33,0xc0, 0xc3};
// exe+1e62e1f: CompositeBody pre-frame-sync-end record whose owner [rec+0x68] was freed in the same frame (our puppet respawn killed a prop;
// fault exe+1e62e3c). Resume = the function's own tail (exe+1e62e77), where its jne branches go when the record needs no update.
static const uint8_t cg_sig_cbowner[] = {0x8b,0x4b,0x58, 0x8b,0xc1, 0x25,0x00,0x00,0x0c,0x00, 0x3d,0x00,0x00,0x08,0x00, 0x74,0x15, 0x85,0xff, 0x74,0x04,
                                         0x85,0xc0, 0x75,0x3f, 0x48,0x8b,0x43,0x68, 0xf6,0x80,0x78,0x03,0x00,0x00,0x10, 0x75,0x32, 0xf6,0xc1,0x04,
                                         0x75,0x1b, 0xc5,0xf8,0x57,0xc0, 0xc5,0xf8,0x2f,0x83,0x80,0x00,0x00,0x00, 0x72,0x0d, 0x33};
// exe+15fd1a7: anim layer update (fn exe+15fd140) copies the input pose into the job's output pose descriptor [job+0x178] with two memcpy calls
// (exe+15fd1ba, exe+15fd1d4). In several reports the descriptor was stale after a heap compaction move: destination and size
// were garbage, so memcpy faulted (exe+2872b0b rep movsb, exe+2872ca0 AVX path). The copy is skipped: the same result as a copy of 0 bytes; the
// code after each call does not use rax. Matched: the bytes up to the first call (rel32 left out), then the bytes after it (post) up to the second
// call, which hold the je over the second copy. The memcpy is the first call's target; its rep movsb block sits 0x20 bytes before it.
static const uint8_t cg_sig_posecopy[] = {0x49,0x8b,0x00, 0x4d,0x63,0x47,0x1c, 0x49,0x89,0x07, 0x48,0x89,0x54,0x24,0x40, 0x48,0x8b,0x53,0x08, 0xe8};
static const uint8_t cg_posecopy_post[] = {0xf6,0x86,0xb4,0x01,0x00,0x00,0x40, 0x74,0x11, 0x4d,0x63,0x47,0x20, 0x48,0x8b,0x53,0x10, 0x49,0x8b,0x4f,0x10, 0xe8};
#define CG_POSE_RET1 0x18             // return address of the first copy (exe+15fd1bf) = start of post
#define CG_POSE_RET2 0x32             // return address of the second copy (exe+15fd1d9)
static const uint8_t cg_memcpy_rep[] = {0x57, 0x56, 0x48,0x8b,0xf9, 0x48,0x8b,0xf2, 0x49,0x8b,0xc8, 0xf3,0xa4, 0x5e, 0x5f, 0xc3};   // push rdi/rsi .. rep movsb .. ret
// exe+14f5e92: PlayerLookAtIkController::UpdateIk: a joint index of the look-at table is -1 (joint not in this skeleton) and is used as an
// index (fault exe+14f5e95). Resume = its own failure exit exe+14f5f5d (al = 0, epilogue), taken already when the Player or its anim
// control is missing; the caller ignores al. The signature ends with the jb back to the loop top. Off in the -l exes (another exit there).
static const uint8_t cg_sig_lookik[] = {0x4c,0x8b,0xc0,0xc5,0xf8,0x10,0x48,0x20,0xc5,0xf8,0x10,0x40,0x10,0x8b,0xd5,0x48,0xc1,0xe2,0x05,0x48,0x8b,0x4f,0x20,0x48,0x03,0x11,0xc5,0xf8,0x11,0x0a,0xc5,0xf8,0x11,0x42,0x10,0x8b,0xd5,0x48,0x03,0xd2,0x48,0x8b,0x47,0x20,0x48,0x8b,0x48,0x10,0xc4,0xc1,0x78,0x10,0x00,0xc5,0xf8,0x11,0x04,0xd1,0x48,0x8b,0x47,0x20,0x48,0x8b,0x48,0x20,0x40,0x88,0x34,0x0b,0xff,0xc5,0x0f,0xbf,0x47,0x12,0x3b,0xe8,0x72,0x9e};
static const uint8_t cg_lookik_exit[] = {0x32,0xc0,0x4c,0x8d,0x5c,0x24,0x60,0x49,0x8b,0x5b,0x28};
// exe+cee934: the tail of a lookup (fn exe+cee910) that reads [obj+0x248] of the new Player's sub-object in the frame of our own spawn; the
// field held c000000000000000 (not set yet), so [rax+0x50b8] faulted (exe+cee928). Resume = its own "none" exit exe+cee946 (rax = 0);
// every caller tests for 0. The function's start (before the call) is checked as well: a twin at exe+cee960 has the same start.
static const uint8_t cg_sig_owner[] = {0x48,0x85,0xc0,0x74,0x0d,0x40,0x84,0xff,0x75,0x0a,0x8b,0x4b,0x78,0x39,0x48,0x28,0x74,0x02,0x33,0xc0,0x48,0x8b,0x5c,0x24,0x30,0x48,0x83,0xc4,0x20,0x5f,0xc3};
static const uint8_t cg_owner_head[] = {0x48,0x89,0x5c,0x24,0x08,0x57,0x48,0x83,0xec,0x20,0x48,0x8b,0x81,0x48,0x02,0x00,0x00,0x48,0x8b,0xd9,0x41,0x0f,0xb6,0xf8,0x48,0x8b,0x88,0xb8,0x50,0x00,0x00,0xe8};
// exe+21446b3: AiLogicControl::ResolveControlStack walks a hash chain; a node's next pointer held a string id hash one frame after a corpse
// removal (fault exe+2144590, the loop top, 0x123 before the signature). Resume = the end of that set's chain (exe+21446d5), the
// engine's own path when the chain ends. The signature holds the jne back to the loop top.
static const uint8_t cg_sig_aictl[] = {0x48,0x8b,0x36,0x48,0x85,0xf6,0x75,0x11,0x0f,0x1f,0x44,0x00,0x00,0x48,0x83,0xc7,0x08,0x48,0x8b,0x37,0x48,0x85,0xf6,0x74,0xf4,0x49,0x3b,0xf4,0x0f,0x85,0xbb,0xfe,0xff,0xff,0x48,0x8b,0x54,0x24};
static const uint8_t cg_aictl_top[] = {0x48,0x8b,0x5e,0x10,0x33,0xd2};
// exe+d9ac7c: notify of a listener object that was freed and zeroed (call [rax+0x80] faults reading 0x80, exe+d9ac90). Resume = the
// engine's own skip path exe+d9accb (the jl in the signature goes there); the function is void.
static const uint8_t cg_sig_listen[] = {0x83,0xb8,0x10,0x01,0x00,0x00,0x01,0x7c,0x46,0x48,0x8b,0x07,0x48,0x8d,0x54,0x24,0x30,0x48,0x8b,0xcf,0xff,0x90,0x80,0x00,0x00,0x00,0x48,0xb9,0x78,0xc2,0x54,0xaa,0x9b,0xe1,0x7c,0x9a,0x48,0x39,0x08,0x75,0x26,0x48,0x8b,0x8b};
static const uint8_t cg_listen_exit[] = {0x48,0x8b,0x5c,0x24,0x38,0x48,0x83,0xc4,0x20,0x5f,0xc3};
// exe+1b01fd0: getter `mov rax, [rcx+0x1b8]; ret` (the Player's AnimControl), shared by many callers. One caller (fn exe+d6d310, the update of
// the Player component at +0x30c8) called it with a garbage object in the frame of our own spawn. Returning 0 would only move the crash
// into the next call (exe+14440d0), so only that caller is handled: its return address must sit on the stack and its bytes around it must
// match; then rip = its exit (exe+d6d3c6: stack cookie check, xmm6 / rbx restored, ret); it returns nothing (void).
static const uint8_t cg_sig_acget[] = {0x48,0x8b,0x81,0xb8,0x01,0x00,0x00,0xc3,0xcc,0xcc,0xcc,0xcc,0xcc,0xcc,0xcc,0xcc};
static const uint8_t cg_accall_head[] = {0x40,0x53,0x48,0x83,0xec,0x70,0xc5,0xf8,0x29,0x74,0x24,0x60,0x48,0x8b,0x05};       // ret - 0x2b: push rbx, sub rsp 0x70, cookie load
static const uint8_t cg_accall_mid[] = {0x48,0x33,0xc4,0x48,0x89,0x44,0x24,0x50,0x48,0x8b,0x89,0x18,0x01,0x00,0x00,0xc5,0xf8,0x28,0xf1,0xe8};  // ret - 0x18 .. the call
static const uint8_t cg_accall_exit[] = {0x48,0x8b,0x4c,0x24,0x50,0x48,0x33,0xcc};       // ret + 0x8b: mov rcx, [rsp+0x50]; xor rcx, rsp
#define CG_ACCALL_EXIT 0x8b

#define CG_N 55
static const cg_site g_cg_sites[CG_N] = {
    {"relocator", 0x6c5710, cg_sig_reloc, sizeof cg_sig_reloc, {{7, 0}, {0x13, 0}}, 2, CG_SKIP, 0x16, 0x16, 0,
     "AiFullKnowledge::Relocate pool slot with a null / garbage vtable skipped (was exe+6c5723, 8 players)"},
    {"relocator sub", 0x6bc1a0, cg_sig_reloc48, sizeof cg_sig_reloc48, {{0, 0}, {8, 0}}, 2, CG_RET, 0, 0, 0,
     "relocate of a slot sub-object with a null vtable skipped (was exe+6bc1a8)"},
    {"anim ring", 0x16046a0, cg_sig_animring, sizeof cg_sig_animring, {{3, 0}, {6, 0}, {9, 0}}, 3, CG_SKIP, 0x12, 9, 0,
     "anim layer history record of a freed state object skipped (was exe+16046a6, 4 players)"},
    {"get parent", 0x1340b10, cg_sig_parent, sizeof cg_sig_parent, {{0, 0}, {0xc, 0}, {0x15, 0}}, 3, CG_RET, 0, 0, 0,
     "Process::GetParent of a freed process returns 0 (was exe+1340b1c, 2 players)"},
    {"state check", 0x1341430, cg_sig_statechk, sizeof cg_sig_statechk, {{0, 0}, {0xc, 0}, {0x14, 0}, {0x18, 0}}, 4, CG_RET, 0, 0, 0,
     "target state check with a broken state chain returns false (was exe+1341448, 2 players, at executions)"},
    {"leg ik", 0x47eca7, cg_sig_legik, sizeof cg_sig_legik, {{0, 0x28}, {7, 0}}, 2, CG_RET, 0, 0, 0,
     "leg IK component with a null vtable returns 0 (was exe+47ecae)"},
    {"joint lookup", 0x1b01be0, cg_sig_joint, sizeof cg_sig_joint, {{0, 0}}, 1, CG_RET, 0, 0, 0xffffffffULL,
     "joint lookup on a dead object returns -1 = not found (was exe+1b01be0)"},
    {"anim control", 0x1b01ff0, cg_sig_animctl, sizeof cg_sig_animctl, {{0, 0}}, 1, CG_RET, 0, 0, 0,
     "GetAnimControl on a dead object returns 0 (was exe+1b01ff0)"},
    {"composite body", 0x1b02d10, cg_sig_cbody, sizeof cg_sig_cbody, {{0, 0}}, 1, CG_RET, 0, 0, 0,
     "composite body getter on a dead object returns 0 (was exe+1b02d10)"},
    {"leg ik flag", 0x1ce9e70, cg_sig_legflag, sizeof cg_sig_legflag, {{0, 0}, {0xc, 0}, {0x13, 0}}, 3, CG_RET, 0, 0, 0,
     "leg IK flag read through a broken chain returns 0 (was exe+1ce9e83)"},
    {"layer list", 0x16061f9, cg_sig_lyrlist, sizeof cg_sig_lyrlist, {{0xb, 0}}, 1, CG_SKIP, 0x3e, 0, 0,
     "anim layer list walk of a missing object skipped (was exe+1606204, after an execution)"},
    {"layer lookup", 0x16017da, cg_sig_lyrget, sizeof cg_sig_lyrget, {{5, 0}}, 1, CG_SKIP, 0x41, 0, 0,
     "anim layer lookup of a missing object: taken as the empty result (was exe+16017df, after a layer list skip)"},
    {"layer reloc", 0x16043b2, cg_sig_lyrreloc, sizeof cg_sig_lyrreloc, {{0x17, 0}, {0x1a, 0}}, 2, CG_SKIP, 0x1d, 0x1d, 0,
     "anim layer relocate of a layer with a null / garbage vtable skipped (was exe+16043cc, 2 players)"},
    {"component 898", 0x1cee2ab, cg_sig_c898, sizeof cg_sig_c898, {{0x13, 0}, {0x1a, 0}}, 2, CG_SKIP, 0x43f, 0, 0,
     "update of a component with no data skipped (was exe+1cee2c5, 2 players)"},
    {"table entry", 0x2029c90, cg_sig_tabent, sizeof cg_sig_tabent, {{9, 0}, {0x18, 0}, {0x1b, 0}}, 3, CG_RET, 0, 0, 0,
     "table entry of a freed object reads as none (was exe+2029ca8 / 2029c99, 3 players)"},
    {"handle list", 0x1dfc1d3, cg_sig_hlist, sizeof cg_sig_hlist, {{0x25, 0}, {0x2e, 0}, {0x34, 0}}, 3, CG_SKIP, 0x37, 0x37, 0,
     "list entry of a removed process skipped (was exe+1dfc1f8, 2 players)"},
    {"record list", 0x17db931, cg_sig_reclist, sizeof cg_sig_reclist, {{0x22, 0}, {0x28, 0}}, 2, CG_SKIP, 0xcb, 0x2b, 0,
     "list record of a removed process skipped (was exe+17db953)"},
    {"process type A", 0x1cd43ce, cg_sig_isproc, sizeof cg_sig_isproc, {{0, 0}, {0xf, 0}}, 2, CG_RET, 0, 0, 0,
     "type test of a removed process answers no (was exe+1cd43dd)"},
    {"process type B", 0x1cd43fe, cg_sig_isproc, sizeof cg_sig_isproc, {{0, 0}, {0xf, 0}}, 2, CG_RET, 0, 0, 0,
     "type test of a removed process answers no (was exe+1cd440d, 2 players)"},
    {"type bit", 0x14ccb85, cg_sig_typebit, sizeof cg_sig_typebit, {{0x11, 0}}, 1, CG_RET, 0, 0, 0,
     "type bit of a removed process answers no (was exe+14ccb96, 2 players)"},
    {"sub-object bool", 0x66a7b0, cg_sig_subbool, sizeof cg_sig_subbool, {{9, 0}, {0xc, 0}}, 2, CG_RET, 0, 0, 0,
     "virtual bool of a freed sub-object is false (was exe+66a7bc)"},
    {"null lookup", 0x1357750, cg_sig_look0, sizeof cg_sig_look0, {{9, 0x28}}, 1, CG_RET, 0, 0, 0,
     "lookup without a result reads 0 (was exe+1357759, 4 players)"},
    {"owned delete", 0xe1c8d0, cg_sig_dtor, sizeof cg_sig_dtor, {{0xe, 0}, {0x16, 0}}, 2, CG_SKIP, 0x18, 0x18, 0,
     "delete of an owned object that is freed already skipped (was exe+e1c8e6)"},
    {"notify", 0x144335c, cg_sig_notify, sizeof cg_sig_notify, {{4, 0}, {0x11, 0}}, 2, CG_SKIP, 0x15, 0x15, 0,
     "notify of a freed listener skipped (was exe+144336d)"},
    {"layer element reloc", 0x15f8490, cg_sig_lyrnode, sizeof cg_sig_lyrnode, {{0x17, 0}, {0x1a, 0}}, 2, CG_SKIP, 0x1d, 0x1d, 0,
     "anim layer element with a null / garbage vtable not relocated (was exe+15f84aa, 9 players, silent)"},
    {"layer play", 0x15fe855, cg_sig_lyrplay, sizeof cg_sig_lyrplay, {{0, 0}, {8, 0}, {0x11, 0}}, 3, CG_SKIP, 0x5f, 0x14, 0,
     "anim layer of a freed state not played (was exe+15fe866, 2 players)"},
    {"fg detach assert", 0x1538879, cg_sig_fgdet, sizeof cg_sig_fgdet, {{0, 0}}, 1, CG_INT3, 0, 0, 0,
     "mesh that is not in its instance list: detach assert passed (was int3 exe+1538879, 4 players)"},
    {"photo assert", 0xa20630, cg_sig_photo, sizeof cg_sig_photo, {{0, 0}}, 1, CG_INT3, 0, 0, 0,
     "PhotoModeManager::ClosePhotomodeFromPopup assert m_inExitPopUp stepped over (was exe+a20630, Photo Mode opened from the friends page)"},
#ifdef T2R_EXE_L
#define CG_CTLBIT_RESUME 0xf0         // tlou-ii-l.exe 1d20bbb: lea rax, [rdi-1] (no blsr in the no-AVX2 build)
#else
#define CG_CTLBIT_RESUME 0xf5         // 201 1cfc801: blsr rdi, rdi = next set bit
#endif
    {"ctl bit walk", 0x1cfc70c, cg_sig_ctlbit, sizeof cg_sig_ctlbit, {{0x11, 0}}, 1, CG_SKIP, CG_CTLBIT_RESUME, 0, 0,
     "process bit walk: a slot whose handle no longer resolves (r14 = 0 / freed) skipped, next bit (was exe+1cfc71d)"},
    {"ctl array walk", 0x2132540, cg_sig_ctlarr, sizeof cg_sig_ctlarr, {{8, 0}}, 1, CG_SKIP, 0x75, 0, 0,
     "process array walk: a freed entry skipped, next entry (was exe+2132548)"},
    // ---- ----
    {"fg joint set", 0x1e6013b, cg_sig_fgjoint, sizeof cg_sig_fgjoint, {{0xd, 0}}, 1, CG_SKIP, 0xe8, 0, 0,
     "joint / mesh set routine: [obj+0x50] garbage instead of null, taken as the null branch (was exe+1e60148, pipebomb, execution victim)"},
    {"fg instance", 0x1539aaf, cg_sig_fginst, sizeof cg_sig_fginst, {{0xb, 0}}, 1, CG_SKIP, 0x41b, 0, 0,
     "PrepareInstanceForRendering: an instance whose flag word cannot be read is skipped, next instance (was exe+1539aba, 2 sightings)"},
    {"hash key walk", 0x1df8cc0, cg_sig_keywalk, sizeof cg_sig_keywalk, {{7, 0}, {0x11, 0}}, 2, CG_SKIP, 0xd9, 0x14, 0,
     "key table walk over a freed object: entry counted as no match, next entry (was exe+1df8cd1, null vtable call)"},
    {"fse flag A", 0x20d4a72, cg_sig_fseA, sizeof cg_sig_fseA, {{0xc, 0}}, 1, CG_SKIP, 0x44, 0, 0,
     "CompositeBody frame-sync-end flag store: the side array is not a pointer, skipped as when it is null (was exe+20d4a7e)"},
    {"fse flag B", 0x20d4a9c, cg_sig_fseB, sizeof cg_sig_fseB, {{0x15, 0}}, 1, CG_SKIP, 0x1a, 0, 0,
     "CompositeBody frame-sync-end flag store: the side array is not a pointer, skipped as when it is null (was exe+20d4ab1, after host handover)"},
    {"relocate member", 0x5ece95, cg_sig_relmem, sizeof cg_sig_relmem, {{0xc, 0}, {0x18, 0}}, 2, CG_SKIP, 0x3c, 0x1b, 0,
     "relocate of a member [obj+0x6b8] with a garbage vtable skipped as when it is null (was exe+5ecead, trick stab)"},
    {"ctl listener", 0x1c1109f, cg_sig_ctllis, sizeof cg_sig_ctllis, {{0xc, 0}, {0xf, 0}}, 2, CG_SKIP, 0x35, 0x12, 0,
     "listener [obj+0xf0] with a garbage vtable skipped as when it is null (was exe+1c110ab, match end)"},
    {"melee query", 0xe6bbab, cg_sig_melee, sizeof cg_sig_melee, {{5, 0}, {0xb, 0}}, 2, CG_SKIP, 0x17, 0x11, 0,
     "script query on a freed object returns false as when the lookup finds nothing (was exe+e6bbb6, melee throw)"},
    {"anim key query", 0x15fda3a, cg_sig_animkey, sizeof cg_sig_animkey, {{5, 0}, {0xd, 0}, {0x22, 0}}, 3, CG_SKIPZ, 0x33, 0x17, 0,
     "anim layer binding with a zeroed object: taken as the null result, flag = 0 (was exe+15fda47, rcx 0)"},
    {"vcall valid read", 0x129f80d, cg_sig_vread, sizeof cg_sig_vread, {{0xd, 0}, {0x10, 0}}, 2, CG_SKIPZ, 0x13, 0, 0,
     "validity check of a freed object (vtable 0 / -1) reads false, list walk goes on (was exe+129f81d, LCSF / KZCX / UYDP)"},
    // ---- ----
    {"path remove", 0x1ce237e, cg_sig_pathrm, sizeof cg_sig_pathrm, {{CG_PATHRM_READ, 0}}, 1, CG_SKIP, CG_PATHRM_EXIT, 0, 0,
     "PathfindManager::RemoveRequest of a stale handle (garbage index): nothing removed, manager lock released (was exe+1ce239e, puppet re-place)"},
    {"hk leaf bounds", 0x2938920, cg_sig_hkaabb, sizeof cg_sig_hkaabb, {{0x23, 0}, {0x28, 0}}, 2, CG_SKIP, 0x43, 0, 0,
     "Havok bounds of a broken leaf block (huge entry count): bounds of the entries read so far, walk stopped (was exe+2938943)"},
    {"entity sub vcall", 0x1b0d20f, cg_sig_entsub, sizeof cg_sig_entsub, {{0x22, 0}}, 1, CG_SKIP, 0x25, 0x25, 0,
     "entity update: virtual call on a freed sub-object (+0x4a8) skipped, result not used (was exe+1b0d231, after a corpse removal)"},
    {"hk record", 0x1c912d9, cg_sig_hkrec, sizeof cg_sig_hkrec, {{5, 0}}, 1, CG_SKIP, 0x252, 0, 0,
     "corpse Havok record pointer is not a pointer: the function's exit, as when it is null (was exe+1c912de)"},
    {"hk record caller", 0x1c91701, cg_sig_hkrec2, sizeof cg_sig_hkrec2, {{0xd, 0}}, 1, CG_SKIP, 0x1ee, 0, 0,
     "same record read again by the caller: its exit, as when it is null (was exe+1c9170e)"},
    {"jump finder", 0xe1730a, cg_sig_jumpfind, sizeof cg_sig_jumpfind, {{0xb, 0}}, 1, CG_SKIP, 0x268, 0xe, 0,
     "jump target finder's sub-object with a garbage vtable: the function's exit (was exe+e17315)"},
    {"rope traverse", 0x20f5c4e, cg_sig_rope, sizeof cg_sig_rope, {{0x10, 0}, {0x2e, 0}}, 2, CG_SKIP, CG_ROPE_EXIT, 0, 0,
     "rope collision cell index read from an unset slot: the query ends with no collision (was exe+20f5c7c)"},
    {"targetable mark", 0x1d16c00, cg_sig_tgtmark, sizeof cg_sig_tgtmark, {{0, 0}, {0x16, 0}, {0x1f, 0}, {0x28, 0}}, 4, CG_RET, 0, 0, 0,
     "targetable mark of a freed object returns 0 = not found (was exe+1d16c00)"},
    {"body record owner", 0x1e62e1f, cg_sig_cbowner, sizeof cg_sig_cbowner, {{0x1d, 0}}, 1, CG_SKIP, 0x58, 0, 0,
     "composite body record of a freed owner: no update, as for a record that needs none (was exe+1e62e3c)"},
    {"pose copy", 0x15fd1a7, cg_sig_posecopy, sizeof cg_sig_posecopy, {{0, 0}}, 0, CG_COPY, 0, 0, 0,
     "pose copy into a stale output descriptor skipped (was memcpy exe+2872b0b / 2872ca0 from exe+15fd1ba / 15fd1d4)"},
    {"look-at ik joint", 0x14f5e92, cg_sig_lookik, sizeof cg_sig_lookik, {{3, 0}}, 1, CG_SKIP, 0xcb, 0, 0,
     "look-at IK with a joint missing from the skeleton (-1): no IK this frame (was exe+14f5e95)"},
    {"owner lookup", 0xcee934, cg_sig_owner, sizeof cg_sig_owner, {{-0xc, 0}}, 1, CG_SKIP, 0x12, 0, 0,
     "lookup through a field that is not set yet answers none (was exe+cee928, own spawn)"},
    {"ai control chain", 0x21446b3, cg_sig_aictl, sizeof cg_sig_aictl, {{-0x123, 0}}, 1, CG_SKIP, 0x22, 0, 0,
     "AI control hash chain with a broken next pointer: chain ends (was exe+2144590, after a corpse removal)"},
    {"listener notify", 0xd9ac7c, cg_sig_listen, sizeof cg_sig_listen, {{0x14, 0}}, 1, CG_SKIP, 0x4f, 0, 0,
     "notify of a freed listener skipped (was exe+d9ac90)"},
    {"anim control caller", 0x1b01fd0, cg_sig_acget, sizeof cg_sig_acget, {{0, 0}}, 1, CG_CALLEE, 0, 0, 0,
     "Player component update with a garbage object: skipped at its exit (was exe+1b01fd0 from exe+d6d336, own spawn)"},
};
// bytes outside a signature that must be there too (an exit or a fault instruction the signature does not hold); else the site is not armed
typedef struct { const uint8_t *sig; int off; const uint8_t *b; int n; } cg_chk;
static const cg_chk g_cg_chk[] = {
    {cg_sig_rope, CG_ROPE_EXIT, cg_rope_exit, sizeof cg_rope_exit},
    {cg_sig_lookik, 0xcb, cg_lookik_exit, sizeof cg_lookik_exit},
    {cg_sig_owner, -0x24, cg_owner_head, sizeof cg_owner_head},
    {cg_sig_aictl, -0x123, cg_aictl_top, sizeof cg_aictl_top},
    {cg_sig_listen, 0x4f, cg_listen_exit, sizeof cg_listen_exit},
};
static uint64_t g_cg_at[CG_N];          // armed site address (0 = not armed)
static volatile LONG g_cg_n[CG_N];
static int g_cg_on;
static int g_cg_pathrm = -1;           // index of "path remove" in g_cg_sites
static int g_cg_pose = -1;             // index of "pose copy" in g_cg_sites
static uint64_t g_cg_memcpy;           // the memcpy both pose copies call (its rep movsb block is 0x20 before), 0 = pose copy not armed
static uint64_t g_cg_lock;              // the lock routine RemoveRequest calls (exe+1246fd0), 0 = second path remove case not armed

// ---- null / garbage virtual calls (null-rip crashes: rip 0, 6, 33e ... with the return address on the stack) ----
// An engine virtual call through a freed object's vtable jumped to 0 or to a garbage address. The crash is at the target, so no engine
// instruction faults; the return address on the stack names the call. For the calls below the callee's result is either not used (the
// caller reloads its registers after the call) or tested as false / 0.0 (the caller's own "nothing" path), so the guard pops the return
// address and returns rax = 0, xmm0 = 0 as if the call did nothing. Only when rip is outside every module (the target was never run).
typedef struct {
    const char *name;
    uint32_t rva;                     // 201 tlou-ii.exe address of sig[0]
    const uint8_t *sig; int siglen;
    int ret[2]; int nr;               // offsets of the guarded calls' return addresses in sig
    const char *what;
} cg_call;
static const uint8_t cg_sig_vc_662[] = {0x48,0x8b,0x01, 0x4c,0x8b,0xcf, 0x4c,0x8b,0xc6, 0x48,0x8b,0xd5, 0xff,0x50,0x38, 0x48,0x8b,0x4b,0x18, 0x48,0x85,0xc9, 0x74,0x12};
static const uint8_t cg_sig_vc_16b[] = {0x48,0x8b,0x01, 0xff,0x50,0x28, 0x48,0x8b,0x07, 0x48,0x8b,0xcf, 0xff,0x50,0x28, 0x48,0x8b,0x4f,0x50};
static const uint8_t cg_sig_vc_20e[] = {0x48,0x83,0x38,0x00, 0x75,0x46, 0x48,0x8b,0x07, 0x48,0x8b,0xcf, 0xff,0x50,0x30};
static const uint8_t cg_sig_vc_119[] = {0x48,0x8b,0x07, 0x48,0x8b,0x98,0x98,0x02,0x00,0x00, 0x48,0x8b,0x06, 0xff,0x90,0xa0,0x02,0x00,0x00,
                                        0xc5,0xf8,0x28,0xc8, 0x48,0x8b,0xcf, 0xff,0xd3};
static const uint8_t cg_sig_vc_160[] = {0x48,0x8b,0x41,0x10, 0x48,0x89,0x43,0x20, 0x48,0x8b,0x01, 0xff,0x50,0x18, 0x48,0x8b,0x4b,0x10, 0x33,0xd2,
                                        0x48,0x8b,0x01, 0xff,0x10, 0x33,0xc0};
static const uint8_t cg_sig_vc_129[] = {0x48,0x8b,0x4d,0x08, 0x48,0x85,0xc9, 0x0f,0x84,0x11,0x04,0x00,0x00, 0x48,0x8b,0x01, 0xff,0x50,0x18, 0x84,0xc0};
static const uint8_t cg_sig_vc_144[] = {0x48,0x8b,0x01, 0xff,0x50,0x08, 0xff,0xc3, 0x3b,0x5f,0x24, 0x72,0xdf};
// exe+1608ad6: compaction relocate of a puppet process component calls its child [this+0x10], which was
// freed (vtable = data). The code after the call reloads [rbx+0x10] and does not use rax: the child is not relocated.
static const uint8_t cg_sig_vc_1608[] = {0x48,0x8b,0x4b,0x10, 0x48,0x85,0xc9, 0x74,0x24, 0x48,0x8b,0x01, 0x4c,0x8b,0xc6, 0xff,0x50,0x08,
                                         0x48,0x8b,0x4b,0x10, 0x48,0x85,0xc9, 0x74,0x12, 0x48,0x3b,0xce, 0x72,0x0d, 0x48,0x3b,0xcf, 0x73,0x08,
                                         0x48,0x8d,0x04,0x29, 0x48,0x89,0x43,0x10};
#define CGV_N 8
static const cg_call g_cgv[CGV_N] = {
    {"vcall reloc ptrs", 0x662cde, cg_sig_vc_662, sizeof cg_sig_vc_662, {0xf}, 1,
     "pointer relocate of a freed sub-object skipped (was rip 0, return exe+662ced)"},
    {"vcall anim layer", 0x16b3f16, cg_sig_vc_16b, sizeof cg_sig_vc_16b, {6}, 1,
     "anim layer update of a freed child skipped (was rip 0, return exe+16b3f1c, 2 players)"},
    {"vcall state float", 0x20ec96b, cg_sig_vc_20e, sizeof cg_sig_vc_20e, {0xf}, 1,
     "float query of a freed object reads 0 = false (was rip 0, return exe+20ec97a)"},
    {"vcall body set", 0x1190806, cg_sig_vc_119, sizeof cg_sig_vc_119, {0x1c}, 1,
     "setter on a freed body skipped (was rip 0 via call rbx, return exe+1190822)"},
    {"vcall release", 0x16089b2, cg_sig_vc_160, sizeof cg_sig_vc_160, {0xe, 0x19}, 2,
     "release / destroy of a freed object skipped (was rip 6, return exe+16089c0)"},
    {"vcall valid", 0x129f80d, cg_sig_vc_129, sizeof cg_sig_vc_129, {0x13}, 1,
     "validity check of a freed object reads false, list walk goes on (was rip 33e, return exe+129f820)"},
    {"vcall listener", 0x14453c4, cg_sig_vc_144, sizeof cg_sig_vc_144, {6}, 1,
     "notify of a freed listener skipped, loop goes on (was rip 0 / 10000, return exe+14453ca, at our own respawn, 3 players)"},
    {"vcall relocate child", 0x1608ad6, cg_sig_vc_1608, sizeof cg_sig_vc_1608, {0x12}, 1,
     "relocate of a freed child skipped (was exe+1608ae5, vtable = data)"},
};
static uint64_t g_cgv_at[CGV_N];
static volatile LONG g_cgv_n[CGV_N];

static int cg_text(const uint8_t *base, const uint8_t **t0, size_t *tn) {
    const IMAGE_DOS_HEADER *d = (const IMAGE_DOS_HEADER *)base;
    const IMAGE_NT_HEADERS64 *nt = (const IMAGE_NT_HEADERS64 *)(base + d->e_lfanew);
    const IMAGE_SECTION_HEADER *s = IMAGE_FIRST_SECTION(nt);
    for (int i = 0; i < nt->FileHeader.NumberOfSections; i++)
        if (!memcmp(s[i].Name, ".text", 6)) { *t0 = base + s[i].VirtualAddress; *tn = s[i].Misc.VirtualSize; return 1; }
    return 0;
}
static const uint8_t *cg_find(const uint8_t *t0, size_t tn, const uint8_t *sig, int n) {
    const uint8_t *hit = NULL;
    for (size_t i = 0; i + (size_t)n <= tn; i++) {
        if (t0[i] != sig[0] || memcmp(t0 + i, sig, (size_t)n)) continue;
        if (hit) return (const uint8_t *)1;     // not unique
        hit = t0 + i;
    }
    return hit;
}
static void cg_install(void) {
    if (GetFileAttributesA("t2r-no-crash-guard.txt") != INVALID_FILE_ATTRIBUTES) { xlog("crash guard: off (t2r-no-crash-guard.txt)"); return; }
    const uint8_t *base = (const uint8_t *)GetModuleHandleW(NULL), *t0 = NULL; size_t tn = 0;
    if (!cg_text(base, &t0, &tn)) { xlog("crash guard: no .text section, not armed"); return; }
    int armed = 0; char miss[400]; size_t ml = 0; miss[0] = 0;
    for (int i = 0; i < CG_N; i++) {
        const cg_site *s = &g_cg_sites[i];
        const uint8_t *at = base + s->rva;
        if (!(at >= t0 && at + s->siglen <= t0 + tn && !memcmp(at, s->sig, (size_t)s->siglen))) {
            at = cg_find(t0, tn, s->sig, s->siglen);
            if (at == (const uint8_t *)1) at = NULL;
        }
        // GetParent: winmm's inline hook (WidgetFirstChild) replaces its first 7-byte instruction with a jump, so the bytes are matched from the
        // second instruction. The rest still runs in place (a tail jump from the hook's trampoline), its return address on top of the stack.
        if (!at && s->sig == cg_sig_parent) {
            at = cg_find(t0, tn, s->sig + 7, s->siglen - 7);
            if (at == (const uint8_t *)1) at = NULL;
            if (at) { at -= 7; if (at < t0 || (at[0] != 0xe9 && at[0] != 0xff)) at = NULL; }
        }
        for (size_t k = 0; at && k < sizeof g_cg_chk / sizeof g_cg_chk[0]; k++) {
            const cg_chk *x = &g_cg_chk[k];
            if (x->sig == s->sig && (at + x->off < t0 || at + x->off + x->n > t0 + tn || memcmp(at + x->off, x->b, (size_t)x->n))) at = NULL;
        }
        // pose copy: the bytes after the first call, and the call target must be the memcpy with its rep movsb block 0x20 bytes before it
        if (at && s->sig == cg_sig_posecopy) {
            const uint8_t *fn = at + CG_POSE_RET1 + *(const int32_t *)(at + sizeof cg_sig_posecopy);
            if (at + CG_POSE_RET1 + sizeof cg_posecopy_post > t0 + tn || memcmp(at + CG_POSE_RET1, cg_posecopy_post, sizeof cg_posecopy_post) ||
                at + CG_POSE_RET2 + *(const int32_t *)(at + CG_POSE_RET2 - 4) != fn ||          // the second call goes to the same memcpy
                fn - 0x20 < t0 || fn + 0x500 > t0 + tn || memcmp(fn - 0x20, cg_memcpy_rep, sizeof cg_memcpy_rep)) at = NULL;
            else { g_cg_memcpy = (uint64_t)fn; g_cg_pose = i; }
        }
        if (!at) { ml += (size_t)snprintf(miss + ml, SNLEFT(miss, ml), "%s%s", ml ? ", " : "", s->name); continue; }
        g_cg_at[i] = (uint64_t)at;
        armed++;
    }
    int varmed = 0;
    for (int i = 0; i < CGV_N; i++) {
        const cg_call *v = &g_cgv[i];
        const uint8_t *at = base + v->rva;
        if (!(at >= t0 && at + v->siglen <= t0 + tn && !memcmp(at, v->sig, (size_t)v->siglen))) {
            at = cg_find(t0, tn, v->sig, v->siglen);
            if (at == (const uint8_t *)1) at = NULL;
        }
        if (!at) { ml += (size_t)snprintf(miss + ml, SNLEFT(miss, ml), "%s%s", ml ? ", " : "", v->name); continue; }
        g_cgv_at[i] = (uint64_t)at;
        varmed++;
    }
    // path remove, the null request case: the fault is inside the shared lock routine, so it is armed only through the call in RemoveRequest
    for (int i = 0; i < CG_N; i++) if (g_cg_sites[i].sig == cg_sig_pathrm) g_cg_pathrm = i;
    if (g_cg_pathrm >= 0 && g_cg_at[g_cg_pathrm]) {
        const uint8_t *call = (const uint8_t *)g_cg_at[g_cg_pathrm] + CG_PATHRM_LOCKCALL;
        static const uint8_t lk[] = {0x48,0x8b,0xd9, 0x33,0xff, 0x48,0xbe,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x80, 0x0f,0x1f,0x00, 0x90, 0x48,0x8b,0x03};
        if (call[0] == 0xe8) {
            const uint8_t *fn = call + 5 + *(const int32_t *)(call + 1);
            if (fn >= t0 && fn + CG_LOCK_READ + 3 <= t0 + tn && !memcmp(fn + CG_LOCK_READ + 3 - sizeof lk, lk, sizeof lk)) g_cg_lock = (uint64_t)fn;
        }
        if (!g_cg_lock) ml += (size_t)snprintf(miss + ml, SNLEFT(miss, ml), "%spath remove lock", ml ? ", " : "");
    }
    g_cg_on = armed + varmed > 0;
    xlog("crash guard: %d of %d engine crash sites + %d of %d null-call sites armed (fail-soft on a freed object)%s%s",
         armed, CG_N, varmed, CGV_N, ml ? "; not found: " : "", miss);
}
// offset in sig of the memory call (`call [reg+disp]`) that returns to ret; -1 = not such a call
static int cgv_call_at(const cg_call *v, int ret) {
    const uint8_t *s = v->sig;
    if (ret >= 3 && s[ret - 3] == 0xff && (s[ret - 2] & 0xf8) == 0x50) return ret - 3;
    if (ret >= 6 && s[ret - 6] == 0xff && (s[ret - 5] & 0xf8) == 0x90) return ret - 6;
    if (ret >= 2 && s[ret - 2] == 0xff && (s[ret - 1] & 0xf8) == 0x10) return ret - 2;
    return -1;
}
static LONG CALLBACK cg_veh(EXCEPTION_POINTERS *ep) {
    if (!g_cg_on || !ep || !ep->ExceptionRecord || !ep->ContextRecord) return EXCEPTION_CONTINUE_SEARCH;
    DWORD code = ep->ExceptionRecord->ExceptionCode;
    if (code != 0xC0000005 && code != 0x80000003) return EXCEPTION_CONTINUE_SEARCH;
    CONTEXT *c = ep->ContextRecord;
    uint64_t rip = c->Rip;
    // path remove, null request: the lock routine read [null + 0x10] for RemoveRequest's second lock. Its frame is push rdi / sub rsp, 0x30
    // (rbx, rsi saved in the caller's home slots): undo it and resume at RemoveRequest's exit, where the manager lock (rdi) is released.
    if (code == 0xC0000005 && g_cg_lock && rip == g_cg_lock + CG_LOCK_READ && c->Rbx < 0x10000 && !IsBadReadPtr((void *)c->Rsp, 0x58) &&
        *(uint64_t *)(c->Rsp + 0x38) == g_cg_at[g_cg_pathrm] + CG_PATHRM_LOCKRET) {
        uint64_t sp = c->Rsp, rbx0 = c->Rbx;
        c->Rdi = *(uint64_t *)(sp + 0x30);
        c->Rbx = *(uint64_t *)(sp + 0x48);
        c->Rsi = *(uint64_t *)(sp + 0x50);
        c->Rsp = sp + 0x40;
        c->Rip = g_cg_at[g_cg_pathrm] + CG_PATHRM_EXIT;
        LONG n = InterlockedIncrement(&g_cg_n[g_cg_pathrm]);
        if (n <= 6)
            xlog("crash guard #%ld path remove: PathfindManager::RemoveRequest of a stale handle (no request): nothing removed, manager lock released (was exe+1247001, lock at %llx), "
                 "manager %llx, thread %lu, frame %llu", n, (unsigned long long)rbx0, (unsigned long long)c->Rdi, (unsigned long)GetCurrentThreadId(), (unsigned long long)g_frame);
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    // pose copy: a fault inside the memcpy the two pose copies call. The memcpy is shared by the whole game, so only a fault whose return address
    // is one of those two calls is touched. rep movsb block (fn - 0x20): push rdi, push rsi, so the return address is at [rsp + 0x10] and rsi /
    // rdi are restored from [rsp] / [rsp + 8]. Every other path pushes nothing: the return address is at [rsp]. memcpy only reads / writes
    // through rcx / rdx / r8 (scratch registers), so returning to the caller with them changed is what a finished call does.
    if (code == 0xC0000005 && g_cg_memcpy && g_cg_pose >= 0 && rip >= g_cg_memcpy - 0x20 && rip < g_cg_memcpy + 0x500) {
        uint64_t sp = c->Rsp, r1 = g_cg_at[g_cg_pose] + CG_POSE_RET1, r2 = g_cg_at[g_cg_pose] + CG_POSE_RET2, slot = 0;
        int rep = rip == g_cg_memcpy - 0x20 + 0xb;   // rep movsb
        if (rep) { if (!IsBadReadPtr((void *)sp, 0x18) && (*(uint64_t *)(sp + 0x10) == r1 || *(uint64_t *)(sp + 0x10) == r2)) slot = sp + 0x10; }
        else if (!IsBadReadPtr((void *)sp, 8) && (*(uint64_t *)sp == r1 || *(uint64_t *)sp == r2)) slot = sp;
        if (slot) {
            uint64_t dst = rep ? c->Rdi : c->Rcx, n0 = rep ? c->Rcx : c->R8, ra = *(uint64_t *)slot, r15 = c->R15;
            if (rep) { c->Rsi = *(uint64_t *)sp; c->Rdi = *(uint64_t *)(sp + 8); }
            c->Rip = ra;
            c->Rsp = slot + 8;
            LONG n = InterlockedIncrement(&g_cg_n[g_cg_pose]);
            if (n <= 6) {
                // probe: the descriptor words, so a report names what overwrote it
                uint64_t w[6] = {0};
                if (!IsBadReadPtr((void *)r15, sizeof w)) memcpy(w, (const void *)r15, sizeof w);
                xlog("crash guard #%ld pose copy: %s - copy %d at fault +%llx, dst %llx, left %llx, read %llx, descriptor %llx: %llx %llx %llx %llx %llx %llx, job %llx, thread %lu, frame %llu",
                     n, g_cg_sites[g_cg_pose].what, ra == r1 ? 1 : 2, (unsigned long long)(rip - (g_cg_memcpy - 0x20)), (unsigned long long)dst,
                     (unsigned long long)n0, (unsigned long long)ep->ExceptionRecord->ExceptionInformation[1], (unsigned long long)r15,
                     (unsigned long long)w[0], (unsigned long long)w[1], (unsigned long long)w[2], (unsigned long long)w[3], (unsigned long long)w[4],
                     (unsigned long long)w[5], (unsigned long long)c->Rsi, (unsigned long)GetCurrentThreadId(), (unsigned long long)g_frame);
            }
            return EXCEPTION_CONTINUE_EXECUTION;
        }
    }
    for (int i = 0; i < CG_N; i++) {
        uint64_t at = g_cg_at[i];
        if (!at) continue;
        const cg_site *s = &g_cg_sites[i];
        if ((s->mode == CG_INT3) != (code == 0x80000003)) continue;
        if (s->mode == CG_COPY) continue;               // handled above
        if (s->mode == CG_CALLEE) {
            // anim control caller: the getter faulted on its first instruction; only for the one caller whose bytes match around the return address
            if (rip != at || IsBadReadPtr((void *)c->Rsp, 8)) continue;
            uint64_t ra = *(uint64_t *)c->Rsp;
            const uint8_t *base = (const uint8_t *)GetModuleHandleW(NULL), *t0 = NULL; size_t tn = 0;
            if (!cg_text(base, &t0, &tn)) continue;
            const uint8_t *r = (const uint8_t *)ra;
            if (r - 0x2b < t0 || r + CG_ACCALL_EXIT + sizeof cg_accall_exit > t0 + tn) continue;
            if (memcmp(r - 0x2b, cg_accall_head, sizeof cg_accall_head) || memcmp(r - 0x18, cg_accall_mid, sizeof cg_accall_mid) ||
                r + *(const int32_t *)(r - 4) != (const uint8_t *)at || memcmp(r + CG_ACCALL_EXIT, cg_accall_exit, sizeof cg_accall_exit)) continue;
            uint64_t rcx0 = c->Rcx;
            c->Rsp += 8;
            c->Rip = ra + CG_ACCALL_EXIT;
            LONG n = InterlockedIncrement(&g_cg_n[i]);
            if (n <= 6)
                xlog("crash guard #%ld %s: %s - object %llx, caller exe+%llx, thread %lu, frame %llu", n, s->name, s->what, (unsigned long long)rcx0,
                     (unsigned long long)(ra - (uint64_t)base), (unsigned long)GetCurrentThreadId(), (unsigned long long)g_frame);
            return EXCEPTION_CONTINUE_EXECUTION;
        }
        int hit = -1, jumped = 0;
        for (int k = 0; k < s->nf; k++) if (rip == at + (uint64_t)s->f[k].off) { hit = k; break; }
        if (hit < 0 && (s->mode == CG_SKIP || s->mode == CG_SKIPZ) && s->cret && !IsBadReadPtr((void *)c->Rsp, 8) && *(uint64_t *)c->Rsp == at + (uint64_t)s->cret) {
            // the guarded call jumped to a garbage target (rip outside every module): the fault is at the target, its return address on the stack
            HMODULE m = NULL;
            if ((rip >> 47) != 0 || !GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCSTR)rip, &m)) jumped = 1;
        }
        if (hit < 0 && !jumped) continue;
        uint64_t rcx0 = c->Rcx, rax0 = c->Rax;
        if (s->mode == CG_INT3) {
            c->Rip = at + (uint64_t)s->f[hit].off + 1;
        } else if (s->mode == CG_RET) {
            uint64_t sp = c->Rsp + (uint64_t)s->f[hit].adj;
            if (IsBadReadPtr((void *)sp, 8)) return EXCEPTION_CONTINUE_SEARCH;
            c->Rip = *(uint64_t *)sp;
            c->Rsp = sp + 8;
            c->Rax = s->ret;
        } else {
            if (jumped) c->Rsp += 8;
            c->Rip = at + (uint64_t)s->resume;
            if (s->sig == cg_sig_lyrnode && (IsBadReadPtr((void *)(c->Rbx + 0x90), 4) || *(uint32_t *)(c->Rbx + 0x90) > 64)) c->Rip = at + CG_LYRNODE_END;
            if (s->mode == CG_SKIPZ) c->Rax = s->ret;
        }
        LONG n = InterlockedIncrement(&g_cg_n[i]);
        if (n <= 6)
            xlog("crash guard #%ld %s: %s - fault +%x%s, read %llx, rax %llx rcx %llx rbx %llx rsi %llx rdi %llx r12 %llx r15 %llx, thread %lu, frame %llu",
                 n, s->name, s->what, jumped ? s->cret : s->f[hit].off, jumped ? " (call jumped to garbage)" : "",
                 (unsigned long long)ep->ExceptionRecord->ExceptionInformation[1], (unsigned long long)rax0, (unsigned long long)rcx0,
                 (unsigned long long)c->Rbx, (unsigned long long)c->Rsi, (unsigned long long)c->Rdi, (unsigned long long)c->R12,
                 (unsigned long long)c->R15, (unsigned long)GetCurrentThreadId(), (unsigned long long)g_frame);
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    // the call instruction itself (or the vtable load right before it) faulted: the vtable is null / garbage, nothing was pushed yet
    if (code == 0xC0000005)
        for (int i = 0; i < CGV_N; i++) {
            uint64_t at = g_cgv_at[i];
            if (!at || rip < at || rip >= at + (uint64_t)g_cgv[i].siglen) continue;
            const cg_call *v = &g_cgv[i];
            for (int k = 0; k < v->nr; k++) {
                int call = cgv_call_at(v, v->ret[k]);
                if (call < 0 || (rip != at + (uint64_t)call && !(call >= 3 && rip == at + (uint64_t)call - 3 && !memcmp(v->sig + call - 3, "\x48\x8b\x01", 3)))) continue;
                uint64_t rcx0 = c->Rcx, rax0 = c->Rax;
                c->Rip = at + (uint64_t)v->ret[k];
                c->Rax = 0;
                memset(&c->Xmm0, 0, sizeof c->Xmm0);
                LONG n = InterlockedIncrement(&g_cgv_n[i]);
                if (n <= 6)
                    xlog("crash guard #%ld %s: %s - the call at +%x faulted (vtable %llx, read %llx), rcx %llx rbx %llx rsi %llx rdi %llx, thread %lu, frame %llu",
                         n, v->name, v->what, call, (unsigned long long)rax0, (unsigned long long)ep->ExceptionRecord->ExceptionInformation[1],
                         (unsigned long long)rcx0, (unsigned long long)c->Rbx, (unsigned long long)c->Rsi, (unsigned long long)c->Rdi,
                         (unsigned long)GetCurrentThreadId(), (unsigned long long)g_frame);
                return EXCEPTION_CONTINUE_EXECUTION;
            }
        }
    // only an execute fault (info[0] = 8) at rip itself: the call landed on 0 / garbage, no code there ran
    if (code != 0xC0000005 || ep->ExceptionRecord->NumberParameters < 2 || ep->ExceptionRecord->ExceptionInformation[0] != 8 ||
        ep->ExceptionRecord->ExceptionInformation[1] != rip || IsBadReadPtr((void *)c->Rsp, 8)) return EXCEPTION_CONTINUE_SEARCH;
    uint64_t ra = *(uint64_t *)c->Rsp;
    for (int i = 0; i < CGV_N; i++) {
        uint64_t at = g_cgv_at[i];
        if (!at) continue;
        const cg_call *v = &g_cgv[i];
        int k = 0;
        while (k < v->nr && ra != at + (uint64_t)v->ret[k]) k++;
        if (k == v->nr) continue;
        // the call's target must be outside every module (0, a small number, or garbage): then no callee code ran
        HMODULE m = NULL;
        if (rip >= 0x10000 && (rip >> 47) == 0 &&
            GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCSTR)rip, &m)) return EXCEPTION_CONTINUE_SEARCH;
        uint64_t rcx0 = c->Rcx, rax0 = c->Rax;
        c->Rip = ra;
        c->Rsp += 8;
        c->Rax = 0;
        memset(&c->Xmm0, 0, sizeof c->Xmm0);
        LONG n = InterlockedIncrement(&g_cgv_n[i]);
        if (n <= 6)
            xlog("crash guard #%ld %s: %s - call to %llx returned 0 at +%x, rax %llx rcx %llx rbx %llx rsi %llx rdi %llx, thread %lu, frame %llu",
                 n, v->name, v->what, (unsigned long long)rip, v->ret[k], (unsigned long long)rax0, (unsigned long long)rcx0,
                 (unsigned long long)c->Rbx, (unsigned long long)c->Rsi, (unsigned long long)c->Rdi,
                 (unsigned long)GetCurrentThreadId(), (unsigned long long)g_frame);
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    return EXCEPTION_CONTINUE_SEARCH;
}
static void cg_tick(void) {   // every recovery after the first 6 of a site: one summed line when the count grows
    static LONG seen[CG_N];
    for (int i = 0; i < CG_N; i++) {
        LONG now = g_cg_n[i], from = seen[i] > 6 ? seen[i] : 6;
        if (now <= from) continue;
        xlog("crash guard: %s recovered %ld more time%s (total %ld)", g_cg_sites[i].name, (long)(now - from), now - from == 1 ? "" : "s", (long)now);
        seen[i] = now;
    }
    static LONG vseen[CGV_N];
    for (int i = 0; i < CGV_N; i++) {
        LONG now = g_cgv_n[i], from = vseen[i] > 6 ? vseen[i] : 6;
        if (now <= from) continue;
        xlog("crash guard: %s recovered %ld more time%s (total %ld)", g_cgv[i].name, (long)(now - from), now - from == 1 ? "" : "s", (long)now);
        vseen[i] = now;
    }
}

// ---- Havok broad-phase leaf guard (exe+24df382 x7 players, twin exe+24e11f0 x1; re/crashes-1127/group_B.md section 1) ----
// UpdateVolatileTree (a Havok job worker) reads a leaf block's entry count from the block's first dword and walks that many 16-byte entries.
// In every crash the block's header slot held entry data (the "count" was 0x3e903cae and the like), the walk read node 0xfffffe and faulted.
// A leaf block has room for (0x200 - 0x16) / 0x10 = 30 entries at most, so a count above 30 can only be garbage. The guard treats such a block as
// empty, which is the engine's own path for a count <= 0 (jle at 24df295 / 24e11e4). Counted; the tick logs it with the block address.
// Root cause still unknown (corruption of the block header, not a stale index). Opt-out: t2r-no-hk-leaf-guard.txt.
static volatile LONG *g_hkl_cnt[2];   // per patch: [0] count of broken leaf blocks read as empty, [+8] the last such block
static int hkl_patch(uint8_t *site, const uint8_t *stub, int sn, const char *what) {
    // 6 bytes = 2 whole instructions -> jmp stub + nop. Written hot-patch style, because Havok workers may already run this code: first a
    // 2-byte `jmp $` (a thread reaching the site spins), then bytes 2..5, then the first 2 bytes (E9 + rel32 low byte). Both 2-byte stores
    // sit inside one 8-byte unit (checked), so they are atomic.
    if (((uintptr_t)site & 7) == 7) { hook_fail("hk leaf guard: %s site straddles an 8-byte unit, not patched", what); return 0; }
    DWORD old;
    if (!VirtualProtect(site, 6, PAGE_EXECUTE_READWRITE, &old)) { hook_fail("hk leaf guard: %s not writable", what); return 0; }
    FlushInstructionCache(GetCurrentProcess(), stub, (SIZE_T)sn);
    uint8_t j[6] = {0xe9, 0, 0, 0, 0, 0x90};
    *(int32_t *)(j + 1) = (int32_t)(stub - (site + 5));
    *(volatile uint16_t *)site = 0xfeeb;                                   // jmp $
    FlushInstructionCache(GetCurrentProcess(), site, 6);
    for (int i = 2; i < 6; i++) ((volatile uint8_t *)site)[i] = j[i];
    FlushInstructionCache(GetCurrentProcess(), site, 6);
    *(volatile uint16_t *)site = (uint16_t)(j[0] | (j[1] << 8));          // jmp stub
    FlushInstructionCache(GetCurrentProcess(), site, 6);
    VirtualProtect(site, 6, old, &old);
    return 1;
}
static int hkl_emit_bad(uint8_t *s, int n, uint8_t *data, uint8_t reg_rm) {
    // lock inc dword [rip+cnt] ; mov [rip+last], r14 or r10 (the block)
    s[n++] = 0xf0; s[n++] = 0xff; s[n++] = 0x05; *(int32_t *)(s + n) = (int32_t)(data - (s + n + 4)); n += 4;
    s[n++] = 0x4c; s[n++] = 0x89; s[n++] = reg_rm; *(int32_t *)(s + n) = (int32_t)((data + 8) - (s + n + 4)); n += 4;
    return n;
}
static void hkl_install(void) {
    if (GetFileAttributesA("t2r-no-hk-leaf-guard.txt") != INVALID_FILE_ATTRIBUTES) { xlog("hk leaf guard: off (t2r-no-hk-leaf-guard.txt)"); return; }
    uint8_t *base = (uint8_t *)GetModuleHandleW(NULL); const uint8_t *t0 = NULL; size_t tn = 0;
    if (!cg_text(base, &t0, &tn)) return;
    static const uint8_t s1[] = {0x49,0x63,0x36, 0x4c,0x8b,0xfe, 0x49,0x83,0xe7,0xfe, 0x0f,0x8e};        // movsxd rsi,[r14]; mov r15,rsi; and r15,-2; jle rel32
    static const uint8_t s2[] = {0x49,0x63,0x1a, 0x48,0x85,0xdb, 0x7e, 0x2e, 0x4d,0x8d,0x42,0x16};      // movsxd rbx,[r10]; test rbx,rbx; jle +2e; lea r8,[r10+0x16]
    uint8_t *a1 = base + 0x24df28b, *a2 = base + 0x24e11de;
#define HKL_IN(a, sg) ((const uint8_t *)(a) >= t0 && (const uint8_t *)(a) + sizeof sg <= t0 + tn && !memcmp((a), sg, sizeof sg))
    if (!HKL_IN(a1, s1)) { a1 = (uint8_t *)cg_find(t0, tn, s1, sizeof s1); if (a1 == (uint8_t *)1) a1 = NULL; }
    if (!HKL_IN(a2, s2)) { a2 = (uint8_t *)cg_find(t0, tn, s2, sizeof s2); if (a2 == (uint8_t *)1) a2 = NULL; }
#undef HKL_IN
    int ok = 0;
    if (a1) {   // patch movsxd rsi,[r14] + mov r15,rsi; back at a1+6 = and r15,-2 (its flags feed the jle, as before)
        uint8_t *s = alloc_near(a1, 128);
        if (!s) hook_fail("hk leaf guard: no stub memory");
        else {
            uint8_t *data = s + 96; int n = 0;
            s[n++] = 0x49; s[n++] = 0x63; s[n++] = 0x36;                               // movsxd rsi, [r14]
            s[n++] = 0x48; s[n++] = 0x83; s[n++] = 0xfe; s[n++] = 0x1e;                 // cmp rsi, 30
            s[n++] = 0x76; int jb = n++;                                                // jbe ok (a negative count is counted too; both read as empty)
            n = hkl_emit_bad(s, n, data, 0x35);                                         // (mov [rip+d], r14)
            s[n++] = 0x31; s[n++] = 0xf6;                                               // xor esi, esi
            s[jb] = (uint8_t)(n - (jb + 1));
            s[n++] = 0x4c; s[n++] = 0x8b; s[n++] = 0xfe;                                // ok: mov r15, rsi
            s[n++] = 0xe9; *(int32_t *)(s + n) = (int32_t)((a1 + 6) - (s + n + 4)); n += 4;                  // jmp back
            g_hkl_cnt[0] = (volatile LONG *)data;
            if (hkl_patch(a1, s, n, "UpdateVolatileTree")) ok++;
        }
    }
    if (a2) {   // patch movsxd rbx,[r10] + test rbx,rbx; back at a2+6 = the jle (flags from our test)
        uint8_t *s = alloc_near(a2, 128);
        if (!s) hook_fail("hk leaf guard: no stub memory");
        else {
            uint8_t *data = s + 96; int n = 0;
            s[n++] = 0x49; s[n++] = 0x63; s[n++] = 0x1a;                               // movsxd rbx, [r10]
            s[n++] = 0x48; s[n++] = 0x83; s[n++] = 0xfb; s[n++] = 0x1e;                 // cmp rbx, 30
            s[n++] = 0x76; int jb = n++;                                                // jbe ok
            n = hkl_emit_bad(s, n, data, 0x15);                                         // (mov [rip+d], r10)
            s[n++] = 0x31; s[n++] = 0xdb;                                               // xor ebx, ebx
            s[jb] = (uint8_t)(n - (jb + 1));
            s[n++] = 0x48; s[n++] = 0x85; s[n++] = 0xdb;                                // ok: test rbx, rbx
            s[n++] = 0xe9; *(int32_t *)(s + n) = (int32_t)((a2 + 6) - (s + n + 4)); n += 4;                  // jmp back (to the jle)
            g_hkl_cnt[1] = (volatile LONG *)data;
            if (hkl_patch(a2, s, n, "tree twin")) ok++;
        }
    }
    xlog("hk leaf guard: %d of 2 Havok broad-phase leaf reads guarded (a leaf count over 30 = a broken block, read as empty; was exe+24df382 / 24e11f0)", ok);
}
static void hkl_tick(void) {
    static LONG seen[2];
    for (int i = 0; i < 2; i++) {
        if (!g_hkl_cnt[i]) continue;
        LONG now = *g_hkl_cnt[i];
        if (now == seen[i]) continue;
        void *blk = *(void *volatile *)((uint8_t *)g_hkl_cnt[i] + 8);
        uint32_t w[4] = {0};
        if (blk && !IsBadReadPtr(blk, 16)) memcpy(w, blk, 16);
        xlog("hk leaf guard: %ld broken Havok leaf block%s read as empty in %s (total %ld; last block %p starts %08x %08x %08x %08x) - was the exe+%s crash",
             (long)(now - seen[i]), now - seen[i] == 1 ? "" : "s", i ? "the tree twin" : "UpdateVolatileTree", (long)now, blk, w[0], w[1], w[2], w[3], i ? "24e11f0" : "24df382");
        seen[i] = now;
    }
}
