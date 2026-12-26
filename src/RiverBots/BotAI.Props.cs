using System;
using System.Collections.Generic;
using RCG;
using RCG.Environment.Movement;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.Rollback.Mono;
using Tools.BinaryRollback;
using UnityEngine;
using RCG.UI;

namespace RiverBots
{
	/// <summary>
	/// 0.23.0 fun props in quiet rooms (Kyoko's bedroom and balcony, and the same props elsewhere):
	///  - Bed: the bouncy bed is a Unity object tagged "Bouncy" (PlayerEntity.OnGroundHit turns a FALL onto it into
	///    PlayerEntityBounce, impulse 22 while A is held, 17 otherwise). A bot walks up to the bed, jumps onto it,
	///    holds A while it falls so it bounces high, bounces a few times and then goes back to following P1.
	///  - Punching bag: a WorldBreakableEntity that never breaks (its WorldBreakable has m_canHitWithNoHealth,
	///    or its scene object name contains "bag" / "punch"). Bots walk into punch range from a free side and
	///    throw light / heavy / special hits for a few seconds, then rest.
	/// Both only run from WorldTasks: no enemy close, P1 not far away, and doors / revive / shop / defence already
	/// had their turn earlier in the tick, so a bot drops the prop at once when P1 heads for a door or a fight starts.
	/// </summary>
	internal static partial class BotAI
	{
		private struct BedSpot
		{
			public Bounds Bounds;
			public string Name;
		}

		private static readonly List<BedSpot> _beds = new List<BedSpot>();
		private static string _bedsScene = null;
		private static string _propsScene = null;
		private static float _bedsScanAt;
		private static bool _bedsLogged;

		// punching bag: which bot uses it per side (0 = left of the bag, 1 = right), slot index or -1
		private static readonly int[] _bagSide = { -1, -1 };
		private static readonly float[] _bagSideUntil = new float[2];
		private static readonly Dictionary<uint, string> _bagNames = new Dictionary<uint, string>();
		private static float _bagScanMarkAt;

		// ---------------- shared ----------------

		private static string PropsTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem)
		{
			try
			{
				string scene = Telemetry.SceneName ?? "";
				if (scene != _propsScene)
				{
					_propsScene = scene;
					_bagNames.Clear(); // NetIDs are reused between rooms
					mem.PropMode = 0;
				}
				// finish what we started even if the scan would not pick it again
				if (mem.PropMode == 1)
				{
					return BedTick(session, iter, bot, lead, width, now, mem, scene);
				}
				if (mem.PropMode == 2)
				{
					return BagTick(session, iter, bot, lead, width, now, mem);
				}
				if (bot.HeldWeapon(iter) != null)
				{
					return null;
				}
				if (!bot.IsGrounded)
				{
					return null;
				}
				if (now >= mem.BedRestUntil)
				{
					string bed = BedTick(session, iter, bot, lead, width, now, mem, scene);
					if (bed != null)
					{
						return bed;
					}
				}
				if (now >= mem.BagRestUntil)
				{
					return BagTick(session, iter, bot, lead, width, now, mem);
				}
				return null;
			}
			catch (Exception ex)
			{
				mem.PropMode = 0;
				BotLog.Warn("props tick failed: " + ex.Message);
				return null;
			}
		}

		private static void PropEnd(Memory mem, int slot, float now, bool bed, string why)
		{
			mem.PropMode = 0;
			if (bed)
			{
				mem.BedRestUntil = now + 14f + slot * 3f;
			}
			else
			{
				ReleaseBagSide(slot);
				mem.BagRestUntil = now + 10f + slot * 2.5f;
			}
			Telemetry.BotMark(slot, bed ? "prop_bed_done" : "prop_bag_done", why);
			BotLog.Info("P" + (slot + 2) + " " + (bed ? "prop_bed_done" : "prop_bag_done") + ": " + why);
		}

		private static bool LeadBusyWithDoor(PlayerEntity lead)
		{
			try
			{
				return lead != null && (lead.IsInDoor
					|| lead.StateMachine.GetCurrentStateAs<PlayerEntityEnterDoor>() != null);
			}
			catch
			{
				return false;
			}
		}


		// ---------------- 0.25.0 human-player proximity gate ----------------

		/// <summary>A human player must be within this distance of a prop / the recruit closet before a bot heads for it.</summary>
		private const float PropNearDist = 5.0f;
		/// <summary>Once started, stop and follow the player again if every human player is farther than this from it.</summary>
		private const float PropLeaveDist = 7.5f;

