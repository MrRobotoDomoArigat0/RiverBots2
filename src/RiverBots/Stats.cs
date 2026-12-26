using System;
using System.Collections.Generic;

namespace RiverBots
{
	internal static class StatUtil
	{
		public static void Bump(Dictionary<string, int> d, string key, int n)
		{
			if (string.IsNullOrEmpty(key))
			{
				key = "?";
			}
			int v;
			d.TryGetValue(key, out v);
			d[key] = v + n;
		}

		public static void Bump(Dictionary<string, float> d, string key, float n)
		{
			if (string.IsNullOrEmpty(key))
			{
				key = "?";
			}
			float v;
			d.TryGetValue(key, out v);
			d[key] = v + n;
		}

		public static void Merge(Dictionary<string, int> into, Dictionary<string, int> from)
		{
			foreach (KeyValuePair<string, int> kv in from)
			{
				Bump(into, kv.Key, kv.Value);
			}
		}

		public static void Merge(Dictionary<string, float> into, Dictionary<string, float> from)
		{
			foreach (KeyValuePair<string, float> kv in from)
			{
				Bump(into, kv.Key, kv.Value);
			}
		}

		public static double Percentile(List<float> sorted, double p)
		{
			if (sorted == null || sorted.Count == 0)
			{
				return double.NaN;
			}
			double idx = (sorted.Count - 1) * p;
			int lo = (int)Math.Floor(idx);
			int hi = (int)Math.Ceiling(idx);
			if (lo == hi)
			{
				return sorted[lo];
			}
			return sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
		}
	}

	/// <summary>Per-bot counters for one stage (and, merged, for the whole session).</summary>
	internal sealed class BotCounters
	{
		public string Character = "";
		public int Color;
		public int Hits;
		public float DmgDealt;
		public int HitsTaken;
		public float DmgTaken;
		public int Kos;
		public int Deaths;
		public int AttackPresses;
		public int Combos;
		public int ComboLenSum;
		public int ComboMax;
		public int Specials;
		public int Dodges;
		public int Blocks;
		public int BlockReacts;
		public int ParryTries;
		public int Parries;
		public int Catches;
		public int DoorTrips;
		public int Jumps;
		public int JumpAttacks;
		public int WallJumps;
		public int StuckEvents;
		public int Revives;
		public int RevivesOk;
		public int WeaponsGot;
		public int Heals;
		public int Targets;
		public int Decisions;
		public int DecisionsDropped;
		public int FriendlyHitsDealt;
		public float StuckSec;
		public float IdleSec;
		public float IdleWithEnemiesSec;
		public float ActiveSec;
		public float LockedSec;
		public float MinHp = 1f;
		public readonly Dictionary<string, float> CatSec = new Dictionary<string, float>();
		public readonly Dictionary<string, int> MoveHits = new Dictionary<string, int>();
		public readonly Dictionary<string, float> MoveDmg = new Dictionary<string, float>();
		public readonly Dictionary<string, float> DmgFrom = new Dictionary<string, float>();
		public readonly Dictionary<string, int> Marks = new Dictionary<string, int>();

		public bool HasActivity()
		{
			return ActiveSec > 1f || Hits > 0 || HitsTaken > 0 || Deaths > 0;
		}

