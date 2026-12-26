using System;
using RCG;
using RCG.UI;
using RCG.Entities.Bosses.Marian;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.Rollback.Components.Bosses;
using RCG.Rollback.Components.Bosses.Blaire;
using RCG.Rollback.Components.Bosses.Helicopter;
using RCG.Rollback.Components.Bosses.Ken;
using RCG.Rollback.Components.Bosses.Marian;
using RCG.Rollback.Components.Bosses.Primo;
using RCG.Rollback.Components.Bosses.Provie;
using RCG.Rollback.Components.Bosses.Sabu;
using RCG.Rollback.Components.Bosses.Tsuiko;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.26.0 Phase A boss strategies for all bosses:
	///  - Attack Helicopter: ignore direct melee, grab grounded Grenades even with thugs around, throw with Y.
	///  - Marian: hop onto active non-falling TW_PlatformEntity during ToxicWasted acid phases, punish dizzy.
	///  - Blaire: helper for active D20 shield so DefenseTick parries incoming D20 dice back into her shield.
	///  - Sabu: ignore/dodge exploding SabuCloneEntity, shelter behind strong KB_PillarEntity or exit beam during KiBlast.
	///  - Primo: back off during PrimoState_Lie / ChickaCha getup spice burst, then re-engage.
	/// </summary>
	internal static partial class BotAI
	{
		private static void LogBoss(BotSession session, Memory mem, float now, string tag, string detail)
		{
			if (now < mem.NextBossLog)
			{
				return;
			}
			mem.NextBossLog = now + 2.5f;
			BotLog.Info("P" + session.DisplaySlot + " " + tag + ": " + detail);
			Telemetry.BotMark(session.SlotIndex, tag, detail);
		}

		/// <summary>Returns true if a living real SabuntityNetworked is currently targetable (not BossAvoid).</summary>
		private static bool HasTargetableRealSabu(SimulationIteration iter)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<SabuntityNetworked> list);
				if (list == null)
				{
					return false;
				}
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					SabuntityNetworked s = list[i];
					if (s != null && Targetable(iter, s) && BossKind(s) != BossAvoid)
					{
						return true;
					}
				}
			}
			catch
			{
			}
			return false;
		}

		/// <summary>Returns true if Blaire's D20 shield is currently enabled in the arena.</summary>
		private static bool IsBlaireShieldActive(SimulationIteration iter)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<BlaireEnvironment_D20ShieldEntity> shields);
				if (shields == null)
				{
					return false;
				}
				for (int i = 0; i < shields.RestrictedCount; i++)
				{
					BlaireEnvironment_D20ShieldEntity sh = shields[i];
					if (sh != null && sh.IsEnable())
					{
						return true;
					}
				}
			}
			catch
			{
			}
			return false;
		}

		/// <summary>
		/// Active boss gimmick handler, called after LaneDodgeTick and DefenseTick.
		/// Returns an action label if a boss mechanic takes priority this tick, otherwise null.
		/// </summary>
		private static string BossTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, bool normal, float now, Memory mem, float hp)
		{
			try
			{
				string marian = MarianPlatformTick(session, iter, bot, width, now, mem);
				if (marian != null)
				{
					return marian;
				}

				string sabu = SabuTick(session, iter, bot, width, now, mem);
				if (sabu != null)
				{
					return sabu;
				}

				string primo = PrimoTick(session, iter, bot, width, now, mem);
				if (primo != null)
				{
					return primo;
				}

				string heli = HelicopterTick(session, iter, bot, width, now, mem);
				if (heli != null)
				{
					return heli;
				}
			}
			catch
			{
			}
			return null;
		}

		// ---------- Attack Helicopter: grenade pickup + Y throw ----------

		private static string HelicopterTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float width, float now, Memory mem)
		{
			HelicopterEntityNetworked heli = null;
			try
			{
				iter.GetEntities(out IRestrictedList<HelicopterEntityNetworked> list);
				if (list != null)
				{
					for (int i = 0; i < list.RestrictedCount; i++)
					{
						HelicopterEntityNetworked h = list[i];
						if (h != null && Alive(iter, h))
						{
							heli = h;
							break;
						}
					}
				}
			}
			catch
			{
				return null;
			}

			if (heli == null)
			{
				return null;
			}

			WeaponEntity held = null;
			try
			{
				held = bot.HeldWeapon(iter) as WeaponEntity;
			}
			catch
			{
			}

			if (held != null && held.WeaponName == "Grenade")
			{
				Vector3 hpPos = heli.Position;
				try
				{
					if (heli.DefenceBounds.size.sqrMagnitude > 0.01f)
					{
						hpPos = heli.DefenceBounds.center;
					}
				}
				catch
				{
				}
				Vector3 bp = bot.Position;
				float dx = hpPos.x - bp.x;
				float adx = Mathf.Abs(dx);
				float dz = Mathf.Abs(hpPos.z - bp.z);

				// Good throwing window: same depth lane and medium horizontal range facing the helicopter
				bool inRange = dz <= width * 1.3f && adx >= width * 1.2f && adx <= width * 9.5f;
				if (inRange)
				{
					bool facingRight = !bot.FacingLeft;
					bool needRight = dx >= 0f;
					if (facingRight != needRight)
					{
						FaceToward(session, dx);
						return "aiming grenade at Helicopter";
					}
					if (now >= mem.NextAttack)
					{
						session.Press(PlayerInput.Y);
						mem.NextAttack = now + 0.45f;
						LogBoss(session, mem, now, "boss_heli_throw", "throwing grenade at Helicopter dx=" + adx.ToString("0.0") + " dz=" + dz.ToString("0.0"));
						return "throwing grenade at Helicopter";
					}
					FaceToward(session, dx);
					return "aiming grenade at Helicopter";
				}

				// Move to a clean throw spot at ~4.5 widths away on the helicopter's depth lane
				float side = bp.x <= hpPos.x ? -1f : 1f;
				Vector3 goal = new Vector3(hpPos.x + side * width * 4.5f, bp.y, hpPos.z);
				MoveToward(session, bot, goal, width, now, mem, sprint: adx > width * 6f, jumpIfStuck: false);
				return "lining up grenade vs Helicopter";
			}

			// Empty-handed: pick up any grounded Grenade even when thugs are nearby!
			if (held == null)
			{
				WeaponEntity grenade = FindGroundedGrenade(iter, bot, width * 16f, mem, now);
				if (grenade != null)
				{
					string act = ReachItem(session, bot, grenade.NetID, grenade.DetectionBounds, width, now, mem, "grabbing grenade", true, 9f);
					if (act != null)
					{
						return act;
					}
				}
			}

			return null;
		}

		private static WeaponEntity FindGroundedGrenade(SimulationIteration iter, PlayerEntity bot, float maxDist, Memory mem, float now)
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
					if (w == null || w.WeaponName != "Grenade" || IsBanned(mem, w.NetID, now) || IsDead(mem, w.NetID))
					{
						continue;
					}
					if (w.StateMachine == null || w.StateMachine.GetCurrentStateAs<WeaponEntity.WeaponGroundIdle>() == null || !w.InteractionActive)
					{
						continue;
					}
					if (Mathf.Abs(w.Position.y - bot.Position.y) > 1.5f || OverPit(w.Position, 0.5f))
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

		// ---------- Marian: Toxic Wasted safe platform hopping ----------

		private static string MarianPlatformTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float width, float now, Memory mem)
		{
			MarianArenaData arena = null;
			try
			{
				arena = iter.GetFirst<MarianArenaData>();
			}
			catch
			{
				return null;
			}
			if (arena == null)
			{
				return null;
			}

			ArenaState st = arena.m_state;
			bool toxicPhase = st == ArenaState.ToxicWasted_PlatFall
			                  || st == ArenaState.ToxicWasted_Fill
			                  || st == ArenaState.ToxicWasted_Attack;
			if (!toxicPhase)
			{
				return null;
			}

			// Find nearest active, non-falling safe platform
			TW_PlatformEntity best = null;
			float bestDist = float.MaxValue;
			Vector3 bp = bot.Position;
			try
			{
				iter.GetEntities(out IRestrictedList<TW_PlatformEntity> plats);
				if (plats != null)
				{
					for (int i = 0; i < plats.RestrictedCount; i++)
					{
						TW_PlatformEntity p = plats[i];
						if (p == null || p.Data == null || !p.Data.m_active || p.ActiveAttack)
						{
							continue;
						}
						Vector3 pp = p.Position;
						float d = (Flatten(pp) - Flatten(bp)).magnitude;
						if (d < bestDist)
						{
							bestDist = d;
							best = p;
						}
					}
				}
			}
			catch
			{
				return null;
			}

			if (best == null)
			{
				return null;
			}

			Vector3 goal = best.Position;
			Bounds pb = default(Bounds);
			bool hasBounds = false;
			try
			{
				pb = best.AttackBounds;
				hasBounds = pb.size.sqrMagnitude > 0.01f;
				if (hasBounds)
				{
					goal = pb.center;
				}
			}
			catch
			{
			}

			float halfX = hasBounds ? Mathf.Max(0.45f, pb.extents.x * 0.65f) : width * 0.7f;
			float halfZ = hasBounds ? Mathf.Max(0.35f, pb.extents.z * 0.65f) : width * 0.55f;
			bool onXZ = Mathf.Abs(bp.x - goal.x) <= halfX && Mathf.Abs(bp.z - goal.z) <= halfZ;
			bool elevated = bp.y >= best.Position.y + 0.15f;

			if (onXZ && elevated)
			{
				LogBoss(session, mem, now, "boss_marian_platform", "holding safe platform during " + st);
				if (now < mem.JumpUntil)
				{
					session.Hold(PlayerInput.A, true);
				}
				return "safe platform (Marian)";
			}

			LogBoss(session, mem, now, "boss_marian_platform", "heading to safe platform during " + st);
			MoveToward(session, bot, goal, width, now, mem, sprint: bestDist > width * 2.5f, jumpIfStuck: false);

			// Hop onto the platform when near its edge
			if (bestDist < width * 2.6f && !elevated && bot.IsGrounded && now >= mem.NextJump)
			{
				session.Press(PlayerInput.A);
				session.Hold(PlayerInput.A, true);
				mem.JumpUntil = now + 0.42f;
				mem.NextJump = now + 0.75f;
			}
			if (now < mem.JumpUntil)
			{
				session.Hold(PlayerInput.A, true);
			}
			return "hopping to platform (Marian)";
		}

		// ---------- Sabu: exploding clones & KiBlast pillar/lane shelter ----------

		private static string SabuTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float width, float now, Memory mem)
		{
			Vector3 bp = bot.Position;

			// 1. Stay away from dying/exploding SabuCloneEntity
			try
			{
				iter.GetEntities(out IRestrictedList<SabuCloneEntity> clones);
				if (clones != null)
				{
					for (int i = 0; i < clones.RestrictedCount; i++)
					{
						SabuCloneEntity c = clones[i];
						if (c == null || c.m_explodeDelay <= -10f)
						{
							continue;
						}
						Vector3 diff = Flatten(bp) - Flatten(c.Position);
						float d = diff.magnitude;
						if (d < width * 3.8f)
						{
							Vector3 dir = d > 0.05f ? diff / d : new Vector3(1f, 0f, 0f);
							Vector3 away = bp + dir * (width * 4.5f);
							MoveToward(session, bot, away, width, now, mem, sprint: true, jumpIfStuck: false);
							return "avoiding exploding Sabu clone";
						}
					}
				}
			}
			catch
			{
			}

			// 2. Sabu KiBlast: shelter behind strong KB_PillarEntity or get out of beam lane
			SabuntityNetworked sabu = null;
			bool kiPhase = false;
			try
			{
				sabu = iter.GetFirst<SabuntityNetworked>();
				if (sabu != null && Alive(iter, sabu))
				{
					string st = Telemetry.StateName(sabu.StateMachine);
					kiPhase = Has(st, "KiBlastState") || Has(st, "KiReadyJump") || Has(st, "ActivateKiBlast")
					          || (Has(st, "KiBlast") && !Has(st, "Tired"));
				}
			}
			catch
			{
			}

			SabuKiBlastEntity beam = null;
			try
			{
				beam = iter.GetFirst<SabuKiBlastEntity>();
				if (beam != null && beam.ActiveAttack)
				{
					kiPhase = true;
				}
			}
			catch
			{
			}

			if (!kiPhase)
			{
				return null;
			}

			Vector3 sabuPos = sabu != null ? sabu.Position : (beam != null ? beam.Position : bp);

			// Prefer hiding behind a strong, grounded KB_PillarEntity
			KB_PillarEntity bestPillar = null;
			float bestPillarDist = float.MaxValue;
			try
			{
				iter.GetEntities(out IRestrictedList<KB_PillarEntity> pillars);
				if (pillars != null)
				{
					for (int i = 0; i < pillars.RestrictedCount; i++)
					{
						KB_PillarEntity p = pillars[i];
						if (p == null || p.Data == null || !p.ActiveSelf || p.Data.m_isWeakPillar || p.ActiveAttack)
						{
							continue;
						}
						float d = (Flatten(p.Position) - Flatten(bp)).magnitude;
						if (d < bestPillarDist)
						{
							bestPillarDist = d;
							bestPillar = p;
						}
					}
				}
			}
			catch
			{
			}

			if (bestPillar != null)
			{
				// Stand on the side of the strong pillar opposite Sabu, aligned in Z
				float awaySign = bestPillar.Position.x >= sabuPos.x ? 1f : -1f;
				Vector3 cover = new Vector3(bestPillar.Position.x + awaySign * (width * 1.15f), bp.y, bestPillar.Position.z);
				float dCover = (Flatten(cover) - Flatten(bp)).magnitude;
				LogBoss(session, mem, now, "boss_sabu_kiblast", "taking cover behind strong pillar");
				if (dCover > width * 0.45f)
				{
					MoveToward(session, bot, cover, width, now, mem, sprint: dCover > width * 2.2f, jumpIfStuck: false);
					return "moving behind pillar (Sabu)";
				}
				return "behind pillar (Sabu)";
			}

			// Fallback: move vertically out of the KiBlast beam Z lane
			float beamZ = beam != null ? beam.AttackBounds.center.z : sabuPos.z;
			float halfZ = beam != null ? Mathf.Max(1.0f, beam.AttackBounds.extents.z) : 1.4f;
			if (Mathf.Abs(bp.z - beamZ) < halfZ + 0.9f)
			{
				float side = bp.z >= beamZ ? 1f : -1f;
				Vector3 safe = new Vector3(bp.x, bp.y, beamZ + side * (halfZ + 1.6f));
				LogBoss(session, mem, now, "boss_sabu_kiblast", "stepping out of KiBlast lane");
				MoveToward(session, bot, safe, width, now, mem, sprint: true, jumpIfStuck: false);
				return "dodging Sabu KiBlast";
			}

			return "waiting out Sabu KiBlast";
		}

		// ---------- Primo: back off during Lie / ChickaCha getup spice burst ----------

		private static string PrimoTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float width, float now, Memory mem)
		{
			PrimoEntityNetworked primo = null;
			string st = null;
			try
			{
				primo = iter.GetFirst<PrimoEntityNetworked>();
				if (primo == null || !Alive(iter, primo))
				{
					return null;
				}
				st = Telemetry.StateName(primo.StateMachine);
			}
			catch
			{
				return null;
			}

			if (string.IsNullOrEmpty(st))
			{
				return null;
			}

			bool spiceDanger = Has(st, "PrimoState_Lie") || Has(st, "ChickaCha");
			if (!spiceDanger)
			{
				return null;
			}

			Vector3 bp = bot.Position;
			Vector3 pp = primo.Position;
			Vector3 diff = Flatten(bp) - Flatten(pp);
			float dist = diff.magnitude;
			if (dist >= width * 4.6f)
			{
				return null;
			}

			Vector3 dir = dist > 0.05f ? diff / dist : new Vector3(bp.x >= pp.x ? 1f : -1f, 0f, 0f);
			Vector3 safe = pp + dir * (width * 5.4f);
			safe.y = bp.y;
			LogBoss(session, mem, now, "boss_primo_retreat", "backing off from Primo " + st);
			MoveToward(session, bot, safe, width, now, mem, sprint: dist < width * 3.0f, jumpIfStuck: false);
			return "retreating from Primo burst";
		}
	}
}
