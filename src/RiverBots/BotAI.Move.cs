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
	/// 0.12.0 movement layer. Everything that walks goes through <see cref="Steer"/>:
	///  - arrival dead zones with hysteresis (start moving at the big radius, stop at a smaller one) and a short
	///    minimum time before a direction may reverse: no more rapid left/right/up/down twitching,
	///  - real stuck handling: no progress for 0.7 s = slide along the wall (sideways, alternating), then report "blocked"
	///    so the caller can give the goal up and blacklist it (test11: bots walked into the side of a store, and Marian
	///    stood at a fence trying to reach an item),
	///  - pits: PitEntity trigger boxes are avoided (never walk into one, slide along its edge), and follow slots that
	///    lie over a pit are moved to solid ground (test11: Billy fell into the same hole again and again).
	/// </summary>
	internal static partial class BotAI
	{
		private static readonly List<Bounds> _pits = new List<Bounds>();
		private static int _pitFrame = -1;

		internal static void RefreshPits(SimulationIteration iter)
		{
			if (_pitFrame == Time.frameCount)
			{
				return;
			}
			_pitFrame = Time.frameCount;
			_pits.Clear();
			if (_learnedStage != Telemetry.StageNo)
			{
				_learnedStage = Telemetry.StageNo;
				_learned.Clear();
			}
			try
			{
				iter.GetEntities(out IRestrictedList<PitEntity> list);
				if (list == null)
				{
					return;
				}
				for (int i = 0; i < list.RestrictedCount && _pits.Count < 64; i++)
				{
					PitEntity p = list[i];
					if (p == null)
					{
						continue;
					}
					Bounds b = p.DetectionBounds;
					if (b.size.x < 0.15f || b.size.z < 0.02f || b.size.x > 60f || b.size.z > 60f)
					{
						continue;
					}
					_pits.Add(b);
				}
			}
			catch
			{
			}
			for (int i = 0; i < _learned.Count; i++)
			{
				_pits.Add(_learned[i]);
			}
		}

		private static bool InRect(float x, float z, Bounds b, float m)
		{
			return x >= b.min.x - m && x <= b.max.x + m && z >= b.min.z - m && z <= b.max.z + m;
		}

		private const string WarehouseScene = "World_7_RoboticsWarehouse";

		internal static bool IsWarehouse()
		{
			return string.Equals(Telemetry.SceneName, WarehouseScene, StringComparison.Ordinal);
		}

		private const string MechAreaScene = "World_7_MechArea";

		internal static bool IsMechArea()
		{
			return string.Equals(Telemetry.SceneName, MechAreaScene, StringComparison.Ordinal);
		}

		/// <summary>
		/// 0.33.0 MechArea: on the right side the front (bottom) half of the floor is a gap. Falls into it
		/// are learned as small boxes around the fall, and those boxes reach back onto the solid back walkway.
		/// z = -2.15 is on that back strip (logs: grounded there across x 20..30); the walkway lip is about z -3.2.
		/// </summary>
		private const float MechBackLaneZ = -2.15f;

		/// <summary>Grounded on the solid back side of a learned front-gap box in MechArea.</summary>
		private static bool MechOnBackLip(Vector3 bp, Bounds b)
		{
			return IsMechArea() && IsLearnedPit(b) && bp.z >= b.center.z;
		}

		/// <summary>
		/// 0.32.0 warehouse: the pit trigger boxes sit 1-2 units below the conveyor belts, so the usual height rule
		/// (ignore a pit more than 0.4 below the point) skipped them. Here a pit below the point still counts, unless the
		/// point is on a belt / platform surface of its own height (the big front pit boxes also lie under the belts).
		/// </summary>
		private static bool PitIgnoredByHeight(Vector3 p, Bounds b)
		{
			if (p.y <= b.max.y + 0.4f)
			{
				return false;
			}
			if (!IsWarehouse())
			{
				return true;
			}
			return WarehouseSupported(p);
		}

		/// <summary>Belt / platform surfaces of World_7_RoboticsWarehouse, from where the bots stood in the logs.</summary>
		private static bool WarehouseSupported(Vector3 p)
		{
			float y = p.y, x = p.x, z = p.z;
			if (y > -0.2f || y < -5.0f)
			{
				return false;
			}
			if (y <= -4.15f)
			{
				// bottom floor
				return x >= -5.55f && x <= 5.55f && z >= -1.30f && z <= 0.32f;
			}
			bool middleGap = x > -1.50f && x < 1.50f;
			if (y <= -2.75f)
			{
				// lower belt
				return !middleGap && z >= 0.18f && z <= 1.08f && x >= -5.6f && x <= 20.5f;
			}
			if (y <= -1.55f)
			{
				// middle belt
				return !middleGap && z >= 0.98f && z <= 1.80f;
			}
			// top belt / upper platform; the left platform reaches further back
			if (x <= -10.2f)
			{
				return z >= 1.55f && z <= 3.65f;
			}
			return !middleGap && z >= 1.55f && z <= 2.68f;
		}

		private static bool IsLearnedPit(Bounds b)
		{
			for (int i = 0; i < _learned.Count; i++)
			{
				Bounds l = _learned[i];
				if (l.min.x == b.min.x && l.max.x == b.max.x && l.min.z == b.min.z && l.max.z == b.max.z)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>True when the XZ point is over (or right next to) a pit that matters at this height.</summary>
		internal static bool OverPit(Vector3 p, float margin)
		{
			for (int i = 0; i < _pits.Count; i++)
			{
				Bounds b = _pits[i];
				if (PitIgnoredByHeight(p, b))
				{
					continue;
				}
				if (InRect(p.x, p.z, b, margin))
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>Moves a wanted spot (follow slot) back towards the leader until it is not over a pit.</summary>
		internal static Vector3 SafeSlot(Vector3 slot, Vector3 lead, float width)
		{
			if (_pits.Count == 0)
			{
				return slot;
			}
			float m = width * 0.9f;
			slot.y = lead.y;
			if (!OverPit(slot, m))
			{
				return slot;
			}
			for (int i = 1; i <= 10; i++)
			{
				Vector3 p = Vector3.Lerp(slot, lead, i / 10f);
				p.y = lead.y;
				if (!OverPit(p, m))
				{
					return p;
				}
			}
			return lead;
		}

		/// <summary>Bends the wanted move (dx, dz) so the next step does not enter a pit. Returns true when a pit is in the way.</summary>
		private static bool AvoidPits(PlayerEntity bot, ref float dx, ref float dz, float width, bool sprint, out bool frontLip)
		{
			frontLip = false;
			if (_pits.Count == 0)
			{
				return false;
			}
			try
			{
				if (!bot.IsGrounded)
				{
					return false;
				}
			}
			catch
			{
			}
			Vector3 bp = bot.Position;
			float wantX = dx;
			float m = width * 0.85f;
			float look = width * (sprint ? 2.4f : 1.3f);
			bool blocked = false;
			for (int i = 0; i < _pits.Count; i++)
			{
				Bounds b = _pits[i];
				if (PitIgnoredByHeight(bp, b))
				{
					continue;
				}
				if (InRect(bp.x, bp.z, b, m))
				{
					// Already on the edge: step out through the nearest side.
					float l = bp.x - (b.min.x - m), r = (b.max.x + m) - bp.x, d = bp.z - (b.min.z - m), u = (b.max.z + m) - bp.z;
					float mn = Mathf.Min(Mathf.Min(l, r), Mathf.Min(d, u));
					dx = 0f;
					dz = 0f;
					// 0.32.0 graves (World_7_VRRoom): a learned box is drawn around a fall and reaches forward onto the safe
					// front lip. A grounded bot standing there on solid ground had the front as its nearest side and kept
					// walking into the stage edge. Go sideways along the lip instead (toward the destination if it has a side).
					// 0.33.0 MechArea: standing on the back walkway inside a learned front-gap box.
					// The nearest side is often the left or right edge, and the box on the other side
					// pushes the opposite way, so the bot paced left and right. Keep the wanted
					// left/right move toward the destination, refuse a step toward the front gap,
					// and ease back onto the back strip.
					if (MechOnBackLip(bp, b))
					{
						dx = wantX;
						if (bp.z < MechBackLaneZ)
						{
							dz = width * 1.2f;
						}
						else if (dz < 0f)
						{
							dz = 0f;
						}
						return true;
					}
					if (mn == d && IsLearnedPit(b) && FrontSideIsStageEdge(b, m, bp))
					{
						float side;
						if (Mathf.Abs(wantX) > width * 0.3f)
						{
							side = wantX < 0f ? -1f : 1f;
						}
						else
						{
							side = l <= r ? -1f : 1f;
						}
						dx = side * width * 2f;
						frontLip = true;
						return true;
					}
					if (mn == l) dx = -width * 2f;
					else if (mn == r) dx = width * 2f;
					else if (mn == d) dz = -width * 2f;
					else dz = width * 2f;
					return true;
				}
				float len = Mathf.Sqrt(dx * dx + dz * dz);
				if (len < 0.01f)
				{
					continue;
				}
				float ux = dx / len, uz = dz / len;
				if (!InRect(bp.x + ux * look, bp.z + uz * look, b, m))
				{
					continue;
				}
				// 0.33.0 MechArea: walking left/right along the back walkway is not entering the front gap.
				// Do not stop the sideways move; only refuse a step toward the front, and ease back if still near the lip.
				if (MechOnBackLip(bp, b))
				{
					if (bp.z < MechBackLaneZ)
					{
						dz = width * 1.2f;
					}
					else if (dz < 0f)
					{
						dz = 0f;
					}
					continue;
				}
				blocked = true;
				bool xHit = InRect(bp.x + Mathf.Sign(dx) * look, bp.z, b, m);
				bool zHit = InRect(bp.x, bp.z + Mathf.Sign(dz) * look, b, m);
				bool zeroX;
				if (xHit && !zHit)
				{
					zeroX = true;
				}
				else if (zHit && !xHit)
				{
					zeroX = false;
				}
				else
				{
					zeroX = Mathf.Abs(dx) >= Mathf.Abs(dz);
				}
				if (zeroX)
				{
					dx = 0f;
					if (Mathf.Abs(dz) < width * 0.4f)
					{
						dz = (bp.z >= b.center.z ? 1f : -1f) * width * 2f;
					}
				}
				else
				{
					dz = 0f;
					if (Mathf.Abs(dx) < width * 0.4f)
					{
						dx = (bp.x >= b.center.x ? 1f : -1f) * width * 2f;
					}
				}
			}
			return blocked;
		}

		/// <summary>The front side of this pit box reaches the stage's front edge, or the bot stands on the front lip.</summary>
		private static bool FrontSideIsStageEdge(Bounds b, float m, Vector3 bp)
		{
			if (_zMin > 90f)
			{
				return false;
			}
			return (b.min.z - m) <= _zMin + 0.45f || bp.z <= _zMin + 0.6f;
		}

		/// <summary>Grounded and standing inside a pit box (margin included): on a lip, not in front of a pit to cross.</summary>
		private static bool InsidePitBox(PlayerEntity bot, float width)
		{
			try
			{
				if (!bot.IsGrounded)
				{
					return false;
				}
			}
			catch
			{
			}
			Vector3 bp = bot.Position;
			float m = width * 0.85f;
			for (int i = 0; i < _pits.Count; i++)
			{
				Bounds b = _pits[i];
				if (PitIgnoredByHeight(bp, b))
				{
					continue;
				}
				if (InRect(bp.x, bp.z, b, m))
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// 0.32.0: a pit jump is only tried from outside the pit box, and only when the line toward the destination
		/// crosses a pit and reaches solid ground on the far side within jump reach.
		/// </summary>
		private static bool PitJumpFarSideSolid(PlayerEntity bot, Vector3 dest, float width)
		{
			if (InsidePitBox(bot, width))
			{
				return false;
			}
			Vector3 bp = bot.Position;
			float dx = dest.x - bp.x, dz = dest.z - bp.z;
			float len = Mathf.Sqrt(dx * dx + dz * dz);
			if (len < 0.2f)
			{
				return false;
			}
			float ux = dx / len, uz = dz / len;
			float reach = Mathf.Min(len, width * 7f);
			bool crossed = false;
			for (float t = 0.3f; t <= reach + 0.01f; t += 0.2f)
			{
				Vector3 p = new Vector3(bp.x + ux * t, bp.y, bp.z + uz * t);
				bool over = OverPit(p, width * 0.3f);
				if (over)
				{
					crossed = true;
				}
				else if (crossed)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// Slide target is over a pit. A learned box also covers the safe front lip, so a sideways slide that stays on
		/// that lip (same z, grounded, already inside that learned box) is allowed.
		/// </summary>
		private static bool SlideIntoPit(Vector3 bp, float sx, float sz, float width)
		{
			float m = width * 0.5f;
			bool sidewaysOnLip = Mathf.Abs(sz - bp.z) < 0.05f;
			for (int i = 0; i < _pits.Count; i++)
			{
				Bounds b = _pits[i];
				if (PitIgnoredByHeight(new Vector3(sx, bp.y, sz), b))
				{
					continue;
				}
				if (!InRect(sx, sz, b, m))
				{
					continue;
				}
				if (sidewaysOnLip && IsLearnedPit(b) && InRect(bp.x, bp.z, b, width * 0.85f) && FrontSideIsStageEdge(b, width * 0.85f, bp))
				{
					continue;
				}
				return true;
			}
			return false;
		}

		/// <summary>One axis with hysteresis: start at |d| &gt; dead, stop at 0.55 dead, reverse only after 0.2 s.</summary>
		private static int Axis(float d, ref int cur, ref float at, float dead, float now)
		{
			float ad = Mathf.Abs(d);
			int s = d < 0f ? -1 : 1;
			if (cur != 0)
			{
				if (s != cur)
				{
					if (ad > dead * 1.4f && now - at > 0.2f)
					{
						cur = s;
						at = now;
					}
					else
					{
						cur = 0;
						at = now;
					}
				}
				else if (ad < dead * 0.55f)
				{
					cur = 0;
					at = now;
				}
			}
			else if (ad > dead && now - at > 0.06f)
			{
				cur = s;
				at = now;
			}
			return cur;
		}

		/// <summary>The one place that presses direction keys for walking. Returns true when the bot is really blocked.</summary>
		private static bool Steer(BotSession session, PlayerEntity bot, Vector3 dest, float width, float now, Memory mem, bool sprint, float xDead, float zDead, bool allowSlide)
		{
			Vector3 bp = bot.Position;
			float dx = dest.x - bp.x;
			float dz = dest.z - bp.z;
			bool pitBlocked = false;
			bool frontLip = false;
			if (now < mem.PitJumpUntil)
			{
				sprint = true;
				session.Hold(PlayerInput.A, true);
			}
			else
			{
				pitBlocked = AvoidPits(bot, ref dx, ref dz, width, sprint, out frontLip);
			}
			if (pitBlocked)
			{
				if (mem.PitBlockedSince < 0f)
				{
					mem.PitBlockedSince = now;
				}
				else if (!frontLip && now - mem.PitBlockedSince > 6f && mem.LeadDist > width * 7f && now >= mem.PitJumpNext && mem.PitJumps < 3
				         && PitJumpFarSideSolid(bot, dest, width))
				{
					bool grounded = true;
					try { grounded = bot.IsGrounded; } catch { }
					if (grounded)
					{
						session.Press(PlayerInput.A);
						session.Hold(PlayerInput.A, true);
						mem.PitJumpUntil = now + 0.9f;
						mem.PitJumpNext = now + 8f;
						mem.PitJumps++;
						Telemetry.BotMark(session.SlotIndex, "pit_jump", "leader is across a pit, trying to jump it");
					}
				}
			}
			else if (mem.PitBlockedSince >= 0f && now - mem.PitBlockedSince > 0.5f)
			{
				if (now - mem.PitBlockedSince > 10f)
				{
					mem.PitJumps = 0;
				}
				mem.PitBlockedSince = -1f;
			}

			if (now < mem.SlideUntil)
			{
				// 0.32.0: a wall slide now also runs while pit avoidance is active; do not slide into a pit.
				float sx = mem.SlideAxisX ? bp.x : bp.x + mem.SlideSign * width * 1.3f;
				float sz = mem.SlideAxisX ? bp.z + mem.SlideSign * width * 1.3f : bp.z;
				if (SlideIntoPit(bp, sx, sz, width))
				{
					mem.SlideSign = -mem.SlideSign;
					sx = mem.SlideAxisX ? bp.x : bp.x + mem.SlideSign * width * 1.3f;
					sz = mem.SlideAxisX ? bp.z + mem.SlideSign * width * 1.3f : bp.z;
					if (SlideIntoPit(bp, sx, sz, width))
					{
						mem.SlideUntil = 0f;
					}
				}
			}
			if (now < mem.SlideUntil)
			{
				if (mem.SlideAxisX)
				{
					dz = mem.SlideSign * width * 2f;
				}
				else
				{
					dx = mem.SlideSign * width * 2f;
				}
			}

			int wx = Axis(dx, ref mem.SteerX, ref mem.SteerXAt, xDead, now);
			int wz = Axis(dz, ref mem.SteerZ, ref mem.SteerZAt, zDead, now);
			bool moving = wx != 0 || wz != 0;
			if (wx != 0)
			{
				PlayerInput dir = wx < 0 ? PlayerInput.Left : PlayerInput.Right;
				session.Hold(dir, true);
				if (sprint)
				{
					session.DoubleHold(dir);
				}
			}
			if (wz != 0)
			{
				session.Hold(wz < 0 ? PlayerInput.Down : PlayerInput.Up, true);
			}

			// 0.32.0: keep the stuck check while pit avoidance is active, so a bot held in place can slide sideways.
			bool raw = UpdateStuck(bot, now, mem, moving && now >= mem.SlideUntil);
			if (!raw)
			{
				return false;
			}
			if (!allowSlide)
			{
				return true;
			}
			if (now - mem.SlideWindowAt > 8f)
			{
				mem.SlideTries = 0;
			}
			if (mem.SlideTries == 0)
			{
				mem.SlideWindowAt = now;
			}
			mem.SlideTries++;
			mem.StuckSince = -1f;
			if (mem.SlideTries > 3)
			{
				mem.SlideTries = 0;
				Telemetry.BotMark(session.SlotIndex, "blocked", "slid along the wall 3 times, still no way");
				return true;
			}
			mem.SlideAxisX = Mathf.Abs(dx) >= Mathf.Abs(dz);
			if (frontLip)
			{
				mem.SlideAxisX = false; // sideways along the front lip (x)
			}
			float pref = mem.SlideAxisX ? dz : dx;
			if (mem.SlideTries == 1 && Mathf.Abs(pref) > width * 0.3f)
			{
				mem.SlideSign = pref < 0f ? -1 : 1;
			}
			else
			{
				mem.SlideSign = -mem.SlideSign;
			}
			mem.SlideUntil = now + 0.6f;
			Telemetry.BotMark(session.SlotIndex, "wall_slide", mem.SlideAxisX ? "sideways (z)" : "sideways (x)");
			return false;
		}

		private static bool MoveToward(BotSession session, PlayerEntity bot, Vector3 dest, float width, float now, Memory mem, bool sprint, bool jumpIfStuck)
		{
			dest = AdjustForLane(bot, dest, mem, now);
			bool allowSlide = !jumpIfStuck || now < mem.GiveUpJumpsUntil;
			bool stuck = Steer(session, bot, dest, width, now, mem, sprint, width * 0.4f, width * 0.35f, allowSlide);
			if (!stuck || !jumpIfStuck || !bot.IsGrounded || now < mem.NextJump || now < mem.GiveUpJumpsUntil)
			{
				return stuck;
			}
			// Obstacle / ledge jump: only a few tries, then give up for a while instead of hopping forever.
			Vector3 here = Flatten(bot.Position);
			if (mem.StuckJumps > 0 && ((here - Flatten(mem.StuckJumpPos)).magnitude > 1.5f || now - mem.StuckJumpWindow > 6f))
			{
				mem.StuckJumps = 0;
			}
			if (mem.StuckJumps == 0)
			{
				mem.StuckJumpPos = bot.Position;
				mem.StuckJumpWindow = now;
			}
			mem.StuckJumps++;
			if (mem.StuckJumps > 3)
			{
				mem.GiveUpJumpsUntil = now + 4f;
				mem.StuckJumps = 0;
				return stuck;
			}
			session.Press(PlayerInput.A);
			session.Hold(PlayerInput.A, true);
			mem.JumpUntil = now + 0.4f;
			mem.NextJump = now + 0.7f;
			Telemetry.BotMark(session.SlotIndex, "jump", "stuck");
			try
			{
				if (bot.IsWallJumpAvailable)
				{
					Telemetry.BotMark(session.SlotIndex, "wall_jump", "stuck at wall");
					// After the 3-frame wall-jump cooldown, a fresh Jump press leaves the wall.
					session.Press(PlayerInput.A);
					if (bot.FacingLeft)
					{
						session.Hold(PlayerInput.Right, true);
						session.Hold(PlayerInput.Left, false);
					}
					else
					{
						session.Hold(PlayerInput.Left, true);
						session.Hold(PlayerInput.Right, false);
					}
				}
			}
			catch
			{
			}
			return stuck;
		}

		/// <summary>Exact walking (items, bodies, breakables): small dead zones, still with hysteresis + wall slide.</summary>
		private static bool MoveExact(BotSession session, PlayerEntity bot, Vector3 dest, float xDead, float zDead, bool sprint, float now, Memory mem)
		{
			return Steer(session, bot, dest, CharWidth(bot), now, mem, sprint, Mathf.Max(xDead, 0.08f), Mathf.Max(zDead, 0.06f), true);
		}

		private static bool UpdateStuck(PlayerEntity bot, float now, Memory mem, bool moving)
		{
			bool r = UpdateStuckCore(bot, now, mem, moving);
			if (r)
			{
				mem.StuckActive = true;
			}
			return r;
		}

		private static bool UpdateStuckCore(PlayerEntity bot, float now, Memory mem, bool moving)
		{
			if (!moving)
			{
				mem.StuckSince = -1f;
				mem.LastPos = bot.Position;
				return false;
			}
			Vector3 p = bot.Position;
			p.y = 0f;
			Vector3 last = mem.LastPos;
			last.y = 0f;
			if ((p - last).magnitude > 0.08f)
			{
				mem.LastPos = bot.Position;
				mem.StuckSince = -1f;
				return false;
			}
			if (mem.StuckSince < 0f)
			{
				mem.StuckSince = now;
				mem.LastPos = bot.Position;
				return false;
			}
			return now - mem.StuckSince > 0.7f;
		}

		private static void FaceToward(BotSession session, float dx)
		{
			// small dead zone so the facing does not flip-flop when the target is almost straight above / below
			if (Mathf.Abs(dx) > 0.3f)
			{
				session.Hold(dx < 0f ? PlayerInput.Left : PlayerInput.Right, true);
			}
		}
	}
}
