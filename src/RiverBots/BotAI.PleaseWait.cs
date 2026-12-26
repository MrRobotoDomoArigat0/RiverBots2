using System;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.UI;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.31.0: player one "Please wait...". The HUD shows that text while player one is in
	/// PlayerEntityFadeout or PlayerEntityDead, or while the save slot says player one is dead.
	/// The revive window (DeathLie_Down / DeathLie_GetHit) is earlier and does not show it.
	/// A dead player one cannot use a door, and bots only follow a door player one is already using,
	/// so the party can stay stuck until the area changes.
	/// When player one is on "Please wait...":
	///  - living bots stop following player one,
	///  - while a fight still locks the screen (ScreenLockBase) they keep fighting,
	///  - once the lock is gone they walk to the nearest unlocked area exit (DoorEntity, not a shop)
	///    and hold X. Every living bot does this, so the door changes the area as soon as more than
	///    half of the living players are inside, instead of waiting out the 10 s countdown.
	/// Bots already inside do not step back out just because player one is not in the door.
	/// </summary>
	internal static partial class BotAI
	{
		private static bool _pleaseWaitLogged;
		private static bool _pleaseWaitLockLogged;

		/// <summary>True when player one's HUD is showing "Please wait..." (fading out, dead, or dead status).</summary>
		private static bool LeadPleaseWait(SimulationIteration iter, PlayerEntity lead)
		{
			if (lead == null)
			{
				return false;
			}
			try
			{
				// Still revivable: the angel window. Do not leave while a revive is still possible.
				if (lead.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie_Down>() != null
				    || lead.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie_GetHit>() != null
				    || lead.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie>() != null
				    || lead.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie_BeginDeath>() != null
				    || lead.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie_SpawningAngel>() != null)
				{
					return false;
				}
				if (lead.StateMachine.GetCurrentStateAs<PlayerEntityFadeout>() != null
				    || lead.StateMachine.GetCurrentStateAs<PlayerEntityDead>() != null)
				{
					return true;
				}
				PlayerControllerEntity ctl = lead.Controller(iter) as PlayerControllerEntity;
				if (ctl != null && ctl.SaveSlot(iter) != null && ctl.SaveSlot(iter).GetPlayerDeadStatus(ctl.LocalID))
				{
					return true;
				}
			}
			catch
			{
			}
			return false;
		}

		private static bool ScreenLocked(SimulationIteration iter)
		{
			try
			{
				return iter.GetFirst<ScreenLockBase>() != null;
			}
			catch
			{
				return false;
			}
		}

		private static bool AreaExitUsable(DoorEntity d)
		{
			if (d == null)
			{
				return false;
			}
			try
			{
				return d.Enabled && !d.Locked && d.InteractionActive;
			}
			catch
			{
				return false;
			}
		}

		/// <summary>Nearest unlocked area exit. Shop, bus, chest and closet doors are not area exits.</summary>
		private static DoorEntity FindNearestAreaExit(SimulationIteration iter, PlayerEntity bot)
		{
			DoorEntity best = null;
			float bestD = float.MaxValue;
			try
			{
				iter.GetEntities(out IRestrictedList<DoorEntity> doors);
				if (doors == null)
				{
					return null;
				}
				Vector3 bp = bot.Position;
				for (int i = 0; i < doors.RestrictedCount; i++)
				{
					DoorEntity d = doors[i];
					if (!AreaExitUsable(d))
					{
						continue;
					}
					Vector3 delta = d.DetectionBounds.center - bp;
					float dist = delta.magnitude;
					if (dist < bestD)
					{
						bestD = dist;
						best = d;
					}
				}
			}
			catch
			{
			}
			return best;
		}

		/// <summary>
		/// Door step for the player-one "Please wait..." exit. Returns an action label, or null if this bot
		/// should keep fighting (screen still locked, or no unlocked area exit).
		/// </summary>
		private static string PleaseWaitExitTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float width, float now, Memory mem)
		{
			bool botInside = false;
			try
			{
				botInside = bot.StateMachine.GetCurrentStateAs<PlayerEntityEnterDoor>() != null;
			}
			catch
			{
			}
			if (botInside)
			{
				if (!mem.WasInDoor)
				{
					mem.WasInDoor = true;
					mem.DoorSince = now;
					Telemetry.BotMark(session.SlotIndex, "please_wait_door_enter", "player one is on Please wait");
					BotLog.Info("P" + session.DisplaySlot + " please_wait_exit: inside the exit, staying in");
				}
				// Do not cancel: player one cannot be in the door, and leaving would restart the wait.
				return "please wait exit (inside)";
			}
			mem.WasInDoor = false;

			if (ScreenLocked(iter))
			{
				if (!_pleaseWaitLockLogged)
				{
					_pleaseWaitLockLogged = true;
					BotLog.Info("P" + session.DisplaySlot + " please_wait_exit: exits locked by a fight, keep fighting");
					Telemetry.BotMark(session.SlotIndex, "please_wait_locked", "screen lock still up");
				}
				return null;
			}
			_pleaseWaitLockLogged = false;

			DoorEntity door = FindNearestAreaExit(iter, bot);
			if (door == null)
			{
				return null;
			}

			if (IsNightclubScene() && door.DetectionBounds.center.y >= NightclubTopY - 0.2f && bot.Position.y < NightclubTopY)
			{
				// Upstairs club exit: do not walk into the stairs from below. Existing club climb is unchanged.
				return null;
			}

			try
			{
				if (bot.StateMachine.GetCurrentStateAs<PlayerEntityLeaveDoor>() != null)
				{
					return "please wait exit (leaving door)";
				}
			}
			catch
			{
			}

			if (mem.DoorSince < 0f)
			{
				mem.DoorSince = now;
			}

			Bounds db = door.DetectionBounds;
			Vector3 center = bot.DetectionBounds.center;
			if (BoxTouchesSphere(db, center, bot.SphericalRadiusSqr))
			{
				bool canUse = false;
				try
				{
					canUse = (bot.CanInteractWith & InteractableMask.Door) != 0 && bot.IsGrounded;
				}
				catch
				{
				}
				if (canUse)
				{
					session.Hold(PlayerInput.X, true);
					return "please wait exit (holding X)";
				}
				return "please wait exit (waiting to land)";
			}

			Vector3 aim = bot.Position;
			aim.x = Mathf.Clamp(bot.Position.x, db.min.x + 0.15f, db.max.x - 0.15f);
			aim.z = Mathf.Clamp(bot.Position.z, db.min.z + 0.05f, db.max.z - 0.05f);
			Vector3 inward = new Vector3(db.center.x - aim.x, 0f, db.center.z - aim.z);
			if (inward.sqrMagnitude > 0.0001f)
			{
				aim += inward.normalized * 0.2f;
			}
			float dist = (Flatten(aim) - Flatten(bot.Position)).magnitude;
			MoveToward(session, bot, aim, width, now, mem, sprint: dist > width * 4f, jumpIfStuck: false);
			return "please wait exit (walking to it)";
		}

		private static void NotePleaseWait(BotSession session, bool active)
		{
			if (active && !_pleaseWaitLogged)
			{
				_pleaseWaitLogged = true;
				_pleaseWaitLockLogged = false;
				BotLog.Info("P" + session.DisplaySlot + " please_wait_exit: player one is on Please wait, bots will use an exit once it is unlocked");
				Telemetry.BotMark(session.SlotIndex, "please_wait", "player one Please wait");
			}
			else if (!active && _pleaseWaitLogged)
			{
				_pleaseWaitLogged = false;
				_pleaseWaitLockLogged = false;
				BotLog.Info("please_wait_exit: player one is no longer on Please wait");
			}
		}
	}
}
