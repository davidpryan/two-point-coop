#!/usr/bin/env python3
"""Builds tiny synthetic metadata files in the v31 and v27-style layouts and checks il2cpp-names.py reads both.
Proves the decoder's plumbing, not that the layouts match a real game (that needs a real file)."""
import importlib.util
import os
import struct
import sys
import tempfile

here = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location("names", os.path.join(here, "il2cpp-names.py"))
mod = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mod)


def build(layout, msize, ver):
    strings = b""
    idx = {}
    for w in ["", "TPC.Game.dll", "TPC.Game", "CourseManager", "Inner", "AddCourse", "Update", "Tick"]:
        idx[w] = len(strings)
        strings += w.encode() + b"\0"
    methods = b"".join(struct.pack("<i", idx[n]) + b"\0" * (msize - 4) for n in ["AddCourse", "Update", "Tick"])
    def td(name, ns, mstart, mcount, nstart, ncount, fields):
        vals = dict.fromkeys(layout["names"], 0)
        vals.update(name=idx[name], ns=idx[ns], methodStart=mstart, methodCount=mcount, nestedStart=nstart, nestedCount=ncount, fieldCount=fields)
        return struct.pack(layout["fmt"], *[vals[n] for n in layout["names"]])
    types = td("CourseManager", "TPC.Game", 0, 2, 0, 1, 5) + td("Inner", "", 2, 1, 0, 0, 1)
    nested = struct.pack("<i", 1)
    images = struct.pack("<iiiiiiiIii", idx["TPC.Game.dll"], 0, 0, 2, 0, 0, -1, 0, 0, 0)
    secs = {"string": strings, "methods": methods, "nestedTypes": nested, "typeDefinitions": types, "images": images}
    head = 8 + 8 * len(mod.SECTIONS)
    body = b""
    table = b""
    for n in mod.SECTIONS:
        data = secs.get(n, b"")
        table += struct.pack("<ii", head + len(body), len(data))
        body += data
    return struct.pack("<Ii", 0xFAB11BAF, ver) + table + body


ok = True
for layout, msize, ver in [(mod.TYPEDEFS[0], 36, 31), (mod.TYPEDEFS[1], 32, 27)]:
    d = tempfile.mkdtemp()
    p, o = os.path.join(d, "m.dat"), os.path.join(d, "o.tsv")
    open(p, "wb").write(build(layout, msize, ver))
    mod.main(p, o)
    lines = open(o, encoding="utf8").read().splitlines()
    want = ["TPC.Game.dll\tTPC.Game.CourseManager\t5\tAddCourse Update", "TPC.Game.dll\tTPC.Game.CourseManager/Inner\t1\tTick"]
    good = lines == want
    ok &= good
    print(("ok   " if good else "FAIL ") + "[il2cpp-names] v%d %s: %r" % (ver, layout["label"], lines))
print("IL2CPP-NAMES PASSED" if ok else "IL2CPP-NAMES FAILED")
sys.exit(0 if ok else 1)
