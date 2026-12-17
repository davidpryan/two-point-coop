#!/usr/bin/env python3
"""Coverage map for Hospital co-op: every synced action (ActionKind, plus the sub-ops some kinds carry) and where it is tested.

Sources:
  - src/Core/Coop/Contract.cs           the ActionKind list (the universe)
  - tests/scenarios/*.txt               in-game bot scenarios: which steps run as host or client, refused or contested
  - tests/*.cs                          game-free suites that name ActionKind.X (simulator / core coverage)
  - --logs <files>                      PC run logs: "COVER <Kind>[.<sub>] p<player> ok|refused" lines (the mod writes one per
                                        kind, sub-op, player and outcome per session), i.e. what really went through the host

  - src/Mod/**/*.cs                     host decision domains (constants named *Domain*/Dom* or in a *Domains class, Decide("x"))
  - --logs (again)                      "BRIDGE sim summary" lines: "<domain> sent N" (host) and "<domain> blocked a/applied b" (client)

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
SUBSTEP_FIXED = {"shoot-pest": ("DlcAction", "pest"), "ambulance": ("DlcAction", "amb"), "elec": ("DlcAction", "elec")}
LOAN = {"take": "TakeLoan", "repay": "RepayLoan"}
MUSEUM_ONLY = {"GameSpecific"}
# why a kind cannot run in the sandbox the scenarios use (shown in the map; still listed as gaps until a scenario covers them)
NOTES = {
    "PlotChallenge": "career levels only (a plot's challenge button)",
    "RoboJanitor": "needs the robo-janitor kit item (DLC)",
    "RoomSetting.era.pre": "era rooms (DLC)", "RoomSetting.era.med": "era rooms (DLC)", "RoomSetting.era.pres": "era rooms (DLC)",
    "DlcAction.amb": "player ambulances (DLC) and an ambulance emergency", "DlcAction.elec": "electricity panel (the EcoCity challenge starts without DLC; coop-dlc)",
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

# ---- host decisions (sim outcomes the host decides and clients replay) ----
# step verb -> domains a scenario step makes the host decide (forced on purpose, not left to chance)
FORCE_STEP = {
    "spawn-pest": ["pest"], "shoot-pest": ["pest"], "resign": ["resign"], "seed-objective": ["objective"], "accept-objective": ["objective"],
    "seed-letter": ["letter"], "hire": ["applicant", "applicant.remove"], "fill-applicants": ["applicant"], "reject-applicant": ["applicant.remove"],
    "build-room": ["roomid"], "edit-room": ["rlimbo"], "close-level-message": ["lsmsg"], "challenge-answer": ["staffch"],
    "start-challenge": ["challenge", "chstate", "chend"],
    # gap steps (src/Mod/Bot/GapOps.cs, docs/GAPS-REVIEW.md Sweep 16)
    "finish-training": ["squal"], "finish-research": ["research"], "auto-promote": ["autopromote"], "kill-patient": ["pdeath"],
    "break-item": ["ifire", "iexpl", "iwreck"], "close-yearly-review": ["awards"], "award-star": ["star"],
    "racoon-raid": ["racoon"], "tunnel-switch": ["ttunnel"], "alien-flash": ["alienfx"], "train-drop": ["tdrop"], "research-reward": ["rpick"],
}
# start-challenge argument -> the extra domain that challenge type decides
FORCE_CHALLENGE = {"VIP": "vip", "Horde": "horde", "Epidemic": "infect", "RacoonAttack": "racoon", "Ghosts": "ghost",
                   "EarthquakePatients": "pspawn", "SpecialPatient": "pspawn", "AmbulanceEmergency": "ambpat"}
# domains the mod decides without the sim counters, so a "BRIDGE sim summary" never names them (seen in game = n/a)
UNCOUNTED = {"patient", "despawn", "applicant", "applicant.remove", "challenge", "letter", "letter.rm", "lsmsg", "roomid"}
DOM_NOTES = {
    "alienfx": "aliens (Close Encounters DLC; coop-dlc skips without it, the PC copies have none)", "ttunnel": "time tunnel rooms (A Stitch in Time DLC; coop-dlc skips without it)",
    "ambpat": "player ambulances (DLC) and a level with ambulance departments", "racoon": "needs bins placed first (racoon-bin), coop-events",
    "star": "career levels only (a star awarded)", "awards": "yearly review; off in every run unless a scenario runs 'unattended review=on' (coop-gaps)",
    "iexpl": "a broken machine left unrepaired explodes", "iwreck": "the wreck an explosion leaves", "ifire": "item fires",
    "tdrop": "a trainee dropped when a full training room loses a desk (train-drop)", "squal": "a course completes", "autopromote": "auto-promotion policy",
    "research": "a research project completes", "rpick": "a random research reward (objective/challenge reward without a project)",
    "pdeath": "a patient dies", "ptreat": "treatment outcome",
}

def domains():
    d = {}
    for p in glob.glob(os.path.join(ROOT, "src/Mod/**/*.cs"), recursive=True):
        t = open(p, encoding="utf-8", errors="replace").read(); rel = os.path.relpath(p, ROOT); cls = ""
        for m in re.finditer(r"\bclass (\w+)|const string ([^;]*);", t):
            if m.group(1): cls = m.group(1); continue
            for n, v in re.findall(r'(\w+) = "([a-z][a-z0-9.]*)"', m.group(2)):
                if cls.endswith("Domains") or "Domain" in n or n.startswith("Dom"): d.setdefault(v, rel)
        for v in re.findall(r'\bDecide\("([a-z][a-z0-9.]*)"', t): d.setdefault(v, rel)
    return d

def decision_section(scen, logs):
    doms = domains()
    forced = {k: set() for k in doms}
    for path, name, lines in scen:
        tag = name[:-4] + ("*" if name in SIM_ONLY_SCEN else "")
        for role, verb, args, opts in lines:
            ds = list(FORCE_STEP.get(verb, []))
            if verb == "start-challenge":
                for a in list(args) + list(opts.values()):
                    for key, dom in FORCE_CHALLENGE.items():
                        if key.lower() in a.lower(): ds.append(dom)
            for dm in ds:
                if dm in forced: forced[dm].add(tag)
    host, client = {}, {}
    for lp in logs:
        for line in open(lp, encoding="utf-8", errors="replace"):
            if "BRIDGE sim summary:" not in line: continue
            body = line.split("BRIDGE sim summary:", 1)[1].split(";")[0]
            for m in re.finditer(r"([a-z][a-z0-9.]*) sent (\d+)", body): host[m.group(1)] = max(host.get(m.group(1), 0), int(m.group(2)))
            for m in re.finditer(r"([a-z][a-z0-9.]*) blocked \d+/applied (\d+)", body): client[m.group(1)] = max(client.get(m.group(1), 0), int(m.group(2)))
    out = ["", "## Host decisions", "",
           "Sim outcomes the host decides and clients replay (`SimGate.HostEmit` / `GameBridge.Decide`). **forced by** = scenarios with a step that makes "
           "the host decide it on purpose; **seen in game** = the largest count in a `BRIDGE sim summary` line of the given logs (host sent / client applied; "
           "the summary is written every 120 s, so a short run can miss one). A domain with neither runs only by chance in long play.", "",
           "| Domain | file | forced by | seen in game | note |", "|---|---|---|---|---|"]
    gaps = []
    for k in sorted(doms):
        f = ", ".join(sorted(forced[k])) or "-"
        if k in UNCOUNTED: seen = "n/a"
        elif not logs: seen = "-"
        else: seen = ("host %d / client %d" % (host.get(k, 0), client.get(k, 0))) if (host.get(k) or client.get(k)) else "never"
        out.append("| %s | %s | %s | %s | %s |" % (k, doms[k], f, seen, DOM_NOTES.get(k, "")))
        if not forced[k] and seen in ("never", "-"): gaps.append(k)
    out += ["", "Never forced and never seen in the given logs: " + (", ".join(gaps) if gaps else "none") + "."]
    return out, len(doms), gaps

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
    dsec, ndom, dgaps = decision_section(scen, logs)
    out += dsec
    text = "\n".join(out) + "\n"
    if "--stdout" in argv: sys.stdout.write(text)
    else:
        open(os.path.join(ROOT, "docs/COVERAGE-MAP.md"), "w").write(text)
        print("coverage-map: %d actions, %d not in any scenario, %d partly covered; %d host decision domains, %d never forced or seen -> docs/COVERAGE-MAP.md" % (len(rows), len(gaps), len(half), ndom, len(dgaps)))

main()
