using System;
using System.Collections.Generic;
using System.Globalization;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	// Bot-side event API (called from BotAI / BotSession) + JSONL writer helpers.
	internal static partial class Telemetry
	{
		private static JsonW BeginBot(string ev, int slot)
		{
			JsonW w = _jw;
			w.Reset();
			w.Begin();
			w.N("t", Now);
			w.S("ev", ev);
			if (slot >= 0)
			{
				w.S("p", "P" + (slot + 2));
			}
			w.I("stg", _stageNo);
			return w;
		}

		private static void EmitBot(JsonW w)
		{
			w.End();
			_botW.Write(w.ToString());
		}

		private static void RefillTokens(BotState b, float now)
		{
			float dt = now - b.LastTokenT;
			if (dt <= 0f)
			{
				return;
			}
			b.LastTokenT = now;
			b.Tokens = Math.Min(10f, b.Tokens + dt * 6f);
			b.MarkTokens = Math.Min(4f, b.MarkTokens + dt * 4f);
			b.HitTokens = Math.Min(10f, b.HitTokens + dt * 8f);
		}

		/// <summary>Map a BotAI action label to a short stable category.</summary>
		internal static string Cat(string label)
		{
			if (string.IsNullOrEmpty(label))
			{
				return "none";
			}
			if (label.StartsWith("fighting", StringComparison.Ordinal)) return "fight";
			if (label.StartsWith("jump attack", StringComparison.Ordinal)) return "jump_attack";
			if (label.StartsWith("jump (climb", StringComparison.Ordinal)) return "climb";
			if (label.StartsWith("blocking", StringComparison.Ordinal)) return "block";
			if (label.StartsWith("parrying", StringComparison.Ordinal)) return "parry";
			if (label.StartsWith("catching", StringComparison.Ordinal)) return "catch";
			if (label.StartsWith("door", StringComparison.Ordinal)) return "door";
			if (label.StartsWith("shop", StringComparison.Ordinal)) return "shop";
			if (label.StartsWith("breaking", StringComparison.Ordinal)) return "break";
			if (label.StartsWith("ledge", StringComparison.Ordinal)) return "ledge";
			if (label.StartsWith("grabbing loot", StringComparison.Ordinal)) return "loot";
			if (label.StartsWith("recruiting", StringComparison.Ordinal)) return "recruit";
			if (label.StartsWith("dodging", StringComparison.Ordinal)) return "dodge";
			if (label.StartsWith("holding", StringComparison.Ordinal)) return "hold";
			if (label.StartsWith("grabbing food", StringComparison.Ordinal)) return "food";
			if (label.StartsWith("grabbing", StringComparison.Ordinal)) return "grab";
			if (label.StartsWith("picking up weapon", StringComparison.Ordinal)) return "weapon";
			if (label.StartsWith("reviving", StringComparison.Ordinal)) return "revive";
			if (label.StartsWith("retreating", StringComparison.Ordinal)) return "retreat";
			if (label.StartsWith("special", StringComparison.Ordinal)) return "special";
			if (label.StartsWith("repositioning", StringComparison.Ordinal)) return "reposition";
			if (label.StartsWith("approaching", StringComparison.Ordinal)) return "approach";
			if (label.StartsWith("sprinting to", StringComparison.Ordinal)) return "sprint_to";
			if (label.StartsWith("sprinting", StringComparison.Ordinal)) return "sprint";
			if (label.StartsWith("following", StringComparison.Ordinal)) return "follow";
			if (label.StartsWith("downed", StringComparison.Ordinal)) return "downed";
			if (label.StartsWith("auto-continue", StringComparison.Ordinal)) return "auto_continue";
			if (label.StartsWith("error", StringComparison.Ordinal)) return "error";
			if (label.StartsWith("waiting", StringComparison.Ordinal)) return "waiting";
			// world-lock reasons from BotAI.WorldLockedReason
			return "locked";
		}

		private static bool IsLockedCat(string cat)
		{
			return cat == "locked" || cat == "shop" || cat == "waiting" || cat == "auto_continue" || cat == "error";
		}

		/// <summary>One call per bot per Update with the label BotAI chose. Cheap; writes only on change.</summary>
		public static void BotTick(int slot, string label, string tgtCls, uint tgtId, float tDist, float tDx, float tDz, bool stuck, float x, float z, float leadDist)
		{
			if (!BotsActive || slot < 0 || slot > 2)
			{
				return;
			}
			BotState b = _bs[slot];
			BotCounters c = _botStage[slot];
			float now = Now;
			float dt = b.LastBotTickT < 0f ? 0f : Mathf.Min(now - b.LastBotTickT, 0.25f);
			b.LastBotTickT = now;
			RefillTokens(b, now);
			string cat = Cat(label);

			if (b.BurstLen > 0 && now - b.LastAtk > 0.8f)
			{
				CloseBurst(slot, b, now);
			}

			b.Label = label;
			b.TgtCls = tgtCls ?? "";
			b.TgtDist = tDist;
			b.TgtDx = tDx;
			b.TgtDz = tDz;
			b.LeadDist = leadDist;

			// time accounting
			c.ActiveSec += dt;
			StatUtil.Bump(c.CatSec, cat, dt);
			if (IsLockedCat(cat))
			{
				c.LockedSec += dt;
			}
			float spd = 0f;
			if (b.HasLast && dt > 0.0001f)
			{
				float ddx = x - b.LastX;
				float ddz = z - b.LastZ;
				spd = Mathf.Sqrt(ddx * ddx + ddz * ddz) / dt;
			}
			b.LastX = x;
			b.LastZ = z;
			b.HasLast = true;
			if (cat == "follow" && spd < 0.05f)
			{
				c.IdleSec += dt;
				if (_enemyAlive > 0)
				{
					c.IdleWithEnemiesSec += dt;
				}
			}
			if (stuck)
			{
				c.StuckSec += dt;
			}
			if (stuck != b.Stuck)
			{
				b.Stuck = stuck;
				if (stuck)
				{
					b.StuckSince = now;
					c.StuckEvents++;
					JsonW w = BeginBot("stuck", slot);
					w.S("state", "begin").S("cat", cat).N("x", x).N("z", z).S("tgt", b.TgtCls);
					EmitBot(w);
				}
				else
				{
					JsonW w = BeginBot("stuck", slot);
					w.S("state", "end").N("dur", now - b.StuckSince).N("x", x).N("z", z);
					EmitBot(w);
				}
			}

			bool changed = cat != b.Cat || tgtId != b.TgtId;
			if (!changed)
			{
				return;
			}
			if (cat != b.Cat)
			{
				if (cat == "block")
				{
					c.Blocks++;
				}
				else if (cat == "special")
				{
					// counted by BotMark("special") when the button is pressed
				}
			}
			c.Decisions++;
			bool allow = b.Tokens >= 1f;
			string prevCat = b.Cat;
			b.Cat = cat;
			b.TgtId = tgtId;
			b.CatSince = now;
			if (!allow)
			{
				c.DecisionsDropped++;
				return;
			}
			b.Tokens -= 1f;
			Part p = _parts[slot + 1];
			JsonW wa = BeginBot("act", slot);
			wa.S("cat", cat).S("label", label).S("from", prevCat);
			if (tgtId != 0)
			{
				wa.S("tgt", b.TgtCls).I("tid", tgtId).N("d", tDist).N("dx", tDx).N("dz", tDz);
			}
			wa.N("hp", Pct(p.Hp, p.Max)).N("lead", leadDist);
			EmitBot(wa);
		}

		public static void BotTarget(int slot, string cls, uint id, float dist, int enemiesNear)
		{
			if (!BotsActive || slot < 0 || slot > 2)
			{
				return;
			}
			_botStage[slot].Targets++;
			BotState b = _bs[slot];
			RefillTokens(b, Now);
			if (b.Tokens < 1f)
			{
				return;
			}
			b.Tokens -= 1f;
			JsonW w = BeginBot("target", slot);
			w.S("tgt", cls).I("tid", id).N("d", dist).I("n_enemies", enemiesNear);
			EmitBot(w);
		}

		public static void BotAttack(int slot, string btn, float tDist)
		{
			if (!BotsActive || slot < 0 || slot > 2)
			{
				return;
			}
			BotState b = _bs[slot];
			float now = Now;
			if (b.BurstLen > 0 && now - b.LastAtk > 0.8f)
			{
				CloseBurst(slot, b, now);
			}
			_botStage[slot].AttackPresses++;
			if (b.BurstLen == 0)
			{
				b.BurstStart = now;
				b.BurstDistSum = 0f;
				b.Seq = "";
			}
			b.BurstLen++;
			b.LastAtk = now;
			b.BurstDistSum += tDist;
			if (b.Seq.Length < 24)
			{
				b.Seq += btn;
			}
		}

		private static void CloseBurst(int slot, BotState b, float now)
		{
			if (b.BurstLen <= 0)
			{
				return;
			}
			int len = b.BurstLen;
			b.BurstLen = 0;
			if (!BotsActive)
			{
				return;
			}
			BotCounters c = _botStage[slot];
			c.Combos++;
			c.ComboLenSum += len;
			if (len > c.ComboMax)
			{
				c.ComboMax = len;
			}
			JsonW w = BeginBot("combo", slot);
			w.I("len", len).S("seq", b.Seq).N("dur", b.LastAtk - b.BurstStart).N("d", b.BurstDistSum / len);
			EmitBot(w);
		}

		/// <summary>Discrete AI actions: special, dodge, jump, jump_attack, wall_jump, stuck_jump, interact, jump_gap.</summary>
		public static void BotMark(int slot, string kind, string detail)
		{
			if (!BotsActive || slot < 0 || slot > 2)
			{
				return;
			}
			BotState b = _bs[slot];
			BotCounters c = _botStage[slot];
			StatUtil.Bump(c.Marks, kind, 1);
			switch (kind)
			{
				case "special": c.Specials++; break;
				case "dodge": c.Dodges++; break;
				case "jump": c.Jumps++; break;
				case "jump_attack": c.JumpAttacks++; break;
				case "wall_jump": c.WallJumps++; break;
				case "parry_try": c.ParryTries++; break;
				case "parry": c.Parries++; break;
				case "block_hit": c.BlockReacts++; break;
				case "catch": c.Catches++; break;
				case "door_enter": c.DoorTrips++; break;
			}
			RefillTokens(b, Now);
			if (b.MarkTokens < 1f)
			{
				return;
			}
			b.MarkTokens -= 1f;
			JsonW w = BeginBot("mark", slot);
			w.S("k", kind);
			if (!string.IsNullOrEmpty(detail))
			{
				w.S("d", detail);
			}
			w.S("tgt", b.TgtCls).N("dist", b.TgtDist);
			EmitBot(w);
		}

		public static void BotRevive(int slot, uint netId)
		{
			if (!BotsActive || slot < 0 || slot > 2)
			{
				return;
			}
			BotState b = _bs[slot];
			float now = Now;
			if (b.ReviveTarget == netId && now - b.ReviveAt < 6f)
			{
				return;
			}
			b.ReviveTarget = netId;
			b.ReviveAt = now;
			_botStage[slot].Revives++;
		}

		public static void BotOn(int slot, string character, int color)
		{
			if (!_ready || _dead || !_cfg.BotLogging || slot < 0 || slot > 2)
			{
				return;
			}
			BotsActive = true;
			JsonW w = BeginBot("bot_on", slot);
			w.S("want_character", character).I("want_color", color).S("skill", _cfg.Skill);
			EmitBot(w);
		}

		public static void BotOff(int slot, string reason)
		{
			if (!_ready || _dead || slot < 0 || slot > 2)
			{
				return;
			}
			BotState b = _bs[slot];
			CloseBurst(slot, b, Now);
			if (BotsActive)
			{
				JsonW w = BeginBot("bot_off", slot);
				w.S("reason", reason);
				EmitBot(w);
			}
			b.Cat = "";
			b.TgtId = 0;
			b.Stuck = false;
			b.HasLast = false;
			b.LastBotTickT = -100f;
			_parts[slot + 1].Present = false;
		}

		private static void BotSnapshots(SimulationIteration iter, float now)
		{
			float hz = Mathf.Clamp(_cfg.SnapshotHz, 1f, 4f);
			if (now < _nextSnap)
			{
				return;
			}
			_nextSnap = now + 1f / hz;
			Part lead = _parts[0];
			for (int i = 0; i < 3; i++)
			{
				Part p = _parts[i + 1];
				if (!p.Present || p.Pawn == null)
				{
					continue;
				}
				BotState b = _bs[i];
				float ldist = -1f;
				if (lead.Pawn != null)
				{
					float dx = p.X - lead.X;
					float dz = p.Z - lead.Z;
					ldist = Mathf.Sqrt(dx * dx + dz * dz);
				}
				JsonW w = BeginBot("snap", i);
				w.N("x", p.X).N("y", p.Y).N("z", p.Z).N("hp", Pct(p.Hp, p.Max)).N("sp", Pct(p.Special, p.MaxSpecial));
				w.S("cat", b.Cat).S("st", p.State);
				if (b.TgtId != 0)
				{
					w.S("tgt", b.TgtCls).N("d", b.TgtDist);
				}
				w.N("lead", ldist).I("near", CountEnemiesNear(p.Pawn.Position, 6f)).B("stuck", b.Stuck);
				EmitBot(w);
			}
		}
	}
}
