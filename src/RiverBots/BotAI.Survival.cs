using System;
using System.Collections.Generic;
using RCG;
using RCG.Buffs.Actions;
using RCG.Rollback;
using RCG.UI;
using RCG.Rollback.Components;
using RCG.Rollback.Components.CustomEnemies.FemBot;
using RCG.Rollback.Components.Minigames.Beanball;
using RCG.Rollback.Components.Minigames.FireHall;
using RCG.Rollback.Components.Minigames.Yeeting;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.11.0 additions, all from the test10 logs and the game's own tips:
	///  - who counts as a target (never begging / spawning / hidden / held enemies),
	///  - pickups: food is picked up by TOUCHING it (PickupEntity.Interact on bounds overlap, no button), weapons need
	///    X while the two detection boxes overlap; both are time boxed and bannable,
	///  - reviving a downed player = hitting the body (PlayerEntityDeathLie_Down -> GetHit -> angel.Hit(0.25)),
	///  - holding a grabbed enemy (attack / throw), or letting a begging one go so P1 can recruit it,
	///  - retreating when hurt, backing out of crowds, and the special-button sanity check.
	/// </summary>
	internal static partial class BotAI
	{
		private static readonly uint[] _slotTarget = new uint[3];

		// ---------- bans ----------

		private static bool IsBanned(Memory mem, uint id, float now)
		{
			float until;
			if (mem.Ban.TryGetValue(id, out until))
			{
				if (now < until)
				{
					return true;
				}
				mem.Ban.Remove(id);
			}
			return false;
		}

		private static void BanId(Memory mem, int slot, uint id, float now, float seconds, string why)
		{
			if (mem.Ban.Count > 48)
			{
				mem.Ban.Clear();
			}
			mem.Ban[id] = now + seconds;
			Telemetry.BotMark(slot, "give_up", why);
		}

		// ---------- enemy filters ----------

		internal static bool IsBegging(EnemyNetworkEntity e)
		{
			try
			{
				return e.StateMachine.GetCurrentStateAs<EnemyEntityBegging>() != null
				       || e.StateMachine.GetCurrentStateAs<EnemyEntityBeggingEnd>() != null;
			}
			catch
			{
				return false;
			}
		}

		/// <summary>True for an enemy a bot may attack or walk up to.</summary>
		private static bool Targetable(SimulationIteration iter, EnemyNetworkEntity e)
		{
			if (e == null || !Alive(iter, e))
			{
				return false;
			}
			try
			{
				if (e.IsRecruit)
				{
					return false;
				}
				var sm = e.StateMachine;
				if (sm.GetCurrentStateAs<EnemyEntityBegging>() != null
				    || sm.GetCurrentStateAs<EnemyEntityBeggingEnd>() != null
				    || sm.GetCurrentStateAs<EnemyEntityHidden>() != null
				    || sm.GetCurrentStateAs<EnemeyEntitySpawnIn>() != null
				    || sm.GetCurrentStateAs<EnemyEntitySpawnIntroDoor>() != null
				    || sm.GetCurrentStateAs<EnemyEntitySpawnIntroRunIn>() != null
				    || sm.GetCurrentStateAs<EnemyEntitySpawnFromDoor_Wait>() != null
				    || sm.GetCurrentStateAs<EnemyEntitySpawnFromDoor_Walk>() != null
				    || sm.GetCurrentStateAs<EnemyEntityRecruit>() != null
				    || sm.GetCurrentStateAs<EnemyEntityRecruitJumpOffScreen>() != null
				    || sm.GetCurrentStateAs<EnemyEntitySlaveIdle>() != null
				    // an enemy carried overhead (by anyone) sits on its holder and is not a target
				    || sm.GetCurrentStateAs<EnemyEntityAsWeaponHeld>() != null)
				{
					return false;
				}
			}
			catch
			{
			}
			return true;
		}

		/// <summary>Counts a swing; after many swings without the target losing health, ban it for a while.</summary>
		private static void CountSwing(BotSession session, SimulationIteration iter, EnemyNetworkEntity target, float now, Memory mem)
		{
			try
			{
				float hpT = SafeRatio(target.GetStamina(iter), target.MaxStamina(iter));
				if (mem.SwingId != target.NetID)
				{
					mem.SwingId = target.NetID;
					mem.SwingCount = 0;
					mem.SwingHp = hpT;
					mem.Whiffs = 0;
					return;
				}
				if (hpT < mem.SwingHp - 0.002f)
				{
					mem.SwingHp = hpT;
					mem.SwingCount = 0;
					mem.Whiffs = 0;
					return;
				}
				mem.SwingCount++;
				mem.Whiffs = mem.SwingCount;
				// 0.13.0: 9 presses without any damage (was 12): the reach shrinks after 2 whiffs (see Fight), then it gives up
				if (mem.SwingCount >= 9)
				{
					mem.SwingCount = 0;
					BanId(mem, session.SlotIndex, target.NetID, now, 6f, "swinging at nothing: " + NameOf(target));
				}
			}
			catch
			{
			}
		}

		// ---------- pickups ----------

		private static PickupEntity FindFood(SimulationIteration iter, PlayerEntity bot, float maxDist, Memory mem, float now)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<PickupEntity> list);
				if (list == null)
				{
					return null;
				}
				PickupEntity best = null;
				float bestD = maxDist;
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					StatPickupEntity p = list[i] as StatPickupEntity;
					if (p == null || p.m_stat != AddStatValue.StatType.Stamina || !p.InteractionActive || IsBanned(mem, p.NetID, now) || IsDead(mem, p.NetID))
					{
						continue;
					}
					if (Mathf.Abs(p.Position.y - bot.Position.y) > 1.5f)
					{
						continue;
					}
					float d = (Flatten(p.Position) - Flatten(bot.Position)).magnitude;
					if (d < bestD)
					{
						bestD = d;
						best = p;
					}
				}
				return best;
			}
			catch
			{
				return null;
			}
		}

		private static float width3(float maxDist)
		{
			return maxDist * 0.43f;
		}

		private static WeaponEntity FindFreeWeapon(SimulationIteration iter, PlayerEntity bot, float maxDist, Memory mem, float now)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<WeaponEntity> list);
				if (list == null)
				{
					return null;
				}
				WeaponEntity best = null;
				float bestD = maxDist;
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					WeaponEntity w = list[i];
					if (w == null || IsBanned(mem, w.NetID, now) || IsDead(mem, w.NetID))
					{
						continue;
					}
					// Only ordinary lying-around weapons: not quest items, minigame props, ghost traps, bean balls.
					if (w is WeaponEntity_Quest || w is FireHallDialEntity || w is YeetCrateEntity || w is BeanballWeaponEntity || w is GhostTrapPickup)
					{
						continue;
					}
					try
					{
						if (w.StateMachine == null || w.StateMachine.GetCurrentStateAs<WeaponEntity.WeaponGroundIdle>() == null || !w.InteractionActive)
						{
							continue;
						}
					}
					catch
					{
						continue;
					}
					if (Mathf.Abs(w.Position.y - bot.Position.y) > 1.2f || OverPit(w.Position, 0.6f))
					{
						continue;
					}
					if (!OnScreen(w.Position, 0.03f) && (Flatten(w.Position) - Flatten(bot.Position)).magnitude > width3(maxDist))
					{
						continue;
					}
					float d = (Flatten(w.Position) - Flatten(bot.Position)).magnitude;
					if (d < bestD)
					{
						bestD = d;
						best = w;
					}
				}
				return best;
			}
			catch
			{
				return null;
			}
		}

		/// <summary>
		/// Walk onto an item until the bot's detection box overlaps the item's (that is how the game picks things up),
		/// then press X for weapons (food needs no button). Gives up after no progress / too long / too many presses.
		/// Returns null when it gave up (the caller carries on with something else).
		/// </summary>
		private static string ReachItem(BotSession session, PlayerEntity bot, uint id, Bounds itemBounds, float width, float now, Memory mem, string label, bool press, float maxSeconds)
		{
			// 0.13.0: HARD time cap per object, independent of "progress" (test12: Billy spent 60 s on one blocked coin,
			// because tiny moves kept resetting the progress timer and the id kept alternating). The time is summed
			// per object over the whole stage, then the object goes on this bot's dead list until the stage changes.
			if (IsDead(mem, id))
			{
				return null;
			}
			float dtc = now - mem.PickLastAt;
			mem.PickLastAt = now;
			if (dtc < 0f || dtc > 0.5f)
			{
				dtc = 0f;
			}
			float spent;
			mem.PickSpent.TryGetValue(id, out spent);
			spent += dtc;
			mem.PickSpent[id] = spent;
			float cap = press ? 5.5f : 4.5f;
			bool osc = spent > 1.5f && Oscillating(mem, now, width);
			if (spent > cap || osc)
			{
				if (osc && now - mem.OscMarkAt > 3f)
				{
					mem.OscMarkAt = now;
					Telemetry.BotMark(session.SlotIndex, "oscillate", label + ": walking back and forth");
				}
				MarkDead(mem, session.SlotIndex, id, label + ": " + (osc ? "going back and forth" : "time cap " + cap.ToString("0.0") + " s"));
				BanId(mem, session.SlotIndex, id, now, 120f, label + ": gave up");
				mem.PickId = 0;
				return null;
			}
			if (mem.PickId != id)
			{
				mem.PickId = id;
				mem.PickSince = now;
				mem.PickProgressAt = now;
				mem.PickBest = 999f;
				mem.PickPresses = 0;
				mem.PickOverlapSince = -1f;
			}
			Vector3 c = itemBounds.center;
			Vector3 d = c - bot.Position;
			d.y = 0f;
			float dist = d.magnitude;
			if (dist < mem.PickBest - 0.2f)
			{
				mem.PickBest = dist;
				mem.PickProgressAt = now;
			}
			bool overlap = false;
			try
			{
				overlap = bot.DetectionBounds.Intersects(itemBounds);
			}
			catch
			{
			}
			if (overlap)
			{
				if (mem.PickOverlapSince < 0f)
				{
					mem.PickOverlapSince = now;
				}
				if (press)
				{
					if (now >= mem.NextPickPress)
					{
						session.Press(PlayerInput.X);
						mem.NextPickPress = now + 0.4f;
						mem.PickPresses++;
						Telemetry.BotMark(session.SlotIndex, "interact_press", label);
					}
					if (mem.PickPresses > 4)
					{
						BanId(mem, session.SlotIndex, id, now, 60f, label + ": pressed X on it, nothing happened");
						mem.PickId = 0;
						return null;
					}
				}
				else if (now - mem.PickOverlapSince > 1.5f)
				{
					BanId(mem, session.SlotIndex, id, now, 60f, label + ": touched it, nothing happened");
					mem.PickId = 0;
					return null;
				}
				UpdateStuck(bot, now, mem, moving: false);
				return label;
			}
			mem.PickOverlapSince = -1f;
			if (now - mem.PickProgressAt > 2.0f || now - mem.PickSince > Mathf.Min(maxSeconds, cap))
			{
				BanId(mem, session.SlotIndex, id, now, 45f, label + ": cannot get there");
				mem.PickId = 0;
				return null;
			}
			MoveExact(session, bot, c, width * 0.1f, 0.05f, dist > width * 4f, now, mem);
			return label;
		}


		private static uint _femBotHeadLogId;

		/// <summary>If this bot is holding a FemBot head, throw it with Y. Null if not holding one.</summary>
		private static string FemBotHeadThrowTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float now, Memory mem)
		{
			FemBotHeadEntity head = null;
			try
			{
				head = bot.HeldWeapon(iter) as FemBotHeadEntity;
			}
			catch
			{
			}
			if (head == null)
			{
				return null;
			}
			bool canThrow = true;
			try
			{
				canThrow = head.CanThrow;
			}
			catch
			{
			}
			if (!bot.IsGrounded)
			{
				return "holding FemBot head (waiting to land)";
			}
			if (now >= mem.NextCarryThrow)
			{
				session.Press(PlayerInput.Y);
				mem.NextCarryThrow = now + 0.35f;
				if (_femBotHeadLogId != head.NetID)
				{
					_femBotHeadLogId = head.NetID;
					string detail = canThrow ? "throwing FemBot head with Y" : "Y on FemBot head, CanThrow is false so the game drops it";
					BotLog.Info("P" + session.DisplaySlot + " fembot_head_throw: " + detail);
					Telemetry.BotMark(session.SlotIndex, "fembot_head_throw", detail);
				}
			}
			return canThrow ? "throwing FemBot head" : "dropping FemBot head";
		}

		// ---------- holding a grabbed enemy ----------

		private static string HoldTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem)
		{
			// 0.31.0: a FemBot head is a weapon object, not an EnemyNetworkEntity, so the carried-enemy throw never saw it.
			// Throwing it (Y) marks it to break when it lands, which is how the broken FemBot can be finished.
			string headThrow = FemBotHeadThrowTick(session, iter, bot, now, mem);
			if (headThrow != null)
			{
				return headThrow;
			}

			// 0.27.0: carrying a downed enemy overhead (stored in HeldWeapon as EnemyNetworkEntity, not PlayerEntityMasterIdle)
			EnemyNetworkEntity carried = null;
			try
			{
				carried = bot.HeldWeapon(iter) as EnemyNetworkEntity;
			}
			catch
			{
			}
			if (carried != null)
			{
				return CarryEnemyTick(session, iter, bot, lead, width, carried, now, mem);
			}
			mem.CarryThrowLogId = 0;
			mem.CarryId = 0;

			PlayerEntityMasterIdle mi = null;
			try
			{
				mi = bot.StateMachine.GetCurrentStateAs<PlayerEntityMasterIdle>();
			}
			catch
			{
			}
			if (mi == null)
			{
				mem.HoldHits = 0;
				mem.RecruitTries = 0;
				return null;
			}
			try
			{
				EnemyNetworkEntity en = mi.Slave(iter) as EnemyNetworkEntity;
				if (en != null && IsBeggingNow(iter, en))
				{
					// 0.12.0 / 0.26.0: recruit it (into an empty slot, or into slot 2 when full if it is a new recruit),
					// unless a human who still has a free slot is close or a human is holding it.
					string rec = RecruitHeld(session, iter, bot, lead, width, en, now, mem);
					if (rec != null)
					{
						return rec;
					}
					// otherwise let go (a human with a free slot is close, it is already unlocked and slots are full, or 5 tries failed).
					if (now >= mem.NextReleaseHold)
					{
						session.Press(PlayerInput.RBumper);
						mem.NextReleaseHold = now + 0.8f;
						Telemetry.BotMark(session.SlotIndex, "release_begging", "");
					}
					return "holding begging enemy (letting go)";
				}
			}
			catch
			{
			}
			// 0.12.0: a grab special (Grab, Special) when the character owns one and the meter pays for it
			if (now >= mem.NextGrabSpecial && now >= mem.SpecialOffUntil)
			{
				try
				{
					BotBook gb = GetBook(session, iter, bot, now);
					float gsp = 0f;
					try { gsp = bot.GetSpecial(iter); } catch { }
					if (gb.Valid)
					{
						BotMove gm = FindUsable(gb, DisplayData.MoveType.Grab, gsp, m => m.Special) ?? FindUsable(gb, DisplayData.MoveType.Grab_Behind, gsp, m => m.Special);
						if (gm != null)
						{
							session.Press(PlayerInput.B);
							mem.NextGrabSpecial = now + 6f;
							mem.NextHoldHit = now + 0.5f;
							Telemetry.BotMark(session.SlotIndex, "grab_special", gm.Name);
							return "holding enemy (special)";
						}
					}
				}
				catch
				{
				}
				mem.NextGrabSpecial = now + 2f;
			}
			if (now >= mem.NextHoldHit)
			{
				bool throwIt = mem.HoldHits % 4 == 3;
				session.Press(throwIt ? PlayerInput.Y : PlayerInput.X);
				if (throwIt)
				{
					Telemetry.BotMark(session.SlotIndex, "grab_throw", "");
				}
				else if (mem.HoldHits % 4 == 0)
				{
					Telemetry.BotMark(session.SlotIndex, "grab_hit", "(first of a string)");
				}
				mem.HoldHits++;
				mem.NextHoldHit = now + 0.22f;
			}
			return "holding enemy";
		}

		/// <summary>
		/// Carried enemy overhead (HeldWeapon is EnemyNetworkEntity). The game treats a carried enemy like a two-handed
		/// weapon: X swings it (PlayerEntityObjectSwing plays "human_weapon" for an EnemyNetworkEntity), Y throws it,
		/// and it can be walked around with (no jumping: TwoHanded = WeighedDown). It wriggles free after about 4 s
		/// (EnemyEntityAsWeaponHeld, m_HumanAsWeapon_HoldTime).
		/// 0.27.0 stood still on "aiming carried" (needTurn used 0.25, FaceToward ignores dx within 0.30).
		/// Now: while other enemies are around, return null so the normal fight / follow logic moves and swings (X) with it.
		/// With no other enemy around, face a direction and throw it away (Y); if the turn is not done after 0.5 s, throw anyway.
		/// Safety: after 3.2 s of carrying it is thrown no matter what.
		/// </summary>
		private static string CarryEnemyTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, EnemyNetworkEntity carried, float now, Memory mem)
		{
			if (mem.CarryId != carried.NetID)
			{
				mem.CarryId = carried.NetID;
				mem.CarrySince = now;
				mem.CarryThrowSince = -1f;
				mem.CarryFightLogged = false;
			}
			float held = now - mem.CarrySince;

			// Existing begging check kept as is (carried enemies are not expected to beg); it only takes over if it decides to recruit.
			try
			{
				if (IsBeggingNow(iter, carried))
				{
					string rec = RecruitHeld(session, iter, bot, lead, width, carried, now, mem);
					if (rec != null)
					{
						return rec;
					}
				}
			}
			catch
			{
			}

			Vector3 bp = bot.Position;
			EnemyNetworkEntity aimTarget = null;
			float bestD = float.MaxValue;
			try
			{
				iter.GetEntities(out IRestrictedList<EnemyNetworkEntity> list);
				if (list != null)
				{
					for (int i = 0; i < list.RestrictedCount; i++)
					{
						EnemyNetworkEntity e = list[i];
						if (e == null || e.NetID == carried.NetID || !Targetable(iter, e) || IsBanned(mem, e.NetID, now))
						{
							continue;
						}
						float d = (Flatten(e.Position) - Flatten(bp)).magnitude;
						if (d < bestD)
						{
							bestD = d;
							aimTarget = e;
						}
					}
				}
			}
			catch
			{
			}

			bool enemiesAround = aimTarget != null && bestD <= width * 14f;
			if (enemiesAround && held < 3.2f)
			{
				// Carry it like a bike: normal logic walks, follows and swings (X swings the held enemy).
				mem.CarryThrowSince = -1f;
				if (!mem.CarryFightLogged)
				{
					mem.CarryFightLogged = true;
					string d1 = NameOf(carried) + ", nearest " + NameOf(aimTarget) + " at " + bestD.ToString("0.0");
					BotLog.Info("P" + session.DisplaySlot + " carry_fight: carrying " + d1);
					Telemetry.BotMark(session.SlotIndex, "carry_fight", d1);
				}
				return null;
			}

			// No other enemy around (or carried too long): throw it away.
			if (mem.CarryThrowSince < 0f)
			{
				mem.CarryThrowSince = now;
			}
			float aimDx = 0f;
			bool haveAim = false;
			if (aimTarget != null)
			{
				aimDx = aimTarget.Position.x - bp.x;
				haveAim = true;
			}
			else
			{
				try
				{
					Camera cam = Camera.main;
					if (cam != null)
					{
						aimDx = cam.transform.position.x - bp.x;
						haveAim = true;
					}
				}
				catch
				{
				}
				if (!haveAim && lead != null)
				{
					aimDx = lead.Position.x - bp.x;
					haveAim = true;
				}
			}
			// Turn only when FaceToward will actually press a direction (|dx| > 0.3), and never longer than 0.5 s.
			bool needTurn = haveAim && Mathf.Abs(aimDx) > 0.3f && ((aimDx < 0f) != bot.FacingLeft);
			if (needTurn && now - mem.CarryThrowSince < 0.5f && held < 3.2f)
			{
				FaceToward(session, aimDx);
				return "aiming carried " + NameOf(carried);
			}
			if (now >= mem.NextCarryThrow)
			{
				if (haveAim && Mathf.Abs(aimDx) > 0.3f && !needTurn)
				{
					FaceToward(session, aimDx);
				}
				session.Press(PlayerInput.Y);
				mem.NextCarryThrow = now + 0.35f;
				if (mem.CarryThrowLogId != carried.NetID)
				{
					mem.CarryThrowLogId = carried.NetID;
					string detail = NameOf(carried) + (enemiesAround ? " (carried too long)" : (aimTarget != null ? " toward far " + NameOf(aimTarget) : " away, no enemies around"))
						+ (needTurn ? ", turn not finished" : "") + ", held " + held.ToString("0.0") + " s";
					BotLog.Info("P" + session.DisplaySlot + " carry_throw: " + detail);
					Telemetry.BotMark(session.SlotIndex, "carry_throw", detail);
				}
			}
			return "throwing carried " + NameOf(carried);
		}

		// ---------- retreat / spacing ----------

		/// <summary>
		/// Retreat (0.14.0: ONE committed goal with hysteresis). test13: at 1.5 % health P2 / P3 switched between "retreating"
		/// (an enemy within 6.5 widths) and "sprinting" back to the follow slot (nobody close any more) every 0.2 s for 5 s.
		/// Now the goal (away from the enemies, towards P1 when P1 is up and not in the fight) is picked once and kept for
		/// at least 2.5 s; after arriving the bot stays put until no enemy has been near for 3 s; when an enemy is right
		/// next to a nearly-dead bot it holds block (facing him) instead of running into him.
		/// </summary>
		private static string Flee(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem, string label)
		{
			Vector3 sum = Vector3.zero;
			int n = 0;
			float dmin = 999f;
			EnemyNetworkEntity nearest = null;
			try
			{
				iter.GetEntities(out IRestrictedList<EnemyNetworkEntity> list);
				if (list != null)
				{
					for (int i = 0; i < list.RestrictedCount; i++)
					{
						EnemyNetworkEntity e = list[i];
						if (e == null || !Targetable(iter, e))
						{
							continue;
						}
						float d = (Flatten(e.Position) - Flatten(bot.Position)).magnitude;
						if (d <= width * 6.5f)
						{
							sum += Flatten(e.Position);
							n++;
							if (d < dmin)
							{
								dmin = d;
								nearest = e;
							}
						}
					}
				}
			}
			catch
			{
			}
			float hp = 1f;
			try { hp = SafeRatio(bot.GetStamina(iter), bot.MaxStamina(iter)); } catch { }
			if (n > 0)
			{
				mem.RetreatThreatAt = now;
			}

			// nearly dead and an enemy is right here: guard, facing him, instead of turning our back or running into him
			if (nearest != null && hp < 0.25f)
			{
				bool inBlock = now < mem.LowBlockUntil;
				if (!inBlock && dmin < width * 1.5f && now >= mem.NextLowBlock)
				{
					mem.LowBlockUntil = now + 1.0f;
					mem.NextLowBlock = now + 2.5f;
					inBlock = true;
					Telemetry.BotMark(session.SlotIndex, "low_block", "guarding against " + NameOf(nearest));
				}
				if (inBlock)
				{
					FaceToward(session, nearest.Position.x - bot.Position.x);
					session.Hold(PlayerInput.RBumper, true);
					return "blocking (low health) " + NameOf(nearest);
				}
			}

			bool committed = mem.RetreatSet && now < mem.RetreatUntil;
			if (n == 0 && !committed)
			{
				if (mem.RetreatSet && now - mem.RetreatThreatAt < 3f)
				{
					UpdateStuck(bot, now, mem, moving: false);
					return "retreating (holding)";
				}
				mem.RetreatSet = false;
				mem.RetreatSince = -1f;
				return null;
			}

			if (mem.RetreatSet && (Flatten(mem.RetreatGoal) - Flatten(bot.Position)).magnitude < width * 1.2f)
			{
				// arrived: keep the spot (no re-pick, no sprint back) until enemies show up again
				mem.RetreatUntil = now;
				committed = false;
				if (n == 0)
				{
					if (now - mem.RetreatThreatAt < 3f)
					{
						UpdateStuck(bot, now, mem, moving: false);
						return "retreating (holding)";
					}
					mem.RetreatSet = false;
					mem.RetreatSince = -1f;
					return null;
				}
			}

			if (n > 0 && (!mem.RetreatSet || now >= mem.RetreatUntil))
			{
				Vector3 away = Flatten(bot.Position) - sum / n;
				if (away.magnitude < 0.05f)
				{
					away = new Vector3(bot.FacingLeft ? 1f : -1f, 0f, 0f);
				}
				away.Normalize();
				Vector3 goal = bot.Position + away * width * 5.5f;
				string kind = "away";
				if (LeadAlive(iter, lead))
				{
					// towards P1 unless P1 is in the middle of the fight
					float leadToThreat = (Flatten(lead.Position) - sum / n).magnitude;
					float k = leadToThreat > width * 3.5f ? 0.75f : 0.2f;
					goal = Vector3.Lerp(goal, lead.Position, k);
					kind = k > 0.5f ? "to P1" : "away";
				}
				goal = SafeSlot(goal, lead != null ? lead.Position : bot.Position, width);
				mem.RetreatGoal = goal;
				mem.RetreatSet = true;
				mem.RetreatUntil = now + 2.5f;
				if (mem.RetreatSince < 0f)
				{
					mem.RetreatSince = now;
				}
				if (mem.RetreatKind != kind || now - mem.RetreatThreatAt > 4f)
				{
					Telemetry.BotMark(session.SlotIndex, "retreat_goal", kind + ", " + n + " enemies near, hp " + ((int)(hp * 100f)) + "%");
				}
				mem.RetreatKind = kind;
			}

			bool stuck = MoveToward(session, bot, mem.RetreatGoal, width, now, mem, sprint: true, jumpIfStuck: false);
			if (stuck)
			{
				if (mem.FleeStuckSince < 0f)
				{
					mem.FleeStuckSince = now;
				}
				else if (now - mem.FleeStuckSince > 0.8f)
				{
					// Cornered: stop running and fight back for a few seconds.
					mem.FleeBlockedUntil = now + 3f;
					mem.FleeStuckSince = -1f;
					mem.FleeUntil = 0f;
					mem.CrowdUntil = 0f;
					mem.RetreatSet = false;
					Telemetry.BotMark(session.SlotIndex, "cornered", "");
					return null;
				}
			}
			else
			{
				mem.FleeStuckSince = -1f;
			}
			return label;
		}

		/// <summary>When another player stands almost on top of us, a small Z shift for the aim point.</summary>
		private static float TeammateStackShift(SimulationIteration iter, PlayerEntity bot, float width)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<PlayerEntity> list);
				if (list == null)
				{
					return 0f;
				}
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					PlayerEntity p = list[i];
					if (p == null || p == bot)
					{
						continue;
					}
					Vector3 d = Flatten(bot.Position) - Flatten(p.Position);
					if (d.magnitude < width * 0.6f)
					{
						float s = d.z != 0f ? Mathf.Sign(d.z) : ((bot.NetID % 2 == 0) ? 1f : -1f);
						return s * width * 0.45f;
					}
				}
			}
			catch
			{
			}
			return 0f;
		}

		// ---------- special button sanity check ----------

		private static void CheckSpecialResult(BotSession session, Memory mem, float special, float now)
		{
			if (mem.SpecialCheckAt <= 0f || now < mem.SpecialCheckAt)
			{
				return;
			}
			mem.SpecialCheckAt = 0f;
			if (special >= mem.SpecialBefore - 0.02f)
			{
				mem.SpecialFails++;
				Telemetry.BotMark(session.SlotIndex, "special_fail", "meter did not drop (pressed from " + mem.SpecialState + ")");
				if (mem.SpecialFails >= 3)
				{
					mem.SpecialOffUntil = now + 60f;
					mem.SpecialFails = 0;
					Telemetry.BotMark(session.SlotIndex, "special_off", "3 casts in a row did nothing; stopped pressing B for 1 min");
				}
			}
			else
			{
				mem.SpecialFails = 0;
			}
		}
	}
}
