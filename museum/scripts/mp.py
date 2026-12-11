# Minimal MessagePack reader/writer for Two Point Museum's localpreferences.json (it is MessagePack, not JSON).
# Round-trips the game's file byte for byte (checked on the PC, build 12.1.249096). Used by make-low-prefs.py.
import struct, sys, json

class F32(float): pass

def dec(b, i):
    t = b[i]
    if t <= 0x7f: return t, i+1
    if 0x80 <= t <= 0x8f: return dmap(b, i+1, t & 0x0f)
    if 0x90 <= t <= 0x9f: return darr(b, i+1, t & 0x0f)
    if 0xa0 <= t <= 0xbf: n = t & 0x1f; return b[i+1:i+1+n].decode('utf8'), i+1+n
    if t >= 0xe0: return t - 0x100, i+1
    if t == 0xc0: return None, i+1
    if t == 0xc2: return False, i+1
    if t == 0xc3: return True, i+1
    if t == 0xca: return F32(struct.unpack('>f', b[i+1:i+5])[0]), i+5
    if t == 0xcb: return struct.unpack('>d', b[i+1:i+9])[0], i+9
    if t == 0xcc: return ('u8', b[i+1]), i+2
    if t == 0xcd: return ('u16', struct.unpack('>H', b[i+1:i+3])[0]), i+3
    if t == 0xce: return ('u32', struct.unpack('>I', b[i+1:i+5])[0]), i+5
    if t == 0xd0: return ('i8', struct.unpack('>b', b[i+1:i+2])[0]), i+2
    if t == 0xd1: return ('i16', struct.unpack('>h', b[i+1:i+3])[0]), i+3
    if t == 0xd2: return ('i32', struct.unpack('>i', b[i+1:i+5])[0]), i+5
    if t == 0xd9: n = b[i+1]; return b[i+2:i+2+n].decode('utf8'), i+2+n
    if t == 0xda: n = struct.unpack('>H', b[i+1:i+3])[0]; return b[i+3:i+3+n].decode('utf8'), i+3+n
    if t == 0xdc: n = struct.unpack('>H', b[i+1:i+3])[0]; return darr(b, i+3, n)
    if t == 0xde: n = struct.unpack('>H', b[i+1:i+3])[0]; return dmap(b, i+3, n)
    raise ValueError('type %x at %d' % (t, i))

def dmap(b, i, n):
    d = {}
    for _ in range(n):
        k, i = dec(b, i); v, i = dec(b, i); d[k] = v
    return d, i

def darr(b, i, n):
    a = []
    for _ in range(n):
        v, i = dec(b, i); a.append(v)
    return a, i

def enc(v):
    if v is None: return b'\xc0'
    if v is True: return b'\xc3'
    if v is False: return b'\xc2'
    if isinstance(v, F32): return b'\xca' + struct.pack('>f', v)
    if isinstance(v, float): return b'\xcb' + struct.pack('>d', v)
    if isinstance(v, tuple):
        k, x = v
        fm = {'u8': '>B', 'u16': '>H', 'u32': '>I', 'i8': '>b', 'i16': '>h', 'i32': '>i'}[k]
        tag = {'u8': 0xcc, 'u16': 0xcd, 'u32': 0xce, 'i8': 0xd0, 'i16': 0xd1, 'i32': 0xd2}[k]
        return bytes([tag]) + struct.pack(fm, x)
    if isinstance(v, int):
        if 0 <= v <= 0x7f: return bytes([v])
        if -32 <= v < 0: return bytes([v + 0x100])
        raise ValueError(v)
    if isinstance(v, str):
        e = v.encode('utf8'); n = len(e)
        if n <= 31: return bytes([0xa0 | n]) + e
        if n <= 255: return b'\xd9' + bytes([n]) + e
        return b'\xda' + struct.pack('>H', n) + e
    if isinstance(v, list):
        n = len(v); h = bytes([0x90 | n]) if n <= 15 else b'\xdc' + struct.pack('>H', n)
        return h + b''.join(enc(x) for x in v)
    if isinstance(v, dict):
        n = len(v); h = bytes([0x80 | n]) if n <= 15 else b'\xde' + struct.pack('>H', n)
        return h + b''.join(enc(k) + enc(x) for k, x in v.items())
    raise ValueError(type(v))

def load(path):
    b = open(path, 'rb').read()
    objs, i = [], 0
    while i < len(b):
        v, i = dec(b, i); objs.append(v)
    return b, objs

if __name__ == '__main__':
    b, objs = load(sys.argv[1])
    print('objects:', len(objs))
    print('roundtrip identical:', b''.join(enc(o) for o in objs) == b)
    for o in objs:
        print(json.dumps(o, default=str, indent=1)[:4000])
