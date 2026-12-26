using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.UI;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.15.0 WALL JUMP TO FOLLOW P1 UP TO A HIGHER AREA (from the clip: jump into the wall from the pink roof, kick off it up
	/// and to the left onto the ledge). What the game code says (CombatEntity / PlayerEntityJump / PlayerEntityFall /
	/// PlayerEntityWallJumpIntro):
	///  - a wall jump is only offered when the player is in the AIR and TOUCHES a wall for the first time
	///    (OnCollisionEnter: !grounded && wall && collider not tagged NoWallJump). Walking up to a wall and then jumping does
	///    not count, the contact has to start in mid-air;
	///  - then a fresh Jump press (3 frames after the jump started) starts the wall jump: the player sticks to the wall for
	///    0.25 s, then is thrown AWAY from the wall at x = 6 and up with the normal jump (WallJumpImpulse 6 x 15), x locked;
	///  - so the wall has to be on the side AWAY from the ledge, and the direction needs no input.
	/// The bots cannot see wall geometry, so they probe: walk away from P1's side until they bump into a wall, step back a bit,
	/// jump into the wall holding the direction, press Jump again on contact, and see whether they landed up with P1.
	/// Three tries, then give up for a while (they wait near P1's x on the ground as before). Wall jumps P1 makes are
	/// recorded as routes (mark climb_route, file logs\climb-routes.txt) and the first probe goes to such a spot.
	/// Not tested in the game.
	/// </summary>
	internal static partial class BotAI
	{
		private sealed class Route
		{
			public string Scene;
			public float X, Y, Z;
			public int Kick; // direction P1 was thrown (away from the wall)
		}

		private static readonly List<Route> _routes = new List<Route>();
		private static bool _routesSeeded;

		private sealed class ClimbMem
		{
			public int Phase; // 0 none, 1 walk to the wall, 2 back off, 3 jump, 4 in the air, 5 landed (judge)
			public float PhaseAt;
			public float StartAt;
			public float HigherSince = -1f;
			public float GiveUpUntil;
			public int Tries;
			public int TriesStage = -1;
			public int Dir; // direction of the wall from us (-1 left, +1 right)
			public bool Flipped;
			public Vector3 Start;
			public bool SawWallJump;
			public float JumpAt;
			public bool WasWJ;
			public float LastX;
			public float LastMoveAt;
			public bool UsedRoute;
			public float NextMark;
		}

		private static readonly Dictionary<int, ClimbMem> _climb = new Dictionary<int, ClimbMem>();
		private static bool _p1WasWJ;

		private static ClimbMem CM(int localId)
		{
			ClimbMem m;
			if (!_climb.TryGetValue(localId, out m))
			{
				m = new ClimbMem();
				_climb[localId] = m;
			}
			return m;
		}

		private static void SeedRoutes()
		{
			if (_routesSeeded)
			{
				return;
			}
			_routesSeeded = true;
			// spots from the user's own wall jumps in the test12-test14 player logs (x, y, z, direction thrown)
			AddRoute("World_2_StoreEntrances", 5.30f, 4.00f, -3.47f, -1, false);
			AddRoute("World_2_MallLobby", 18.89f, 3.44f, -2.62f, -1, false);
			AddRoute("World_2_MallLobby", 16.48f, 1.83f, -1.90f, -1, false);
			AddRoute("World_2_MallLobby", 14.68f, 3.55f, -3.06f, 1, false);
			AddRoute("World_2_MallLobby", 13.36f, 8.13f, -1.27f, -1, false);
		}

		private static void AddRoute(string scene, float x, float y, float z, int kick, bool live)
		{
			foreach (Route r in _routes)
			{
				if (r.Scene == scene && r.Kick == kick && Mathf.Abs(r.X - x) < 1.2f && Mathf.Abs(r.Y - y) < 1.2f)
				{
					return;
				}
			}
			Route n = new Route();
			n.Scene = scene;
			n.X = x;
			n.Y = y;
			n.Z = z;
			n.Kick = kick;
			_routes.Add(n);
			if (live)
			{
				try
				{
					if (LogStore.Dir != null)
					{
						if (false) File.AppendAllText(Path.Combine(LogStore.Dir, "climb-routes.txt"), scene + "\t" + x.ToString("0.00", CultureInfo.InvariantCulture) + "\t" + y.ToString("0.00", CultureInfo.InvariantCulture)
							+ "\t" + z.ToString("0.00", CultureInfo.InvariantCulture) + "\t" + kick + "\t(P1 wall jump " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + ")" + Environment.NewLine);
					}
				}
				catch
				{
				}
			}
		}

		private static void LearnP1WallJump(BotSession session, PlayerEntity lead)
		{
			bool wj = false;
			try
			{
				wj = lead.StateMachine.GetCurrentStateAs<PlayerEntityWallJumpIntro>() != null;
			}
			catch
			{
			}
			if (wj && !_p1WasWJ)
			{
				Vector3 p = lead.Position;
				int kick = lead.FacingLeft ? -1 : 1; // the intro turns the player to face away from the wall
				AddRoute(Telemetry.SceneName, p.x, p.y, p.z, kick, true);
				Telemetry.BotMark(session.SlotIndex, "climb_route", "P1 wall jump at x=" + F2(p.x) + " y=" + F2(p.y) + " z=" + F2(p.z) + " thrown " + (kick < 0 ? "left" : "right") + " in " + Telemetry.SceneName);
			}
			_p1WasWJ = wj;
		}

		private static void ClimbReset(ClimbMem cm)
		{
			cm.Phase = 0;
			cm.Flipped = false;
			cm.SawWallJump = false;
			cm.UsedRoute = false;
		}

		private static string ClimbTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem, float hp)
		{
			if (lead == null)
			{
				return null;
			}
			SeedRoutes();
			LearnP1WallJump(session, lead);
			ClimbMem cm = CM(session.LocalId);
			if (cm.TriesStage != Telemetry.StageNo)
			{
				cm.TriesStage = Telemetry.StageNo;
				cm.Tries = 0;
				cm.GiveUpUntil = 0f;
				ClimbReset(cm);
			}
			Vector3 bp = bot.Position;
			Vector3 lp = lead.Position;
			float dy = lp.y - bp.y;
			bool leadUp = LeadAlive(iter, lead) && dy > 2.2f && Mathf.Abs(lp.x - bp.x) < 9f;
			bool grounded = bot.IsGrounded;

			if (cm.Phase == 0)
			{
				if (!leadUp || !grounded || now < cm.GiveUpUntil || hp < 0.3f)
				{
					cm.HigherSince = -1f;
					return null;
				}
				if (cm.HigherSince < 0f)
				{
					cm.HigherSince = now;
				}
				if (now - cm.HigherSince < 3.5f || CountNearbyEnemies(iter, bot, width * 5f) > 0)
				{
					return null;
				}
				// start a try: the wall is on the side away from P1 (the kick sends us towards P1)
				cm.Dir = bp.x >= lp.x ? 1 : -1;
				cm.UsedRoute = false;
				float bestD = 30f;
				foreach (Route r in _routes)
				{
					if (r.Scene != Telemetry.SceneName || r.Y < bp.y - 1f || r.Y > lp.y + 2.5f)
					{
						continue;
					}
					// the route's kick must point from the wall to P1's side
					if ((lp.x - r.X) * r.Kick < -1f)
					{
						continue;
					}
					float d = Mathf.Abs(r.X - bp.x);
					if (d < bestD)
					{
						bestD = d;
						cm.Dir = -r.Kick;
						cm.UsedRoute = true;
						cm.Start = new Vector3(r.X, bp.y, r.Z);
					}
				}
				cm.Phase = 1;
				cm.PhaseAt = now;
				cm.StartAt = now;
				cm.LastX = bp.x;
				cm.LastMoveAt = now;
				cm.Tries++;
				Telemetry.BotMark(session.SlotIndex, "wall_jump_try", "try " + cm.Tries + " of 3: P1 is " + F2(dy) + " higher; looking for a wall on the " + (cm.Dir < 0 ? "left" : "right") + (cm.UsedRoute ? " (known route spot)" : ""));
			}

			// abort conditions
			if (!LeadAlive(iter, lead) || CountNearbyEnemies(iter, bot, width * 3f) > 0 || now - cm.StartAt > 14f)
			{
				string why = !LeadAlive(iter, lead) ? "P1 down" : (now - cm.StartAt > 14f ? "took too long" : "enemies close");
				Telemetry.BotMark(session.SlotIndex, "wall_jump_fail", why);
				if (now - cm.StartAt > 14f)
				{
					cm.GiveUpUntil = now + 20f;
				}
				ClimbReset(cm);
				return null;
			}
			if (dy < 1.2f && grounded && cm.Phase >= 1)
			{
				Telemetry.BotMark(session.SlotIndex, "wall_jump_ok", "up with P1 (dy " + F2(dy) + ") after " + F2(now - cm.StartAt) + " s, try " + cm.Tries + (cm.SawWallJump ? ", wall jump used" : ", no wall jump needed"));
				cm.Tries = 0;
				ClimbReset(cm);
				return null;
			}

			float side = cm.Dir;
			PlayerInput toward = cm.Dir < 0 ? PlayerInput.Left : PlayerInput.Right;
			bool wjIntro = false;
			try
			{
				wjIntro = bot.StateMachine.GetCurrentStateAs<PlayerEntityWallJumpIntro>() != null;
			}
			catch
			{
			}
			if (wjIntro && !cm.WasWJ)
			{
				cm.SawWallJump = true;
				Telemetry.BotMark(session.SlotIndex, "wall_jump", "climb: kicked off the wall at x=" + F2(bp.x) + " y=" + F2(bp.y));
			}
			cm.WasWJ = wjIntro;

			switch (cm.Phase)
			{
				case 1:
				{
					// walk towards the wall until blocked
					if (!grounded)
					{
						return "jump (climb: walking to the wall)";
					}
					if (cm.UsedRoute && Mathf.Abs(bp.x - cm.Start.x) > 2.5f)
					{
						MoveToward(session, bot, new Vector3(cm.Start.x - cm.Dir * 1.0f, bp.y, cm.Start.z), width, now, mem, bp.x - cm.Start.x > 6f || cm.Start.x - bp.x > 6f, false);
						cm.LastX = bp.x;
						cm.LastMoveAt = now;
						return "following (climb: going to the wall spot)";
					}
					if (OverPit(new Vector3(bp.x + side * 1.2f, bp.y, bp.z), width * 0.5f))
					{
						return ClimbNextSide(session, cm, now, "pit ahead");
					}
					bool wallHere = false;
					try
					{
						wallHere = bot.IsCollidingWithWall && (bot.WallOnLeft == (cm.Dir < 0));
					}
					catch
					{
					}
					if (Mathf.Abs(bp.x - cm.LastX) > 0.05f)
					{
						cm.LastX = bp.x;
						cm.LastMoveAt = now;
					}
					bool stalled = now - cm.LastMoveAt > 0.45f;
					if (wallHere || stalled)
					{
						cm.Phase = 2;
						cm.PhaseAt = now;
						return "following (climb: at the wall)";
					}
					if (now - cm.PhaseAt > 7f)
					{
						return ClimbNextSide(session, cm, now, "no wall found in 7 s");
					}
					session.Hold(toward, true);
					return "following (climb: looking for a wall)";
				}
				case 2:
				{
					// back off about one step so the next contact starts in mid-air
					session.Hold(toward == PlayerInput.Left ? PlayerInput.Right : PlayerInput.Left, true);
					if (now - cm.PhaseAt > 0.30f)
					{
						cm.Phase = 3;
						cm.PhaseAt = now;
					}
					return "following (climb: stepping back)";
				}
				case 3:
				{
					if (!grounded)
					{
						return "jump (climb)";
					}
					session.Press(PlayerInput.A);
					session.Hold(PlayerInput.A, true);
					session.Hold(toward, true);
					cm.Phase = 4;
					cm.PhaseAt = now;
					cm.JumpAt = now;
					return "jump (climb: into the wall)";
				}
				case 4:
				{
					// in the air: keep pushing into the wall; when the game offers the wall jump press Jump again (fresh press)
					if (grounded && now - cm.JumpAt > 0.25f)
					{
						// landed: judge it
						if (dy < 1.2f)
						{
							return null;
						}
						Telemetry.BotMark(session.SlotIndex, "wall_jump_fail", "landed, still " + F2(dy) + " below P1" + (cm.SawWallJump ? " (wall jump was used)" : " (no wall contact in the air)"));
						if (cm.Tries >= 3)
						{
							Telemetry.BotMark(session.SlotIndex, "wall_jump_giveup", "3 tries; waiting on the ground near P1");
							cm.GiveUpUntil = now + 25f;
							ClimbReset(cm);
							return null;
						}
						cm.Tries++;
						cm.Phase = cm.SawWallJump ? 1 : 2;
						cm.PhaseAt = now;
						cm.LastX = bp.x;
						cm.LastMoveAt = now;
						cm.SawWallJump = false;
						cm.Dir = cm.Tries % 2 == 0 ? -cm.Dir : cm.Dir;
						Telemetry.BotMark(session.SlotIndex, "wall_jump_try", "try " + cm.Tries + " of 3");
						return "following (climb: again)";
					}
					if (wjIntro)
					{
						return "jump (climb: wall jump)";
					}
					bool avail = false;
					try
					{
						avail = bot.IsWallJumpAvailable;
					}
					catch
					{
					}
					if (avail && now - cm.JumpAt > 0.06f)
					{
						session.Press(PlayerInput.A);
						return "jump (climb: wall jump)";
					}
					session.Hold(toward, true);
					if (now - cm.JumpAt < 0.35f)
					{
						session.Hold(PlayerInput.A, true);
					}
					return "jump (climb: in the air)";
				}
			}
			ClimbReset(cm);
			return null;
		}

		private static string ClimbNextSide(BotSession session, ClimbMem cm, float now, string why)
		{
			if (!cm.Flipped)
			{
				cm.Flipped = true;
				cm.Dir = -cm.Dir;
				cm.PhaseAt = now;
				cm.UsedRoute = false;
				Telemetry.BotMark(session.SlotIndex, "wall_jump_try", "other side: " + why);
				return "following (climb: other side)";
			}
			Telemetry.BotMark(session.SlotIndex, "wall_jump_giveup", why + "; waiting on the ground near P1");
			cm.GiveUpUntil = now + 25f;
			ClimbReset(cm);
			return null;
		}
	}
}
