#include "net/ui/modepick-core.hpp"
#include <cstdio>
int main(){ int f=0; auto C=[&](bool ok,const char*w){std::printf("%s %s\n",ok?"ok  ":"FAIL",w);if(!ok)++f;};
 namespace c=net::ui::modepick::core;
 c::Reply r; c::ParseReply("q0=1 q1=2 mode=1 forced=1 any=1 qa=3 mm=0",r);
 C(r.have&&r.q[0]==1&&r.q[1]==2&&r.mode==1&&r.forced==1&&r.any==1&&r.qa==3&&r.mm==0,"parse 0xBD");
 C(c::kMkOp==0xBC&&c::kMkRep==0xBD&&c::kMkAny==255&&c::kMkN==4&&c::kMkPriv==3,"op/rows");
 C(c::kModeN==2&&std::strcmp(c::kModes[0].label,"SUPPLY RAID")==0&&std::strcmp(c::kModes[1].label,"INTERROGATION")==0,"modes");
 C(c::EaseOut(0)==0&&c::EaseOut(1)==1,"ease");
 if(f){std::printf("%d modepick core FAILED\n",f);return 1;} std::puts("modepick core: all checks passed"); return 0; }
