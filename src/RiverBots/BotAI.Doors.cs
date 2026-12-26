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
	/// Doors / area exits (0.10.0). In the game every player has to stand at the door and HOLD X for 0.5 s
	/// (DoorEntityBase.PlayerLockout). The player then goes into the door ("PlayerEntityEnterDoor"). The scene
	/// changes once more than half of the living players are in the door, or after a 10 s countdown that starts
	/// when the first one goes in. Bots therefore walk to the door when P1 is holding X on it and hold X too.
	/// 0.12.0: plain doors AND shop / dojo doors are followed (a bot then takes its own turn in the shop menu, see
	/// BotAI.Shop.cs). Bus stops, chests and recruit closets are still left alone.
	/// </summary>
	internal static partial class BotAI
	{
		private static uint _partyDoorId;
		private static float _partyDoorUntil;

		private static DoorEntityBase FindPartyDoor(SimulationIteration iter, PlayerEntity lead, float now, out bool leadInside)
		{
			leadInside = false;
			if (lead == null)
			{
				return null;
			}
			DoorEntityBase door = null;
			try
			{
				PlayerEntityEnterDoor st = lead.StateMachine.GetCurrentStateAs<PlayerEntityEnterDoor>();
				if (st != null)
				{
					door = AsFollowableDoor(st.Door(iter));
					leadInside = door != null;
				}
			}
			catch
			{
			}
			if (door == null)
			{
				try
				{
					iter.GetEntities(out IRestrictedList<DoorEntity> doors);
					if (doors != null)
					{
						for (int i = 0; i < doors.RestrictedCount && door == null; i++)
						{
							if (LeadHoldsDoor(doors[i], lead))
							{
								door = doors[i];
							}
						}
					}
					iter.GetEntities(out IRestrictedList<ShopDoorEntity> shops);
					if (shops != null)
					{
						for (int i = 0; i < shops.RestrictedCount && door == null; i++)
						{
							if (LeadHoldsDoor(shops[i], lead))
							{
								door = shops[i];
							}
						}
					}
				}
				catch
				{
				}
			}
			if (door != null)
			{
				_partyDoorId = door.NetID;
				_partyDoorUntil = now + 1.5f;
				return door;
			}
			if (now < _partyDoorUntil)
			{
				try
				{
					DoorEntityBase d2 = (DoorEntityBase)iter.GetEntity<DoorEntity>(_partyDoorId) ?? iter.GetEntity<ShopDoorEntity>(_partyDoorId);
					if (AsFollowableDoor(d2) != null && d2.Enabled && d2.InteractionActive)
					{
						return d2;
					}
				}
				catch
				{
				}
			}
			return null;
		}

		private static DoorEntityBase AsFollowableDoor(DoorEntityBase d)
		{
			return d is DoorEntity || d is ShopDoorEntity ? d : null;
		}

		private static bool LeadHoldsDoor(DoorEntityBase d, PlayerEntity lead)
		{
			if (d == null || !d.Enabled || !d.InteractionActive)
			{
				return false;
			}
			for (int j = 0; j < d.lockouts.Count; j++)
			{
				DoorEntityBase.PlayerLockout lo = d.lockouts[j];
				if (lo != null && lo.ID == lead.NetID && lo.percentFilled > 0.02f)
				{
					return true;
				}
			}
			return false;
		}

		private static bool BoxTouchesSphere(Bounds box, Vector3 center, double radiusSqr)
		{
			float x = Mathf.Max(box.min.x, Mathf.Min(center.x, box.max.x));
			float y = Mathf.Max(box.min.y, Mathf.Min(center.y, box.max.y));
			float z = Mathf.Max(box.min.z, Mathf.Min(center.z, box.max.z));
			return (double)((x - center.x) * (x - center.x) + (y - center.y) * (y - center.y) + (z - center.z) * (z - center.z)) < radiusSqr;
		}

		/// <summary>Returns an action label when the bot is busy with a door, otherwise null.</summary>
		private static string DoorTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem)
		{
			if (lead == null || lead == bot)
			{
				return null;
			}
			bool botInside = false;
			try
			{
				botInside = bot.StateMachine.GetCurrentStateAs<PlayerEntityEnterDoor>() != null;
			}
			catch
			{
			}
			bool leadInside;
			DoorEntityBase door = FindPartyDoor(iter, lead, now, out leadInside);

			if (botInside)
			{
				if (!mem.WasInDoor)
				{
					mem.WasInDoor = true;
					mem.DoorSince = now;
					Telemetry.BotMark(session.SlotIndex, "door_enter", "");
				}
				if (!leadInside && LeadPleaseWait(iter, lead))
				{
					// 0.31.0: player one is on "Please wait..." and cannot be in the door. Stay in.
					mem.LeadNotInDoorSince = -1f;
					return "please wait exit (inside)";
				}
				if (!leadInside)
				{
					if (mem.LeadNotInDoorSince < 0f)
					{
						mem.LeadNotInDoorSince = now;
					}
					else if (now - mem.LeadNotInDoorSince > 1.5f && now >= mem.NextCancel && DoorCountdownRunning(iter))
					{
						// P1 backed out of the door: step back out too (Cancel = B).
						session.Press(PlayerInput.B);
						mem.NextCancel = now + 0.6f;
						Telemetry.BotMark(session.SlotIndex, "door_cancel", "");
					}
				}
				else
				{
					mem.LeadNotInDoorSince = -1f;
				}
				return "door waiting";
			}
			mem.WasInDoor = false;
			mem.LeadNotInDoorSince = -1f;

			if (door == null)
			{
				mem.DoorSince = -1f;
				return null;
			}
			if (IsNightclubScene() && door.DetectionBounds.center.y >= NightclubTopY - 0.2f && bot.Position.y < NightclubTopY)
			{
				// World_3_Nightclub: finish climbing to the top floor before walking toward the upstairs exit door
				mem.DoorSince = -1f;
				return null;
			}
			if (now < mem.DoorGiveUpUntil)
			{
				return null;
			}
			try
			{
				if (bot.StateMachine.GetCurrentStateAs<PlayerEntityLeaveDoor>() != null)
				{
					return null;
				}
			}
			catch
			{
			}
			if (CountNearbyEnemies(iter, bot, width * 3f) > 0)
			{
				return null;
			}
			if (mem.DoorSince < 0f)
			{
				mem.DoorSince = now;
			}
			else if (now - mem.DoorSince > 14f)
			{
				// Could not get into reach of this door (blocked?) - stop trying for a while.
				mem.DoorGiveUpUntil = now + 8f;
				mem.DoorSince = -1f;
				Telemetry.BotMark(session.SlotIndex, "door_giveup", "");
				return null;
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
					// Hold only (no press): holding X at a door is what the game wants and it does not punch.
					session.Hold(PlayerInput.X, true);
					return "door (holding X)";
				}
				return "door (waiting to land)";
			}

			Vector3 aim = bot.Position;
			aim.x = Mathf.Clamp(bot.Position.x, db.min.x + 0.15f, db.max.x - 0.15f);
			aim.z = Mathf.Clamp(bot.Position.z, db.min.z + 0.05f, db.max.z - 0.05f);
			// walk a little past the edge so the 1.0-unit reach sphere is surely touching
			Vector3 inward = new Vector3(db.center.x - aim.x, 0f, db.center.z - aim.z);
			if (inward.sqrMagnitude > 0.0001f)
			{
				aim += inward.normalized * 0.2f;
			}
			float dist = (Flatten(aim) - Flatten(bot.Position)).magnitude;
			MoveToward(session, bot, aim, width, now, mem, sprint: dist > width * 4f, jumpIfStuck: false);
			return "door (walking to it)";
		}

		private static bool DoorCountdownRunning(SimulationIteration iter)
		{
			try
			{
				ServerStateEntity ss = ServerStateEntity.Singleton(iter);
				return ss != null && ss.m_serverData.DoorCountdown > 0.5f;
			}
			catch
			{
				return false;
			}
		}
	}
}
