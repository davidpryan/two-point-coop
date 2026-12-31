#!/usr/bin/env python3
"""Lint the test-bot scenarios (tests/scenarios/*.txt) before they cost a PC run.

Checks, per line (same parsing as src/Mod/Bot/Scenario.cs: '#' comments, an optional [filter], verb, args, key=value options):
  * the verb is one Steps.Run knows (the `case "..."` labels of src/Mod/Bot/Steps.cs Run);
  * the filter is host, client, solo, client:<name> or a copy name;
  * every key=value option is one some step reads (Opt/OptNum/OptBool of src/Mod/Bot), so a typo is caught;
  * timeout= is a positive number, critical= is 0 or 1;
  * include <name> [section=body] [as=tag] names an existing scenario and has no filter; section lines are markers;
  * barrier lines have no filter (every copy must reach a barrier) and a name.
Warnings (never fail the lint): an action line (a step that changes the game, i.e. not in NEUTRAL and not a check) with no
check after it (a verb starting with expect, or an include, which may bring its own) before the next `section end` or the end of
the file: nothing would notice if the action broke the shared state.
Exit 1 on any error. Usage: tools/scenario-lint.py [files...]
"""
import glob, os, re, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def known_verbs():
    src = open(os.path.join(ROOT, "src/Mod/Bot/Steps.cs"), encoding="utf-8").read()
    start = src.index("public static StepResult Run(StepCtx c)")
    end = src.index("default: return StepResult.Fail(\"unknown step", start)
    return set(re.findall(r'case "([a-z0-9-]+)":', src[start:end]))  # includes "include" and "section" (handled by Scenario.Expand)


def known_options():
    names = {"timeout", "critical"}
    for f in glob.glob(os.path.join(ROOT, "src/Mod/Bot/*.cs")):
        names |= set(re.findall(r'Opt(?:Num|Bool|Int)?\("([a-z0-9_-]+)"', open(f, encoding="utf-8").read()))
    return names


def tokens(line):
    res, cur, quoted = [], "", False
    for ch in line:
        if ch == '"':
            quoted = not quoted
            continue
        if not quoted and ch.isspace():
            if cur:
                res.append(cur)
                cur = ""
            continue
        cur += ch
    if cur:
        res.append(cur)
    return res


# Steps that neither change the shared game nor check it: setup, waits, logging, session plumbing.
NEUTRAL = {"barrier", "digest", "section", "log", "quit", "keep-solo", "join-host", "leave-session", "new-sandbox", "load-level",
           "dump-defs", "messages-mark", "saves-mark", "unattended", "set-password", "slow-key-seconds", "set-perms", "speed", "pause", "quicksave",
           "kill-link", "report-desync"}


def is_check(verb):
    return verb.startswith("expect") or verb.startswith("compare") or verb == "include"


def is_action(verb):
    return not is_check(verb) and verb not in NEUTRAL and not verb.startswith("wait-")


FILTER = re.compile(r"^(host|client|solo|client:[a-z0-9_-]{1,8}|[a-z0-9_-]{1,8})$")


def lint(path, verbs, options, warns=None):
    errs = []
    unchecked = []   # (line number, verb) of actions not yet followed by a check
    for no, raw in enumerate(open(path, encoding="utf-8").read().replace("\r", "").split("\n"), 1):
        line = raw.split("#", 1)[0].strip()
        if not line:
            continue
        t = tokens(line)
        filt = None
        if t and t[0].startswith("[") and t[0].endswith("]"):
            filt = t.pop(0)[1:-1].lower()
            if not FILTER.match(filt):
                errs.append("%s:%d: bad filter [%s]" % (path, no, filt))
        if not t:
            errs.append("%s:%d: filter without a step" % (path, no))
            continue
        verb = t[0].lower()
        if verb == "section" and len(t) > 1 and t[1].lower() == "end" or is_check(verb):
            if verb == "section" and warns is not None:
                warns += ["%s:%d: '%s' has no check (expect*) after it before the section end" % (path, n, v) for n, v in unchecked]
            unchecked = []
        elif is_action(verb):
            unchecked.append((no, verb))
        opts = {}
        args = []
        for tok in t[1:]:
            eq = tok.find("=")
            if eq > 0 and tok[0].isalpha():
                opts[tok[:eq]] = tok[eq + 1:]
            else:
                args.append(tok)
        if verb not in verbs:
            errs.append("%s:%d: unknown step '%s'" % (path, no, verb))
        for k in opts:
            if k not in options:
                errs.append("%s:%d: unknown option '%s=' (no step reads it; a typo?)" % (path, no, k))
        if "timeout" in opts:
            try:
                if float(opts["timeout"]) <= 0:
                    raise ValueError
            except ValueError:
                errs.append("%s:%d: timeout=%s is not a positive number" % (path, no, opts["timeout"]))
        if "critical" in opts and opts["critical"] not in ("0", "1"):
            errs.append("%s:%d: critical=%s (0 or 1)" % (path, no, opts["critical"]))
        if verb == "include":
            if filt is not None or not args:
                errs.append("%s:%d: include needs a scenario name and no filter" % (path, no))
            elif not os.path.exists(os.path.join(ROOT, "tests/scenarios", args[0] + ".txt")):
                errs.append("%s:%d: include of unknown scenario '%s'" % (path, no, args[0]))
        if verb == "barrier":
            if filt is not None:
                errs.append("%s:%d: barrier with a filter: the other copies never reach it" % (path, no))
            if not args:
                errs.append("%s:%d: barrier without a name" % (path, no))
    if warns is not None:
        warns += ["%s:%d: '%s' has no check (expect*) after it before the end of the file" % (path, n, v) for n, v in unchecked]
    return errs


def main():
    files = sys.argv[1:] or sorted(glob.glob(os.path.join(ROOT, "tests/scenarios/*.txt")))
    verbs = known_verbs()
    options = known_options()
    errs, warns = [], []
    for f in files:
        errs += lint(f, verbs, options, warns)
    for w in warns:
        print("WARNING " + os.path.relpath(w.split(":")[0], ROOT) + ":" + w.split(":", 1)[1])
    for e in errs:
        print("FAIL " + os.path.relpath(e.split(":")[0], ROOT) + ":" + e.split(":", 1)[1])
    print("scenario-lint: %d file(s), %d known steps, %d error(s), %d warning(s)" % (len(files), len(verbs), len(errs), len(warns)))
    return 1 if errs else 0


if __name__ == "__main__":
    sys.exit(main())
