#!/usr/bin/env python3
"""Lints the Museum autotest scenarios (museum/tests/scenarios/*.txt) before a PC run, so a typo costs seconds here instead of
a 30-minute run on the two game copies. Run from anywhere: python3 museum/scripts/scenario_lint.py [--strict] [name|file ...]
Exit code 1 when there is an error (--strict: or a warning). Stdlib only, no game files or .NET needed (CI runs it).

Every list it checks against is read from the C# source each run, so it never drifts from the bot:
  verbs            Steps.cs `Verbs` set (and each one has a case in Steps.Run, or is handled by Bot)
  act <name>       ActionKind names registered with ActionRegistry.On(ActionKind.X) and ops registered with OnOp("x")
                   (museum/src); the same rule as Steps.Act: a name starting upper-case that parses as an ActionKind is
                   that kind, anything else is a GameSpecific op
  force/exped/draw the case labels of Steps.Force / GapSteps.Exped / GapSteps.Draw; room-plan: the modes RoomPlanStep tests
  wait-until       the WaitUntil case labels (else a digest key, then <op> <number>); expect/wait-until ops: Steps.Compare
  $placeholders    the names and prefixes Steps.Resolve tests
  fuzz actions=    Fuzz.All
  key=value        every key some step reads with Opt("k")/OptNum("k") (one set for all verbs; act passes its keys on)
Bot rules mirrored from Bot.Parse/Expand/Section: '#' starts a comment (even inside quotes), [filter] prefixes, include
(target exists, the requested section exists, no role filter, nesting up to 4), barriers renamed <tag>/<name> (a repeated
tag gets #2). Each scenario is expanded as its own run; per role (host = A, client = B, plus any client a filter names) the
barrier sequence up to that role's quit must be the same for the host and every client, or one copy waits forever.
Steps after a role's quit never run. Silence a known false positive in ALLOW below, with the reason."""
import os, re, sys, glob

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SRC = os.path.join(ROOT, "museum", "src")
TESTING = os.path.join(SRC, "Testing")
SCEN = os.path.join(ROOT, "museum", "tests", "scenarios")
CONTRACT = os.path.join(ROOT, "src", "Core", "Coop", "Contract.cs")
MAX_DEPTH = 4   # Bot.Expand: "if (depth >= 4) ... nested too deep"

# Known false positives: (scenario file, code, substring of the message) -> why it is fine. Keep entries narrow.
ALLOW = {
}

# Verbs whose key=value tokens are not options: act passes them on as action args; log prints them.
FREE_OPTS = {"act", "log", "expect-toast"}
BOT_OPTS = {"timeout", "critical"}   # read by Bot for every step


# ---------------------------------------------------------------- C# source facts

def read(p):
    with open(p, encoding="utf-8-sig") as f:
        return f.read()


def body_of(src, signature_re):
    """The text between the braces of the first method whose header matches signature_re (strings and comments skipped)."""
    m = re.search(signature_re, src)
    if not m:
        return None
    i = src.index("{", m.end())
    depth, j, n = 0, i, len(src)
    while j < n:
        c = src[j]
        if c == '"':
            verbatim = j > 0 and src[j - 1] == "@"
            j += 1
            while j < n:
                if verbatim and src[j] == '"' and j + 1 < n and src[j + 1] == '"':
                    j += 2; continue
                if not verbatim and src[j] == "\\":
                    j += 2; continue
                if src[j] == '"':
                    break
                j += 1
        elif c == "'":
            j += 1
            while j < n and src[j] != "'":
                j += 2 if src[j] == "\\" else 1
        elif src.startswith("//", j):
            j = src.find("\n", j)
            if j < 0:
                break
        elif src.startswith("/*", j):
            j = src.find("*/", j) + 1
        elif c == "{":
            depth += 1
        elif c == "}":
            depth -= 1
            if depth == 0:
                return src[i + 1:j]
        j += 1
    return None


def cases(body):
    return set(re.findall(r'case\s+"([^"]*)"\s*:', body or ""))


