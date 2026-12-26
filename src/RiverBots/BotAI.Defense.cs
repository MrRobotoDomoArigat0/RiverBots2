using System;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.UI;
using Tools.AnimationProccessor;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// Defence (0.10.0): timed parry, catching thrown weapons, hold-block and dodge.
	///
	/// Game facts (decompiled): holding RBumper enters PlayerEntityBlockIdle with a parry timer at 0. A hit that lands
	/// while that timer is below CombatEntity.ParryWindow (0.083 s) and whose move is parriable is PARRIED (the
	/// attacker is staggered; a thrown weapon is CAUGHT). Later hits are only blocked. The block must face the
	/// attacker. Releasing the button plays a BlockOutro lock, so a bot must not hold block "just in case" - it starts
	/// the block just before the hit.
	///
	/// Prediction: an enemy in an EnemyEntityAttack state plays a baked move (MoveDescriptionData). Each baked frame says
	/// whether the attack collider is on and where it is. We walk the upcoming frames, place the collider in the world
	/// the same way the game does (CombatEntity.TransformPoint) and test it against the bot's defence box. The first
	/// frame that touches gives the time to impact. Thrown weapons are predicted from position and velocity.
	/// </summary>
	internal static partial class BotAI
	{
		// Seconds between pressing block and the hit landing that works best. The input goes through the rollback
		// input delay and one sim step before the block state exists (~3 frames), and the window is 5 frames wide.
		private const float ParryLeadNormal = 0.095f;
		private const float ParryLeadEasy = 0.150f;

		private struct Threat
		{
			public float T;
			public bool Parriable;
			public bool Blockable;
			public bool Known;
			public bool Projectile;
			public bool BossParry;
			public float AttackerX;
			public float AttackerZ;
			public uint Id;
			public string Src;
		}

		private static bool FindThreat(SimulationIteration iter, PlayerEntity bot, float width, out Threat best)
		{
			best = default(Threat);
			bool found = false;
			float bestT = float.MaxValue;
			Vector3 bp = bot.Position;

			try
			{
				iter.GetEntities(out IRestrictedList<EnemyNetworkEntity> list);
				if (list != null)
				{
					Bounds dbase = bot.DefenceBounds;
					dbase.Expand(new Vector3(0.25f, 0.2f, 0.2f));
					for (int i = 0; i < list.RestrictedCount; i++)
					{
						EnemyNetworkEntity e = list[i];
						if (e == null || !Alive(iter, e))
						{
							continue;
						}
						Vector3 d = e.Position - bp;
						d.y = 0f;
						float dist = d.magnitude;
						if (dist > width * 9f)
						{
							continue;
						}
						try
						{
							if (e.IsRecruit)
							{
								continue;
							}
							if (e.StateMachine.GetCurrentStateAs<EnemyEntityAttack>() == null)
							{
								continue;
							}
						}
						catch
						{
							continue;
						}

						Threat t = default(Threat);
						t.Id = e.NetID;
						t.Src = NameOf(e);
						t.AttackerX = e.Position.x;
						t.AttackerZ = e.Position.z;
						t.Parriable = true;
						t.Blockable = true;
						bool predicted = false;
						try
						{
							MoveDescriptionData md = e.m_baseData.Animation as MoveDescriptionData;
							if (md != null)
							{
								t.Parriable = !md.Unparriable;
								t.Blockable = !md.Unblockable;
								FrameData[] frames = md.m_animationData != null ? md.m_animationData.frames : null;
								if (frames != null && frames.Length > 0)
								{
									float rate = md.FrameSampleRate > 1f ? md.FrameSampleRate : 30f;
									float at = e.m_baseData.AnimationFrameTime;
									int cur = Mathf.Max(0, (int)(at * rate));
									int last = Mathf.Min(frames.Length - 1, cur + (int)(rate * 0.8f) + 1);
									for (int f = cur; f <= last; f++)
									{
										FrameData fd = frames[f];
										if (fd == null || !fd.m_attackColliderOn)
										{
											continue;
										}
										Vector3 size = new Vector3(fd.m_attackColliderSize.x, fd.m_attackColliderSize.y, Mathf.Max(fd.m_attackColliderSize.z, 0.3f));
										Bounds ab = new Bounds(e.TransformPoint(fd.m_attackColliderCenter), size);
										if (ab.Intersects(dbase))
										{
											t.T = Mathf.Max(0f, (f / rate) - at);
											predicted = true;
											break;
										}
									}
									if (!predicted)
									{
										// A full baked move that never reaches us: not a threat.
										continue;
									}
									t.Known = true;
								}
							}
						}
						catch
						{
						}
						if (!predicted)
						{
							// No frame data: coarse guess - an attacking enemy right next to us.
							if (dist > width * 2.4f)
							{
								continue;
							}
							t.T = 0.2f;
							t.Known = false;
						}
						if (t.T < bestT)
						{
							bestT = t.T;
							best = t;
							found = true;
						}
					}
				}
			}
			catch
			{
			}

			try
			{
				iter.GetEntities(out IRestrictedList<WeaponEntity> ws);
				if (ws != null)
				{
					for (int i = 0; i < ws.RestrictedCount; i++)
					{
						WeaponEntity w = ws[i];
						if (w == null)
						{
							continue;
						}
						WeaponEntity.WeaponThrown th = w.StateMachine != null ? w.StateMachine.GetCurrentStateAs<WeaponEntity.WeaponThrown>() : null;
						if (th == null)
						{
							continue;
						}
						IHoldWeapon holder = th.Holder(iter);
						if (holder is PlayerEntity)
						{
							continue;
						}
						Vector3 rel = w.Position - bp;
						Vector3 v = w.Velocity;
						if (Mathf.Abs(v.x) < 0.5f || rel.x * v.x >= 0f || Mathf.Abs(rel.z) > 0.9f || rel.y < -0.8f || rel.y > 2.4f)
						{
							continue;
						}
						float t2 = (Mathf.Abs(rel.x) - 0.5f) / Mathf.Abs(v.x);
						if (t2 < 0f)
						{
							t2 = 0f;
						}
						if (t2 > 0.8f)
						{
							continue;
						}
						if (t2 < bestT)
						{
							bestT = t2;
							Threat p = default(Threat);
							p.T = t2;
							p.Known = true;
							p.Projectile = true;
							p.Parriable = !w.IsHeavy;
							p.Blockable = true;
							p.AttackerX = w.Position.x;
							p.AttackerZ = w.Position.z;
							p.Id = w.NetID;
							p.Src = "thrown weapon";
							best = p;
							found = true;
						}
					}
				}
			}
			catch
			{
			}
			// 0.26.0: Blaire D20 floating dice — parry back into her shield to shatter it!
			try
			{
				if (IsBlaireShieldActive(iter))
				{
					iter.GetEntities(out IRestrictedList<BlaireD20_BulletEntityPhysics> dice);
					if (dice != null)
					{
						for (int i = 0; i < dice.RestrictedCount; i++)
						{
							BlaireD20_BulletEntityPhysics die = dice[i];
							if (die == null)
							{
								continue;
							}
							TeamType team = die.Team(iter);
							if (team != TeamType.Enemy && team != TeamType.Environment)
							{
								continue;
							}
							Vector3 v = die.Velocity;
							Vector3 v2 = new Vector3(v.x, 0f, v.z);
							float spd = v2.magnitude;
							if (spd < 0.6f)
							{
								continue;
							}
							Vector3 toBot = bp - die.Position;
							if (Mathf.Abs(toBot.y) > 2.2f)
							{
								continue;
							}
							Vector3 toBot2 = new Vector3(toBot.x, 0f, toBot.z);
							Vector3 dir = v2 / spd;
							float along = Vector3.Dot(toBot2, dir);
							if (along < -0.2f || along > 10f)
							{
								continue;
							}
							float perp = (toBot2 - dir * along).magnitude;
							if (perp > width * 1.15f)
							{
								continue;
							}
							float tDie = Mathf.Max(0f, (along - 0.55f) / spd);
							if (tDie > 0.75f)
							{
								continue;
							}
							if (tDie < bestT || !best.BossParry)
							{
								bestT = tDie;
								Threat dth = default(Threat);
								dth.T = tDie;
								dth.Known = true;
								dth.Projectile = true;
								dth.BossParry = true;
								dth.Parriable = true;
								dth.Blockable = true;
								dth.AttackerX = die.Position.x;
								dth.AttackerZ = die.Position.z;
								dth.Id = die.NetID;
								dth.Src = "Blaire D20";
								best = dth;
								found = true;
							}
						}
					}
				}
			}
			catch
			{
			}
			return found;
		}

		/// <summary>
		/// Returns an action label when the bot is busy defending, otherwise null (null = the fight code may attack).
		///
		/// 0.11.0: test10 parried at every predicted hit and returned a "waiting" label that froze all offence, so the
		/// bots mostly stood and parried and still took 3-hit combos. Now:
		///  - a real threat is needed: a hit predicted from the baked move frames that reaches THIS bot, from an
		///    attacker on this bot's depth lane and close by;
		///  - parry tries have a cooldown (Normal 2.0 s, Easy 6.0 s) and a cap per 12 s (Normal 3, Easy 1); Easy only
		///    tries about one threat in five;
		///  - no long "waiting": the bot only holds still for the last 0.28 s before a hit it is about to parry;
		///  - plain blocking only when hurt, with its own cooldown; dodge (double-tap up/down) is the other hurt option.
		/// </summary>
		private static string DefenseTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float width, bool normal, float now, Memory mem, float hp)
		{
			bool parryState = false, reactState = false, catchState = false, blockIdle = false;
			try
			{
				parryState = bot.StateMachine.GetCurrentStateAs<PlayerEntityBlockParry>() != null;
				reactState = bot.StateMachine.GetCurrentStateAs<PlayerEntityBlockReact>() != null;
				catchState = bot.StateMachine.GetCurrentStateAs<PlayerEntityCatchObject>() != null;
				blockIdle = bot.StateMachine.GetCurrentStateAs<PlayerEntityBlockIdle>() != null;
			}
			catch
			{
			}
			if (parryState && !mem.WasParry)
			{
				Telemetry.BotMark(session.SlotIndex, "parry", "");
			}
			if (reactState && !mem.WasBlockReact)
			{
				Telemetry.BotMark(session.SlotIndex, "block_hit", "");
			}
			if (catchState && !mem.WasCatch)
			{
				Telemetry.BotMark(session.SlotIndex, "catch", "");
			}
			mem.WasParry = parryState;
			mem.WasBlockReact = reactState;
			mem.WasCatch = catchState;

			if (parryState)
			{
				// Parried: the attacker is staggered. Keep the guard up briefly (no outro lock) so the fight code can counter with X.
				session.Hold(PlayerInput.RBumper, true);
				mem.BlockHoldUntil = now + 0.25f;
				return null;
			}

			if (now - mem.ParryWinStart > 12f)
			{
				mem.ParryWinStart = now;
				mem.ParryWinCount = 0;
			}

			Threat th;
			bool has = FindThreat(iter, bot, width, out th);
			if (!has || th.T > 0.32f)
			{
				if (now < mem.BlockHoldUntil && (blockIdle || reactState))
				{
					session.Hold(PlayerInput.RBumper, true);
					return "blocking (guard)";
				}
				if (!has)
				{
					mem.ParryThreatId = 0;
					mem.ParryTried = false;
				}
				return null;
			}

			if (th.Id != mem.ParryThreatId)
			{
				mem.ParryThreatId = th.Id;
				mem.ParryTried = false;
				mem.ParrySkipLogged = false;
				int h = (int)((th.Id * 2654435761u) >> 8) & 0xFFFF;
				float jitter = ((h % 100) / 100f - 0.5f) * 0.10f;
				mem.ParryLead = normal ? ParryLeadNormal + jitter * 0.1f : ParryLeadEasy + jitter;
				mem.ParryEasyAttempt = normal || (h % 100) < 18;
			}

			// A real threat for THIS bot: the attacker is close and on this bot's depth lane (projectiles are tested by their path).
			if (!th.Projectile)
			{
				float adx = Mathf.Abs(th.AttackerX - bot.Position.x);
				float adz = Mathf.Abs(th.AttackerZ - bot.Position.z);
				if (adz > width * 0.9f || adx > width * 3.6f)
				{
					return null;
				}
			}

			// The attacker has to be in front of the bot for a block to count.
			bool attackerRight = th.AttackerX >= bot.Position.x;
			bool facingOk = attackerRight != bot.FacingLeft;

			bool inProgress = mem.ParryTried && th.Id == mem.ParryThreatId;
			bool parryReady = th.BossParry
				|| (th.Known && th.Parriable && th.Blockable && mem.ParryEasyAttempt
				    && (inProgress || (now >= mem.NextParry && mem.ParryWinCount < (normal ? 3 : 1))));
			bool blockReady = th.Blockable && hp < (normal ? 0.45f : 0.35f) && (blockIdle || reactState || now >= mem.NextBlock);

			if (!th.Blockable)
			{
				// Unblockable: dodge it (double-tap up/down), only possible with empty hands.
				if (CanDodge(bot, iter, now, mem) && th.T < 0.30f && (normal || UnityEngine.Random.value < 0.6f))
				{
					session.DoublePress(bot.Position.z <= th.AttackerZ ? PlayerInput.Down : PlayerInput.Up);
					mem.NextDodge = now + 1.2f;
					Telemetry.BotMark(session.SlotIndex, "dodge", "unblockable " + th.Src);
					return "dodging " + th.Src;
				}
				return null;
			}

			if (!parryReady && !blockReady)
			{
				if (!mem.ParrySkipLogged)
				{
					mem.ParrySkipLogged = true;
					string why = !th.Known || !th.Parriable ? "not parriable" : !mem.ParryEasyAttempt ? "easy: skipped" : now < mem.NextParry ? "parry cooldown" : "parry cap";
					Telemetry.BotMark(session.SlotIndex, "parry_skip", why);
				}
				// Hurt and no guard available: sidestep a big hit instead of eating it.
				if (hp < 0.55f && th.T < 0.28f && CanDodge(bot, iter, now, mem) && (normal || UnityEngine.Random.value < 0.5f))
				{
					session.DoublePress(bot.Position.z <= th.AttackerZ ? PlayerInput.Down : PlayerInput.Up);
					mem.NextDodge = now + 1.6f;
					Telemetry.BotMark(session.SlotIndex, "dodge", "hurt, guard on cooldown: " + th.Src);
					return "dodging " + th.Src;
				}
				return null;
			}

			if (!facingOk)
			{
				if (blockIdle || reactState)
				{
					return null;
				}
				FaceToward(session, th.AttackerX - bot.Position.x);
				return "parrying " + th.Src + " (turning)";
			}

			if (parryReady)
			{
				if (th.T <= mem.ParryLead)
				{
					session.Hold(PlayerInput.RBumper, true);
					if (!mem.ParryTried)
					{
						mem.ParryTried = true;
						if (th.BossParry)
						{
							LogBoss(session, mem, now, "boss_blaire_parry", "parrying Blaire D20 die t=" + th.T.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
						}
						else
						{
							mem.NextParry = now + (normal ? 2.0f : 6.0f);
							mem.ParryWinCount++;
							Telemetry.BotMark(session.SlotIndex, "parry_try", th.Src + " t=" + th.T.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
						}
					}
					mem.BlockHoldUntil = now + th.T + 0.2f;
					return (th.Projectile ? "catching " : "parrying ") + th.Src;
				}
				if (th.T <= 0.28f)
				{
					// Last moment before the hit: do not start a new swing we could not cancel.
					return (th.Projectile ? "catching " : "parrying ") + th.Src + " (set)";
				}
				return null;
			}

			// Plain hold-block (hurt only): a bit earlier, no precise timing needed.
			float blockLead = th.Known ? (normal ? 0.16f : 0.28f) : 0.2f;
			if (th.T <= blockLead || blockIdle || reactState)
			{
				session.Hold(PlayerInput.RBumper, true);
				if (!blockIdle && !reactState)
				{
					mem.NextBlock = now + 1.3f;
				}
				mem.BlockHoldUntil = now + th.T + 0.2f;
				return "blocking " + th.Src;
			}
			return null;
		}

		private static bool CanDodge(PlayerEntity bot, SimulationIteration iter, float now, Memory mem)
		{
			try
			{
				return bot.IsGrounded && now >= mem.NextDodge && bot.HeldWeapon(iter) == null;
			}
			catch
			{
				return false;
			}
		}
	}
}
