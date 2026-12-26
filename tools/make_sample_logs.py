#!/usr/bin/env python3
"""Writes a small SYNTHETIC set of River Bots logs (same columns/fields the mod writes) so you can
try summarize_logs.py without playing:  python make_sample_logs.py sample-logs  &&  python summarize_logs.py sample-logs
The numbers are random; they are not real gameplay."""
import csv, json, os, random, sys

out = sys.argv[1] if len(sys.argv) > 1 else "sample-logs"
os.makedirs(out, exist_ok=True)
sid = "20261119-120000"
random.seed(9)
HDR = "t,stage,kind,name,cls,val,hp,sp,gnd,x,y,z,face,state,anim,dirs,n_en,en,en_dist,en_dx,en_dz,en_state,en_hp,en_atk,note".split(",")

# --- bots-*.jsonl
ev = []
def E(t, e, p=None, **kw):
    d = {"t": round(t, 2), "ev": e}
    if p: d["p"] = p
    d["stg"] = 1
    d.update(kw)
    ev.append(d)
E(0, "session", version="0.9.0", session=sid, skill="Normal", started="2026-11-19 12:00:00", snapshot_hz=3)
E(0.5, "stage", scene="World_01_Street", n=1)
for p, ch, col in (("P2", "Misako", 2), ("P3", "Kyoko", 1)):
    E(1, "bot_on", p, want_character=ch, want_color=col, skill="Normal")
    E(2, "join", p, character=ch, color=col, hp=1)
t = 5.0
for i in range(40):
    for p in ("P2", "P3"):
        cat = random.choice(["approach", "fight", "fight", "follow", "block", "sprint_to"])
        E(t, "act", p, cat=cat, label=cat, **{"from": "follow"}, tgt="Bruiser", tid=100 + i, d=round(random.uniform(.8, 5), 2), dx=1, dz=.2, hp=round(random.uniform(.4, 1), 2), lead=2.5)
        if cat == "fight":
            n = random.randint(1, 5)
            E(t + .5, "combo", p, len=n, seq=("XXXY"*3)[:n], dur=round(n*.2, 2), d=round(random.uniform(.9, 1.6), 2))
            E(t + .6, "hit", p, tgt="Bruiser", dmg=random.randint(8, 20), tgt_hp=.6, move=random.choice(["Misako_Jab", "Misako_Heavy"]), state="Attack", d=round(random.uniform(.9, 1.5), 2))
        if random.random() < .08:
            E(t + 1, "hurt", p, dmg=random.randint(5, 15), hp=.7, by="Bruiser", move="Bruiser_Punch", cat=cat, state="Idle", d=1.1, near=3, x=3, z=1)
        t += .35
E(t, "stuck", "P3", state="begin", cat="approach", x=12.5, z=0.5, tgt="")
E(t + 3.2, "stuck", "P3", state="end", dur=3.2, x=12.5, z=.5)
E(t + 4, "death", "P2", dmg=14, hp=0, by="Boss", move="Boss_Slam", cat="fight", state="Idle", d=1.0, near=4, x=8, z=1)
for k in range(30):
    for p in ("P2", "P3"):
        E(5 + k / 3, "snap", p, x=k, y=0, z=1, hp=round(random.uniform(.5, 1), 2), sp=.3, cat=random.choice(["follow", "fight"]), st="Idle", tgt="Bruiser", d=2, lead=round(random.uniform(1.5, 6), 2), near=2, stuck=False)
with open(os.path.join(out, "bots-%s.jsonl" % sid), "w") as f:
    for e in ev:
        f.write(json.dumps(e) + "\n")

# --- player-*.csv
rows = []
def R(t, kind, name="", cls="", val="", **kw):
    r = {h: "" for h in HDR}
    r.update(t="%.2f" % t, stage="World_01_Street", kind=kind, name=name, cls=cls, val=val, hp=".9", sp=".2", gnd="1", x="1", y="0", z="1",
           face="1", state="Idle", anim="", dirs="R", n_en="2", en="Bruiser", en_dist="%.2f" % random.uniform(.7, 2), en_dx="%.2f" % random.uniform(.5, 1.6),
           en_dz="%.2f" % random.uniform(-.4, .4), en_state="Walk", en_hp=".8", en_atk=random.choice(["0", "1"]), note="")
    r.update({k: v for k, v in kw.items()})
    rows.append(r)
R(0, "session", "0.9.0", note="skill=Normal"); 
t = 3
for i in range(60):
    R(t, "press", random.choice(["X", "X", "X", "Y", "A"]))
    if random.random() < .5:
        R(t + .02, "action", random.choice(["Jimmy_HeavyJab", "Jimmy_Cross"]), "attack", note="state=Attack")
    if random.random() < .15:
        R(t + .1, "action", "", "block", note="state=BlockIdle")
    if random.random() < .1:
        R(t + .2, "action", "", "sprint", dirs="R!")
    if random.random() < .2:
        n = random.randint(1, 4)
        R(t + .5, "combo", ("XXY" * 3)[:n], "", n, note="dur=.6")
    if random.random() < .3:
        R(t + .3, "hit", "Jimmy_HeavyJab", "", random.randint(8, 20), note="Bruiser hp=.5 by_state=Attack")
    if random.random() < .1:
        R(t + .4, "hurt", "Bruiser_Punch", "", random.randint(5, 12), note="Bruiser state=Idle")
    if i % 3 == 0:
        R(t + .8, "snap")
    t += .9
R(t, "hold", "A", "", .45)
with open(os.path.join(out, "player-%s.csv" % sid), "w", newline="") as f:
    w = csv.DictWriter(f, fieldnames=HDR)
    w.writeheader()
    w.writerows(rows)
print("wrote synthetic logs to", out)