class Facts:
    def __init__(self):
        steps = read(os.path.join(TESTING, "Steps.cs"))
        gaps = read(os.path.join(TESTING, "GapSteps.cs"))
        fuzz = read(os.path.join(TESTING, "Fuzz.cs"))
        self.problems = []   # drift in the C# itself (the linter's assumptions no longer hold)

        m = re.search(r"HashSet<string>\s+Verbs\s*=\s*new\s+HashSet<string>\s*\{(.*?)\};", steps, re.S)
        if not m:
            raise SystemExit("scenario_lint: cannot find the Verbs set in Steps.cs")
        self.verbs = set(re.findall(r'"([^"]+)"', re.sub(r"//[^\n]*", "", m.group(1))))
        run = body_of(steps, r"public\s+static\s+StepResult\s+Run\s*\(")
        dispatched = cases(run) | {"hold", "include", "section"}   # hold: Bot.Hold; include/section: Bot.Expand
        for v in sorted(self.verbs - dispatched):
            self.problems.append("Steps.Verbs has '%s' but Steps.Run has no case for it" % v)

        def must(name, s):
            if not s:
                self.problems.append("cannot read %s from the source; its check is off" % name)
            return s or set()

        self.force = must("Steps.Force cases", cases(body_of(steps, r"static\s+StepResult\s+Force\s*\(")))
        self.exped = must("GapSteps.Exped cases", cases(body_of(gaps, r"static\s+StepResult\s+Exped\s*\(")))
        self.draw = must("GapSteps.Draw cases", cases(body_of(gaps, r"static\s+StepResult\s+Draw\s*\(")))
        self.wait_until = must("Steps.WaitUntil cases", cases(body_of(steps, r"static\s+StepResult\s+WaitUntil\s*\(")))
        self.ops = must("Steps.Compare cases", cases(body_of(steps, r"static\s+bool\s+Compare\s*\(")))
        self.room_plan = must("RoomPlanStep modes", set(re.findall(r'mode\s*==\s*"([^"]+)"',
                                                                  body_of(steps, r"static\s+StepResult\s+RoomPlanStep\s*\(") or "")))
        res = body_of(steps, r"static\s+string\s+Resolve\s*\(\s*string\s+v\s*\)") or ""
        self.res_exact = must("Resolve names", set(re.findall(r'v\s*==\s*"(\$[^"]*)"', res)))
        self.res_prefix = must("Resolve prefixes", set(re.findall(r'v\.StartsWith\(\s*"(\$[^"]+)"', res)))
        m = re.search(r"string\[\]\s+All\s*=\s*\{(.*?)\};", fuzz, re.S)
        self.fuzz = must("Fuzz.All", set(re.findall(r'"([^"]+)"', m.group(1))) if m else set())

        allsrc = ""
        for p in glob.glob(os.path.join(SRC, "**", "*.cs"), recursive=True):
            allsrc += read(p) + "\n"
        self.opt_keys = set(re.findall(r'\bOpt(?:Num)?\(\s*"([^"]+)"', allsrc)) | BOT_OPTS
        self.reg_kinds = set(re.findall(r"ActionRegistry\.On\(\s*ActionKind\.(\w+)", allsrc))
        self.reg_ops = set(re.findall(r'ActionRegistry\.OnOp\(\s*"([^"]+)"', allsrc))
        m = re.search(r"enum\s+ActionKind\s*\{(.*?)\}", re.sub(r"//[^\n]*", "", read(CONTRACT)), re.S)
        self.kinds = [k.strip().split("=")[0].strip() for k in m.group(1).split(",") if k.strip()] if m else []
        if not self.kinds:
            self.problems.append("cannot read enum ActionKind from src/Core/Coop/Contract.cs")
        if not self.reg_ops or not self.reg_kinds:
            self.problems.append("no ActionRegistry.On/OnOp registrations found; the act check is off")

    def placeholder_ok(self, v):
        if v in self.res_exact:
            return True
        for p in self.res_prefix:
            if v.startswith(p):
                rest = v[len(p):]
                if p == "$itemlp":
                    return rest == "" or re.fullmatch(r"[+-]?\d+(\.\d+)?", rest) is not None
                if p == "$staffpos.":
                    return rest in ("x", "y", "z")
                if p == "$def:":
                    return re.fullmatch(r"[A-Za-z_]\w*(:\d+)?", rest) is not None
                return rest == ""   # $itemdef, $itemarea
        return False


