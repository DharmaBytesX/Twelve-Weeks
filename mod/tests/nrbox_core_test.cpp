#include "net/match/nrbox-core.hpp"
#include <cstdio>
int main(){ int f=0; auto C=[&](bool ok,const char*w){std::printf("%s %s\n",ok?"ok  ":"FAIL",w);if(!ok)++f;};
 namespace c=net::match::nrbox::core;
 C(c::kSlots==12&&c::kRole[5]==1,"slots/melee role"); float a[4]={0,0,0,1},o[4]; c::QMul(a,a,o); C(o[3]==1,"qmul identity");
 C(c::FloorState(3.0f,0)==1&&c::FloorState(-3.0f,0)==2&&c::FloorState(1.0f,0)==0&&c::FloorState(1.95f,1)==1,"floor hysteresis");
 C(c::SlotKind(0)==1&&c::SlotKind(3)==4&&c::SlotKind(4)==2,"slot kind");
 if(f){std::printf("%d nrbox core FAILED\n",f);return 1;} std::puts("nrbox core: all checks passed"); return 0; }
