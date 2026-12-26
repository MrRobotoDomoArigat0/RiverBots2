using System;
using RCG;
using RCG.Minigames;
using RCG.Minigames.Dansu;
using RCG.Rollback.Components;
using RCG.Rollback.Components.Minigames;
using RCG.Rollback.Components.Minigames.Beanball;
using RCG.Rollback.Components.Minigames.Dansu;
using RCG.Rollback.Components.Minigames.Dansu.Player;
using RCG.Rollback.Components.Minigames.FireHall;
using RCG.Rollback.Components.Minigames.Mainframe;
using RCG.Rollback.Components.Minigames.WeightLifting;
using RCG.UI;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.27.0 Minigame must-haves:
	///  - Minigame guard: bots hold all inputs on minigame select screens and P1-only minigames (Ultra Dance select/spectate,
	///    Shimizu Weightlifting, Try Again prompts) so they never steal the active slot or disrupt P1. Exempts Bean Ball Blitz.
	///  - Ultra Dance (Dansu): if a bot ever becomes the active dancer, press the exact track prompts on beat; spectators stay still.
	///  - VR Chess Terminal (Mainframe): avoid attacking near unsolved ChessCodeActiveElement pieces so bots never reset the sequence.
	///  - Boiler Valves (FireHall): avoid attacking near attached, unsolved FireHallValveEntity valves so bots never rotate them.
	/// </summary>
	internal static partial class BotAI
	{
		private static void LogMinigameOnce(BotSession session, Memory mem, string tag, string detail)
		{
			string key = tag + ":" + detail;
			if (mem.MinigameLogTag == key)
			{
				return;
			}
			mem.MinigameLogTag = key;
			BotLog.Info("P" + session.DisplaySlot + " " + tag + ": " + detail);
			Telemetry.BotMark(session.SlotIndex, tag, detail);
		}

		private static string MinigameTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float now, Memory mem)
		{
			// Exempt Bean Ball Blitz (dodgeball) so BotAI.Beanball.cs runs normally.
			if (BeanballActive(iter))
			{
				mem.MinigameLogTag = "";
				return null;
			}

			// 1. Ultra Dance (World_3_ArcadeDDR / DansuGameEntity)
			try
			{
				DansuGameEntity dansu = iter.GetFirst<DansuGameEntity>();
				if (dansu != null && dansu.State != MinigameStateFlow.Destory && dansu.State != MinigameStateFlow.ExitTransitionOutro)
				{
					return DansuTick(session, iter, bot, dansu, now, mem);
				}
			}
			catch
			{
			}

			// 2. Shimizu's Weightlifting Challenge (P1-only; bots stay quiet)
			try
			{
				WeightliftingGameEntity wl = iter.GetFirst<WeightliftingGameEntity>();
				if (wl != null && wl.State != MinigameStateFlow.Destory && wl.State != MinigameStateFlow.ExitTransitionOutro)
				{
					LogMinigameOnce(session, mem, "minigame_guard", "weightlifting (" + wl.State + ")");
					return "minigame (weightlifting: waiting)";
				}
			}
			catch
			{
			}

			// 3. Generic minigame select / passive-spectator guard (never press A/Confirm on any select or Try Again screen)
			try
			{
				if (bot.StateMachine.GetCurrentStateAs<PlayerMG_SelectIdle>() != null)
				{
					LogMinigameOnce(session, mem, "minigame_guard", "PlayerMG_SelectIdle (holding inputs)");
					return "minigame (select screen: waiting)";
				}
				if (bot.StateMachine.GetCurrentStateAs<PlayerEntityPassiveIdle>() != null)
				{
					LogMinigameOnce(session, mem, "minigame_guard", "PlayerEntityPassiveIdle (holding inputs)");
					return "minigame (spectating)";
				}
			}
			catch
			{
			}

			mem.MinigameLogTag = "";
			return null;
		}

		private static string DansuTick(BotSession session, SimulationIteration iter, PlayerEntity bot, DansuGameEntity dansu, float now, Memory mem)
		{
			DansuGameData gd = dansu.CastedGameData;
			if (dansu.State == MinigameStateFlow.Active
			    && gd != null
			    && gd.RoundState == RoundState.ActiveRound
			    && bot.NetID == gd.m_playerID)
			{
				LogMinigameOnce(session, mem, "minigame_dansu", "dancer active round " + (gd.m_round + 1));

				if (mem.DansuRound != gd.m_round)
				{
					mem.DansuRound = gd.m_round;
					mem.DansuLastIdx = -1;
				}

				// If locked in a non-cancelable dance state, wait for it to finish before pressing.
				try
				{
					DansuState_PlayerActiveBase activeState = bot.StateMachine.GetCurrentStateAs<DansuState_PlayerActiveBase>();
					if (activeState != null && !activeState.CanCancel)
					{
						return "minigame (ultra dance: dancing)";
					}
				}
				catch
				{
				}

				try
				{
					DansuGameController arena = dansu.Arena;
					if (arena != null && gd.m_trackData != null && gd.m_trackData.m_track != null)
					{
						RollbackList<EventInstance> track = gd.m_trackData.m_track;
						float early = arena.HitTiming_EarlyLimit;
						float late = arena.HitTiming_LateLimit;
						float aimStart = early * 0.35f;
						float aimEnd = late * 0.92f;
						int startIdx = Mathf.Max(0, gd.m_trackData.m_lastTrackedAction - 1);

						for (int i = startIdx; i < track.Count; i++)
						{
							EventInstance ev = track[i];
							if (ev == null || !ev.Track)
							{
								continue;
							}
							float dt = gd.m_roundTimer - ev.TimeStamp;
							if (dt < early)
							{
								break;
							}
							if (dt < aimStart || dt > aimEnd)
							{
								continue;
							}
							if (i <= mem.DansuLastIdx)
							{
								continue;
							}
							PlayerInput btn;
							if (MapDansuAction(ev.Action, out btn))
							{
								session.Press(btn);
								mem.DansuLastIdx = i;
							}
							break;
						}
					}
				}
				catch
				{
				}

				return "minigame (ultra dance: dancing)";
			}

			// Not the active dancer (select screen, spectator, countdown, round transition, win/loss)
			LogMinigameOnce(session, mem, "minigame_dansu", "waiting (" + dansu.State + ")");
			return "minigame (ultra dance: waiting)";
		}

		private static bool MapDansuAction(RCG.Minigames.Dansu.Action action, out PlayerInput btn)
		{
			switch (action)
			{
				case RCG.Minigames.Dansu.Action.StepUp:
					btn = PlayerInput.Up;
					return true;
				case RCG.Minigames.Dansu.Action.StepDown:
					btn = PlayerInput.Down;
					return true;
				case RCG.Minigames.Dansu.Action.StepLeft:
					btn = PlayerInput.Left;
					return true;
				case RCG.Minigames.Dansu.Action.StepRight:
					btn = PlayerInput.Right;
					return true;
				case RCG.Minigames.Dansu.Action.Attack:
					btn = PlayerInput.X;
					return true;
				case RCG.Minigames.Dansu.Action.Jump:
					btn = InputManager.Jump;
					return true;
				case RCG.Minigames.Dansu.Action.Parry:
					btn = PlayerInput.RBumper;
					return true;
				default:
					btn = PlayerInput.None;
					return false;
			}
		}

		/// <summary>
		/// True when swinging here could hit an unsolved VR Chess piece (which resets the sequence) or an attached,
		/// unsolved Boiler Valve (which rotates it). Fast no-op in every other room.
		/// </summary>
		private static bool AttackHazardNearby(SimulationIteration iter, PlayerEntity bot, float width, out Vector3 hazardPos, out string hazardReason)
		{
			hazardPos = Vector3.zero;
			hazardReason = null;
			Vector3 bp = bot.Position;

			// VR Chess Terminal (Mainframe): ChessCodeActiveElement DefenceColliderBounds spans +-0.5 X and +-5.0 Z.
			try
			{
				iter.GetEntities(out IRestrictedList<ChessCodeActiveElement> pieces);
				if (pieces != null && pieces.RestrictedCount > 0)
				{
					float reachX = width * 2.1f + 0.6f;
					for (int i = 0; i < pieces.RestrictedCount; i++)
					{
						ChessCodeActiveElement c = pieces[i];
						if (c == null || c.solved || !c.ActiveDefence)
						{
							continue;
						}
						if (Mathf.Abs(bp.x - c.Position.x) <= reachX && Mathf.Abs(bp.z - c.Position.z) <= 5.5f)
						{
							hazardPos = c.Position;
							hazardReason = "VR chess piece";
							return true;
						}
					}
				}
			}
			catch
			{
			}

			// Boiler Valves (FireHall): m_state == 255 means not attached yet; solved valves ignore hits.
			try
			{
				iter.GetEntities(out IRestrictedList<FireHallValveEntity> valves);
				if (valves != null && valves.RestrictedCount > 0)
				{
					for (int i = 0; i < valves.RestrictedCount; i++)
					{
						FireHallValveEntity v = valves[i];
						if (v == null || v.m_state == byte.MaxValue)
						{
							continue;
						}
						bool complete = false;
						try { complete = v.IsComplete(iter); } catch { }
						if (complete)
						{
							continue;
						}
						Bounds hb = v.m_hitBounds;
						if (Mathf.Abs(bp.x - hb.center.x) <= hb.extents.x + width * 2.0f
						    && Mathf.Abs(bp.z - hb.center.z) <= hb.extents.z + width * 1.2f)
						{
							hazardPos = hb.center;
							hazardReason = "unsolved boiler valve";
							return true;
						}
					}
				}
			}
			catch
			{
			}

			return false;
		}
	}
}
