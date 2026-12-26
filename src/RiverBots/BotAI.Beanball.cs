using System;
using System.Collections.Generic;
using RCG.UI;
using RCG;
using RCG.Minigames;
using RCG.Minigames.Beanball;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.Rollback.Components.Minigames.Beanball;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.15.0 BEAN BALL BLITZ (a dodgeball minigame; test14 log: World_2_BeanBallCourt). What the game code says:
	///  - the opponents are BeanballEnemyEntity (CombatEntity, NOT EnemyNetworkEntity), so the normal target search never
	///    saw them; the ball is a BeanballWeaponEntity (excluded from the normal weapon pickup on purpose);
	///  - picking a ball up is X (PickupObject), throwing it is Y (ObjectThrow), in the direction the player faces; the
	///    ball flies straight along its depth (z) lane; an opponent loses one point per hit (m_hitPoints); we lose a
	///    heart per hit (3 each); the minigame is "active" when BeanballControllerEntity.State == Active;
	///  - the user's own play (player CSV): X to pick up, then Y a moment later, standing on the left side facing right.
	/// While it is active the bots do ONLY this: fetch a free ball on our side, line up with an opponent (same z), face
	/// it, throw (Y), sidestep thrown balls when holding one (catching still goes through DefenseTick when empty-handed),
	/// and never walk past the middle of the court. Marks: minigame_enter, ball_pickup, ball_throw, ball_hit, ball_miss.
	/// </summary>
	internal static partial class BotAI
	{
		private sealed class BeanMem
		{
			public bool Active;
			public bool HadBall;
			public uint BallId;
			public float BallSince;
			public int BallPresses;
			public float NextPress;
			public float AimSince = -1f;
			public float NextThrow;
			public uint ShotTarget;
			public int ShotHp;
			public float ShotUntil;
			public float DodgeUntil;
			public int Hearts = -1;
			public int Throws;
			public int Hits;
			public int Misses;
			public readonly Dictionary<uint, float> Ban = new Dictionary<uint, float>();
		}

		private static readonly Dictionary<int, BeanMem> _bean = new Dictionary<int, BeanMem>();
		private static readonly uint[] _ballClaim = new uint[3];

		private static BeanMem BM(int localId)
		{
			BeanMem m;
			if (!_bean.TryGetValue(localId, out m))
			{
				m = new BeanMem();
				_bean[localId] = m;
			}
			return m;
		}

		internal static bool BeanballActive(SimulationIteration iter)
		{
			try
			{
				BeanballControllerEntity c = iter.GetFirst<BeanballControllerEntity>();
				return c != null && c.State == MinigameStateFlow.Active;
			}
			catch
			{
				return false;
			}
		}

		private static string BallStateName(BeanballEnemyEntity e)
		{
			try
			{
				return Telemetry.StateName(e.StateMachine);
			}
			catch
			{
				return "";
			}
		}

		private static bool EnemyHittable(BeanballEnemyEntity e)
		{
			if (e == null || e.m_data.m_hitPoints == 0)
			{
				return false;
			}
			string s = BallStateName(e);
			return s.IndexOf("Knockdown", StringComparison.OrdinalIgnoreCase) < 0
				&& s.IndexOf("Death", StringComparison.OrdinalIgnoreCase) < 0
				&& s.IndexOf("Block", StringComparison.OrdinalIgnoreCase) < 0
				&& s.IndexOf("Dead", StringComparison.OrdinalIgnoreCase) < 0;
		}

		/// <summary>Returns a label while the minigame is active (the normal brawl logic is off), otherwise null.</summary>
		private static string BeanballTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, bool normal, float now, Memory mem, float hp)
		{
			BeanballControllerEntity ctrl = null;
			try
			{
				ctrl = iter.GetFirst<BeanballControllerEntity>();
			}
			catch
			{
			}
			BeanMem bm = BM(session.LocalId);
			if (ctrl == null || ctrl.State != MinigameStateFlow.Active)
			{
				bm.Active = false;
				bm.HadBall = false;
				return null;
			}

			Vector3 bp = bot.Position;
			int slot = Mathf.Clamp(session.SlotIndex, 0, 2);

			// ---- court geometry: our side is the half the players spawn on ----
			float ourX = bp.x;
			float limit = float.NaN;
			float ourSign = 1f;
			try
			{
				BeanballGameController arena = ctrl.Arena;
				if (arena != null && arena.m_enemySpawnGroups != null && arena.m_enemySpawnGroups.Length > 0 && arena.m_enemySpawnGroups[0] != null)
				{
					ourX = arena.PlayerPosition(0).x;
					float ex = arena.m_enemySpawnGroups[0].position.x;
					ourSign = ex >= ourX ? 1f : -1f;
					limit = (ourX + ex) * 0.5f;
				}
			}
			catch
			{
			}

			List<BeanballEnemyEntity> foes = new List<BeanballEnemyEntity>();
			int ballsFree = 0;
			try
			{
				iter.GetEntities(out IRestrictedList<BeanballEnemyEntity> el);
				if (el != null)
				{
					for (int i = 0; i < el.RestrictedCount; i++)
					{
						BeanballEnemyEntity e = el[i];
						if (e != null && e.m_data.m_hitPoints > 0)
						{
							foes.Add(e);
						}
					}
				}
			}
			catch
			{
			}
			if (float.IsNaN(limit) && foes.Count > 0)
			{
				float sx = 0f;
				foreach (BeanballEnemyEntity e in foes)
				{
					sx += e.Position.x;
				}
				sx /= foes.Count;
				ourSign = sx >= bp.x ? 1f : -1f;
				limit = (sx + bp.x) * 0.5f;
			}

			WeaponEntity held = null;
			try
			{
				held = bot.HeldWeapon(iter) as WeaponEntity;
			}
			catch
			{
			}
			bool hasBall = held is BeanballWeaponEntity;

			if (!bm.Active)
			{
				bm.Active = true;
				bm.Throws = 0;
				bm.Hits = 0;
				bm.Misses = 0;
				bm.Hearts = -1;
				bm.AimSince = -1f;
				bm.ShotUntil = 0f;
				bm.Ban.Clear();
				Telemetry.BotMark(session.SlotIndex, "minigame_enter", "bean ball blitz: " + foes.Count + " opponents, side limit x="
					+ (float.IsNaN(limit) ? "?" : limit.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))
					+ ", start x=" + bp.x.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
			}

			// hearts (log only)
			try
			{
				int h = ctrl.CastedGameData.GetHealth(bot.NetID, false);
				if (bm.Hearts >= 0 && h < bm.Hearts)
				{
					Telemetry.BotMark(session.SlotIndex, "ball_hit", "taken: hearts " + bm.Hearts + " -> " + h);
				}
				bm.Hearts = h;
			}
			catch
			{
			}

			// result of the last throw
			if (bm.ShotTarget != 0u && bm.ShotUntil > 0f)
			{
				int cur = -1;
				foreach (BeanballEnemyEntity e in foes)
				{
					if (e.NetID == bm.ShotTarget)
					{
						cur = e.m_data.m_hitPoints;
					}
				}
				if (cur < 0)
				{
					cur = 0; // gone = defeated
				}
				if (cur < bm.ShotHp)
				{
					bm.Hits++;
					Telemetry.BotMark(session.SlotIndex, "ball_hit", "opponent hit: hp " + bm.ShotHp + " -> " + cur + " (" + bm.Hits + " of " + bm.Throws + " throws)");
					bm.ShotUntil = 0f;
				}
				else if (now > bm.ShotUntil)
				{
					bm.Misses++;
					Telemetry.BotMark(session.SlotIndex, "ball_miss", "no hit after throw (" + bm.Misses + " misses)");
					bm.ShotUntil = 0f;
				}
			}

			// ---- stay on our side ----
			if (!float.IsNaN(limit) && (bp.x - limit) * ourSign > -0.4f)
			{
				MoveToward(session, bot, new Vector3(limit - ourSign * 1.5f, bp.y, bp.z), width, now, mem, false, false);
				return "following (bean ball: back to our side)";
			}

			if (hasBall)
			{
				if (!bm.HadBall)
				{
					bm.HadBall = true;
					bm.AimSince = -1f;
					Telemetry.BotMark(session.SlotIndex, "ball_pickup", "holding a ball");
				}
				_ballClaim[slot] = 0u;

				// sidestep a ball that is flying at us (catching is only possible with empty hands)
				Threat th;
				if (FindThreat(iter, bot, width, out th) && th.Projectile && th.T < 0.55f)
				{
					int dir = bp.z >= th.AttackerZ ? 1 : -1;
					if (Mathf.Abs(bp.z - th.AttackerZ) < 0.15f)
					{
						dir = (slot % 2 == 0) ? 1 : -1;
					}
					if (OverPit(new Vector3(bp.x, bp.y, bp.z + dir * 1.2f), width * 0.5f))
					{
						dir = -dir;
					}
					mem.SideDir = dir;
					mem.SideGoalZ = th.AttackerZ + dir * 1.3f;
					mem.SideStuckSince = -1f;
					mem.SideLastZ = bp.z;
					bm.DodgeUntil = now + 0.5f;
					Telemetry.BotMark(session.SlotIndex, "dodge", "bean ball: sidestep, T=" + th.T.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
				}
				if (now < bm.DodgeUntil)
				{
					string sm = SideMove(session, bot, now, mem);
					if (sm != null)
					{
						return "dodging bean ball";
					}
				}

				// choose the opponent: the hittable ones by depth lane first, a different one per bot when possible
				List<BeanballEnemyEntity> cand = new List<BeanballEnemyEntity>();
				foreach (BeanballEnemyEntity e in foes)
				{
					if (EnemyHittable(e))
					{
						cand.Add(e);
					}
				}
				if (cand.Count == 0)
				{
					cand = foes;
				}
				if (cand.Count == 0)
				{
					return "following (bean ball: no opponent)";
				}
				cand.Sort((a, b) => Score(iter, a, bp).CompareTo(Score(iter, b, bp)));
				BeanballEnemyEntity tgt = cand[slot % Mathf.Min(cand.Count, 2)];
				float dx = tgt.Position.x - bp.x;
				float dz = tgt.Position.z - bp.z;
				bool faceOk = bot.FacingLeft == (dx < 0f);

				if (bm.AimSince < 0f)
				{
					bm.AimSince = now;
				}
				bool inLane = Mathf.Abs(dz) <= 0.4f;
				bool tooFar = Mathf.Abs(dx) > 11f && (float.IsNaN(limit) || (bp.x - limit) * ourSign < -2f);
				if (tooFar)
				{
					MoveToward(session, bot, new Vector3(bp.x + Mathf.Sign(dx) * 2f, bp.y, tgt.Position.z), width, now, mem, false, false);
					return "following (bean ball: closing in)";
				}
				if (!inLane && now - bm.AimSince < 3f)
				{
					session.Hold(dz > 0f ? PlayerInput.Up : PlayerInput.Down, true);
					if (!faceOk)
					{
						FaceToward(session, dx);
					}
					return "fighting (bean ball: lining up)";
				}
				if (!faceOk)
				{
					FaceToward(session, dx);
					return "fighting (bean ball: turning)";
				}
				if (now >= bm.NextThrow && bot.IsGrounded)
				{
					session.Press(PlayerInput.Y);
					bm.NextThrow = now + 0.6f;
					bm.AimSince = -1f;
					bm.Throws++;
					bm.ShotTarget = tgt.NetID;
					bm.ShotHp = tgt.m_data.m_hitPoints;
					bm.ShotUntil = now + 2.2f;
					Telemetry.BotMark(session.SlotIndex, "ball_throw", "at " + tgt.GetType().Name + " dx=" + dx.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
						+ " dz=" + dz.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " state=" + BallStateName(tgt));
				}
				return "fighting (bean ball: throwing)";
			}

			if (bm.HadBall)
			{
				bm.HadBall = false;
			}

			// empty-handed: catching a thrown ball / blocking still goes through DefenseTick
			string defend = DefenseTick(session, iter, bot, width, normal, now, mem, hp);
			if (defend != null)
			{
				return defend;
			}

			// fetch the nearest free ball on our side that no teammate is already going for
			BeanballWeaponEntity best = null;
			float bestD = float.MaxValue;
			try
			{
				iter.GetEntities(out IRestrictedList<WeaponEntity> ws);
				if (ws != null)
				{
					for (int i = 0; i < ws.RestrictedCount; i++)
					{
						BeanballWeaponEntity w = ws[i] as BeanballWeaponEntity;
						if (w == null)
						{
							continue;
						}
						float until;
						if (bm.Ban.TryGetValue(w.NetID, out until) && now < until)
						{
							continue;
						}
						if (w.StateMachine == null || w.StateMachine.GetCurrentStateAs<WeaponEntity.WeaponGroundIdle>() == null || !w.InteractionActive)
						{
							continue;
						}
						ballsFree++;
						if (!float.IsNaN(limit) && (w.Position.x - limit) * ourSign > -0.3f)
						{
							continue;
						}
						bool claimed = false;
						for (int s = 0; s < 3; s++)
						{
							if (s != slot && _ballClaim[s] == w.NetID)
							{
								claimed = true;
							}
						}
						if (claimed || Mathf.Abs(w.Position.y - bp.y) > 1.5f)
						{
							continue;
						}
						float d = (Flatten(w.Position) - Flatten(bp)).magnitude;
						if (d < bestD)
						{
							bestD = d;
							best = w;
						}
					}
				}
			}
			catch
			{
			}
			if (best != null)
			{
				if (bm.BallId != best.NetID)
				{
					bm.BallId = best.NetID;
					bm.BallSince = now;
					bm.BallPresses = 0;
				}
				_ballClaim[slot] = best.NetID;
				bool overlap = false;
				try
				{
					overlap = bot.DetectionBounds.Intersects(best.DetectionBounds);
				}
				catch
				{
				}
				if (overlap)
				{
					if (now >= bm.NextPress)
					{
						session.Press(PlayerInput.X);
						bm.NextPress = now + 0.35f;
						bm.BallPresses++;
					}
					if (bm.BallPresses > 4)
					{
						bm.Ban[best.NetID] = now + 4f;
						_ballClaim[slot] = 0u;
						bm.BallId = 0u;
					}
				}
				else
				{
					MoveExact(session, bot, best.Position, 0.15f, 0.12f, true, now, mem);
				}
				if (now - bm.BallSince > 4.5f)
				{
					bm.Ban[best.NetID] = now + 5f;
					_ballClaim[slot] = 0u;
					bm.BallId = 0u;
					Telemetry.BotMark(session.SlotIndex, "ball_giveup", "could not reach ball in 4.5 s");
				}
				return "picking up weapon (bean ball)";
			}

			_ballClaim[slot] = 0u;
			// nothing to fetch: wait on our side, spread over the depth lanes, ready to catch
			Vector3 home = new Vector3(float.IsNaN(limit) ? bp.x : limit - ourSign * 4f - slot * 0.8f * ourSign, bp.y, bp.z);
			if (lead != null)
			{
				home.z = lead.Position.z + (slot - 1) * 1.6f;
			}
			if (Mathf.Abs(home.x - bp.x) > 1.2f || Mathf.Abs(home.z - bp.z) > 0.5f)
			{
				MoveToward(session, bot, home, width, now, mem, false, false);
			}
			return "following (bean ball: waiting for a ball)";
		}

		private static float Score(SimulationIteration iter, BeanballEnemyEntity e, Vector3 bp)
		{
			float s = Mathf.Abs(e.Position.z - bp.z) + 0.12f * Mathf.Abs(e.Position.x - bp.x);
			try
			{
				if (e.HeldWeapon(iter) != null)
				{
					s -= 0.4f;
				}
			}
			catch
			{
			}
			return s;
		}
	}
}
