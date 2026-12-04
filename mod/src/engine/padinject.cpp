#include "padinject.hpp"
#include "engine/script.hpp"
#include "sid/sid.hpp"
#include <cstring>
#include <cstdio>
#include <windows.h>
namespace engine::padinject {
namespace { struct Slot{uint64_t until=0; bool on=false; char cmd[32]{};} g[8]; }
bool Press(const char* command,uint64_t ms){ return PressHeld(command,ms); }
bool PressHeld(const char* command,uint64_t ms){ if(!command)return false; for(auto&s:g)if(!s.on){s.on=true;s.until=::GetTickCount64()+ms;std::snprintf(s.cmd,sizeof s.cmd,"%s",command);return true;} return false; }
bool Active(const char* command){ if(!command)return false; if(DC::JOYPAD_COMMAND_ACTIVE(SID(command)))return true; uint64_t now=::GetTickCount64(); for(auto&s:g)if(s.on&&!std::strcmp(s.cmd,command))return now<s.until; return false; }
void Tick(uint64_t now){ for(auto&s:g)if(s.on&&now>=s.until)s.on=false; }
void Reset(){ for(auto&s:g)s=Slot{}; }
}
