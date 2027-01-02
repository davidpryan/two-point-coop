#!/usr/bin/env python3
"""Writes museum/COVERAGE-MAP.md: every synced Museum action (ActionKind handler or GameSpecific op) and every host
decision domain, with the scenarios that exercise it in-game. Run from the repo root: python3 museum/scripts/coverage_map.py
Sources: museum/src/**/*.cs (ActionRegistry.On / OnOp, HostOnly.Post / DecisionHub.Emit) and museum/tests/scenarios/*.txt.
A scenario covers an action when it has "act <name>", a step that drives that action's button path (STEP_COVERS), a
"force <name>" for a decision domain (FORCE_COVERS), or a "fuzz" step whose action list includes it (FUZZ_COVERS), or a sub-command step such as "exped start" or "draw zone" (SUB_COVERS)."""
import os, re, glob, sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SRC = os.path.join(ROOT, "museum", "src")
SCEN = os.path.join(ROOT, "museum", "tests", "scenarios")
OUT = os.path.join(ROOT, "museum", "COVERAGE-MAP.md")

# bot steps that drive a synced action through the game's own button path
STEP_COVERS = {
    "speed": ["SetSpeed"], "pause": ["SetPause"], "ticket": ["SetPrice"],
    "hire": ["HireStaff", "staff.hire", "staff.hired", "applicant.remove", "hire.place"], "sell-item": ["SellItem"],
}
# steps with a sub-command (Testing/GapSteps.cs): "<verb> <sub>" -> actions and decision domains it reaches
SUB_COVERS = {
    ("exped", "start"): ["exped.start", "exped.stage"],
    ("exped", "skip"): ["exped.complete", "exped.reward"],   # the host finishes the expedition; the reward is picked inside
    ("exped", "answer"): ["exped.dilemma"],                  # the host's dilemma decision, then the client's choice (same name)
    ("exped", "claim"): ["exped.claim"],
    ("exped", "cancel"): ["exped.cancel"],
    ("draw", "zone"): ["zone.set"], ("draw", "queue"): ["queue"], ("draw", "track"): ["track"], ("draw", "tint"): ["track"], ("draw", "wall"): ["proc"],
}
# "act <op>" that also reaches a later report when left to run (gaps-progress lets the upgrade finish)
ACT_ALSO = {"upgrade": ["upgrade.done"], "dice.spin": ["dice.result"], "applicant.resync": ["applicant.full"]}
# "room-plan copy|move"
ROOMPLAN_COVERS = {"copy": ["BuildRoom"], "move": ["room.move"], "grow": ["EditRoom"]}
# "force <name>" -> decision domains it triggers on the host
FORCE_COVERS = {
    "vip": ["visitor.vip"], "inspection": ["visitor.inspection"], "sponsor": ["sponsor.random"],
    "tempexhibit": ["tempexhibit.offer"], "adoption": ["adopt.generate"], "auction": ["auction.start"],
    "raid": ["crime.raid"], "sponsor-initial": ["sponsor.initial"], "bankrupt-offer": ["sponsor.bankrupt"],
    "tempexhibit-end": ["tempexhibit.end"], "adopt-pool": ["adopt.pool"], "raid-end": ["crime.raidend"],
    "event": ["event.start"], "event-stop": ["event.stop"],
    "staff-xp": ["staff.level"], "research": ["research.done"], "award": ["award.give"], "repossess": ["bankrupt.repo"],
    "steal": ["crime.steal"], "unsteal": ["crime.steal"], "visitor": ["visitor.start"],
    "permanent-inspection": ["visitor.permanent"], "items-list": ["items.list"],
    "applicants-refill": ["applicant.add"], "applicants-clear": ["applicant.clear"], "applicants-remove": ["applicant.remove"],
    "year-end": ["awards.year"], "awards-close": ["awards.claim", "awards.reward"],
    "hire-hold": ["hire.hold"], "hire-hold-end": ["hire.cancel"],
}
# what "fuzz" may pick (Testing/Fuzz.cs)
FUZZ_COVERS = ["SetSpeed", "SetPause", "SetPrice", "HireStaff", "SellItem", "PlaceItem", "MoveItem", "TakeLoan",
               "RepayLoan", "SetSalary", "staff.payrise", "staff.break", "FireStaff", "room.open", "plot.start"]

