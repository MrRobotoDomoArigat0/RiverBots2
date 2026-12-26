using System;
using RCG;
using RCG.Rollback;
using RCG.UI;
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
	/// 0.14.0 boss fights (from the test13 Ken fight):
	///  - Lane hazards: a charging Bodyguard (BodyguardRun, 15 dmg + knockdown, hit all three bots at once), Ken's dash
	///    and gallery gun, panic-firing bodyguards, gunmen and every hostile bullet travel along ONE depth (z) lane. A bot
	///    standing in such a lane steps out of it (walk, or a dodge roll when it is about to be hit) and its walking
	///    goals are kept out of the lane while the hazard lasts.
	///  - Ken's state decides what the bots do: AVOID (dash, panic-fire cower, tornado kick, missiles ... never walk up to
	///    him), BACK (gallery / blind-fire / post-dash: only from the side he is not facing), OPEN (tired, dizzy, down,
	///    cower-hit, staggered: every bot goes for him).
	/// Bodyguards are CombatEntity but NOT EnemyNetworkEntity (the game's GetHit is empty for them): they can only be avoided.
	/// </summary>
	internal static partial class BotAI
	{
		internal const int BossNone = 0;
		internal const int BossOpen = 1;
		internal const int BossBack = 2;
		internal const int BossAvoid = 3;

		private struct Lane
		{
			public float Z;
			public float Half;
			public float X0;
			public float X1;
			public float T;
			public bool Persistent;
			public string Kind;
		}

		private static bool Has(string s, string k)
		{
			return s != null && s.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0;
		}

		/// <summary>Current boss state as a bot plan: BossAvoid / BossBack / BossOpen / BossNone.</summary>
		internal static int BossKind(EnemyNetworkEntity e)
		{
			try
			{
				if (e == null)
				{
					return BossNone;
				}

				// Attack Helicopter: punches deal 0 damage; bots only damage it via thrown grenades in BossTick.
				if (e is HelicopterEntityNetworked)
				{
					return BossAvoid;
				}

				// Sabu clones: never attack dying/exploding clones.
				SabuCloneEntity clone = e as SabuCloneEntity;
				if (clone != null)
				{
					return clone.m_explodeDelay > -10f ? BossAvoid : BossNone;
				}

				string s = Telemetry.StateName(e.StateMachine);
				if (string.IsNullOrEmpty(s))
				{
					return BossNone;
				}

				// Ken (existing logic preserved intact)
				if (e is KentityNetworked || NameOf(e) == "Ken")
				{
					if (Has(s, "PanicFire") || Has(s, "MissileSim") || Has(s, "MissileDrop") || Has(s, "EscapeRun") || Has(s, "EscapeJump")
					    || Has(s, "Transition") || Has(s, "Activate") || Has(s, "TornadoKickEnter") || Has(s, "TornadoKickActive")
					    || Has(s, "TornadoKickExit") || Has(s, "JumpKick") || Has(s, "DeathJump") || Has(s, "DeathLoop") || Has(s, "CallBodyguard"))
					{
						return BossAvoid;
					}
					if (Has(s, "ShootingGallery") || Has(s, "BlindFire") || Has(s, "PostDash") || Has(s, "GunState"))
					{
						return BossBack;
					}
					if (Has(s, "Tired") || Has(s, "Dizzy") || Has(s, "Lie") || Has(s, "Tumble") || Has(s, "Cower") || Has(s, "GetHit")
					    || Has(s, "Knockdown") || Has(s, "Blocked") || Has(s, "Blownback") || Has(s, "Groggy") || Has(s, "Walk"))
					{
						return BossOpen;
					}
					return BossNone;
				}

				// Marian
				if (e is MarintityNetworked)
				{
					if (Has(s, "ToxicWasted_TransitionDown") || Has(s, "ToxicWasted_Dizzy") || Has(s, "Dizzy") || Has(s, "Tired")
					    || Has(s, "Groggy") || Has(s, "GetHit") || Has(s, "Knockdown") || Has(s, "Blownback") || Has(s, "Tumble"))
					{
						return BossOpen;
					}
					if (!e.ColliderActive || Has(s, "ToxicWasted") || Has(s, "PhaseTransition") || Has(s, "CrasherFinalDrop")
					    || Has(s, "CrasherFinalIntro") || Has(s, "KOCutter_ChargeLoop") || Has(s, "KOCutter_HomingAttack"))
					{
						return BossAvoid;
					}
					return BossNone;
				}

				// Blaire
				if (e is BlaireNetworked)
				{
					if (Has(s, "Dizzy") || Has(s, "Tired") || Has(s, "Lie") || Has(s, "Groggy") || Has(s, "GetHit")
					    || Has(s, "Knockdown") || Has(s, "Blownback") || Has(s, "Tumble"))
					{
						return BossOpen;
					}
					if (Has(s, "PhaseChange") || Has(s, "TeleportStart") || Has(s, "TeleportEscapeJump"))
					{
						return BossAvoid;
					}
					return BossNone;
				}

				// Sabu
				if (e is SabuntityNetworked)
				{
					if (Has(s, "KiBlastTired") || Has(s, "BlackholeBreak") || Has(s, "Dizzy") || Has(s, "Tired")
					    || Has(s, "Lie") || Has(s, "Groggy") || Has(s, "GetHit") || Has(s, "Knockdown") || Has(s, "Blownback") || Has(s, "Tumble"))
					{
						return BossOpen;
					}
					if (Has(s, "KiBlast") || Has(s, "KiReadyJump") || Has(s, "ActivateKiBlast") || Has(s, "PhaseChange")
					    || Has(s, "JumpToRaging") || Has(s, "BlackholeIntro") || Has(s, "BlackholeActive")
					    || Has(s, "ActivateBlackhole") || Has(s, "RagingActivate") || Has(s, "RagingAdvance") || Has(s, "FakeOutKill"))
					{
						return BossAvoid;
					}
					return BossNone;
				}

				// Primo
				if (e is PrimoEntityNetworked)
				{
					if (Has(s, "PrimoState_Lie") || Has(s, "ChickaCha") || Has(s, "PhaseTransition")
					    || Has(s, "Applause_JumpUp") || Has(s, "ElFlamencoFuego_Jump") || Has(s, "KnifeSpin_Jump"))
					{
						return BossAvoid;
					}
					if (Has(s, "Dizzy") || Has(s, "Tired") || Has(s, "Groggy") || Has(s, "GetHit")
					    || Has(s, "Knockdown") || Has(s, "Blownback") || Has(s, "Tumble"))
					{
						return BossOpen;
					}
					return BossNone;
				}

				// Provie
				if (e is ProvintityNetworked)
				{
					if (Has(s, "Provie_Dizzy") || Has(s, "Dizzy") || Has(s, "Tired") || Has(s, "Lie")
					    || Has(s, "Groggy") || Has(s, "GetHit") || Has(s, "Knockdown") || Has(s, "Blownback") || Has(s, "Tumble"))
					{
						return BossOpen;
					}
					if (Has(s, "PhaseChange") || Has(s, "ActivateBackspin") || Has(s, "Death_RunOutro")
					    || (Has(s, "Backspin") && !Has(s, "Rampdown") && !Has(s, "Finish")))
					{
						return BossAvoid;
					}
					return BossNone;
				}

				// Tsuiko
				if (e is TsuikoNetworked)
				{
					if (Has(s, "Dizzy") || Has(s, "Tired") || Has(s, "Lie") || Has(s, "Groggy")
					    || Has(s, "GetHit") || Has(s, "Knockdown") || Has(s, "Blownback") || Has(s, "Tumble"))
					{
						return BossOpen;
					}
					if (Has(s, "Picstaview") || Has(s, "LaserTeleport") || Has(s, "Transition"))
					{
						return BossAvoid;
					}
					return BossNone;
				}
			}
			catch
			{
			}
			return BossNone;
		}

		/// <summary>Any living BossEntity, or null. Used to widen follow lanes and revive search while a boss fight is on.</summary>
		private static BossEntity FindBoss(SimulationIteration iter)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<EnemyNetworkEntity> list);
				if (list == null)
				{
					return null;
				}
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					BossEntity b = list[i] as BossEntity;
					if (b != null && Alive(iter, b))
					{
						return b;
					}
				}
			}
			catch
			{
			}
			return null;
		}


		// ---------- Provie ground laser (heat wave) ----------

		/// <summary>
		/// Provie's "flaming ground attack" is the ground laser fired by the robot heads at the sides of the arena
		/// (BulletEntity_ProvieHeatWave, 10 damage, Knockdown_OnFire). Scene data: it travels along x at 15 units/s,
		/// its hit box is 1.0 wide (x), 0.5 tall (y, from 0.125 to 0.625 above the floor) and 6 deep (z), so it covers
		/// every depth lane and a sidestep cannot avoid it. A standing player's hurt box starts at the feet, so a jump
		/// that lifts the feet above 0.625 clears it. Returns an action label while jumping, otherwise null.
		/// </summary>
		private static string HeatWaveJumpTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float width, float now, Memory mem)
		{
			try
			{
				Vector3 bp = bot.Position;
				iter.GetEntities(out IRestrictedList<BulletEntity> bl);
				if (bl == null)
				{
					return null;
				}
				bool threat = false;
				bool under = false;
				float bestT = 99f;
				for (int i = 0; i < bl.RestrictedCount; i++)
				{
					BulletEntity_ProvieHeatWave w = bl[i] as BulletEntity_ProvieHeatWave;
					if (w == null)
					{
						continue;
					}
					TeamType team = w.Team(iter);
					if (team != TeamType.Enemy && team != TeamType.Environment)
					{
						continue;
					}
					Vector3 wp = w.Position;
					float vx = w.Velocity.x;
					// hit box: centre offset -0.25 along travel, half width 0.5; player hurt box half width ~0.45
					// the -0.25 centre offset is along the bullet's local x, which the velocity orientation turns into depth (z), so x centre = position
					float cx = wp.x;
					float halfX = 0.5f + 0.5f;
					float dz = Mathf.Abs(bp.z - wp.z);
					if (dz > 3.0f + 0.3f)
					{
						continue;
					}
					float dx = bp.x - cx;
					if (Mathf.Abs(dx) <= halfX)
					{
						under = true;
						threat = true;
						bestT = Mathf.Min(bestT, 0f);
						continue;
					}
					if (Mathf.Abs(vx) < 1f)
					{
						continue;
					}
					bool coming = dx * vx > 0f; // bot is ahead of the wave along its travel direction
					if (!coming)
					{
						continue;
					}
					float t = (Mathf.Abs(dx) - halfX) / Mathf.Abs(vx);
					if (t <= 0.5f)
					{
						threat = true;
						bestT = Mathf.Min(bestT, t);
					}
				}
				if (!threat)
				{
					// keep holding jump for a moment after the wave passes so the bot does not drop early
					if (now < mem.HeatJumpUntil && !bot.IsGrounded)
					{
						session.Hold(PlayerInput.A, true);
						return "jumping over Provie heat wave";
					}
					return null;
				}
				// already high enough: the feet are above the laser top (0.625)
				if (bp.y > 0.7f)
				{
					mem.HeatJumpUntil = Mathf.Max(mem.HeatJumpUntil, now + 0.15f);
					session.Hold(PlayerInput.A, true);
					return "jumping over Provie heat wave";
				}
				if (!bot.IsGrounded)
				{
					// rising from our own jump but not yet above the laser: keep holding jump so it stays a full-height jump
					if (now < mem.HeatJumpUntil && bp.y > 0.05f)
					{
						session.Hold(PlayerInput.A, true);
						return "jumping over Provie heat wave";
					}
					return null; // in the air for another reason and low: nothing to press
				}
				try
				{
					if (bot.HeldWeapon(iter) is EnemyNetworkEntity || bot.WeighedDown)
					{
						return null; // carrying something that blocks jumping
					}
				}
				catch
				{
				}
				session.Press(PlayerInput.A);
				session.Hold(PlayerInput.A, true);
				mem.HeatJumpUntil = now + 0.45f;
				mem.JumpUntil = Mathf.Max(mem.JumpUntil, now + 0.4f);
				if (now >= mem.NextHeatMark)
				{
					mem.NextHeatMark = now + 1.5f;
					Telemetry.BotMark(session.SlotIndex, "heat_jump", (under ? "heat wave on me" : "heat wave in " + bestT.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " s") + ", jumping over it");
				}
				return "jumping over Provie heat wave";
			}
			catch
			{
				return null;
			}
		}

		// ---------- lane hazards ----------

		private static readonly Lane[] _lanes = new Lane[24];
		private static int _laneN;

		private static void AddLane(float z, float half, float x0, float x1, float t, bool persistent, string kind)
		{
			if (_laneN >= _lanes.Length)
			{
				return;
			}
			Lane l;
			l.Z = z;
			l.Half = half;
			l.X0 = Mathf.Min(x0, x1);
			l.X1 = Mathf.Max(x0, x1);
			l.T = t;
			l.Persistent = persistent;
			l.Kind = kind;
			_lanes[_laneN++] = l;
		}

		private static void ForwardLane(Vector3 p, int dir, float behind, float reach, float half, float t, bool persistent, string kind)
		{
			float a = p.x - dir * behind;
			float b = p.x + dir * reach;
			AddLane(p.z, half, a, b, t, persistent, kind);
		}

		private static void ScanLanes(SimulationIteration iter, PlayerEntity bot)
		{
			_laneN = 0;
			Vector3 bp = bot.Position;

			// Ken's bodyguards: the escort run (BodyguardRun) and the panic-fire guns
			try
			{
				iter.GetEntities(out IRestrictedList<BodyguardEntity> bgs);
				if (bgs != null)
				{
					for (int i = 0; i < bgs.RestrictedCount; i++)
					{
						BodyguardEntity g = bgs[i];
						if (g == null)
						{
							continue;
						}
						string s = Telemetry.StateName(g.StateMachine);
						if (string.IsNullOrEmpty(s))
						{
							continue;
						}
						bool run = Has(s, "Escort");
						bool fire = Has(s, "PanicFire") && !Has(s, "Outro");
						if (!run && !fire)
						{
							continue;
						}
						Vector3 gp = g.Position;
						int dir = g.FacingLeft ? -1 : 1;
						float rel = (bp.x - gp.x) * dir;
						if (rel < -2f || rel > 24f)
						{
							continue;
						}
						if (run)
						{
							ForwardLane(gp, dir, 2f, 24f, 1.05f, Mathf.Max(0f, (rel - 1f) / 7f), false, "bodyguard charge");
						}
						else
						{
							ForwardLane(gp, dir, 1f, 26f, 0.85f, 0.5f, true, "bodyguard gunfire");
						}
					}
				}
			}
			catch
			{
			}

			// enemies: Ken's dash / gallery gun, other charges, gunmen
			try
			{
				iter.GetEntities(out IRestrictedList<EnemyNetworkEntity> list);
				if (list != null)
				{
					for (int i = 0; i < list.RestrictedCount; i++)
					{
						EnemyNetworkEntity e = list[i];
						if (e == null || !Alive(iter, e))
						{
							continue;
						}
						Vector3 ep = e.Position;
						if (Mathf.Abs(ep.x - bp.x) > 26f || Mathf.Abs(ep.y - bp.y) > 2.5f)
						{
							continue;
						}
						try
						{
							if (e.IsRecruit)
							{
								continue;
							}
						}
						catch
						{
						}
						int dir = e.FacingLeft ? -1 : 1;
						float rel = (bp.x - ep.x) * dir;
						string s = Telemetry.StateName(e.StateMachine);
						if (NameOf(e) == "Ken")
						{
							if (Has(s, "Dash") || Has(s, "Activate_ShootingGallery") || Has(s, "TornadoKickActive"))
							{
								AddLane(ep.z, 1.3f, ep.x - 14f, ep.x + 14f, Mathf.Abs(bp.x - ep.x) / 10f, false, "Ken dash");
							}
							else if (Has(s, "ShootingGallery") || Has(s, "BlindFire_0"))
							{
								if (rel > -1f)
								{
									ForwardLane(ep, dir, 1f, 26f, 0.9f, 0.4f, true, "Ken gun");
								}
							}
							continue;
						}
						if (rel < -1.5f || rel > 22f)
						{
							continue;
						}
						if (e.StateMachine.GetCurrentStateAs<EnemyEntityAttack>() == null)
						{
							continue;
						}
						string a = AnimNameOf(e);
						if (Has(a, "Run") || Has(a, "Dash") || Has(a, "Charge") || Has(a, "Rush"))
						{
							ForwardLane(ep, dir, 1.5f, 14f, 1.0f, Mathf.Max(0f, (rel - 1f) / 6f), false, "charging " + NameOf(e));
						}
						else if (Has(a, "Shoot") || Has(a, "Fire") || Has(a, "Gun") || Has(a, "Shot"))
						{
							ForwardLane(ep, dir, 0.5f, 22f, 0.8f, 0.5f, false, "gunman " + NameOf(e));
						}
					}
				}
			}
			catch
			{
			}

			// every hostile bullet flying at us
			try
			{
				iter.GetEntities(out IRestrictedList<BulletEntity> bl);
				if (bl != null)
				{
					for (int i = 0; i < bl.RestrictedCount; i++)
					{
						BulletEntity b = bl[i];
						if (b == null)
						{
							continue;
						}
						if (b is BulletEntity_ProvieHeatWave)
						{
							continue; // Provie's ground laser spans the whole depth: jumping over it (HeatWaveJumpTick), not a sidestep
						}
						TeamType team = b.Team(iter);
						if (team != TeamType.Enemy && team != TeamType.Environment)
						{
							continue;
						}
						Vector3 v = b.Velocity;
						Vector3 rel = b.Position - bp;
						// Falling missiles (Helicopter / Ken): create a hazard zone around the landing point
						if (v.y < -1.0f && rel.y > -0.5f && rel.y < 14f && Mathf.Abs(rel.x) < 4.5f && Mathf.Abs(rel.z) < 2.2f)
						{
							float tFall = Mathf.Max(0f, rel.y / Mathf.Abs(v.y));
							if (tFall <= 1.6f)
							{
								AddLane(b.Position.z, 1.15f, b.Position.x - 1.5f, b.Position.x + 1.5f, tFall, false, "falling missile");
							}
							continue;
						}
						if (Mathf.Abs(v.x) < 0.8f || rel.x * v.x >= 0f || Mathf.Abs(rel.x) > 16f || Mathf.Abs(rel.y) > 2.6f)
						{
							continue;
						}
						float t = Mathf.Max(0f, (Mathf.Abs(rel.x) - 0.4f) / Mathf.Abs(v.x));
						if (t > 1.5f)
						{
							continue;
						}
						Vector3 bpos = b.Position;
						float zAt = bpos.z + v.z * t;
						int d = v.x > 0f ? 1 : -1;
						AddLane(zAt, 0.7f, bpos.x - d * 0.5f, bpos.x + d * (Mathf.Abs(rel.x) + 2f), t, false, b is HelicopterBulletEntity_MissileAcross ? "heli missile" : "bullet");
					}
				}
			}
			catch
			{
			}

			// Sabu KiBlast beam lane
			try
			{
				SabuKiBlastEntity ki = iter.GetFirst<SabuKiBlastEntity>();
				if (ki != null && ki.ActiveAttack && ki.AttackBounds.size.sqrMagnitude > 0.01f)
				{
					Bounds kb = ki.AttackBounds;
					AddLane(kb.center.z, Mathf.Max(0.8f, kb.extents.z), kb.min.x, kb.max.x, 0.25f, true, "Sabu KiBlast");
				}
			}
			catch
			{
			}
		}

		private static string AnimNameOf(CombatEntity e)
		{
			return Telemetry.AnimName(e);
		}

		/// <summary>Is this bot standing in the path of a lane hazard? (also refreshes the walking "keep out" zone)</summary>
		private static bool FindLane(PlayerEntity bot, float now, Memory mem, out Lane hit)
		{
			hit = default(Lane);
			bool found = false;
			float bestT = 99f;
			Vector3 bp = bot.Position;
			float nearZ = 99f;
			bool haveAvoid = false;
			Lane avoid = default(Lane);
			for (int i = 0; i < _laneN; i++)
			{
				Lane l = _lanes[i];
				float dz = Mathf.Abs(bp.z - l.Z);
				bool inX = bp.x >= l.X0 - 0.4f && bp.x <= l.X1 + 0.4f;
				if (inX && dz < l.Half + 0.35f && l.T < bestT)
				{
					bestT = l.T;
					hit = l;
					found = true;
				}
				if ((l.Persistent || l.T < 1.5f) && dz < nearZ)
				{
					nearZ = dz;
					avoid = l;
					haveAvoid = true;
				}
			}
			if (haveAvoid)
			{
				mem.AvoidZ = avoid.Z;
				mem.AvoidHalf = avoid.Half;
				mem.AvoidX0 = avoid.X0;
				mem.AvoidX1 = avoid.X1;
				mem.AvoidUntil = now + 0.5f;
			}
			return found;
		}

		/// <summary>Keeps a walking destination out of the current hazard lane (only the stretch the hazard covers).</summary>
		private static Vector3 AdjustForLane(PlayerEntity bot, Vector3 dest, Memory mem, float now)
		{
			if (now >= mem.AvoidUntil)
			{
				return dest;
			}
			if (dest.x < mem.AvoidX0 - 0.5f || dest.x > mem.AvoidX1 + 0.5f)
			{
				return dest;
			}
			float need = mem.AvoidHalf + 0.5f;
			if (Mathf.Abs(dest.z - mem.AvoidZ) >= need)
			{
				return dest;
			}
			float side = bot.Position.z >= mem.AvoidZ ? 1f : -1f;
			dest.z = mem.AvoidZ + side * (mem.AvoidHalf + 0.9f);
			return dest;
		}

		/// <summary>Step out of a lane hazard. Returns an action label, or null when the bot is not in danger.</summary>
		private static string LaneDodgeTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float width, float now, Memory mem)
		{
			ScanLanes(iter, bot);
			Lane l;
			bool hit = FindLane(bot, now, mem, out l);
			Vector3 bp = bot.Position;
			// 0.15.0: a bot that is reviving stays at the body unless the hit is under 0.4 s away (test14: every Ken dash made them leave the body)
			if (hit && now - mem.ReviveActiveAt < 0.6f && !l.Persistent && l.T >= 0.4f)
			{
				return null;
			}
			if (!hit)
			{
				// finish a sidestep that is already under way (a short, committed move; no flip-flopping at the lane edge)
				if (now < mem.SideUntil && Mathf.Abs(bp.z - mem.SideGoalZ) > 0.3f && Mathf.Abs(mem.SideGoalZ - mem.AvoidZ) < 6f && now < mem.AvoidUntil)
				{
					return SideMove(session, bot, now, mem);
				}
				return null;
			}

			if (now >= mem.SideUntil || Mathf.Abs(mem.SideGoalZ - l.Z) < l.Half + 0.3f)
			{
				// choose the side: away from the lane centre; bots in the middle split up by slot
				int dir = bp.z >= l.Z ? 1 : -1;
				if (Mathf.Abs(bp.z - l.Z) < 0.15f)
				{
					dir = (session.SlotIndex % 2 == 0) ? 1 : -1;
				}
				if (now < mem.SideFlipUntil)
				{
					dir = -dir;
				}
				// not into a pit
				if (OverPit(new Vector3(bp.x, bp.y, bp.z + dir * 1.2f), width * 0.5f))
				{
					dir = -dir;
				}
				mem.SideDir = dir;
				mem.SideGoalZ = l.Z + dir * (l.Half + 0.9f + 0.45f * (session.SlotIndex % 3));
				mem.SideUntil = now + 1.0f;
				mem.SideStuckSince = -1f;
				mem.SideLastZ = bp.z;
				if (now >= mem.NextLaneMark)
				{
					mem.NextLaneMark = now + 1.5f;
					Telemetry.BotMark(session.SlotIndex, "lane_dodge", l.Kind + " in my lane, T=" + l.T.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
				}
			}

			// about to be hit: dodge roll (double tap up/down) instead of a slow walk
			if (l.T < 0.45f && !l.Persistent && CanDodge(bot, iter, now, mem) && now >= mem.NextLaneRoll)
			{
				session.DoublePress(mem.SideDir > 0 ? PlayerInput.Up : PlayerInput.Down);
				mem.NextDodge = now + 1.0f;
				mem.NextLaneRoll = now + 1.2f;
				Telemetry.BotMark(session.SlotIndex, "dodge", "lane roll: " + l.Kind);
				return "dodging " + l.Kind;
			}
			string r = SideMove(session, bot, now, mem);
			return r != null ? "dodging " + l.Kind : null;
		}

		private static string SideMove(BotSession session, PlayerEntity bot, float now, Memory mem)
		{
			Vector3 bp = bot.Position;
			float dz = mem.SideGoalZ - bp.z;
			if (Mathf.Abs(dz) < 0.2f)
			{
				mem.SideUntil = 0f;
				return null;
			}
			// walls: no progress for 0.3 s -> the other side for the next 2 s
			if (mem.SideStuckSince < 0f || Mathf.Abs(bp.z - mem.SideLastZ) > 0.04f)
			{
				mem.SideStuckSince = now;
				mem.SideLastZ = bp.z;
			}
			else if (now - mem.SideStuckSince > 0.3f)
			{
				mem.SideFlipUntil = now + 2f;
				mem.SideDir = -mem.SideDir;
				mem.SideGoalZ = bp.z + mem.SideDir * 2.4f;
				mem.SideStuckSince = now;
				mem.SideLastZ = bp.z;
				Telemetry.BotMark(session.SlotIndex, "lane_blocked", "wall; other side");
			}
			session.Hold(dz > 0f ? PlayerInput.Up : PlayerInput.Down, true);
			return "dodging lane";
		}
	}
}
