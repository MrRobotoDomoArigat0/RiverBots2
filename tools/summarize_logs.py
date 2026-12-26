#!/usr/bin/env python3
"""
River Bots 0.9.0 - training log summarizer (standard library only, Python 3.8+).

Reads the files River Bots writes into  <game>\\RiverBots\\logs\\ :
    bots-<session>.jsonl     bot AI events (decisions, hits, hurt, deaths, stuck, snapshots...)
    player-<session>.csv     what P1 (you) did: presses, actions, combos, hits, hurt, snapshots
    summary-<session>.json   per-stage / per-session counters written by the mod

Usage:
    python summarize_logs.py <logs-folder>                 # newest session in the folder
    python summarize_logs.py <logs-folder> --session 20261119-043012
    python summarize_logs.py <logs-folder> --all           # every session found, one report each
    python summarize_logs.py <logs-folder> --out report.md # also save the report
    python summarize_logs.py <logs-folder> --compare       # only the "you vs bots" table

Nothing here talks to the network or to the game; it only reads the log files.
Distances are in game world units (a character is roughly 0.9-1.0 wide).
"""
import argparse
import collections
import csv
import glob
import json
import math
import os
import re
import statistics
import sys

NAME_RX = re.compile(r"^(bots|player|summary)-(\d{8}-\d{6})\.(jsonl|csv|json)$")


# --------------------------------------------------------------------------- helpers
def pct(vals, p):
    if not vals:
        return float("nan")
    s = sorted(vals)
    k = (len(s) - 1) * p
    lo, hi = int(math.floor(k)), int(math.ceil(k))
    if lo == hi:
        return s[lo]
    return s[lo] + (s[hi] - s[lo]) * (k - lo)


def fmt(x, nd=2):
    if x is None or (isinstance(x, float) and math.isnan(x)):
        return "-"
    if isinstance(x, float):
        return ("%." + str(nd) + "f") % x
    return str(x)


def dist_line(vals, nd=2):
    if not vals:
        return "n=0"
    return "n=%d  p10=%s  median=%s  p90=%s  max=%s" % (
        len(vals), fmt(pct(vals, .1), nd), fmt(pct(vals, .5), nd), fmt(pct(vals, .9), nd), fmt(max(vals), nd))


def table(rows, header=None):
    rows = [[str(c) for c in r] for r in rows]
    if header:
        rows.insert(0, [str(h) for h in header])
    if not rows:
        return ""
    widths = [max(len(r[i]) if i < len(r) else 0 for r in rows) for i in range(max(len(r) for r in rows))]
    out = []
    for n, r in enumerate(rows):
        out.append("  " + "  ".join(c.ljust(widths[i]) for i, c in enumerate(r)).rstrip())
        if header and n == 0:
            out.append("  " + "  ".join("-" * w for w in widths))
    return "\n".join(out)


def top(counter, n=10):
    return sorted(counter.items(), key=lambda kv: -kv[1])[:n]


def to_f(s):
    try:
        return float(s)
    except (TypeError, ValueError):
        return None


# --------------------------------------------------------------------------- loading
def find_sessions(folder):
    ids = collections.defaultdict(dict)
    for path in glob.glob(os.path.join(folder, "*")):
        m = NAME_RX.match(os.path.basename(path))
        if m:
            ids[m.group(2)][m.group(1)] = path
    return ids


def load_jsonl(path):
    events = []
    bad = 0
    with open(path, "r", encoding="utf-8", errors="replace") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                events.append(json.loads(line))
            except ValueError:
                bad += 1
    return events, bad


def load_csv(path):
    rows = []
    with open(path, "r", encoding="utf-8", errors="replace", newline="") as f:
        for r in csv.DictReader(f):
            for k in ("t", "val", "hp", "sp", "x", "y", "z", "en_dist", "en_dx", "en_dz", "en_hp"):
                if k in r:
                    r[k] = to_f(r[k])
            rows.append(r)
    return rows


