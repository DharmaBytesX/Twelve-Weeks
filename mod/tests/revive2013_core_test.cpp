#include "net/match/revive2013-core.hpp"
#include <cstdio>
int main(){int f=0;auto C=[&](bool ok,const char*w){std::printf("%s %s\n",ok?"ok  ":"FAIL",w);if(!ok)++f;};namespace c=net::match::revive2013::core;
C(c::kMaxSpd==1.6f&&c::kSkipSpd==1.3f&&c::kTailMs==800.0f&&c::kReviveSeconds==5.0f,"constants");
C(c::Spd(1000,1000)==1.0f&&c::Spd(2000,1000)==1.6f&&c::Spd(500,1000)==1.0f,"spd"); c::Fin fin=c::Finish(1000,500,300,0.1f);C(fin.speed<=c::kMaxSpd&&fin.blend>=0.30f,"finish skip");
if(f){std::printf("%d revive2013 core FAILED\n",f);return 1;}std::puts("revive2013 core: all checks passed");return 0;}