		public void Add(BotCounters o)
		{
			if (!string.IsNullOrEmpty(o.Character))
			{
				Character = o.Character;
				Color = o.Color;
			}
			Hits += o.Hits; DmgDealt += o.DmgDealt; HitsTaken += o.HitsTaken; DmgTaken += o.DmgTaken;
			Kos += o.Kos; Deaths += o.Deaths; AttackPresses += o.AttackPresses;
			Combos += o.Combos; ComboLenSum += o.ComboLenSum; ComboMax = Math.Max(ComboMax, o.ComboMax);
			Specials += o.Specials; Dodges += o.Dodges; Blocks += o.Blocks; BlockReacts += o.BlockReacts;
			ParryTries += o.ParryTries; Parries += o.Parries; Catches += o.Catches; DoorTrips += o.DoorTrips;
			Jumps += o.Jumps; JumpAttacks += o.JumpAttacks; WallJumps += o.WallJumps;
			StuckEvents += o.StuckEvents; Revives += o.Revives; RevivesOk += o.RevivesOk;
			WeaponsGot += o.WeaponsGot; Heals += o.Heals; Targets += o.Targets;
			Decisions += o.Decisions; DecisionsDropped += o.DecisionsDropped; FriendlyHitsDealt += o.FriendlyHitsDealt;
			StuckSec += o.StuckSec; IdleSec += o.IdleSec; IdleWithEnemiesSec += o.IdleWithEnemiesSec;
			ActiveSec += o.ActiveSec; LockedSec += o.LockedSec;
			MinHp = Math.Min(MinHp, o.MinHp);
			StatUtil.Merge(CatSec, o.CatSec);
			StatUtil.Merge(MoveHits, o.MoveHits);
			StatUtil.Merge(MoveDmg, o.MoveDmg);
			StatUtil.Merge(DmgFrom, o.DmgFrom);
			StatUtil.Merge(Marks, o.Marks);
		}

		public void Write(JsonW w, string key)
		{
			w.Begin(key);
			w.S("character", Character).I("color", Color);
			w.N("active_sec", ActiveSec).N("locked_sec", LockedSec);
			w.I("hits_landed", Hits).N("damage_dealt", DmgDealt);
			w.I("hits_taken", HitsTaken).N("damage_taken", DmgTaken);
			w.I("kos", Kos).I("deaths", Deaths).N("min_hp_pct", MinHp);
			w.I("attack_presses", AttackPresses);
			w.N("hit_rate", AttackPresses > 0 ? (double)Hits / AttackPresses : 0.0);
			w.I("combos", Combos).N("combo_len_avg", Combos > 0 ? (double)ComboLenSum / Combos : 0.0).I("combo_len_max", ComboMax);
			w.I("specials", Specials).I("dodges", Dodges).I("blocks", Blocks).I("blocked_hits", BlockReacts);
			w.I("parry_tries", ParryTries).I("parries", Parries).I("catches", Catches).I("door_trips", DoorTrips);
			w.I("jumps", Jumps).I("jump_attacks", JumpAttacks).I("wall_jump_tries", WallJumps);
			w.I("stuck_events", StuckEvents).N("stuck_sec", StuckSec);
			w.N("idle_sec", IdleSec).N("idle_with_enemies_sec", IdleWithEnemiesSec);
			w.I("revive_attempts", Revives).I("revives_ok", RevivesOk).I("weapons_picked", WeaponsGot).I("heals", Heals);
			w.I("targets_picked", Targets).I("decisions", Decisions).I("decisions_dropped", DecisionsDropped);
			w.I("friendly_hits_dealt", FriendlyHitsDealt);
			w.Dict("seconds_by_activity", CatSec);
			w.Dict("hits_by_move", MoveHits);
			w.Dict("damage_by_move", MoveDmg);
			w.Dict("damage_taken_from", DmgFrom);
			w.Dict("marks", Marks);
			w.End();
		}
	}

	/// <summary>Aggregates for what the human (P1) did.</summary>
	internal sealed class PlayerCounters
	{
		public float ActiveSec;
		public int Hits;
		public float DmgDealt;
		public int HitsTaken;
		public float DmgTaken;
		public int Kos;
		public int Deaths;
		public int Combos;
		public int ComboLenSum;
		public int ComboMax;
		public int Rows;
		public readonly Dictionary<string, int> Presses = new Dictionary<string, int>();
		public readonly Dictionary<string, int> Actions = new Dictionary<string, int>();
		public readonly Dictionary<string, float> StateSec = new Dictionary<string, float>();
		public readonly Dictionary<string, int> MoveHits = new Dictionary<string, int>();
		public readonly Dictionary<string, float> MoveDmg = new Dictionary<string, float>();
		public readonly Dictionary<string, float> DmgFrom = new Dictionary<string, float>();
		public readonly Dictionary<string, int> ComboLens = new Dictionary<string, int>();
		public readonly Dictionary<string, int> ComboSeqs = new Dictionary<string, int>();
		// Attack-start context samples (kept small).
		public readonly List<float> AtkFront = new List<float>();
		public readonly List<float> AtkLane = new List<float>();
		public readonly List<float> AtkDist = new List<float>();
		public readonly List<float> JumpHold = new List<float>();
		public readonly List<float> BlockHold = new List<float>();
		public int BlocksVsAttacker;
		public int BlocksTotal;

