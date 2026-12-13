#!/usr/bin/env python3
"""Coverage map for Hospital co-op: every synced action (ActionKind, plus the sub-ops some kinds carry) and where it is tested.

Sources:
  - src/Core/Coop/Contract.cs           the ActionKind list (the universe)
  - tests/scenarios/*.txt               in-game bot scenarios: which steps run as host or client, refused or contested
  - tests/*.cs                          game-free suites that name ActionKind.X (simulator / core coverage)
  - --logs <files>                      PC run logs: "COVER <Kind>[.<sub>] p<player> ok|refused" lines (the mod writes one per
                                        kind, sub-op, player and outcome per session), i.e. what really went through the host

Writes docs/COVERAGE-MAP.md (or prints with --stdout). Exit 0 always; the "Gaps" list is the to-do list for new tests.
Usage: python3 tools/coverage-map.py [--logs run1.log run2.log ...] [--stdout]
"""
import os, re, sys, glob

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# step verb -> action kind(s) it requests. A function of the step's args picks the sub-op where the kind has several.
def _arg(n):
    return lambda a: a[n] if len(a) > n else ""
STEP_KINDS = {
    "build-room": ["BuildRoom"], "edit-room": ["EditLock", "EditRoom"], "edit-room-accept": ["EditRoom"], "delete-room": ["DeleteRoom"],
    "place-item": ["PlaceItem"], "move-item": ["MoveItem"], "pick-up-item": ["MoveItem"], "sell-item": ["SellItem"],
    "buy-plot": ["BuyPlot"], "sell-plot": ["SellPlot"],
    "hire": ["HireStaff"], "hire-hold": ["HireStaff"], "hire-place": ["HireStaff"], "fire-staff": ["FireStaff"],
    "set-salary": ["SetSalary"], "train-staff": ["TrainStaff"], "promote": ["PromoteStaff"],
    "assign-staff": ["AssignStaffJob"], "drop-staff": ["AssignStaffJob"], "pick-up-staff": ["AssignStaffJob"],
    "set-price": ["SetPrice"], "marketing": ["StartCampaign"], "research": ["AssignResearch"],
    "speed": ["SetSpeed"], "pause": ["SetPause"], "cosmetic": ["RoomCosmetic"], "room-open": ["OpenCloseRoom"],
    "policy": ["HospitalPolicy"], "send-home": ["PatientSendHome"], "vaccinate": ["Vaccinate"],
    "room-who": ["RoomWhoCanUse"], "rename": ["RenameCharacter"], "accept-objective": ["ObjectiveAccept"],
    "staff-jobs": ["StaffJobs"], "work-life": ["StaffWorkLife"], "reject-applicant": ["RejectApplicant"],
    "staff-break": ["StaffBreak"], "staff-outfit": ["StaffOutfit"],
    "resign": ["StaffResign"], "robo-janitor": ["RoboJanitor"], "kudosh-unlock": ["KudoshUnlock"],
    "challenge-answer": ["ChallengeResponse"], "plot-challenge": ["PlotChallenge"], "close-level-message": ["ChallengeResponse"],
    "ambulance": ["DlcAction"],
}
# sub-ops: kind -> (the full list the mod handles, function from a step's args to the sub-op)
SUBS = {
    "PatientOrder": (["treat", "diag", "treatdec", "queue", "requeue"], _arg(0)),
    "RoomSetting": (["high", "extra", "diag", "treat", "era.pre", "era.med", "era.pres"], _arg(1)),
    "ItemMaintenance": (["repair", "upgrade", "cancelRepair", "cancelUpgrade"], _arg(1)),
    "DlcAction": (["amb", "pest", "elec"], None),
}
STEP_SUBKIND = {"patient-order": "PatientOrder", "room-setting": "RoomSetting", "item-maint": "ItemMaintenance"}
SUBSTEP_FIXED = {"shoot-pest": ("DlcAction", "pest"), "ambulance": ("DlcAction", "amb")}
LOAN = {"take": "TakeLoan", "repay": "RepayLoan"}
MUSEUM_ONLY = {"GameSpecific"}
# why a kind cannot run in the sandbox the scenarios use (shown in the map; still listed as gaps until a scenario covers them)
NOTES = {
    "PlotChallenge": "career levels only (a plot's challenge button)",
    "RoboJanitor": "needs the robo-janitor kit item (DLC)",
    "RoomSetting.era.pre": "era rooms (DLC)", "RoomSetting.era.med": "era rooms (DLC)", "RoomSetting.era.pres": "era rooms (DLC)",
    "DlcAction.amb": "player ambulances (DLC) and an ambulance emergency", "DlcAction.elec": "electricity (DLC)",
    "StaffResign": "retired: nothing raises it; resignations are the host's 'resign' decision (resign step)",
    "PatientOrder.requeue": "drag a patient to another room's queue (no bot step yet)",
}
SIM_ONLY_SCEN = {"coop-four.txt"}
RACE_SCEN = {"coop-contest.txt", "coop-pairs.txt", "coop-random.txt"}   # both players act at once on the same or related objects   # runs in the simulator, not on the PC