# --------------------------------------------------------------------------- bots
def bot_report(events, out):
    bots = sorted({e["p"] for e in events if e.get("p")})
    if not bots:
        out.append("(no per-bot events)")
        return {}
    cfg = [e for e in events if e.get("ev") in ("cfg",)]
    skills = [e.get("v") for e in cfg if e.get("k") == "skill"]
    out.append("Events: %d   Bots seen: %s" % (len(events), ", ".join(bots)))
    if skills:
        out.append("Skill changes: " + " -> ".join(skills))
    stages = [e for e in events if e.get("ev") == "stage"]
    if stages:
        out.append("Stages: " + "; ".join("%s(n=%s)" % (s.get("scene"), s.get("n")) for s in stages))
    per = {}
    for b in bots:
        ev = [e for e in events if e.get("p") == b]
        join = next((e for e in ev if e.get("ev") == "join"), None)
        who = ("%s color %s" % (join.get("character"), join.get("color"))) if join else "?"
        out.append("")
        out.append("== %s  (%s) ==" % (b, who))
        c = collections.Counter(e["ev"] for e in ev)
        out.append("event counts: " + ", ".join("%s=%d" % kv for kv in sorted(c.items())))

        hits = [e for e in ev if e["ev"] == "hit"]
        hurts = [e for e in ev if e["ev"] == "hurt"]
        deaths = [e for e in ev if e["ev"] == "death"]
        kos = [e for e in ev if e["ev"] == "ko"]
        combos = [e for e in ev if e["ev"] == "combo"]
        dmg_out = sum(e.get("dmg", 0) for e in hits)
        dmg_in = sum(e.get("dmg", 0) for e in hurts) + sum(e.get("dmg", 0) for e in deaths)
        t_last = max([e.get("t", 0) for e in ev] or [0])
        t_first = min([e.get("t", 0) for e in ev] or [0])
        mins = max((t_last - t_first) / 60.0, 1e-9)
        out.append("hits landed %d (dmg %.0f), damage taken %.0f (%d hits), KOs %d, deaths %d  over %.1f min" % (
            len(hits), dmg_out, dmg_in, len(hurts) + len(deaths), len(kos), len(deaths), mins))
        out.append("per minute: dmg dealt %.1f, dmg taken %.1f, hits %.1f" % (dmg_out / mins, dmg_in / mins, len(hits) / mins))

        # time per activity category from decision change events
        acts = [e for e in ev if e["ev"] == "act"]
        cat_time = collections.Counter()
        for a, nxt in zip(acts, acts[1:]):
            cat_time[a.get("cat", "?")] += max(0.0, min(nxt["t"] - a["t"], 30.0))
        tot = sum(cat_time.values()) or 1.0
        if cat_time:
            out.append("time by activity (from decisions, approx): " + ", ".join(
                "%s %.0f%%" % (k, 100.0 * v / tot) for k, v in top(cat_time, 8)))

        # attacks
        if combos:
            lens = [e["len"] for e in combos]
            seqs = collections.Counter(e.get("seq", "") for e in combos)
            out.append("combos: %d  avg len %.2f  max %d  | length hist %s" % (
                len(combos), sum(lens) / len(lens), max(lens), dict(sorted(collections.Counter(lens).items()))))
            out.append("common attack strings: " + ", ".join("%s x%d" % kv for kv in top(seqs, 6)))
            out.append("distance at attack (combo avg): " + dist_line([e["d"] for e in combos if "d" in e]))
        if hits:
            by_move = collections.Counter(e.get("move", "") or "?" for e in hits)
            dm = collections.defaultdict(float)
            for e in hits:
                dm[e.get("move", "") or "?"] += e.get("dmg", 0)
            out.append("hits by move: " + ", ".join("%s x%d (%.0f)" % (k, v, dm[k]) for k, v in top(by_move, 8)))
            out.append("distance when a hit landed: " + dist_line([e["d"] for e in hits if "d" in e]))
        # specials / dodges / jumps
        marks = collections.Counter(e.get("k") for e in ev if e["ev"] == "mark")
        if marks:
            out.append("marks (rate-limited samples): " + ", ".join("%s=%d" % kv for kv in sorted(marks.items())))
        # 0.10.0 defence + doors (from rate-limited marks; exact totals are in the summary json)
        ptries = [e for e in ev if e["ev"] == "mark" and e.get("k") == "parry_try"]
        pok = sum(1 for e in ev if e["ev"] == "mark" and e.get("k") == "parry")
        pblk = sum(1 for e in ev if e["ev"] == "mark" and e.get("k") == "block_hit")
        pcatch = sum(1 for e in ev if e["ev"] == "mark" and e.get("k") == "catch")
        if ptries or pok or pblk or pcatch:
            out.append("defence marks: parry tries %d, parries %d, blocked hits %d, catches %d (samples are rate limited)" % (
                len(ptries), pok, pblk, pcatch))
            import re as _re
            ts = []
            for e in ptries:
                m = _re.search(r"t=([0-9.]+)", e.get("d", ""))
                if m:
                    ts.append(float(m.group(1)))
            if ts:
                out.append("  predicted time-to-hit when block was pressed: " + dist_line(ts, 3))
        doors = [e for e in ev if e["ev"] == "mark" and str(e.get("k", "")).startswith("door")]
        if doors:
            out.append("door marks: " + ", ".join("%s=%d" % kv for kv in sorted(collections.Counter(e["k"] for e in doors).items())))
        # 0.11.0 self-checks (marks; totals per kind are in the summary json "marks")
        giveups = [e for e in ev if e["ev"] == "mark" and e.get("k") == "give_up"]
        if giveups:
            gc = collections.Counter(str(e.get("d", "")).split(":")[0] for e in giveups)
            out.append("gave up (target / pickup / revive it could not reach, samples): " + ", ".join("%s x%d" % kv for kv in top(gc, 6)))
        skips = [e for e in ev if e["ev"] == "mark" and e.get("k") == "parry_skip"]
        if skips:
            out.append("parry skipped (samples): " + ", ".join("%s x%d" % kv for kv in top(collections.Counter(e.get("d", "?") for e in skips), 5)))
        v11 = collections.Counter(e.get("k") for e in ev if e["ev"] == "mark" and e.get("k") in (
            "special_fail", "special_off", "revive_hit", "grab_try", "grab_hit", "grab_throw", "release_begging",
            "crowd_backoff", "cornered", "dodge"))
        if v11:
            out.append("0.11 marks (samples): " + ", ".join("%s=%d" % kv for kv in sorted(v11.items())))
        # 0.13.0 checks
        sp_try = sum(1 for e in ev if e["ev"] == "mark" and e.get("k") == "special")
        sp_fail = sum(1 for e in ev if e["ev"] == "mark" and e.get("k") == "special_fail")
        if sp_try:
            out.append("specials: %d cast attempts, %d did not spend the meter (%.0f%% worked)" % (sp_try, sp_fail, 100.0 * (sp_try - sp_fail) / sp_try))
            sts = collections.Counter()
            for e in ev:
                if e["ev"] == "mark" and e.get("k") == "special_fail":
                    d = str(e.get("d", ""))
                    if "from " in d:
                        sts[d.split("from ")[-1].rstrip(")")] += 1
            if sts:
                out.append("  failed specials were pressed from: " + ", ".join("%s x%d" % kv for kv in top(sts, 6)))
        seqs = [str(e.get("seq", "")) for e in ev if e["ev"] == "combo"]
        if seqs:
            allp = sum(len(q) for q in seqs)
            jp = sum(q.count("J") for q in seqs)
            out.append("attack presses in combos: %d, of which jump attacks %d (%.0f%%)" % (allp, jp, 100.0 * jp / max(1, allp)))
        v13 = collections.Counter(e.get("k") for e in ev if e["ev"] == "mark" and e.get("k") in (
            "oscillate", "offscreen_skip", "pit_fall", "pits", "ally_call", "jump_attack"))
        if v13:
            out.append("0.13 marks (samples): " + ", ".join("%s=%d" % kv for kv in sorted(v13.items())))
        for e in ev:
            if e["ev"] == "mark" and e.get("k") in ("pit_fall", "pits", "oscillate", "ally_call"):
                out.append("  [%s %.0fs] %s: %s" % (e.get("p", "?"), e.get("t", 0), e["k"], e.get("d", "")))
        # 0.14.0 checks (boss fights): lane dodges, committed retreat, '?' damage sources, strafe flip-flops
        v14 = collections.Counter(e.get("k") for e in ev if e["ev"] == "mark" and e.get("k") in (
            "lane_dodge", "lane_blocked", "retreat_goal", "low_block", "dodge"))
        if v14:
            out.append("0.14 marks (samples): " + ", ".join("%s=%d" % kv for kv in sorted(v14.items())))
        for e in ev:
            if e["ev"] == "mark" and e.get("k") in ("lane_dodge", "retreat_goal", "low_block"):
                out.append("  [%s %.0fs] %s: %s" % (e.get("p", "?"), e.get("t", 0), e["k"], e.get("d", "")))
        # 0.15.0 checks: revive (counted hits), wall jump, bean ball blitz
        v15 = collections.Counter(e.get("k") for e in ev if e["ev"] == "mark" and e.get("k") in (
            "revive_move", "revive_target", "revive_press", "revive_contact", "revive_done", "revive_end",
            "wall_jump_try", "wall_jump_ok", "wall_jump_fail", "wall_jump_giveup", "climb_route",
            "minigame_enter", "ball_pickup", "ball_throw", "ball_hit", "ball_miss", "ball_giveup"))
        if v15:
            out.append("0.15 marks: " + ", ".join("%s=%d" % kv for kv in sorted(v15.items())))
            tgt = v15.get("revive_target", 0)
            con = v15.get("revive_contact", 0)
            if tgt:
                out.append("  revive: %d attempts, %d counted hits on a body (revive_contact), %d finished with the player back up" % (tgt, con, v15.get("revive_done", 0)))
            thr = v15.get("ball_throw", 0)
            if thr:
                hit_opp = sum(1 for e in ev if e["ev"] == "mark" and e.get("k") == "ball_hit" and str(e.get("d", "")).startswith("opponent"))
                out.append("  bean ball: %d throws, %d opponent hits, %d misses" % (thr, hit_opp, v15.get("ball_miss", 0)))
        for e in ev:
            if e["ev"] == "mark" and e.get("k") in ("revive_move", "revive_target", "revive_press", "revive_contact", "revive_done", "revive_end", "wall_jump_try", "wall_jump_ok", "wall_jump_fail", "wall_jump_giveup", "climb_route", "minigame_enter"):
                out.append("  [%s %.0fs] %s: %s" % (e.get("p", "?"), e.get("t", 0), e["k"], e.get("d", "")))
        # flip-flop detector: the decision category alternates A,B,A,B... with <= 0.5 s between changes, 6+ changes in a row
        runs = 0
        i = 0
        while i + 6 < len(acts):
            seg = acts[i:i + 7]
            cats = [a.get("cat") for a in seg]
            gaps_ok = all(seg[k + 1]["t"] - seg[k]["t"] <= 0.5 for k in range(6))
            if gaps_ok and len(set(cats)) == 2 and all(cats[k] != cats[k + 1] for k in range(6)):
                runs += 1
                out.append("  FLIP-FLOP t=%.1fs: %s (7 decisions within %.1fs)" % (seg[0]["t"], "/".join(sorted(set(cats))), seg[-1]["t"] - seg[0]["t"]))
                i += 7
            else:
                i += 1
        if runs:
            out.append("flip-flop runs found: %d (should be 0)" % runs)
        qsrc = collections.Counter()
        for e in hurts + deaths:
            b_ = str(e.get("by", ""))
            if b_.startswith("?"):
                qsrc[b_ + " [" + str(e.get("move", "")) + "]"] += e.get("dmg", 0)
        if qsrc:
            out.append("damage from unseen attackers (by '?...'): " + ", ".join("%s %.0f" % kv for kv in top(qsrc, 6)))
        # 0.12.0 marks
        v12 = collections.Counter(e.get("k") for e in ev if e["ev"] == "mark" and e.get("k") in (
            "shop_turn", "shop_buy", "shop_exit", "shop_watchdog", "run_special", "aerial_special", "grab_special",
            "wall_slide", "blocked", "pit_jump", "break_start", "ledge_try", "ledge_jump", "recruit_try", "recruit", "who",
            "moves", "moves_changed"))
        if v12:
            out.append("0.12 marks (samples): " + ", ".join("%s=%d" % kv for kv in sorted(v12.items())))
        for e in ev:
            if e["ev"] == "mark" and e.get("k") in ("shop_plan", "shop_buy", "shop_exit", "shop_watchdog", "moves", "moves_changed", "who", "menu_screen", "special", "recruit"):
                out.append("  [%s %.0fs] %s: %s" % (e.get("p", "?"), e.get("t", 0), e["k"], e.get("d", "")))
        blocks = sum(1 for a in acts if a.get("cat") == "block")
        dodges = sum(1 for a in acts if a.get("cat") == "dodge")
        out.append("block decisions %d, dodge decisions %d, retreat decisions %d, special decisions %d" % (
            blocks, dodges, sum(1 for a in acts if a.get("cat") == "retreat"), sum(1 for a in acts if a.get("cat") == "special")))

        # being hurt
        if hurts or deaths:
            by_enemy = collections.Counter()
            for e in hurts + deaths:
                by_enemy[e.get("by", "?")] += e.get("dmg", 0)
            out.append("damage taken from: " + ", ".join("%s %.0f" % kv for kv in top(by_enemy, 8)))
            by_cat = collections.Counter(e.get("cat", "?") for e in hurts + deaths)
            out.append("what the bot was doing when hurt: " + ", ".join("%s=%d" % kv for kv in top(by_cat, 8)))
            out.append("hurt while blocking/dodging: %d of %d" % (
                sum(1 for e in hurts + deaths if e.get("cat") in ("block", "dodge")), len(hurts) + len(deaths)))
        for d in deaths:
            out.append("  DEATH t=%.1fs by=%s while=%s near=%s pos=(%s,%s)" % (
                d["t"], d.get("by"), d.get("cat"), d.get("near"), fmt(d.get("x")), fmt(d.get("z"))))

        # stuck + idle
        stuck = [e for e in ev if e["ev"] == "stuck"]
        ends = [e for e in stuck if e.get("state") == "end"]
        stuck_total = sum(e.get("dur", 0) for e in ends)
        out.append("stuck episodes: %d  total %.1fs  longest %.1fs" % (
            len([e for e in stuck if e.get("state") == "begin"]), stuck_total, max([e.get("dur", 0) for e in ends] or [0])))
        for e in ends:
            if e.get("dur", 0) >= 2.0:
                out.append("  long stuck at t=%.0fs for %.1fs near (%s,%s)" % (e["t"] - e["dur"], e["dur"], fmt(e.get("x")), fmt(e.get("z"))))
        snaps = [e for e in ev if e["ev"] == "snap"]
        if snaps:
            enemy_snaps = [s for s in snaps if s.get("near", 0) > 0 or s.get("tgt")]
            idle_enemy = [s for s in enemy_snaps if s.get("cat") == "follow"]
            out.append("snapshots %d: bot was just 'following' while enemies were near in %d of %d snapshots (%.0f%%)" % (
                len(snaps), len(idle_enemy), len(enemy_snaps), 100.0 * len(idle_enemy) / max(1, len(enemy_snaps))))
            out.append("distance to P1: " + dist_line([s["lead"] for s in snaps if s.get("lead", -1) >= 0]))
            out.append("distance to target (snaps with a target): " + dist_line([s["d"] for s in snaps if "d" in s]))
            hps = [s["hp"] for s in snaps if "hp" in s]
            out.append("health over time: min %s, mean %s" % (fmt(min(hps) if hps else None), fmt(statistics.mean(hps) if hps else None)))
        per[b] = {
            "hits": len(hits), "dmg_out": dmg_out, "dmg_in": dmg_in, "deaths": len(deaths), "kos": len(kos),
            "mins": mins, "combo_avg": (sum(e["len"] for e in combos) / len(combos)) if combos else None,
            "hit_dist": [e["d"] for e in hits if "d" in e], "combo_dist": [e["d"] for e in combos if "d" in e],
            "block": blocks, "dodge": dodges, "stuck": stuck_total,
            "sprint": sum(1 for a in acts if a.get("cat") in ("sprint", "sprint_to")),
            "jump_attack": sum(1 for a in acts if a.get("cat") == "jump_attack"),
            "special": marks.get("special", 0),
        }
    return per


