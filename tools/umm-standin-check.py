#!/usr/bin/env python3
"""Checks that the Mac stand-in for UnityModManager (mac/src/UnityModManager.cs) still offers what the mod uses.

TwoPointCoop.dll is compiled against tools/UnityModManagerRef.cs (the real UMM's signatures) and the same file runs on the
Mac against mac/src/UnityModManager.cs. A public member that the reference has, that the stand-in lacks or declares
differently, and whose name appears in src/Mod, would fail only on a Mac at run time (MissingMethod/FieldException).
CI never builds the mod against the stand-in (that needs the game's DLLs), so this compares the two declarations.

  python3 tools/umm-standin-check.py [--root DIR]      exit 0: ok, 1: a used member is missing or different
"""
import argparse
import os
import re
import sys

MODIFIERS = {"public", "private", "protected", "internal", "static", "readonly", "virtual", "override", "sealed",
             "abstract", "const", "new", "extern", "unsafe", "volatile", "partial"}
TYPE_KEYWORDS = {"class", "struct", "interface", "enum", "namespace"}


def strip(src):
    """Removes comments, string and char literals and attributes, keeping the code's shape."""
    src = re.sub(r"//[^\n]*", "", src)
    src = re.sub(r"/\*.*?\*/", "", src, flags=re.S)
    src = re.sub(r'@?"(?:\\.|[^"\\])*"', '""', src)
    src = re.sub(r"'(?:\\.|[^'\\])'", "''", src)
    src = re.sub(r"\[\s*[A-Za-z_][\w.]*(?:\([^\]]*\))?\s*\]", " ", src)   # [AttributeUsage(...)]
    return src


def norm(text):
    return re.sub(r"\s+", "", text)


def split_top(text, sep=","):
    """Splits on sep outside <> and ()."""
    out, depth, cur = [], 0, ""
    for ch in text:
        if ch in "<(":
            depth += 1
        elif ch in ">)":
            depth -= 1
        if ch == sep and depth == 0:
            out.append(cur)
            cur = ""
        else:
            cur += ch
    if cur.strip():
        out.append(cur)
    return out


def members(path):
    """{(container, kind, name, static, signature)} for every public member and type in a C# file."""
    src = strip(open(path, encoding="utf-8-sig").read())
    found = set()
    stack = []          # one entry per open brace: a type name, or None for a body/accessor block
    stmt = ""

    def visible():
        return all(s is not None for s in stack) and stack

    def handle(text, opens_block):
        """Records a declaration (a statement before ; or {). Returns the type name it opens, if any."""
        text = text.strip()
        words = re.findall(r"[A-Za-z_]\w*", text.split("(")[0].split("=")[0])
        kw = next((w for w in words if w in TYPE_KEYWORDS), None)
        if kw:
            name = words[words.index(kw) + 1] if words.index(kw) + 1 < len(words) else "?"
            if kw != "namespace" and "public" in words and visible():
                found.add((".".join(stack), "type:" + kw, name, False, ""))
            return name if kw != "namespace" else ""
        if not visible() or "public" not in words or stack and stack[-1] == "":
            return None
        container = ".".join(s for s in stack if s)
        static = "static" in words or "const" in words
        decl = text.split("=")[0] if "(" not in text.split("=")[0] else text
        m = re.match(r"(.*?)\b([A-Za-z_]\w*)\s*\((.*)\)\s*$", decl, flags=re.S)
        if m:                                           # method or constructor
            head, name, params = m.groups()
            typ = norm(" ".join(t for t in re.findall(r"[\w.<>,\[\]?]+", head) if t not in MODIFIERS))
            if typ == "":                               # constructor: the stand-in may add its own
                return None
            ptypes = []
            for p in split_top(params):
                p = re.sub(r"=.*$", "", p).strip()
                p = re.sub(r"\b(ref|out|in|params|this)\b", "", p).strip()
                ptypes.append(norm(p.rsplit(None, 1)[0]) if " " in p else norm(p))
            found.add((container, "method", name, static, typ + "(" + ",".join(ptypes) + ")"))
            return None
        body = [t for t in re.split(r"\s+", decl.strip()) if t]
        body = [t for t in body if t not in MODIFIERS]
        if len(body) < 2:
            return None
        rest = " ".join(body)
        # "Type a, b" declares several fields; a property is a single name followed by { get; ... }.
        mm = re.match(r"(.+?)\s+([A-Za-z_]\w*(?:\s*,\s*[A-Za-z_]\w*)*)$", rest)
        if not mm:
            return None
        typ, names = norm(mm.group(1)), [n.strip() for n in mm.group(2).split(",")]
        kind = "property" if opens_block else "field"
        for n in names:
            found.add((container, kind, n, static, typ))
        return None

    i = 0
    while i < len(src):
        ch = src[i]
        if ch == "{":
            name = handle(stmt, True)
            stack.append(name if name is not None else None)
            stmt = ""
        elif ch == "}":
            if stack:
                stack.pop()
            stmt = ""
        elif ch == ";":
            # a field initialiser with braces (new List<T>()) is fine; ; ends the declaration
            handle(stmt, False)
            stmt = ""
        else:
            stmt += ch
        i += 1
    # namespace entries are "" in the stack; drop them from container names
    return {(".".join(p for p in c.split(".") if p), k, n, s, sig) for (c, k, n, s, sig) in found}


def used_names(mod_dir):
    words = set()
    for d, _, files in os.walk(mod_dir):
        for f in files:
            if f.endswith(".cs"):
                words |= set(re.findall(r"[A-Za-z_]\w*", strip(open(os.path.join(d, f), encoding="utf-8-sig").read())))
    return words


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
    a = ap.parse_args()
    ref = members(os.path.join(a.root, "tools", "UnityModManagerRef.cs"))
    mac = members(os.path.join(a.root, "mac", "src", "UnityModManager.cs"))
    used = used_names(os.path.join(a.root, "src", "Mod"))
    if not ref or not mac:
        print("umm-standin-check: could not read the declarations (ref %d, stand-in %d members)" % (len(ref), len(mac)))
        return 1
    missing = sorted(m for m in ref - mac if m[2] in used)
    unused = sorted(m for m in ref - mac if m[2] not in used)
    for c, k, n, s, sig in missing:
        near = [x for x in mac if x[0] == c and x[2] == n]
        how = "declared differently in the stand-in: %s" % ", ".join("%s %s%s" % (x[1], "static " if x[3] else "", x[4]) for x in near) if near else "missing from the stand-in"
        print("umm-standin-check: FAIL %s.%s (%s %s%s, used in src/Mod) is %s" % (c, n, k, "static " if s else "", sig, how))
    for c, k, n, s, sig in unused:
        print("umm-standin-check: note %s.%s (%s) is only in the reference; src/Mod does not use it" % (c, n, k))
    if missing:
        print("umm-standin-check: add these to mac/src/UnityModManager.cs with the same signature as tools/UnityModManagerRef.cs")
        return 1
    print("umm-standin-check: ok (%d reference members, all used ones in the Mac stand-in)" % len(ref))
    return 0


if __name__ == "__main__":
    sys.exit(main())
