#include "net/match/medkits-core.hpp"
#include <cstdio>
int main(){ int f=0; auto C=[&](bool ok,const char*w){std::printf("%s %s\n",ok?"ok  ":"FAIL",w);if(!ok)++f;};
 namespace c=net::match::medkits::core;
 C(c::kMsgMedkit==0x67,"MSG_MEDKIT"); C(c::kMkUp==0.005f,"surface +0.5cm");
 C(c::Mix(1)!=c::Mix(2),"mix"); C(c::DelayMs(0,0)==c::DelayMs(0,0),"delay pure");
 C(c::kMkMinS==180&&c::kMkSpanS==61,"respawn 180..240");
 if(f){std::printf("%d medkits core FAILED\n",f);return 1;} std::puts("medkits core: all checks passed"); return 0; }
