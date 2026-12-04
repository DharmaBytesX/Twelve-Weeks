#include "net/ui/privlobby-core.hpp"
#include <cstring>
#include <cstdio>
int main(){int f=0;auto C=[&](bool ok,const char*w){std::printf("%s %s\n",ok?"ok  ":"FAIL",w);if(!ok)++f;};namespace c=net::ui::privlobby::core;
C(c::kOp==0xF8&&c::kRep==0xF9&&c::kVer==1&&c::kNMem==8&&c::kCodeLen==5,"wire"); C(c::kRuleN==17&&c::kRules[c::kParts].def==100&&c::kRules[c::kLives].def==20,"rules");
c::State s; c::ParseState("ok=1 in=1 own=1 me=2 st=1 go=3 n=2 map=-1 pool=ff parts=150 p0=Joel t0=0 h1=1",s);
C(s.ok==1&&s.in==1&&s.own==1&&s.me==2&&s.st==1&&s.go==3&&s.n==2&&s.map==c::kMapVote&&s.pool==0xff&&s.r[c::kParts]==150&&std::strcmp(s.nm[0],"Joel")==0&&s.tm[0]==0&&s.host[1]==1,"parse state");
C(c::Step(c::kParts,100,1)==150&&c::Step(c::kParts,500,1)==50,"step wrap");
if(f){std::printf("%d privlobby core FAILED\n",f);return 1;}std::puts("privlobby core: all checks passed");return 0;}