def actions():
    res = {}
    for f in sorted(glob.glob(os.path.join(SRC, "**", "*.cs"), recursive=True)):
        t = open(f, encoding="utf-8").read()
        for m in re.finditer(r'ActionRegistry\.On\(ActionKind\.(\w+)', t): res.setdefault(m.group(1), os.path.basename(f))
        for m in re.finditer(r'ActionRegistry\.OnOp\("([\w.]+)"', t): res.setdefault(m.group(1), os.path.basename(f))
    return res

def domains():
    res = {}
    for f in sorted(glob.glob(os.path.join(SRC, "**", "*.cs"), recursive=True)):
        t = open(f, encoding="utf-8").read()
        for m in re.finditer(r'HostOnly\.Post\([^,]+,\s*"([\w.]+)"', t): res.setdefault(m.group(1), os.path.basename(f))
        for m in re.finditer(r'DecisionHub\.Emit\("([\w.]+)"', t): res.setdefault(m.group(1), os.path.basename(f))
    return res

def scenario_cover():
    cov = {}
    for f in sorted(glob.glob(os.path.join(SCEN, "*.txt"))):
        name = os.path.basename(f)[:-4]
        for line in open(f, encoding="utf-8"):
            line = line.split("#", 1)[0].strip()
            if not line: continue
            toks = line.split()
            if toks[0].startswith("["): toks = toks[1:]
            if not toks: continue
            verb = toks[0].lower()
            hit = []
            if verb == "act" and len(toks) > 1: hit = [toks[1]] + ACT_ALSO.get(toks[1], [])
            elif len(toks) > 1 and (verb, toks[1].lower()) in SUB_COVERS: hit = SUB_COVERS[(verb, toks[1].lower())]
            elif verb in STEP_COVERS: hit = STEP_COVERS[verb]
            elif verb == "force" and len(toks) > 1: hit = FORCE_COVERS.get(toks[1].lower(), [])
            elif verb == "fuzz": hit = FUZZ_COVERS
            elif verb == "room-plan": hit = ROOMPLAN_COVERS.get(toks[1].lower() if len(toks) > 1 else "copy", [])
            for h in hit: cov.setdefault(h, set()).add(name)
    return cov

def main():
    acts, doms, cov = actions(), domains(), scenario_cover()
    lower = {k.lower(): v for k, v in cov.items()}
    def scen(k): return sorted(cov.get(k, set()) | lower.get(k.lower(), set()))
    n_act = sum(1 for k in acts if scen(k)); n_dom = sum(1 for k in doms if scen(k))
    out = ["# Museum coverage map (generated)", "",
           "Generated by `museum/scripts/coverage_map.py`; do not edit by hand. In-game coverage only (two copies, A = host,",
           "B = client). Not live-run counts: a listed scenario exercises the action, it does not mean the run passed.", "",
           "Synced actions covered: %d of %d. Host decision domains covered: %d of %d." % (n_act, len(acts), n_dom, len(doms)), "",
           "## Synced actions (player requests)", "", "| Action | File | Scenarios |", "|---|---|---|"]
    for k in sorted(acts, key=lambda x: (not scen(x), x.lower())):
        s = scen(k)
        out.append("| `%s` | %s | %s |" % (k, acts[k], ", ".join(s) if s else "**none**"))
    out += ["", "## Host decisions (generated on the host, replayed by clients)", "", "| Domain | File | Scenarios |", "|---|---|---|"]
    for k in sorted(doms, key=lambda x: (not scen(x), x)):
        s = scen(k)
        out.append("| `%s` | %s | %s |" % (k, doms[k], ", ".join(s) if s else "**none**"))
    open(OUT, "w", encoding="utf-8").write("\n".join(out) + "\n")
    print("actions %d/%d, decisions %d/%d -> %s" % (n_act, len(acts), n_dom, len(doms), os.path.relpath(OUT, ROOT)))

if __name__ == "__main__":
    main()