# --------------------------------------------------------------------------- player
def player_report(rows, out):
    if not rows:
        out.append("(no player rows)")
        return {}
    t0 = min(r["t"] for r in rows if r["t"] is not None)
    t1 = max(r["t"] for r in rows if r["t"] is not None)
    mins = max((t1 - t0) / 60.0, 1e-9)
    kinds = collections.Counter(r["kind"] for r in rows)
    out.append("rows: %d over %.1f min   kinds: %s" % (len(rows), mins, ", ".join("%s=%d" % kv for kv in sorted(kinds.items()))))
    stages = [r["name"] for r in rows if r["kind"] == "stage"]
    if stages:
        out.append("stages: " + "; ".join(stages))

    presses = collections.Counter(r["name"] for r in rows if r["kind"] == "press")
    dpress = collections.Counter(r["name"] for r in rows if r["kind"] == "dpress")
    out.append("button presses: " + ", ".join("%s=%d" % kv for kv in top(presses, 12)))
    if dpress:
        out.append("double-taps: " + ", ".join("%s=%d" % kv for kv in top(dpress, 8)))
    actions = collections.Counter(r["cls"] for r in rows if r["kind"] == "action")
    out.append("actions: " + ", ".join("%s=%d (%.1f/min)" % (k, v, v / mins) for k, v in top(actions, 14)))
    moves = collections.Counter(r["name"] for r in rows if r["kind"] == "action" and r["cls"] in ("attack", "jump_attack", "grab", "throw", "special"))
    out.append("attack moves/animations used: " + ", ".join("%s x%d" % kv for kv in top(moves, 12)))

    combos = [r for r in rows if r["kind"] == "combo"]
    clen = [int(r["val"]) for r in combos if r["val"]]
    cseq = collections.Counter(r["name"] for r in combos)
    if clen:
        out.append("combos: %d  avg len %.2f  max %d | length hist %s" % (
            len(clen), sum(clen) / len(clen), max(clen), dict(sorted(collections.Counter(clen).items()))))
        out.append("attack strings (X=light Y=heavy J=jump-X y=air-Y): " + ", ".join("%s x%d" % kv for kv in top(cseq, 10)))

    atk = [r for r in rows if r["kind"] == "action" and r["cls"] in ("attack", "jump_attack") and r["en_dist"] is not None]
    d_all = [r["en_dist"] for r in atk]
    dx = [r["en_dx"] for r in atk if r["en_dx"] is not None]
    dz = [abs(r["en_dz"]) for r in atk if r["en_dz"] is not None]
    out.append("attack range (nearest enemy when you swing): dist " + dist_line(d_all))
    out.append("   in front of you (dx, + = ahead):          " + dist_line(dx))
    out.append("   lane offset (|dz|):                       " + dist_line(dz))
    for cls in ("attack", "jump_attack"):
        v = [r["en_dist"] for r in atk if r["cls"] == cls]
        if v:
            out.append("   %-12s dist %s" % (cls, dist_line(v)))

    blocks = [r for r in rows if r["kind"] == "action" and r["cls"] == "block"]
    if blocks:
        vs = sum(1 for r in blocks if r.get("en_atk") == "1")
        out.append("blocks: %d  (%d while the nearest enemy was attacking/winding up = %.0f%%)" % (len(blocks), vs, 100.0 * vs / len(blocks)))
    holds = collections.defaultdict(list)
    for r in rows:
        if r["kind"] == "hold" and r["val"] is not None:
            holds[r["name"]].append(r["val"])
    for k, v in holds.items():
        out.append("hold %-8s %s s" % (k, dist_line(v)))

    hits = [r for r in rows if r["kind"] == "hit"]
    hurt = [r for r in rows if r["kind"] in ("hurt", "death")]
    dmg_out = sum(r["val"] or 0 for r in hits)
    dmg_in = sum(r["val"] or 0 for r in hurt)
    out.append("hits landed %d (dmg %.0f, %.1f/min); damage taken %.0f in %d hits; deaths %d; KOs %d" % (
        len(hits), dmg_out, dmg_out / mins, dmg_in, len(hurt), sum(1 for r in hurt if r["kind"] == "death"),
        sum(1 for r in hits if str(r.get("note", "")).startswith("KO"))))
    by_move = collections.Counter(r["name"] or "?" for r in hits)
    out.append("hits by move: " + ", ".join("%s x%d" % kv for kv in top(by_move, 10)))
    taken = collections.Counter()
    for r in hurt:
        taken[(r.get("note") or "?").split(" ")[0]] += r["val"] or 0
    if taken:
        out.append("damage taken from: " + ", ".join("%s %.0f" % kv for kv in top(taken, 8)))

    snaps = [r for r in rows if r["kind"] == "snap" and r["en_dist"] is not None]
    if snaps:
        d = [r["en_dist"] for r in snaps]
        out.append("spacing while enemies are around (1 Hz): " + dist_line(d))
        out.append("   share of time within 1.5 of an enemy: %.0f%%   beyond 4: %.0f%%" % (
            100.0 * sum(1 for x in d if x <= 1.5) / len(d), 100.0 * sum(1 for x in d if x > 4) / len(d)))
        out.append("   time spent running (dirs contain '!'): %.0f%% of snapshots" % (100.0 * sum(1 for r in snaps if "!" in (r.get("dirs") or "")) / len(snaps)))
    out.append("")
    return {
        "mins": mins, "combo_avg": (sum(clen) / len(clen)) if clen else None, "atk_dist": d_all,
        "hits": len(hits), "dmg_out": dmg_out, "dmg_in": dmg_in,
        "sprint": actions.get("sprint", 0), "dodge": actions.get("dodge", 0), "block": actions.get("block", 0),
        "jump_attack": actions.get("jump_attack", 0), "special": actions.get("special", 0), "grab": actions.get("grab", 0),
        "wall_jump": actions.get("wall_jump", 0),
    }