# ---------------------------------------------------------------- scenario parsing (mirrors Bot.Parse / Tokenize)

class Line:
    __slots__ = ("file", "lineno", "text", "verb", "filter", "args", "opts", "barrier", "chain")

    def where(self):
        return "%s:%d" % (self.file, self.lineno)


def tokenize(s):
    res, sb, quoted = [], [], False
    for c in s:
        if c == '"':
            quoted = not quoted
            continue
        if not quoted and c.isspace():
            if sb:
                res.append("".join(sb)); sb = []
            continue
        sb.append(c)
    if sb:
        res.append("".join(sb))
    return res


def is_num(t):
    try:
        float(t)
        return t.strip().lower() not in ("nan", "inf", "-inf", "+inf", "infinity")
    except ValueError:
        return False


_parsed = {}


def parse(name):
    """Parsed lines of scenario <name>, or None when there is no such file. Parse errors go to out."""
    if name in _parsed:
        return _parsed[name]
    path = os.path.join(SCEN, name + ".txt")
    if not os.path.isfile(path):
        _parsed[name] = None
        return None
    fname = name + ".txt"
    steps, errs = [], []
    for i, raw in enumerate(read(path).replace("\r", "").split("\n")):
        h = raw.find("#")
        s = (raw[:h] if h >= 0 else raw).strip()
        if not s:
            continue
        toks = tokenize(s)
        flt = None
        if toks and toks[0].startswith("[") and toks[0].endswith("]"):
            flt = toks[0][1:-1].lower()
            toks = toks[1:]
        if not toks:
            errs.append((fname, i + 1, "error", "parse", "role filter without a step"))
            continue
        l = Line()
        l.file, l.lineno, l.text, l.filter, l.chain = fname, i + 1, s, flt, ()
        l.verb = toks[0].lower()
        l.args, l.opts = [], {}
        for t in toks[1:]:
            eq = t.find("=")
            if eq > 0 and t[0].isalpha():
                l.opts[t[:eq].lower()] = t[eq + 1:]   # OrdinalIgnoreCase dictionary
            else:
                l.args.append(t)
        l.barrier = None
        steps.append(l)
    _parsed[name] = (steps, errs)
    return _parsed[name]


def section(lines, part):
    start = next((i for i, l in enumerate(lines) if l.verb == "section" and (l.args[0] if l.args else "").lower() == part.lower()), -1)
    if start < 0:
        return lines
    res = []
    for l in lines[start + 1:]:
        if l.verb == "section":
            break
        res.append(l)
    return res


def clone(l, barrier, chain):
    c = Line()
    for k in Line.__slots__:
        setattr(c, k, getattr(l, k))
    c.barrier, c.chain = barrier, chain
    return c


