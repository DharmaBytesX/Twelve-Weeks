"""Reliable event channel, one per link (winmm's event channel, same wire block).

Block: [u8 ackCount][ackCount x u32 id][u8 count][count x (u32 id, u8 type, u8 sender, u8 target, u8 size, data)].
Resend every 0.1 s until acked, give up after 5 s, dedupe incoming ids (last 4096).
"""
import collections
import struct

RESEND_S = 0.1
EXPIRE_S = 5.0
MAX_PAYLOAD = 200
RECENT_CAP = 4096


class Pending:
    __slots__ = ("id", "type", "sender", "target", "data", "first", "last")

    def __init__(self, eid, etype, sender, target, data, now):
        self.id, self.type, self.sender, self.target, self.data = eid, etype, sender, target, data
        self.first, self.last = now, 0.0


class EventChannel:
    def __init__(self):
        self.reset()

    def reset(self):
        self.pending = []
        self.acks = []
        self.recent = collections.deque()
        self.recent_set = set()
        self.next_id = 1
        self.expired = 0

    def queue(self, etype, sender, target, data, now):
        data = bytes(data[:MAX_PAYLOAD])
        self.pending.append(Pending(self.next_id, etype, sender, target, data, now))
        self.next_id = (self.next_id + 1) & 0xFFFFFFFF or 1

    def due(self, now):
        """True when a write would carry something (acks or an event due for (re)send)."""
        if self.acks:
            return True
        return any(e.last <= 0 or now - e.last >= RESEND_S for e in self.pending if now - e.first <= EXPIRE_S)

    def write_block(self, now, cap=1024):
        n0 = len(self.pending)
        self.pending = [e for e in self.pending if now - e.first <= EXPIRE_S]
        self.expired += n0 - len(self.pending)
        out = bytearray()
        k = min(len(self.acks), 255)
        if 1 + k * 4 > cap:
            return b""
        out.append(k)
        for a in self.acks[:k]:
            out += struct.pack("<I", a)
        del self.acks[:k]
        if len(out) + 1 > cap:
            return bytes(out)
        cpos = len(out)
        out.append(0)
        count = 0
        for e in self.pending:
            if e.last > 0 and now - e.last < RESEND_S:
                continue
            need = 8 + len(e.data)
            if len(out) + need > cap or count >= 255:
                break
            out += struct.pack("<IBBBB", e.id, e.type, e.sender, e.target, len(e.data)) + e.data
            e.last = now
            count += 1
        out[cpos] = count
        return bytes(out)

    def read_block(self, buf):
        """Apply acks, return the NEW events [(type, sender, target, data)] (duplicates acked, not returned)."""
        out = []
        o, n = 0, len(buf)
        if o >= n:
            return out
        ackc = buf[o]; o += 1
        for _ in range(ackc):
            if o + 4 > n:
                return out
            a = struct.unpack_from("<I", buf, o)[0]; o += 4
            self.pending = [e for e in self.pending if e.id != a]
        if o >= n:
            return out
        cnt = buf[o]; o += 1
        for _ in range(cnt):
            if o + 8 > n:
                return out
            eid, et, snd, tgt, sz = struct.unpack_from("<IBBBB", buf, o); o += 8
            if o + sz > n:
                return out
            self.acks.append(eid)
            if not self._seen(eid):
                out.append((et, snd, tgt, bytes(buf[o:o + sz])))
            o += sz
        return out

    def _seen(self, eid):
        if eid in self.recent_set:
            return True
        if len(self.recent) >= RECENT_CAP:
            self.recent_set.discard(self.recent.popleft())
        self.recent.append(eid)
        self.recent_set.add(eid)
        return False