def compare(per_bots, per_player, out):
    if not per_bots or not per_player:
        return
    out.append("== You vs the bots (same session) ==")
    rows = []
    hdr = ["", "you"] + sorted(per_bots)
    def row(label, you, getter, nd=2):
        r = [label, fmt(you, nd) if you is not None else "-"]
        for b in sorted(per_bots):
            v = getter(per_bots[b])
            r.append(fmt(v, nd) if v is not None else "-")
        rows.append(r)
    row("play minutes", per_player["mins"], lambda b: b["mins"], 1)
    row("hits landed / min", per_player["hits"] / per_player["mins"], lambda b: b["hits"] / b["mins"], 1)
    row("damage dealt / min", per_player["dmg_out"] / per_player["mins"], lambda b: b["dmg_out"] / b["mins"], 1)
    row("damage taken / min", per_player["dmg_in"] / per_player["mins"], lambda b: b["dmg_in"] / b["mins"], 1)
    row("avg combo length", per_player["combo_avg"], lambda b: b["combo_avg"])
    row("median attack distance", pct(per_player["atk_dist"], .5), lambda b: pct(b["combo_dist"], .5))
    row("sprints / min (bots: sprint decisions)", per_player["sprint"] / per_player["mins"], lambda b: b["sprint"] / b["mins"], 1)
    row("jump attacks / min", per_player["jump_attack"] / per_player["mins"], lambda b: b["jump_attack"] / b["mins"], 1)
    row("blocks / min", per_player["block"] / per_player["mins"], lambda b: b["block"] / b["mins"], 1)
    row("dodges / min", per_player["dodge"] / per_player["mins"], lambda b: b["dodge"] / b["mins"], 1)
    row("specials / min", per_player["special"] / per_player["mins"], lambda b: b["special"] / b["mins"], 1)
    row("deaths", None, lambda b: b["deaths"], 0)
    row("stuck seconds", None, lambda b: b["stuck"], 1)
    out.append(table(rows, hdr))
    out.append("(bot rates count AI decisions/marks, not raw button presses, so treat them as rough.)")


