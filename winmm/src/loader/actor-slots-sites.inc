// written by tools/winmm_abi/actor_slots_sites.py from the four game exes. Do not edit by hand.
constexpr uint32_t kActorsStock = 512, kActors = 768;
constexpr Kind kKinds[] = {   // stock constant, new constant, bytes
	{ 0x200, 0x300, 4 },
	{ 0x418, 0xFFFFCF00, 4 },
	{ 0xC20, 0x1230, 2 },
	{ 0xC2A, 0x123A, 2 },
	{ 0x1000, 0x1840, 4 },
	{ 0x1418, 0xFFFFE740, 4 },
	{ 0x6100, 0x9180, 4 },
	{ 0x6150, 0x91D0, 4 },
};
constexpr Site kSitesSteam[] = {   // 14 sites: RVA of the constant, kind
	{ 0x1FF2049, 6 }, { 0x1FF2552, 0 }, { 0x1FF25A5, 0 }, { 0x1FF2616, 5 }, { 0x1FF2649, 0 }, { 0x1FF269C, 0 },
	{ 0x1FF270D, 5 }, { 0x1FF2730, 1 }, { 0x1FF3227, 1 }, { 0x1FF3233, 4 }, { 0x1FF370B, 7 }, { 0x1FF3712, 6 },
	{ 0x347C32A, 3 }, { 0x347C32E, 2 },
};
constexpr Site kSitesL[] = {   // 14 sites: RVA of the constant, kind
	{ 0x20211F9, 6 }, { 0x2021702, 0 }, { 0x2021755, 0 }, { 0x20217C6, 5 }, { 0x20217F9, 0 }, { 0x202184C, 0 },
	{ 0x20218BD, 5 }, { 0x20218E0, 1 }, { 0x20223D6, 1 }, { 0x20223E3, 4 }, { 0x20228BB, 7 }, { 0x20228C2, 6 },
	{ 0x34B3F3E, 3 }, { 0x34B3F42, 2 },
};
constexpr Site kSitesEpic[] = {   // 14 sites: RVA of the constant, kind
	{ 0x1FF2BF9, 6 }, { 0x1FF3102, 0 }, { 0x1FF3155, 0 }, { 0x1FF31C6, 5 }, { 0x1FF31F9, 0 }, { 0x1FF324C, 0 },
	{ 0x1FF32BD, 5 }, { 0x1FF32E0, 1 }, { 0x1FF3DD7, 1 }, { 0x1FF3DE3, 4 }, { 0x1FF42BB, 7 }, { 0x1FF42C2, 6 },
	{ 0x347D47E, 3 }, { 0x347D482, 2 },
};
constexpr Site kSitesEpicL[] = {   // 14 sites: RVA of the constant, kind
	{ 0x2021DA9, 6 }, { 0x20222B2, 0 }, { 0x2022305, 0 }, { 0x2022376, 5 }, { 0x20223A9, 0 }, { 0x20223FC, 0 },
	{ 0x202246D, 5 }, { 0x2022490, 1 }, { 0x2022F86, 1 }, { 0x2022F93, 4 }, { 0x202346B, 7 }, { 0x2023472, 6 },
	{ 0x34B509A, 3 }, { 0x34B509E, 2 },
};