def expand(lines, depth, out, tags, chain=()):
    """Bot.Expand: include spliced in, section dropped, barriers renamed. Errors go to out as (file, line, sev, code, msg)."""
    res = []
    for s in lines:
        if s.verb == "section":
            continue
        if s.verb != "include":
            res.append(clone(s, s.args[0] if s.verb == "barrier" and s.args else s.barrier, chain + tuple(s.chain)))
            continue
        name = s.args[0] if s.args else ""
        if not name or s.filter is not None:
            out.append((s.file, s.lineno, "error", "include", "usage: include <scenario> [section=body] [as=tag] (no role filter); Bot drops this line"))
            continue
        if depth >= MAX_DEPTH:
            out.append((s.file, s.lineno, "error", "include", "include '%s' nested too deep (Bot stops at depth %d)" % (name, MAX_DEPTH)))
            continue
        p = parse(name)
        if p is None:
            out.append((s.file, s.lineno, "error", "include", "include '%s' not found (no museum/tests/scenarios/%s.txt)" % (name, name)))
            continue
        inner = p[0]
        part = s.opts.get("section", "body")
        names = [(l.args[0] if l.args else "").lower() for l in inner if l.verb == "section"]
        if part.lower() not in names and ("section" in s.opts or names):
            out.append((s.file, s.lineno, "error", "include",
                        "include '%s': it has no 'section %s' (sections: %s), so Bot takes the WHOLE file, setup and quit too"
                        % (name, part, ", ".join(names) or "none")))
        sub = section(inner, part)
        tag = s.opts.get("as", name)
        tags[tag] = tags.get(tag, 0) + 1
        if tags[tag] > 1:
            tag += "#%d" % tags[tag]
        sub = expand(sub, depth + 1, out, tags, chain + ("%s:%d" % (s.file, s.lineno),))
        for t in sub:
            if t.verb == "barrier" and t.barrier is not None:
                t.barrier = tag + "/" + t.barrier
            res.append(t)
    return res


# ---------------------------------------------------------------- checks