def summary_report(path, out):
    try:
        with open(path, "r", encoding="utf-8") as f:
            s = json.load(f)
    except Exception as ex:  # noqa
        out.append("summary json unreadable: %s" % ex)
        return
    out.append("session %s  skill %s  version %s  duration %.0fs  final=%s" % (
        s.get("session"), s.get("skill"), s.get("version"), s.get("duration_sec", 0), s.get("final")))
    for st in s.get("stages", []):
        out.append("  stage %s %s  %.0fs  (%s)" % (st.get("n"), st.get("scene"), st.get("duration_sec", 0), st.get("reason")))
        for b, c in sorted(st.get("bots", {}).items()):
            out.append("    %s %-8s hits %-3s dmg %-5.0f taken %-5.0f KO %-2s deaths %-2s stuck %.1fs idle(w/ enemies) %.1fs" % (
                b, c.get("character"), c.get("hits_landed"), c.get("damage_dealt", 0), c.get("damage_taken", 0), c.get("kos"),
                c.get("deaths"), c.get("stuck_sec", 0), c.get("idle_with_enemies_sec", 0)))
        pl = st.get("player")
        if pl:
            out.append("    you      hits %-3s dmg %-5.0f taken %-5.0f KO %-2s deaths %-2s combos %s (avg %.2f)" % (
                pl.get("hits_landed"), pl.get("damage_dealt", 0), pl.get("damage_taken", 0), pl.get("kos"), pl.get("deaths"),
                pl.get("combos"), pl.get("combo_len_avg", 0)))
    tot = s.get("totals", {})
    if tot.get("player", {}).get("attack_range"):
        ar = tot["player"]["attack_range"]
        out.append("  your attack range (from summary): dist median %s, front-offset median %s, lane median %s" % (
            fmt(ar.get("dist", {}).get("median")), fmt(ar.get("front_offset", {}).get("median")), fmt(ar.get("lane_offset_abs", {}).get("median"))))