		private const int SampleCap = 4000;

		public static void AddSample(List<float> l, float v)
		{
			if (l.Count < SampleCap)
			{
				l.Add(v);
			}
		}

		public bool HasActivity()
		{
			return ActiveSec > 1f || Hits > 0 || HitsTaken > 0 || Combos > 0;
		}

		public void Add(PlayerCounters o)
		{
			ActiveSec += o.ActiveSec; Hits += o.Hits; DmgDealt += o.DmgDealt; HitsTaken += o.HitsTaken; DmgTaken += o.DmgTaken;
			Kos += o.Kos; Deaths += o.Deaths; Combos += o.Combos; ComboLenSum += o.ComboLenSum; ComboMax = Math.Max(ComboMax, o.ComboMax);
			Rows += o.Rows; BlocksVsAttacker += o.BlocksVsAttacker; BlocksTotal += o.BlocksTotal;
			StatUtil.Merge(Presses, o.Presses); StatUtil.Merge(Actions, o.Actions); StatUtil.Merge(StateSec, o.StateSec);
			StatUtil.Merge(MoveHits, o.MoveHits); StatUtil.Merge(MoveDmg, o.MoveDmg); StatUtil.Merge(DmgFrom, o.DmgFrom);
			StatUtil.Merge(ComboLens, o.ComboLens); StatUtil.Merge(ComboSeqs, o.ComboSeqs);
			for (int i = 0; i < o.AtkFront.Count; i++) AddSample(AtkFront, o.AtkFront[i]);
			for (int i = 0; i < o.AtkLane.Count; i++) AddSample(AtkLane, o.AtkLane[i]);
			for (int i = 0; i < o.AtkDist.Count; i++) AddSample(AtkDist, o.AtkDist[i]);
			for (int i = 0; i < o.JumpHold.Count; i++) AddSample(JumpHold, o.JumpHold[i]);
			for (int i = 0; i < o.BlockHold.Count; i++) AddSample(BlockHold, o.BlockHold[i]);
		}

		private static void WriteDist(JsonW w, string key, List<float> samples)
		{
			List<float> s = new List<float>(samples);
			s.Sort();
			w.Begin(key).I("n", s.Count);
			if (s.Count > 0)
			{
				w.N("p10", StatUtil.Percentile(s, 0.10)).N("median", StatUtil.Percentile(s, 0.5)).N("p90", StatUtil.Percentile(s, 0.90)).N("max", s[s.Count - 1]);
			}
			w.End();
		}

		public void Write(JsonW w, string key)
		{
			w.Begin(key);
			w.N("active_sec", ActiveSec).I("rows", Rows);
			w.I("hits_landed", Hits).N("damage_dealt", DmgDealt).I("hits_taken", HitsTaken).N("damage_taken", DmgTaken);
			w.I("kos", Kos).I("deaths", Deaths);
			w.I("combos", Combos).N("combo_len_avg", Combos > 0 ? (double)ComboLenSum / Combos : 0.0).I("combo_len_max", ComboMax);
			w.Dict("combo_length_histogram", ComboLens);
			w.Dict("combo_sequences", ComboSeqs);
			w.Dict("button_presses", Presses);
			w.Dict("actions", Actions);
			w.Dict("seconds_by_state", StateSec);
			w.Dict("hits_by_move", MoveHits);
			w.Dict("damage_by_move", MoveDmg);
			w.Dict("damage_taken_from", DmgFrom);
			w.I("blocks", BlocksTotal).I("blocks_while_enemy_attacking", BlocksVsAttacker);
			w.Begin("attack_range");
			WriteDist(w, "dist", AtkDist);
			WriteDist(w, "front_offset", AtkFront);
			WriteDist(w, "lane_offset_abs", AtkLane);
			w.End();
			WriteDist(w, "jump_hold_sec", JumpHold);
			WriteDist(w, "block_hold_sec", BlockHold);
			w.End();
		}
	}
}
