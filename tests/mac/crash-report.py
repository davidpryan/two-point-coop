"""Prints the useful part of a macOS .ips crash report: crash-report.py <file>"""
import json, sys

r = json.loads(open(sys.argv[1]).read().split("\n", 1)[1])
print(r.get("exception"), r.get("termination"), r.get("vmRegionInfo", ""))
images = r["usedImages"]
for i, t in enumerate(r["threads"]):
    hit = t.get("triggered")
    print("thread", i, t.get("name", ""), "CRASHED" if hit else "")
    for f in t["frames"][:30 if hit else 4]:
        im = images[f["imageIndex"]]
        print("  %x %s %s+%s" % (im.get("base", 0) + f["imageOffset"], im.get("name", "?"), f.get("symbol", ""), f.get("symbolLocation", f["imageOffset"])))
    if hit:
        print({k: hex(v["value"]) for k, v in t.get("threadState", {}).items() if isinstance(v, dict) and "value" in v})