def check_line(l, F, out, names):
    def err(code, msg, sev="error"):
        out.append((l.file, l.lineno, sev, code, msg))

    v, a, o = l.verb, l.args, l.opts
    if l.filter is not None:
        f = l.filter
        if f.startswith("client:"):
            names.add(f[7:])
        elif f not in ("host", "client", "solo"):
            names.add(f)
            if f != "a":
                err("filter", "[%s] matches only a copy named %s (coop.cfg name=)" % (f, f.upper()), "warning")
    if v not in F.verbs:
        err("verb", "unknown step '%s' (Bot logs FAIL parse and the step fails)" % v)
        return
    for tok in a + list(o.values()):
        if tok.startswith("$") and v not in ("log",) and not F.placeholder_ok(tok):
            err("placeholder", "'%s' is not a name Steps.Resolve knows (%s; prefixes %s)"
                % (tok, " ".join(sorted(F.res_exact)), " ".join(sorted(F.res_prefix))))
    if v not in FREE_OPTS and v != "include":
        for k in o:
            if k not in F.opt_keys:
                err("option", "option '%s=' is never read by any step (typo?)" % k, "warning")
    if "critical" in o and o["critical"] not in ("0", "1"):
        err("option", "critical= takes 0 or 1", "warning")
    if "timeout" in o and not is_num(o["timeout"]):
        err("option", "timeout=%s is not a number (the default timeout is used)" % o["timeout"])

    a0 = a[0] if a else ""
    if v == "act":
        if not a0:
            err("act", "usage: act <ActionKind|op> key=value ...")
        else:
            kind = next((k for k in F.kinds if k.lower() == a0.lower()), None) if a0[0].isupper() else None
            if kind is not None:
                if kind not in F.reg_kinds:
                    err("act", "ActionKind %s has no ActionRegistry.On handler in museum/src: the host refuses it" % kind)
            elif a0 not in F.reg_ops:
                close = [x for x in F.reg_ops if x.lower() == a0.lower()]
                err("act", "'%s' is neither a registered ActionKind nor an ActionRegistry.OnOp op%s"
                    % (a0, " (did you mean %s?)" % close[0] if close else ""))
        if len(a) > 1:
            err("act", "extra words %s are ignored (act takes key=value args)" % " ".join(a[1:]), "warning")
    elif v == "force":
        if a0.lower() not in F.force:
            err("force", "force '%s' is not a case in Steps.Force (%s)" % (a0, "|".join(sorted(F.force))))
    elif v == "exped":
        if (a0 or "start").lower() not in F.exped:
            err("exped", "exped '%s' is not one of %s" % (a0, "|".join(sorted(F.exped))))
    elif v == "draw":
        if a0.lower() not in F.draw:
            err("draw", "draw '%s' is not one of %s" % (a0, "|".join(sorted(F.draw))))
    elif v == "room-plan":
        if (a0 or "copy") not in F.room_plan:
            err("room-plan", "room-plan '%s' is not one of %s" % (a0, "|".join(sorted(F.room_plan))))
    elif v == "expect":
        if len(a) < 3 or a[1] not in F.ops or not is_num(a[2]):
            err("expect", "usage: expect <key> <op> <number>, op one of %s" % " ".join(sorted(F.ops)))
    elif v == "wait-until":
        if not a0:
            err("wait-until", "usage: wait-until %s | <digest key> <op> <number>" % "|".join(sorted(F.wait_until)))
        elif a0.lower() not in F.wait_until:
            op = a[1] if len(a) > 1 else ">="
            if op not in F.ops:
                err("wait-until", "operator '%s' is not one of %s (Compare throws)" % (op, " ".join(sorted(F.ops))))
            if len(a) > 2 and not is_num(a[2]):
                err("wait-until", "'%s' is not a number (0 is used)" % a[2], "warning")
            if len(a) < 3:
                err("wait-until", "'%s' is not a wait-until condition (%s); as a digest key it waits for %s %s 0"
                    % (a0, "|".join(sorted(F.wait_until)), a0, op), "warning")
    elif v in ("mark", "expect-change"):
        if not a0:
            err(v, "usage: %s <key>%s" % (v, " <delta>" if v == "expect-change" else ""))
        elif v == "expect-change" and (len(a) < 2 or not is_num(a[1])):
            err(v, "usage: expect-change <key> <delta> [settle=5]")
    elif v == "speed":
        if not (a0.lower() == "max" or (is_num(a0) and float(a0) >= 0)):
            err(v, "usage: speed <index>|max")
    elif v == "pause":
        if a0.lower() not in ("on", "off"):
            err(v, "usage: pause on|off")
    elif v == "ticket":
        if not (is_num(a0) and float(a0) >= 0):
            err(v, "usage: ticket <price>")
    elif v in ("wait-seconds", "expect-peer", "wait-clients"):
        if a0 and not is_num(a0):
            err(v, "'%s' is not a number (the default is used)" % a0, "warning")
        if v == "wait-clients" and not a0:
            err(v, "wait-clients with no number waits for 0 clients", "warning")
    elif v == "barrier":
        if not a0:
            err(v, "usage: barrier <name>")
        if l.filter is not None:
            err(v, "barrier under a role filter [%s]: the copies it skips never arrive (checked per role below)" % l.filter, "warning")
    elif v == "pin":
        if not a0.startswith("$"):
            err(v, "usage: pin $var")
    elif v in ("window", "focus"):
        ok = ("open", "close") if v == "window" else ("on", "off")
        if a0 and a0 not in ok:
            err(v, "usage: %s %s" % (v, "|".join(ok)), "warning")
    elif v == "fuzz":
        for x in filter(None, o.get("actions", "").split(",")):
            if x not in F.fuzz:
                err(v, "fuzz action '%s' is not in Fuzz.All (%s)" % (x, ",".join(sorted(F.fuzz))))
    elif v == "section":
        if not a0:
            err(v, "section without a name", "warning")


def role_steps(steps, role, name):
    def match(f):
        if f is None or f == role:
            return True
        if f in ("host", "client", "solo"):
            return False
        if f.startswith("client:"):
            return role == "client" and f[7:] == name
        return f == name
    return [s for s in steps if match(s.filter)]