def kinds():
    t = open(os.path.join(ROOT, "src/Core/Coop/Contract.cs")).read()
    body = re.search(r"enum ActionKind\s*\{(.*?)\}", t, re.S).group(1)
    body = re.sub(r"//[^\n]*", "", body)
    return [k.strip() for k in body.split(",") if k.strip()]

def scen_lines(path):
    for raw in open(path, encoding="utf-8"):
        line = raw.split("#", 1)[0].strip()
        if not line: continue
        role = "any"
        m = re.match(r"\[([A-Za-z0-9:]+)\]\s*(.*)", line)
        if m: role, line = m.group(1).lower().split(":")[0], m.group(2)
        toks = re.findall(r'"[^"]*"|\S+', line)
        if not toks: continue
        verb = toks[0]; args = [x.strip('"') for x in toks[1:] if "=" not in x]
        opts = dict(x.split("=", 1) for x in toks[1:] if "=" in x and not x.startswith('"'))
        yield role, verb, args, opts

def main():
    argv = sys.argv[1:]
    logs = []
    if "--logs" in argv:
        i = argv.index("--logs"); logs = [a for a in argv[i + 1:] if not a.startswith("--")]
    ks = kinds()
    rows = {}   # key "Kind" or "Kind.sub" -> dict
    def row(key):
        return rows.setdefault(key, {"host": set(), "client": set(), "refused": set(), "contest": set(), "core": 0, "game": set()})
    for k in ks:
        if k in SUBS:
            for s in SUBS[k][0]: row(k + "." + s)
        else: row(k)
    scen = []
    for path in sorted(glob.glob(os.path.join(ROOT, "tests/scenarios/*.txt"))):
        name = os.path.basename(path)
        lines = list(scen_lines(path))
        if any(v == "random-actions" for _, v, _, _ in lines):
            # random-actions runs the pool in src/Mod/Bot/RandomOps.cs on both sides
            pool = re.findall(r'P\(\d+, "([^"]+)"\)', open(os.path.join(ROOT, "src/Mod/Bot/RandomOps.cs")).read())
            for role in ("host", "client"):
                for pl in pool:
                    toks = pl.split(); lines.append((role, toks[0], [x for x in toks[1:] if "=" not in x], {"expect": "either"}))
        scen.append((path, name, lines))
    for path, name, lines in scen:
        tag = name[:-4] + ("*" if name in SIM_ONLY_SCEN else "")
        for role, verb, args, opts in lines:
            keys = []
            if verb == "loan" and args: keys = [LOAN.get(args[0], "TakeLoan")]
            elif verb in STEP_SUBKIND:
                k = STEP_SUBKIND[verb]; sub = SUBS[k][1](args)
                keys = [k + "." + sub] if (k + "." + sub) in rows else [k + "." + s for s in SUBS[k][0][:1]]
            elif verb in SUBSTEP_FIXED: keys = [".".join(SUBSTEP_FIXED[verb])]
            elif verb in STEP_KINDS: keys = [k for k in STEP_KINDS[verb] if k in rows]
            for key in keys:
                r = row(key)
                side = "host" if role in ("host", "a") else "client"
                (r[side]).add(tag)
                if opts.get("expect") in ("refused", "either"): r["refused"].add(tag)
                if name in RACE_SCEN: r["contest"].add(tag)
    for path in glob.glob(os.path.join(ROOT, "tests/*.cs")):
        t = open(path, encoding="utf-8", errors="replace").read()
        for k in ks:
            if re.search(r"ActionKind\." + k + r"\b", t):
                for key in rows:
                    if key == k or key.startswith(k + "."): rows[key]["core"] += 1
    for lp in logs:
        for line in open(lp, encoding="utf-8", errors="replace"):
            m = re.search(r"COVER (\w+)(?:\.([\w.]+))? p(\d+) (ok|refused)", line)
            if not m: continue
            key = m.group(1) + ("." + m.group(2) if m.group(2) else "")
            if key not in rows: key = m.group(1)
            row(key)["game"].add(("host" if m.group(3) == "0" else "client") + " " + m.group(4))
    out = ["# Coverage map: Hospital synced actions", "",
           "Generated by `tools/coverage-map.py`; re-run it after adding scenarios or after a PC run (`--logs <run logs>`). "
           "Columns: **host** / **client** = scenarios that run the action from that side; **refused** = a scenario expects the host to refuse it; "
           "**race** = both players act at once on it or on the same object (coop-contest, coop-pairs, coop-random); **core** = game-free test suites naming it; **seen in game** = `COVER` lines in the given PC logs. "
           "A `*` marks a simulator-only scenario.", ""]
    gaps, half = [], []
    out.append("| Action | host | client | refused | race | core | seen in game | note |")
    out.append("|---|---|---|---|---|---|---|---|")
    for key in sorted(rows, key=lambda x: (ks.index(x.split(".")[0]) if x.split(".")[0] in ks else 999, x)):
        r = rows[key]
        f = lambda s: ", ".join(sorted(s)) if s else "-"
        out.append("| %s | %s | %s | %s | %s | %s | %s | %s |" % (key, f(r["host"]), f(r["client"]), f(r["refused"]), f(r["contest"]), r["core"] or "-", f(r["game"]), NOTES.get(key, "")))
        if key.split(".")[0] in MUSEUM_ONLY or key == "StaffResign": continue
        if not r["host"] and not r["client"]: gaps.append(key)
        elif not r["client"]: half.append(key + " (no client run)")
        elif not r["refused"] and not r["contest"]: half.append(key + " (no refusal or race)")
    out += ["", "## Gaps", "", "Not run in any in-game scenario: " + (", ".join(gaps) if gaps else "none") + ".", "",
            "Partly covered: " + (", ".join(half) if half else "none") + ".", "",
            ("In a scenario but not yet seen applied by the host in the given logs: " + (", ".join(k for k in sorted(rows) if (rows[k]["host"] or rows[k]["client"]) and not rows[k]["game"] and k.split(".")[0] not in MUSEUM_ONLY and k != "StaffResign") or "none") + "." if logs else "Run with --logs to list what the PC runs never applied."), "",
            "Museum-only kinds (" + ", ".join(sorted(MUSEUM_ONLY)) + ") are tracked in the Museum thread."]
    text = "\n".join(out) + "\n"
    if "--stdout" in argv: sys.stdout.write(text)
    else:
        open(os.path.join(ROOT, "docs/COVERAGE-MAP.md"), "w").write(text)
        print("coverage-map: %d actions, %d not in any scenario, %d partly covered -> docs/COVERAGE-MAP.md" % (len(rows), len(gaps), len(half)))

main()
