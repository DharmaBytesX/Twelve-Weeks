#include "net/match/overtime-core.hpp"
#include <cstdio>
int main(){ int f=0; auto C=[&](bool ok,const char*w){std::printf("%s %s\n",ok?"ok  ":"FAIL",w);if(!ok)++f;};
 namespace c=net::match::overtime::core;
 C(c::kOtFloor==30.0f&&c::kOtStart==2.0f&&c::kOtMaxS==60&&c::kOtEmptyMs==5000,"constants");
 C(c::SuddenDeath(0,1)&&c::SuddenDeath(1,0)&&!c::SuddenDeath(1,1),"sudden death");
 C(c::ShouldStart(true,10,1,true,false,false),"start"); C(!c::ShouldStart(true,10,1,false,false,false),"not sd"); C(!c::ShouldStart(true,10,1,true,true,false),"interrogation"); C(!c::ShouldStart(true,10,1,true,false,true),"off");
 if(f){std::printf("%d overtime core FAILED\n",f);return 1;} std::puts("overtime core: all checks passed"); return 0; }