		private static bool IsBotLocalId(int localId)
		{
			try
			{
				BotSession[] sessions = Plugin.Instance != null ? Plugin.Instance.Sessions : null;
				if (sessions == null)
				{
					return false;
				}
				for (int i = 0; i < sessions.Length; i++)
				{
					if (sessions[i] != null && sessions[i].LocalId == localId && sessions[i].IsEnabled)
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
		/// True if a live human player (P1, or any player slot that is not an enabled bot) is within maxDist (ground
		/// plane) of the spot. If no human player can be found, falls back to P1 (lead); with no lead at all, true.
		/// </summary>
		private static bool HumanNearSpot(SimulationIteration iter, PlayerEntity lead, Vector3 spot, float maxDist)
		{
			bool foundHuman = false;
			try
			{
				iter.GetEntities(out IRestrictedList<PlayerEntity> list);
				if (list != null)
				{
					for (int i = 0; i < list.RestrictedCount; i++)
					{
						PlayerEntity p = list[i];
						if (p == null)
						{
							continue;
						}
						PlayerControllerEntity pc = p.Controller(iter) as PlayerControllerEntity;
						if (pc == null || IsBotLocalId(pc.LocalID))
						{
							continue;
						}
						try
						{
							if (p.GetStamina(iter) <= 0f)
							{
								continue; // downed players do not count
							}
						}
						catch
						{
						}
						foundHuman = true;
						if ((Flatten(p.Position) - Flatten(spot)).magnitude <= maxDist)
						{
							return true;
						}
					}
				}
			}
			catch
			{
			}
			if (foundHuman)
			{
				return false;
			}
			if (lead == null)
			{
				return true;
			}
			return (Flatten(lead.Position) - Flatten(spot)).magnitude <= maxDist;
		}

		// ---------------- bed ----------------

		private static void RefreshBeds(string scene, float now)
		{
			if (scene == _bedsScene && now < _bedsScanAt)
			{
				return;
			}
			bool newScene = scene != _bedsScene;
			_bedsScene = scene;
			_bedsScanAt = now + 3f;
			if (newScene)
			{
				_bedsLogged = false;
				_bagNames.Clear(); // NetIDs are reused between rooms
			}
			_beds.Clear();
			// 0.24.0: the game only checks the "Bouncy" TAG on the collider a player lands on
			// (PlayerEntity.OnGroundHit), so collect every object tagged "Bouncy" plus any object with a
			// Bouncy component (deduped by instance id). test23 required both on the same object and found none.
			List<GameObject> cands = new List<GameObject>();
			HashSet<int> ids = new HashSet<int>();
			string rejected = "";
			try
			{
				GameObject[] tagged = GameObject.FindGameObjectsWithTag("Bouncy");
				if (tagged != null)
				{
					for (int i = 0; i < tagged.Length; i++)
					{
						if (tagged[i] != null && tagged[i].activeInHierarchy && ids.Add(tagged[i].GetInstanceID()))
						{
							cands.Add(tagged[i]);
						}
					}
				}
			}
			catch (Exception ex)
			{
				if (newScene) BotLog.Warn("bed tag scan failed: " + ex.Message);
			}
			try
			{
				Bouncy[] found = UnityEngine.Object.FindObjectsOfType<Bouncy>();
				if (found != null)
				{
					for (int i = 0; i < found.Length; i++)
					{
						if (found[i] != null && found[i].isActiveAndEnabled && ids.Add(found[i].gameObject.GetInstanceID()))
						{
							cands.Add(found[i].gameObject);
						}
					}
				}
			}
			catch (Exception ex)
			{
				BotLog.Warn("bed scan failed: " + ex.Message);
			}
			for (int i = 0; i < cands.Count; i++)
			{
				GameObject go = cands[i];
				Bounds bb;
				if (!BedBounds(go, out bb))
				{
					rejected += " " + go.name + "(no bounds)";
					continue;
				}
				if (bb.size.x < 0.3f || bb.size.x > 16f)
				{
					rejected += " " + go.name + "(width " + bb.size.x.ToString("0.00") + ")";
					continue;
				}
				_beds.Add(new BedSpot { Bounds = bb, Name = go.name });
			}
			if (!_bedsLogged && _beds.Count == 0 && cands.Count > 0)
			{
				_bedsLogged = true;
				BotLog.Info("prop_bed_skipped in " + scene + ":" + rejected);
			}
			if (!_bedsLogged && _beds.Count > 0)
			{
				_bedsLogged = true;
				string s = "";
				for (int i = 0; i < _beds.Count; i++)
				{
					Bounds b = _beds[i].Bounds;
					s += (i > 0 ? "; " : "") + _beds[i].Name + " x " + b.min.x.ToString("0.0") + ".." + b.max.x.ToString("0.0")
						+ " z " + b.min.z.ToString("0.0") + ".." + b.max.z.ToString("0.0") + " top " + b.max.y.ToString("0.00");
				}
				BotLog.Info("prop_bed_found in " + scene + ": " + s);
			}
		}

		private static string BedTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem, string scene)
		{
			int slot = session.SlotIndex;
			RefreshBeds(scene, now);
			if (_beds.Count == 0)
			{
				if (mem.PropMode == 1)
				{
					mem.PropMode = 0;
				}
				return null;
			}
			Vector3 bp = bot.Position;

			if (mem.PropMode != 1)
			{
				if (LeadBusyWithDoor(lead))
				{
					return null;
				}
				int best = -1;
				float bestD = width * 11f;
				for (int i = 0; i < _beds.Count; i++)
				{
					Vector3 c = _beds[i].Bounds.center;
					float d = (Flatten(c) - Flatten(bp)).magnitude;
					if (d < bestD)
					{
						bestD = d;
						best = i;
					}
				}
				if (best < 0)
				{
					return null;
				}
				// 0.25.0: only go to the bed once a human player is close to it (never run off screen)
				if (!HumanNearSpot(iter, lead, _beds[best].Bounds.center, PropNearDist))
				{
					return null;
				}
				mem.PropMode = 1;
				mem.PropSince = now;
				mem.PropProgressAt = now;
				mem.PropBest = bestD;
				mem.BedIndex = best;
				mem.BedBounces = 0;
				mem.BedWasBounce = false;
				mem.BedJumpAt = 0f;
				mem.BedGoal = Mathf.Min(4, 2 + slot);
				Telemetry.BotMark(slot, "prop_bed_start", _beds[best].Name + " d=" + bestD.ToString("0.0") + " in " + scene);
				BotLog.Info("P" + (slot + 2) + " prop_bed_start: " + _beds[best].Name + " d=" + bestD.ToString("0.0") + " in " + scene);
			}

			BedSpot bed = _beds[Mathf.Clamp(mem.BedIndex, 0, _beds.Count - 1)];
			Bounds bb = bed.Bounds;
			float top = bb.max.y;
			bool grounded = bot.IsGrounded;
			bool bouncing = bot.StateMachine.GetCurrentStateAs<PlayerEntityBounce>() != null;

			if (bouncing && !mem.BedWasBounce)
			{
				mem.BedBounces++;
				mem.PropProgressAt = now;
				Telemetry.BotMark(slot, "prop_bed_jump", "bounce " + mem.BedBounces + " on " + bed.Name + " y=" + bp.y.ToString("0.00"));
				BotLog.Info("P" + (slot + 2) + " prop_bed_jump: " + "bounce " + mem.BedBounces + " on " + bed.Name + " y=" + bp.y.ToString("0.00"));
			}
			mem.BedWasBounce = bouncing;

			bool leadGone = lead != null && mem.LeadDist > width * 14f;
			if (LeadBusyWithDoor(lead) || leadGone)
			{
				PropEnd(mem, slot, now, true, LeadBusyWithDoor(lead) ? "P1 at a door" : "P1 far away");
				return null;
			}
			// 0.25.0: the human player walked away from the bed: stop and rejoin them
			if (!HumanNearSpot(iter, lead, bb.center, PropLeaveDist))
			{
				PropEnd(mem, slot, now, true, "player moved away from the bed");
				return null;
			}
			if (mem.BedBounces >= mem.BedGoal && grounded && !bouncing)
			{
				PropEnd(mem, slot, now, true, "bounced " + mem.BedBounces + " times");
				return null;
			}
			if (now - mem.PropSince > 16f)
			{
				PropEnd(mem, slot, now, true, "time box 16 s");
				return null;
			}

			bool inAir = !grounded || bouncing || bp.y > top + 0.15f;
			if (inAir)
			{
				// hold A through the fall: the bed bounce is stronger while jump is held
				session.Hold(PlayerInput.A, true);
				float tx = Mathf.Clamp(bp.x, bb.min.x + 0.3f, bb.max.x - 0.3f);
				float tz = Mathf.Clamp(bb.center.z, bb.min.z + 0.2f, bb.max.z - 0.2f);
				if (bouncing && mem.BedBounces >= mem.BedGoal)
				{
					// done: drift off the side we came from
					tx = mem.BedSide < 0f ? bb.min.x - width : bb.max.x + width;
				}
				if (Mathf.Abs(tx - bp.x) > 0.2f)
				{
					session.Hold(tx < bp.x ? PlayerInput.Left : PlayerInput.Right, true);
				}
				if (Mathf.Abs(tz - bp.z) > 0.15f)
				{
					session.Hold(tz < bp.z ? PlayerInput.Down : PlayerInput.Up, true);
				}
				UpdateStuck(bot, now, mem, moving: false);
				return bouncing ? "bouncing on the bed" : "jumping onto the bed";
			}

			// on the ground
			bool onBedTop = bp.y >= top - 0.25f
				&& bp.x > bb.min.x + 0.1f && bp.x < bb.max.x - 0.1f
				&& bp.z > bb.min.z - 0.1f && bp.z < bb.max.z + 0.1f;
			if (onBedTop)
			{
				// standing on the mattress: hop to start bouncing
				if (now >= mem.BedJumpAt)
				{
					session.Press(PlayerInput.A);
					mem.BedJumpAt = now + 0.6f;
				}
				session.Hold(PlayerInput.A, true);
				return "jumping on the bed";
			}

			// walk to a spot just beside the bed, then jump onto it
			float side = bp.x < bb.center.x ? -1f : 1f;
			mem.BedSide = side;
			float standX = side < 0f ? bb.min.x - width * 0.9f : bb.max.x + width * 0.9f;
			float laneZ = Mathf.Clamp(bb.center.z + (slot - 1) * width * 0.35f, bb.min.z + 0.15f, bb.max.z - 0.15f);
			float gapX = side < 0f ? bb.min.x - bp.x : bp.x - bb.max.x;
			bool linedUp = Mathf.Abs(bp.z - laneZ) < width * 0.45f;
			if (gapX > -0.1f && gapX < width * 2.2f && linedUp && now >= mem.BedJumpAt)
			{
				session.Press(PlayerInput.A);
				session.Hold(PlayerInput.A, true);
				session.Hold(side < 0f ? PlayerInput.Right : PlayerInput.Left, true);
				mem.BedJumpAt = now + 1.1f;
				mem.JumpUntil = now + 0.55f;
				return "jumping onto the bed";
			}
			if (now < mem.JumpUntil)
			{
				session.Hold(PlayerInput.A, true);
				session.Hold(side < 0f ? PlayerInput.Right : PlayerInput.Left, true);
				return "jumping onto the bed";
			}
			float dist = (Flatten(bb.center) - Flatten(bp)).magnitude;
			if (dist < mem.PropBest - 0.3f)
			{
				mem.PropBest = dist;
				mem.PropProgressAt = now;
			}
			if (now - mem.PropProgressAt > 4.5f)
			{
				PropEnd(mem, slot, now, true, "cannot reach the bed");
				return null;
			}
			Vector3 aim = new Vector3(standX, bp.y, laneZ);
			bool blocked = MoveExact(session, bot, aim, width * 0.25f, width * 0.15f, dist > width * 5f, now, mem);
			if (blocked)
			{
				PropEnd(mem, slot, now, true, "blocked on the way to the bed");
				return null;
			}
			return "going to the bed";
		}

		// ---------------- punching bag ----------------

		private static string BagName(WorldBreakableEntity b, out bool isBag)
		{
			isBag = false;
			string name;
			if (_bagNames.TryGetValue(b.NetID, out name))
			{
				isBag = name != null;
				return name ?? "";
			}
			name = null;
			try
			{
				WorldBreakable wb;
				SceneReferenceRegistrar.Get<WorldBreakable>(b.m_sceneHashReference, out wb);
				if (wb != null)
				{
					string n = wb.gameObject.name ?? "";
					string lower = n.ToLowerInvariant();
					bool named = lower.Contains("punchingbag") || lower.Contains("punching_bag") || lower.Contains("punchbag")
						|| lower.Contains("punching bag") || (lower.Contains("bag") && !lower.Contains("garbage") && !lower.Contains("trash") && !lower.Contains("handbag"));
					if (wb.m_canHitWithNoHealth || named)
					{
						name = n;
					}
				}
			}
			catch
			{
			}
			_bagNames[b.NetID] = name;
			isBag = name != null;
			return name ?? "";
		}

		private static WorldBreakableEntity FindBag(SimulationIteration iter, PlayerEntity bot, float width)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<WorldBreakableEntity> list);
				if (list == null)
				{
					return null;
				}
				WorldBreakableEntity best = null;
				float bestD = width * 12f;
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					WorldBreakableEntity b = list[i];
					if (b == null || !b.ActiveDefence)
					{
						continue;
					}
					bool isBag;
					BagName(b, out isBag);
					if (!isBag)
					{
						continue;
					}
					Bounds db = b.DefenceBounds;
					if (db.size.x < 0.05f || Mathf.Abs(db.center.y - bot.Position.y) > 3.5f)
					{
						continue;
					}
					float d = (Flatten(db.center) - Flatten(bot.Position)).magnitude;
					if (d < bestD)
					{
						bestD = d;
						best = b;
					}
				}
				return best;
			}
			catch
			{
				return null;
			}
		}

		private static void ReleaseBagSide(int slot)
		{
			for (int s = 0; s < 2; s++)
			{
				if (_bagSide[s] == slot)
				{
					_bagSide[s] = -1;
				}
			}
		}

		private static int ClaimBagSide(int slot, Vector3 bp, float cx, float now)
		{
			for (int s = 0; s < 2; s++)
			{
				if (_bagSide[s] == slot && now < _bagSideUntil[s])
				{
					_bagSideUntil[s] = now + 1.5f;
					return s;
				}
			}
			ReleaseBagSide(slot);
			int pref = bp.x < cx ? 0 : 1;
			for (int k = 0; k < 2; k++)
			{
				int s = k == 0 ? pref : 1 - pref;
				if (_bagSide[s] < 0 || now >= _bagSideUntil[s])
				{
					_bagSide[s] = slot;
					_bagSideUntil[s] = now + 1.5f;
					return s;
				}
			}
			return pref;
		}

		private static string BagTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem)
		{
			int slot = session.SlotIndex;
			WorldBreakableEntity bag = FindBag(iter, bot, width);
			if (bag == null)
			{
				if (mem.PropMode == 2)
				{
					PropEnd(mem, slot, now, false, "bag gone");
				}
				return null;
			}
			if (mem.PropMode != 2)
			{
				if (LeadBusyWithDoor(lead) || bot.HeldWeapon(iter) != null)
				{
					return null;
				}
				// 0.25.0: only go to the punching bag once a human player is close to it (never run off screen)
				if (!HumanNearSpot(iter, lead, bag.DefenceBounds.center, PropNearDist))
				{
					return null;
				}
				mem.PropMode = 2;
				mem.PropSince = now;
				mem.PropProgressAt = now;
				mem.BagId = bag.NetID;
				mem.BagHits = 0;
				mem.BagNextHit = now + 0.2f;
				mem.BagBest = 999f;
				bool dummy;
				Telemetry.BotMark(slot, "prop_bag_start", BagName(bag, out dummy) + " at x=" + bag.DefenceBounds.center.x.ToString("0.0") + " z=" + bag.DefenceBounds.center.z.ToString("0.0"));
				BotLog.Info("P" + (slot + 2) + " prop_bag_start: " + BagName(bag, out dummy) + " at x=" + bag.DefenceBounds.center.x.ToString("0.0") + " z=" + bag.DefenceBounds.center.z.ToString("0.0"));
			}
			else if (mem.BagId != bag.NetID)
			{
				WorldBreakableEntity held = iter.GetEntity<WorldBreakableEntity>(mem.BagId); if (held != null) { bag = held; }
			}

			if (LeadBusyWithDoor(lead) || (lead != null && mem.LeadDist > width * 14f))
			{
				PropEnd(mem, slot, now, false, LeadBusyWithDoor(lead) ? "P1 at a door" : "P1 far away");
				return null;
			}
			// 0.25.0: the human player walked away from the bag: stop and rejoin them
			if (!HumanNearSpot(iter, lead, bag.DefenceBounds.center, PropLeaveDist))
			{
				PropEnd(mem, slot, now, false, "player moved away from the bag");
				return null;
			}
			if (now - mem.PropSince > 9f + slot * 1.5f)
			{
				PropEnd(mem, slot, now, false, "done (" + mem.BagHits + " hits thrown)");
				return null;
			}

			Bounds b = bag.DefenceBounds;
			Vector3 bp = bot.Position;
			float cx = b.center.x;
			int sideIdx = ClaimBagSide(slot, bp, cx, now);
			float side = sideIdx == 0 ? -1f : 1f;
			float gapX = Mathf.Max(0f, Mathf.Abs(bp.x - cx) - b.extents.x);
			float gapZ = Mathf.Abs(bp.z - b.center.z);
			float dist = (Flatten(b.center) - Flatten(bp)).magnitude;
			if (dist < mem.BagBest - 0.3f)
			{
				mem.BagBest = dist;
				mem.PropProgressAt = now;
			}
			bool inReach = gapX <= width * 1.1f && gapZ <= width * 0.55f && (bp.x - cx) * side >= -0.05f;
			if (inReach)
			{
				mem.PropProgressAt = now;
				if (now >= mem.BagNextHit)
				{
					mem.BagHits++;
					int r = mem.BagHits % 6;
					string btn;
					if (r == 0 && bot.GetSpecial(iter) >= bot.MaxSpecial(iter) * 0.5f)
					{
						session.Press(PlayerInput.B);
						btn = "B";
					}
					else if (r == 4)
					{
						session.Press(PlayerInput.Y);
						btn = "Y";
					}
					else
					{
						session.Press(PlayerInput.X);
						btn = "X";
					}
					mem.BagNextHit = now + (btn == "X" ? 0.3f : 0.55f);
					if (mem.BagHits == 1 || now >= _bagScanMarkAt)
					{
						_bagScanMarkAt = now + 3f;
						Telemetry.BotMark(slot, "prop_bag_hit", btn + " hit " + mem.BagHits + " side " + (side < 0f ? "left" : "right"));
						BotLog.Info("P" + (slot + 2) + " prop_bag_hit: " + btn + " hit " + mem.BagHits + " side " + (side < 0f ? "left" : "right"));
					}
				}
				FaceToward(session, cx - bp.x);
				UpdateStuck(bot, now, mem, moving: false);
				return "punching the punching bag";
			}
			if (now - mem.PropProgressAt > 4.5f)
			{
				PropEnd(mem, slot, now, false, "cannot get to the bag");
				return null;
			}
			Vector3 aim = bp;
			aim.x = cx + side * (b.extents.x + width * 0.85f);
			aim.z = b.center.z + (slot - 1) * width * 0.12f;
			bool blocked = MoveExact(session, bot, aim, width * 0.2f, width * 0.15f, dist > width * 5f, now, mem);
			if (blocked)
			{
				PropEnd(mem, slot, now, false, "blocked on the way to the bag");
				return null;
			}
			return "walking to the punching bag";
		}

		private static bool BedBounds(GameObject go, out Bounds bb)
		{
			bb = new Bounds();
			try
			{
				Component[] comps = go.GetComponentsInChildren<Component>();
				for (int i = 0; i < comps.Length; i++)
				{
					Component c = comps[i];
					if (c == null) continue;
					Type t = c.GetType();
					bool isCol = false;
					for (Type tt = t; tt != null; tt = tt.BaseType) { if (tt.Name == "Collider") { isCol = true; break; } }
					if (!isCol) continue;
					var pe = t.GetProperty("enabled");
					if (pe != null && !(bool)pe.GetValue(c, null)) continue;
					var pb = t.GetProperty("bounds");
					if (pb == null) continue;
					bb = (Bounds)pb.GetValue(c, null);
					return true;
				}
				Renderer r = go.GetComponentInChildren<Renderer>();
				if (r != null) { bb = r.bounds; return true; }
				// collider on a parent (tagged child of the bouncy object)
				for (Transform pt = go.transform.parent; pt != null; pt = pt.parent)
				{
					Component[] pc = pt.GetComponents<Component>();
					for (int i = 0; i < pc.Length; i++)
					{
						if (pc[i] == null) continue;
						Type t = pc[i].GetType();
						bool isCol = false;
						for (Type tt = t; tt != null; tt = tt.BaseType) { if (tt.Name == "Collider") { isCol = true; break; } }
						if (!isCol) continue;
						var pb = t.GetProperty("bounds");
						if (pb == null) continue;
						bb = (Bounds)pb.GetValue(pc[i], null);
						return true;
					}
				}
				Renderer pr = go.GetComponentInParent<Renderer>();
				if (pr != null) { bb = pr.bounds; return true; }
			}
			catch { }
			return false;
		}
	}
}