def check_run(name, steps, names, out):
    """One scenario expanded as a run: quit placement and the barrier sequence of every role."""
    coop = any(s.verb in ("join", "wait-session", "barrier") for s in steps)
    roles = [("host", "a")] + [("client", n) for n in sorted(names | {"b"}) if n != "a"]
    seqs = {}
    for role, cname in roles:
        mine = role_steps(steps, role, cname)
        q = next((i for i, s in enumerate(mine) if s.verb == "quit"), -1)
        if q >= 0 and q + 1 < len(mine):
            nxt = mine[q + 1]
            out.append((mine[q].file, mine[q].lineno, "error", "quit",
                        "%s: quit here, but %d later step(s) for %s %s never run (first: %s '%s')%s"
                        % (name, len(mine) - q - 1, role, cname.upper(), nxt.where(), nxt.text, via(mine[q]))))
        if q >= 0:
            mine = mine[:q]
        elif mine and not any(s.verb == "hold" for s in mine):
            out.append((name + ".txt", 0, "warning", "quit", "%s: no quit (or hold) for %s %s: the copy stays open after AUTOTEST DONE"
                        % (name, role, cname.upper())))
        seqs[(role, cname)] = [s for s in mine if s.verb == "barrier" and s.barrier]
    if not coop:
        return
    seen = {}
    for s in seqs[("host", "a")]:
        if s.barrier in seen:
            out.append((s.file, s.lineno, "warning", "barrier",
                        "%s: barrier '%s' already used at %s; the second one is not a sync point (already released)%s"
                        % (name, s.barrier, seen[s.barrier].where(), via(s))))
        seen.setdefault(s.barrier, s)
    host = seqs[("host", "a")]
    for key in roles[1:]:
        cl = seqs[key]
        for i in range(max(len(host), len(cl))):
            h = host[i] if i < len(host) else None
            c = cl[i] if i < len(cl) else None
            if h and c and h.barrier == c.barrier:
                continue
            who = "client " + key[1].upper()
            if h and c:
                msg = "host A waits at barrier '%s' (%s) while %s waits at '%s' (%s): both wait forever" % (h.barrier, h.where(), who, c.barrier, c.where())
                at = h if (h.file, h.lineno) > (c.file, c.lineno) else c
            elif h:
                msg = "host A reaches barrier '%s' but %s never does (role filter or quit): the host waits forever" % (h.barrier, who)
                at = h
            else:
                msg = "%s reaches barrier '%s' but host A never does (role filter or quit): the client waits forever" % (who, c.barrier)
                at = c
            out.append((at.file, at.lineno, "error", "barrier", "%s: %s%s" % (name, msg, via(at))))
            break


def via(s):
    return " [via %s]" % " > ".join(s.chain) if s.chain else ""


def allowed(m):
    f, _, _, code, msg = m
    for (af, ac, sub), why in ALLOW.items():
        if af == f and ac == code and sub in msg:
            return True
    return False


def main(argv):
    strict = "--strict" in argv
    want = [a for a in argv if not a.startswith("--")]
    F = Facts()
    out = [("Steps.cs", 0, "error", "source", p) for p in F.problems]
    files = sorted(glob.glob(os.path.join(SCEN, "*.txt")))
    names_all = [os.path.splitext(os.path.basename(p))[0] for p in files]
    targets = [os.path.splitext(os.path.basename(w))[0] for w in want] or names_all
    for n in targets:
        if n not in names_all:
            out.append((n + ".txt", 0, "error", "file", "no such scenario"))
            continue
        steps, errs = parse(n)
        out.extend(errs)
        names = set()
        for l in steps:
            check_line(l, F, out, names)
        run = expand(steps, 0, out, {})
        check_run(n, run, names, out)

    seen, errors, warnings = set(), 0, 0
    for m in sorted(set(out), key=lambda m: (m[0], m[1], m[3], m[4])):
        if m in seen or allowed(m):
            continue
        seen.add(m)
        f, ln, sev, code, msg = m
        print("museum/tests/scenarios/%s:%d: %s [%s] %s" % (f, ln, sev, code, msg) if f.endswith(".txt") else "%s: %s [%s] %s" % (f, sev, code, msg))
        if sev == "error":
            errors += 1
        else:
            warnings += 1
    print("scenario_lint: %d scenario(s), %d error(s), %d warning(s); %d verbs, %d ops + %d kinds registered"
          % (len(targets), errors, warnings, len(F.verbs), len(F.reg_ops), len(F.reg_kinds)))
    return 1 if errors or (strict and warnings) else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