# --------------------------------------------------------------------------- main
def report_session(sid, files, only_compare=False):
    out = ["# River Bots session %s" % sid, ""]
    per_b, per_p = {}, {}
    if "summary" in files and not only_compare:
        out.append("## Mod summary")
        summary_report(files["summary"], out)
        out.append("")
    if "bots" in files:
        events, bad = load_jsonl(files["bots"])
        if not only_compare:
            out.append("## Bots  (%s%s)" % (os.path.basename(files["bots"]), ", %d unreadable lines" % bad if bad else ""))
        tmp = []
        per_b = bot_report(events, tmp)
        if not only_compare:
            out.extend(tmp)
            out.append("")
    if "player" in files:
        rows = load_csv(files["player"])
        if not only_compare:
            out.append("## You  (%s)" % os.path.basename(files["player"]))
        tmp = []
        per_p = player_report(rows, tmp)
        if not only_compare:
            out.extend(tmp)
    compare(per_b, per_p, out)
    return "\n".join(out)


def main(argv=None):
    ap = argparse.ArgumentParser(description="Summarize River Bots training logs.")
    ap.add_argument("folder", help="the RiverBots\\logs folder (or a copy of it)")
    ap.add_argument("--session", help="session id like 20261119-043012 (default: newest)")
    ap.add_argument("--all", action="store_true", help="report every session in the folder")
    ap.add_argument("--compare", action="store_true", help="only print the you-vs-bots table")
    ap.add_argument("--out", help="also write the report to this file")
    args = ap.parse_args(argv)

    ids = find_sessions(args.folder)
    if not ids:
        print("No River Bots log files found in %s" % args.folder, file=sys.stderr)
        return 2
    if args.session:
        pick = [args.session] if args.session in ids else []
        if not pick:
            print("Session %s not found. Available: %s" % (args.session, ", ".join(sorted(ids))), file=sys.stderr)
            return 2
    elif args.all:
        pick = sorted(ids)
    else:
        pick = [sorted(ids)[-1]]
    text = "\n\n".join(report_session(sid, ids[sid], args.compare) for sid in pick)
    print(text)
    if args.out:
        with open(args.out, "w", encoding="utf-8") as f:
            f.write(text + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
