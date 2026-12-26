using System;
using System.Collections.Generic;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.UI;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.27.0 FOLLOW P1 UP ONTO LEDGES (trucks, crates, dumpsters, awnings, couches used as steps).
	/// P1's step-ups are recorded as breadcrumbs: whenever P1 goes grounded -> airborne -> grounded at least 0.45 higher,
	/// {takeoff, landing} is kept (last 4, so street -> couch/hood -> truck roof works). When P1 stands on a ledge above a
	/// bot and there is no fight, the bot walks to the takeoff spot of the next step up and jumps towards the landing spot.
	/// With no breadcrumb (save state loaded with P1 already up) it walks towards P1 and jumps when close / blocked.
	/// Retry cap: 5 jumps or 5.5 s without gaining 0.35 height, then 6 s of normal ground follow (ends early if P1 moves).
	/// </summary>
	internal static partial class BotAI
	{
		private struct StepUp
		{
			public Vector3 Takeoff;
			public Vector3 Land;
		}

		private const int StepUpMax = 4;
		private const float StepUpMinRise = 0.45f;
		private const float GroundLevelY = 0.25f;
		private const float LedgeAboveDy = 0.75f;
		private const int LedgeMaxJumps = 5;
		private const float LedgeNoGainTime = 5.5f;
		private const float LedgeGainY = 0.35f;
		private const float LedgeCooldown = 6f;
		private const float LedgeLeadMoved = 2.5f;
		private const float LedgeMaxSeconds = 20f;

		// shared breadcrumbs (P1's route up), recorded once per frame
		private static readonly List<StepUp> _stepUps = new List<StepUp>();
		private static string _stepScene = null;
		private static int _stepFrame = -1;
		private static bool _leadPrevGrounded;
		private static bool _leadPrevValid;
		private static bool _leadAirborne;
		private static Vector3 _leadTakeoff;
		private static float _leadAirStart;
		private static Vector3 _leadPrevPos;

		private sealed class LedgeFollowMem
		{
			public bool Active;
			public float StartAt;
			public float ProgressAt;
			public float BestY;
			public int Jumps;
			public bool WasGrounded = true;
			public float AirAt;
			public float CooldownUntil;
			public Vector3 CooldownLead;
			public int Stage = -1;
			public float NextDropAt;
			public float NextLogAt;
			public bool UsedCrumb;
			public bool HighJump;
		}

		private static readonly Dictionary<int, LedgeFollowMem> _ledgeFollow = new Dictionary<int, LedgeFollowMem>();

		private static LedgeFollowMem LM(int localId)
		{
			LedgeFollowMem m;
			if (!_ledgeFollow.TryGetValue(localId, out m))
			{
				m = new LedgeFollowMem();
				_ledgeFollow[localId] = m;
			}
			return m;
		}

		private static string P3(Vector3 p)
		{
			return "(" + F2(p.x) + ", " + F2(p.y) + ", " + F2(p.z) + ")";
		}

		/// <summary>Records P1's step-up breadcrumbs. Safe to call from every bot tick (runs once per frame).</summary>
		private static void RecordLeadStepUps(PlayerEntity lead, float now)
		{
			if (lead == null || Time.frameCount == _stepFrame)
			{
				return;
			}
			_stepFrame = Time.frameCount;
			string scene = Telemetry.SceneName ?? "";
			if (_stepScene == null || scene != _stepScene)
			{
				if (_stepUps.Count > 0)
				{
					BotLog.Info("ledge_breadcrumbs_clear: scene changed to " + scene);
				}
				_stepScene = scene;
				_stepUps.Clear();
				_leadPrevValid = false;
				_leadAirborne = false;
			}
			bool grounded;
			Vector3 p;
			try
			{
				grounded = lead.IsGrounded;
				p = lead.Position;
			}
			catch
			{
				return;
			}
			if (grounded)
			{
				if (_leadAirborne && _leadPrevValid)
				{
					_leadAirborne = false;
					float rise = p.y - _leadTakeoff.y;
					// doors / long air times are not step-ups
					if (rise >= StepUpMinRise && now - _leadAirStart < 6f)
					{
						StepUp s = new StepUp();
						s.Takeoff = _leadTakeoff;
						s.Land = p;
						_stepUps.Add(s);
						while (_stepUps.Count > StepUpMax)
						{
							_stepUps.RemoveAt(0);
						}
						BotLog.Info("ledge_breadcrumb: P1 stepped up " + F2(rise) + " from " + P3(s.Takeoff) + " to " + P3(s.Land) + " (" + _stepUps.Count + " kept) in " + scene);
					}
				}
				_leadAirborne = false;
				// 0.32.0 warehouse: the belts are below y 0.25, so P1 standing on a belt is not "back on ground level".
				if (p.y < GroundLevelY && _stepUps.Count > 0 && !IsWarehouse())
				{
					BotLog.Info("ledge_breadcrumbs_clear: P1 back on ground level at " + P3(p));
					_stepUps.Clear();
				}
			}
			else
			{
				if (_leadPrevValid && _leadPrevGrounded)
				{
					_leadAirborne = true;
					_leadTakeoff = _leadPrevPos;
					_leadAirStart = now;
				}
			}
			_leadPrevGrounded = grounded;
			_leadPrevPos = p;
			_leadPrevValid = true;
		}

		private const string NightclubScene = "World_3_Nightclub";
		private const float NightclubTopY = 4.2f;
		private const float NightclubMidY = 1.5f;
		private const float NightclubBenchY = 2.40f;
		private const float NightclubHighJumpHold = 0.70f;
		private static readonly Vector3 NightclubBenchTakeoff = new Vector3(-10.35f, 2.61f, -0.75f);
		private static readonly Vector3 NightclubTopLand = new Vector3(-12.25f, 5.00f, -0.75f);

		private static bool IsNightclubScene()
		{
			return string.Equals(Telemetry.SceneName, NightclubScene, StringComparison.Ordinal);
		}

		private static bool IsNightclubTopClimb(PlayerEntity bot, PlayerEntity lead)
		{
			try
			{
				return IsNightclubScene() && lead != null && bot != null
					&& lead.Position.y >= NightclubTopY && bot.Position.y < NightclubTopY;
			}
			catch
			{
				return false;
			}
		}

		private static bool LeadInDoor(PlayerEntity lead)
		{
			try
			{
				return lead != null && lead.StateMachine.GetCurrentStateAs<PlayerEntityEnterDoor>() != null;
			}
			catch
			{
				return false;
			}
		}

		private static bool LedgeAboveNow(PlayerEntity lead, PlayerEntity bot)
		{
			try
			{
				if (lead == null || bot == null || lead.Position.y <= bot.Position.y + LedgeAboveDy)
				{
					return false;
				}
				return lead.IsGrounded || (IsNightclubTopClimb(bot, lead) && LeadInDoor(lead));
			}
			catch
			{
				return false;
			}
		}

		/// <summary>True while this bot should be climbing up to P1 (P1 on a higher ledge, quiet, healthy, not cooling down).</summary>
		private static bool LedgeClimbWanted(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, float hp)
		{
			bool clubTop = IsNightclubTopClimb(bot, lead);
			if (lead == null || (!clubTop && hp < 0.3f) || !LedgeAboveNow(lead, bot) || !LeadAlive(iter, lead))
			{
				return false;
			}
			LedgeFollowMem lm = LM(session.LocalId);
			if (now < lm.CooldownUntil)
			{
				Vector3 lp = lead.Position;
				if ((Flatten(lp) - Flatten(lm.CooldownLead)).magnitude > LedgeLeadMoved || Mathf.Abs(lp.y - lm.CooldownLead.y) > 0.5f)
				{
					lm.CooldownUntil = 0f;
				}
				else
				{
					return false;
				}
			}
			return CountNearbyEnemies(iter, bot, width * 6f) == 0;
		}

		private static void LedgeGiveUp(BotSession session, LedgeFollowMem lm, PlayerEntity lead, float now, string why)
		{
			lm.Active = false;
			lm.CooldownUntil = now + LedgeCooldown;
			lm.CooldownLead = lead != null ? lead.Position : Vector3.zero;
			BotLog.Info("P" + session.DisplaySlot + " ledge_climb_stop: " + why + " after " + lm.Jumps + " jumps; normal ground follow for " + F2(LedgeCooldown) + " s (or until P1 moves)");
			Telemetry.BotMark(session.SlotIndex, "ledge_climb_stop", why);
		}

		/// <summary>Picks the lowest recorded step-up that starts at (or below) the bot's height and ends above it.</summary>
		private static bool NextStepUp(PlayerEntity bot, PlayerEntity lead, out StepUp step)
		{
			step = new StepUp();
			float by = bot.Position.y;
			bool clubTop = IsNightclubTopClimb(bot, lead) && by >= NightclubMidY;
			float maxTakeGap = clubTop ? 0.95f : 0.55f;
			bool found = false;
			foreach (StepUp s in _stepUps)
			{
				if (s.Takeoff.y <= by + maxTakeGap && s.Land.y > by + 0.4f)
				{
					if (clubTop && s.Land.y < NightclubTopY)
					{
						continue;
					}
					if (!found || s.Land.y < step.Land.y)
					{
						step = s;
						found = true;
					}
				}
			}
			if (!found && clubTop)
			{
				// Fallback to the known bench-to-top spot in World_3_Nightclub when breadcrumbs were cleared
				step.Takeoff = NightclubBenchTakeoff;
				Vector3 land = NightclubTopLand;
				if (lead != null && lead.Position.x >= -14.5f && lead.Position.x <= -10.0f && lead.Position.z >= -2.2f && lead.Position.z <= 0.4f)
				{
					land = new Vector3(Mathf.Clamp(lead.Position.x, -13.2f, -11.5f), 5.00f, Mathf.Clamp(lead.Position.z, -1.6f, -0.2f));
				}
				step.Land = land;
				return true;
			}
			return found;
		}

		private static string LedgeFollowTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem, float hp)
		{
			LedgeFollowMem lm = LM(session.LocalId);
			if (lm.Stage != Telemetry.StageNo)
			{
				lm.Stage = Telemetry.StageNo;
				lm.Active = false;
				lm.CooldownUntil = 0f;
			}
			bool grounded = true;
			try { grounded = bot.IsGrounded; } catch { }
			Vector3 bp = bot.Position;
			// P1 mid-jump above us: not "standing on a ledge" this frame, but keep the climb state (no false success)
			try
			{
				if (lm.Active && lead != null && !lead.IsGrounded && lead.Position.y > bp.y + LedgeAboveDy)
				{
					return null;
				}
			}
			catch
			{
			}
			bool above = LedgeAboveNow(lead, bot);

			if (!above)
			{
				if (lm.Active && grounded && lead != null && lead.IsGrounded)
				{
					BotLog.Info("P" + session.DisplaySlot + " ledge_climb_ok: up with P1 at y=" + F2(bp.y) + " (P1 y=" + F2(lead.Position.y) + ") after " + F2(now - lm.StartAt) + " s, " + lm.Jumps + " jumps");
					Telemetry.BotMark(session.SlotIndex, "ledge_climb_ok", "y=" + F2(bp.y));
					lm.Active = false;
				}
				else if (lm.Active && grounded)
				{
					lm.Active = false;
				}
				if (grounded && lead != null && lead.IsGrounded)
				{
					lm.CooldownUntil = 0f;
				}
				return null;
			}
			if (!LedgeClimbWanted(session, iter, bot, lead, width, now, hp))
			{
				if (lm.Active)
				{
					lm.Active = false;
					if (now >= lm.NextLogAt)
					{
						lm.NextLogAt = now + 3f;
						BotLog.Info("P" + session.DisplaySlot + " ledge_climb_stop: paused (fight nearby, low health or cooling down)");
					}
				}
				return null;
			}

			if (!lm.Active)
			{
				lm.Active = true;
				lm.StartAt = now;
				lm.ProgressAt = now;
				lm.BestY = bp.y;
				lm.Jumps = 0;
				lm.WasGrounded = grounded;
				StepUp first;
				lm.UsedCrumb = NextStepUp(bot, lead, out first);
				BotLog.Info("P" + session.DisplaySlot + " ledge_climb_start: P1 is " + F2(lead.Position.y - bp.y) + " higher at " + P3(lead.Position) + ", bot at " + P3(bp)
					+ (lm.UsedCrumb ? "; using P1's step-up from " + P3(first.Takeoff) + " to " + P3(first.Land) : "; no step-up recorded, heading for P1"));
				Telemetry.BotMark(session.SlotIndex, "ledge_climb_start", lm.UsedCrumb ? "breadcrumb" : "towards P1");
			}

			// progress: gained height
			if (grounded && bp.y >= lm.BestY + LedgeGainY)
			{
				lm.BestY = bp.y;
				lm.ProgressAt = now;
				lm.Jumps = 0;
			}
			// a finished jump that did not get us higher counts as an attempt
			if (grounded && !lm.WasGrounded && now - lm.AirAt > 0.15f)
			{
				lm.Jumps++;
			}
			if (!grounded && lm.WasGrounded)
			{
				lm.AirAt = now;
			}
			lm.WasGrounded = grounded;

			if (lm.Jumps >= LedgeMaxJumps || now - lm.ProgressAt > LedgeNoGainTime || now - lm.StartAt > LedgeMaxSeconds)
			{
				string why = lm.Jumps >= LedgeMaxJumps ? LedgeMaxJumps + " jump attempts without getting up"
					: (now - lm.ProgressAt > LedgeNoGainTime ? F2(LedgeNoGainTime) + " s without gaining height" : "took too long");
				LedgeGiveUp(session, lm, lead, now, why);
				return null;
			}

			// two-handed weapons make the player WeighedDown: no jump at all (PlayerEntityIdle/Walk: Jump only if !WeighedDown)
			try
			{
				if (bot.WeighedDown && grounded && now >= lm.NextDropAt)
				{
					session.Press(PlayerInput.Y);
					lm.NextDropAt = now + 0.6f;
					if (now >= lm.NextLogAt)
					{
						lm.NextLogAt = now + 3f;
						BotLog.Info("P" + session.DisplaySlot + " ledge_climb: dropping the two-handed weapon so it can jump");
					}
					return "climbing up (dropping weapon)";
				}
			}
			catch
			{
			}

			bool clubTop = IsNightclubTopClimb(bot, lead);
			StepUp step;
			bool crumb = NextStepUp(bot, lead, out step);
			Vector3 land = crumb ? step.Land : lead.Position;
			if (!grounded)
			{
				// in the air: steer onto the landing spot, hold Jump a moment for full height
				Steer(session, bot, land, width, now, mem, false, width * 0.2f, width * 0.2f, false);
				float airHold = lm.HighJump ? NightclubHighJumpHold : 0.35f;
				if (now - lm.AirAt < airHold)
				{
					session.Hold(PlayerInput.A, true);
				}
				return lm.HighJump ? "climbing up (club high jump)" : "climbing up (in the air)";
			}
			lm.HighJump = false;

			// World_3_Nightclub: if still on the ground floor while P1 is upstairs on the top level, walk up the lower stairs first
			if (clubTop && bp.y < NightclubMidY)
			{
				Vector3 stairsGoal = bp.x > -5.5f ? new Vector3(-6.2f, bp.y, -2.1f) : new Vector3(-9.5f, bp.y, -1.6f);
				float dStairs = (Flatten(stairsGoal) - Flatten(bp)).magnitude;
				MoveToward(session, bot, stairsGoal, width, now, mem, sprint: dStairs > width * 3.5f, jumpIfStuck: false);
				return "climbing up (club lower stairs)";
			}

			// World_3_Nightclub: two-stage rise from middle landing -> left bench -> held high jump to top floor
			if (clubTop && crumb)
			{
				Vector3 benchSpot = step.Takeoff;
				benchSpot.y = bp.y;
				float dBench = (Flatten(benchSpot) - Flatten(bp)).magnitude;
				if (bp.y < NightclubBenchY)
				{
					if (dBench > width * 0.85f)
					{
						bool st = MoveToward(session, bot, benchSpot, width, now, mem, sprint: dBench > width * 3.5f, jumpIfStuck: false);
						if (st && dBench < width * 2.4f)
						{
							return LedgeJump(session, bot, lm, benchSpot, now, mem, "club bench hop", false);
						}
						return "climbing up (going to club bench)";
					}
					MoveToward(session, bot, benchSpot, width, now, mem, sprint: false, jumpIfStuck: false);
					return LedgeJump(session, bot, lm, benchSpot, now, mem, "club bench hop", false);
				}
				// On the bench (y >= 2.40): high-jump holding A (~0.70 s) toward the top floor landing
				MoveToward(session, bot, land, width, now, mem, sprint: false, jumpIfStuck: false);
				return LedgeJump(session, bot, lm, land, now, mem, "club_high_jump", true);
			}

			if (crumb)
			{
				Vector3 take = step.Takeoff;
				take.y = bp.y;
				float dTake = (Flatten(take) - Flatten(bp)).magnitude;
				if (dTake > width * 0.9f)
				{
					bool st = MoveToward(session, bot, take, width, now, mem, sprint: dTake > width * 4f, jumpIfStuck: false);
					if (st && dTake < width * 2f)
					{
						// blocked right before the takeoff spot: jump towards the landing anyway
						return LedgeJump(session, bot, lm, land, now, mem, "blocked near takeoff", false);
					}
					return "climbing up (going to P1's takeoff spot)";
				}
				MoveToward(session, bot, land, width, now, mem, sprint: false, jumpIfStuck: false);
				return LedgeJump(session, bot, lm, land, now, mem, "step-up", false);
			}

			// no breadcrumb: walk towards P1 and jump when close or blocked
			Vector3 goal = lead.Position;
			goal.y = bp.y;
			float dLead = (Flatten(goal) - Flatten(bp)).magnitude;
			bool stuck = MoveToward(session, bot, goal, width, now, mem, sprint: dLead > width * 4f, jumpIfStuck: false);
			if (dLead < width * 2.5f || stuck)
			{
				return LedgeJump(session, bot, lm, goal, now, mem, stuck ? "blocked" : "close to P1", false);
			}
			return "climbing up (going to P1)";
		}

		private static string LedgeJump(BotSession session, PlayerEntity bot, LedgeFollowMem lm, Vector3 land, float now, Memory mem, string why, bool highJump)
		{
			if (now >= mem.NextJump)
			{
				float hold = highJump ? NightclubHighJumpHold : 0.45f;
				session.Press(PlayerInput.A);
				session.Hold(PlayerInput.A, true);
				mem.JumpUntil = now + hold;
				mem.NextJump = now + (highJump ? 1.1f : 0.9f);
				lm.AirAt = now;
				lm.HighJump = highJump;
				if (highJump)
				{
					BotLog.Info("P" + session.DisplaySlot + " club_high_jump: from " + P3(bot.Position) + " toward " + P3(land));
				}
				if (Mathf.Abs(land.x - bot.Position.x) > 0.2f)
				{
					session.Hold(land.x < bot.Position.x ? PlayerInput.Left : PlayerInput.Right, true);
				}
				if (Mathf.Abs(land.z - bot.Position.z) > 0.25f)
				{
					session.Hold(land.z < bot.Position.z ? PlayerInput.Down : PlayerInput.Up, true);
				}
			}
			else if (now < mem.JumpUntil)
			{
				session.Hold(PlayerInput.A, true);
			}
			return "climbing up (jump: " + why + ")";
		}
	}
}
