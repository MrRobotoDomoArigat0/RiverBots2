using System;
using Bolt;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.UI;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	public enum BotState
	{
		Off,
		Waiting,
		JoinedAsP2,
		Error
	}

	public class BotSession
	{
		public int LocalId { get; private set; }
		public int SlotIndex { get { return LocalId - 1; } }
		public int DisplaySlot { get { return LocalId + 1; } }
		public int ControllerId { get { return BotInputHandle.DefaultControllerId + LocalId - 1; } }

		public bool IsEnabled { get; private set; }
		public BotState State { get; private set; }
		public string StatusText { get; private set; }
		public BotInputHandle Handle { get; private set; }
		public string GameCharacter { get; private set; }
		public int GameColor { get; private set; }
		public bool GameReady { get; private set; }
		public bool GamePlaying { get; private set; }
		public string OccupiedHint { get; private set; }
		public string LiveAction { get; private set; }

		private readonly Func<BotSlotConfig> _config;
		private float _waitStarted;
		private float _nextSelectTime;
		private int _selectAttempts;
		private int _confirmAttempts;
		private int _unreadyAttempts;
		private bool _didRegister;
		private bool _didActivate;
		private bool _loggedController;
		private bool _loggedLobby;
		private bool _loggedPawn;
		private string _error;

		internal BotSession(int localId, Func<BotSlotConfig> config)
		{
			LocalId = localId;
			_config = config;
			SetState(BotState.Off, "off");
		}

		public string ShortStatus()
		{
			if (!IsEnabled)
			{
				return "OFF";
			}
			if (State == BotState.Error)
			{
				return "ON (" + StatusText + ")";
			}
			if (GamePlaying)
			{
				return "ON (playing)";
			}
			if (GameReady)
			{
				return "ON (ready)";
			}
			if (_didActivate && Handle != null && Handle.Active)
			{
				return "ON (joining)";
			}
			return "ON (waiting)";
		}

		public void Enable()
		{
			if (IsEnabled)
			{
				BotLog.Info("P" + DisplaySlot + " Enable requested but already enabled. State=" + State);
				return;
			}
			IsEnabled = true;
			_error = null;
			_didRegister = false;
			_didActivate = false;
			_loggedController = false;
			_loggedLobby = false;
			_loggedPawn = false;
			_selectAttempts = 0;
			_confirmAttempts = 0;
			_unreadyAttempts = 0;
			_nextSelectTime = 0f;
			_waitStarted = Time.unscaledTime;
			SetState(BotState.Waiting, "waiting");
			BotLog.Info("P" + DisplaySlot + " bot toggle ON. Starting join. Desired=" + DescribeDesired());
			try
			{
				BotSlotConfig c0 = _config != null ? _config() : BotSlotConfig.Default();
				Telemetry.BotOn(SlotIndex, string.IsNullOrEmpty(c0.Character) ? BotRoster.Auto : c0.Character, Math.Max(1, c0.Color));
			}
			catch
			{
			}
		}

		public void Disable(string reason)
		{
			BotLog.Info("P" + DisplaySlot + " bot toggle OFF (" + reason + "). Cleaning up handle.");
			try
			{
				Telemetry.BotOff(SlotIndex, reason);
			}
			catch
			{
			}
			LiveAction = null;
			BotAI.Reset(LocalId);
			IsEnabled = false;
			try
			{
				TeardownHandle();
			}
			catch (Exception ex)
			{
				BotLog.Error("P" + DisplaySlot + " Teardown failed: " + ex);
			}
			Handle = null;
			_didRegister = false;
			_didActivate = false;
			GameCharacter = null;
			GameColor = 0;
			GameReady = false;
			GamePlaying = false;
			OccupiedHint = null;
			SetState(BotState.Off, "off");
		}

		public void SetError(string message)
		{
			_error = message;
			SetState(BotState.Error, "error: " + message);
		}

		private void SetState(BotState state, string text)
		{
			if (State != state || StatusText != text)
			{
				State = state;
				StatusText = text;
				BotLog.Info("P" + DisplaySlot + " Status -> " + text);
			}
			else
			{
				State = state;
				StatusText = text;
			}
		}

		public void Tick()
		{
			if (!IsEnabled)
			{
				return;
			}

			if (!TryGetInputManager(out InputManager input))
			{
				SetState(BotState.Waiting, "waiting (input manager not ready)");
				return;
			}

			if (!_didRegister)
			{
				RegisterHandle(input);
			}

			if (Handle != null && !_didActivate)
			{
				TryActivate(input);
			}

			if (Handle == null || !Handle.Active)
			{
				if (Time.unscaledTime - _waitStarted > 20f)
				{
					SetError("timed out waiting to activate P" + DisplaySlot + " handle");
					IsEnabled = false;
				}
				return;
			}

			TickJoinAndControl();
		}

		private static bool TryGetInputManager(out InputManager input)
		{
			input = null;
			try
			{
				if (!Singleton<InputManager>.HasInstance())
				{
					return false;
				}
				input = Singleton<InputManager>.instance;
				return input != null;
			}
			catch
			{
				return false;
			}
		}

		private void RegisterHandle(InputManager input)
		{
			BotLog.Info("P" + DisplaySlot + " RegisterHandle: SetControllerLimit(4), creating IHandleInput for player " + LocalId);
			try
			{
				input.SetControllerLimit(4);
			}
			catch (Exception ex)
			{
				BotLog.Warn("P" + DisplaySlot + " SetControllerLimit failed: " + ex.Message);
			}

			IHandleInput existing = input.GetHandle(LocalId);
			if (existing is BotInputHandle already)
			{
				Handle = already;
				Handle.WantActive = true;
				_didRegister = true;
				BotLog.Info("P" + DisplaySlot + " Reusing existing BotInputHandle (PlayerID=" + Handle.PlayerID + ", ControllerID=" + Handle.ControllerID + ").");
				return;
			}
			if (existing != null && !(existing is BotInputHandle))
			{
				BotLog.Error("P" + DisplaySlot + " slot already has a different handle (type " + existing.GetType().Name + ", active=" + existing.Active + ").");
				SetError("slot occupied by a human or other handle");
				IsEnabled = false;
				return;
			}

			Handle = new BotInputHandle(LocalId, ControllerId);
			Handle.WantActive = true;
			input.AddExternalHandle(Handle);
			_didRegister = true;
			BotLog.Info("P" + DisplaySlot + " AddExternalHandle complete. PlayerID=" + Handle.PlayerID + " ControllerID=" + Handle.ControllerID);
		}

		private void TryActivate(InputManager input)
		{
			if (Handle == null)
			{
				return;
			}
			Handle.WantActive = true;
			try
			{
				BotLog.Info("P" + DisplaySlot + " Calling InputManager.Activate for PlayerID " + Handle.PlayerID);
				input.Activate(Handle);
				if (Handle.Active)
				{
					_didActivate = true;
					BotLog.Info("P" + DisplaySlot + " Handle is Active. Waiting for lobby pawn / drop-in.");
					SetState(BotState.Waiting, "waiting (handle active, joining as P" + DisplaySlot + ")");
				}
				else
				{
					BotLog.Info("P" + DisplaySlot + " Activate called but handle is still inactive (controller limit or timing). Will retry.");
				}
			}
			catch (Exception ex)
			{
				BotLog.Error("P" + DisplaySlot + " Activate threw: " + ex);
				SetError("Activate failed: " + ex.Message);
				IsEnabled = false;
			}
		}

		private void TeardownHandle()
		{
			if (Handle == null)
			{
				return;
			}
			Handle.WantActive = false;
			Handle.ClearHolds();
			if (!TryGetInputManager(out InputManager input))
			{
				BotLog.Warn("P" + DisplaySlot + " InputManager missing during teardown; handle may remain until next boot.");
				return;
			}
			try
			{
				if (Handle.Active)
				{
					BotLog.Info("P" + DisplaySlot + " Deactivate handle PlayerID=" + Handle.PlayerID);
					input.Deactivate(Handle);
				}
			}
			catch (Exception ex)
			{
				BotLog.Error("P" + DisplaySlot + " Deactivate threw: " + ex);
			}
			try
			{
				BotLog.Info("P" + DisplaySlot + " RemoveExternalHandle PlayerID=" + Handle.PlayerID);
				input.RemoveExternalHandle(Handle);
			}
			catch (Exception ex)
			{
				BotLog.Error("P" + DisplaySlot + " RemoveExternalHandle threw: " + ex);
			}
		}

		private void TickJoinAndControl()
		{
			if (!BoltNetwork.IsRunning)
			{
				SetState(BotState.Waiting, "waiting (local session not started yet — open character select)");
				return;
			}

			SimulationIteration iter = null;
			try
			{
				iter = BoltLinker.OpenCurrentFrame();
			}
			catch (Exception ex)
			{
				BotLog.Warn("P" + DisplaySlot + " OpenCurrentFrame failed: " + ex.Message);
				return;
			}
			if (iter == null)
			{
				SetState(BotState.Waiting, "waiting (no simulation frame)");
				return;
			}

			PlayerControllerEntity ours = FindController(iter, LocalId);
			if (ours == null)
			{
				GameCharacter = null;
				GameColor = 0;
				GameReady = false;
				GamePlaying = false;
				SetState(BotState.Waiting, "waiting (P" + DisplaySlot + " controller not in simulation yet)");
				return;
			}
			if (!_loggedController)
			{
				_loggedController = true;
				BotLog.Info("P" + DisplaySlot + " Simulation now has PlayerControllerEntity for LocalID=" + ours.LocalID + ".");
			}

			IPlayerControlled pawn = ours.Player(iter);
			if (pawn is LobbyEntity lobby)
			{
				GameCharacter = BotRoster.NameOf(lobby.SelectedCharacter);
				GameColor = lobby.SelectedPalette + 1;
				GameReady = lobby.m_ready;
				GamePlaying = false;
				if (!_loggedLobby)
				{
					_loggedLobby = true;
					BotLog.Info("P" + DisplaySlot + " pawn is LobbyEntity (character select). SelectedCharacter=" + lobby.SelectedCharacter + " palette=" + lobby.SelectedPalette + " ready=" + lobby.m_ready);
				}
				DriveCharacterSelect(iter, ours, lobby);
				return;
			}

			if (pawn is PlayerEntity pe)
			{
				GameCharacter = BotRoster.NameOf(pe.PlayerCharacter);
				try
				{
					GameColor = pe.RenderVariation + 1;
				}
				catch
				{
					GameColor = 0;
				}
				GameReady = true;
				GamePlaying = true;
				if (!_loggedPawn)
				{
					_loggedPawn = true;
					BotLog.Info("P" + DisplaySlot + " pawn is PlayerEntity (in-game). Join complete as " + GameCharacter + " color " + GameColor + ".");
				}
				if (State != BotState.JoinedAsP2)
				{
					SetState(BotState.JoinedAsP2, "joined as P" + DisplaySlot + " (" + GameCharacter + ", color " + GameColor + ")");
				}
				DriveInGame(iter, ours);
				return;
			}

			GameReady = false;
			GamePlaying = false;
			SetState(BotState.Waiting, "waiting (P" + DisplaySlot + " exists but pawn is " + (pawn == null ? "null" : pawn.GetType().Name) + ")");
		}

		private void DriveCharacterSelect(SimulationIteration iter, PlayerControllerEntity ours, LobbyEntity lobby)
		{
			PlayerCharacter desired;
			bool auto;
			string conflict;
			if (!ResolveDesired(iter, ours, lobby, out desired, out auto, out conflict))
			{
				OccupiedHint = conflict;
				SetState(BotState.Waiting, "waiting (" + conflict + ")");
				return;
			}
			OccupiedHint = conflict;

			int paletteCount = BotRoster.PaletteCount(lobby);
			int desiredColor0 = DesiredColorIndex(paletteCount, lobby, desired, iter, ours);
			bool charOk = lobby.SelectedCharacter == desired;
			bool colorOk = lobby.SelectedPalette == desiredColor0;

			if (lobby.m_ready)
			{
				if (charOk && colorOk)
				{
					_selectAttempts = 0;
					_confirmAttempts = 0;
					_unreadyAttempts = 0;
					SetState(BotState.JoinedAsP2, "joined as P" + DisplaySlot + " (ready, " + BotRoster.NameOf(desired) + ", color " + (desiredColor0 + 1) + ")");
					return;
				}
				if (Time.unscaledTime < _nextSelectTime)
				{
					return;
				}
				if (_unreadyAttempts >= 6)
				{
					SetError("could not back out of ready to change pick");
					IsEnabled = false;
					return;
				}
				_unreadyAttempts++;
				BotLog.Info("P" + DisplaySlot + " Un-ready (B) to change pick. Have " + lobby.SelectedCharacter + " color " + (lobby.SelectedPalette + 1) + ", want " + desired + " color " + (desiredColor0 + 1) + " (attempt " + _unreadyAttempts + ").");
				Press(PlayerInput.B);
				_nextSelectTime = Time.unscaledTime + 0.28f;
				return;
			}

			SetState(BotState.Waiting, "waiting (character select, current " + lobby.SelectedCharacter + " color " + (lobby.SelectedPalette + 1) + ")");

			if (Time.unscaledTime < _nextSelectTime)
			{
				return;
			}

			if (!charOk)
			{
				if (_selectAttempts >= 16)
				{
					SetError("could not reach character " + BotRoster.NameOf(desired));
					IsEnabled = false;
					return;
				}
				_selectAttempts++;
				BotLog.Info("P" + DisplaySlot + " Cycling character Right from " + lobby.SelectedCharacter + " toward " + desired + (auto ? " (auto)" : "") + " (attempt " + _selectAttempts + ").");
				Press(PlayerInput.Right);
				_nextSelectTime = Time.unscaledTime + 0.22f;
				return;
			}

			if (!colorOk)
			{
				if (_selectAttempts >= 24)
				{
					SetError("could not reach color " + (desiredColor0 + 1) + " for " + BotRoster.NameOf(desired));
					IsEnabled = false;
					return;
				}
				_selectAttempts++;
				int dir = desiredColor0 > lobby.SelectedPalette ? 1 : -1;
				PlayerInput bumper = dir > 0 ? PlayerInput.RBumper2 : PlayerInput.LBumper2;
				BotLog.Info("P" + DisplaySlot + " Cycling palette " + (dir > 0 ? "RBumper2" : "LBumper2") + " from " + (lobby.SelectedPalette + 1) + " toward " + (desiredColor0 + 1) + " (attempt " + _selectAttempts + ").");
				Press(bumper);
				_nextSelectTime = Time.unscaledTime + 0.22f;
				return;
			}

			if (_confirmAttempts >= 8)
			{
				SetError("character confirm did not stick");
				IsEnabled = false;
				return;
			}
			_confirmAttempts++;
			BotLog.Info("P" + DisplaySlot + " Confirming " + desired + " color " + (desiredColor0 + 1) + " (attempt " + _confirmAttempts + ").");
			Press(PlayerInput.A);
			_nextSelectTime = Time.unscaledTime + 0.35f;
		}

		private bool ResolveDesired(SimulationIteration iter, PlayerControllerEntity ours, LobbyEntity lobby, out PlayerCharacter desired, out bool auto, out string conflict)
		{
			desired = lobby.SelectedCharacter;
			auto = true;
			conflict = null;
			BotSlotConfig cfg = _config != null ? _config() : BotSlotConfig.Default();
			if (!BotRoster.TryParse(cfg.Character, out desired, out auto))
			{
				auto = true;
				desired = lobby.SelectedCharacter;
			}
			if (auto)
			{
				if (!BotRoster.IsOccupied(iter, lobby.SelectedCharacter, LocalId, out _)
				    && HasValid(iter, ours, lobby.SelectedCharacter))
				{
					desired = lobby.SelectedCharacter;
					return true;
				}
				for (int i = 0; i < BotRoster.Names.Length; i++)
				{
					PlayerCharacter cand = (PlayerCharacter)i;
					string who;
					if (!BotRoster.IsOccupied(iter, cand, LocalId, out who) && HasValid(iter, ours, cand))
					{
						desired = cand;
						BotLog.Info("P" + DisplaySlot + " Auto picked " + cand + ".");
						return true;
					}
				}
				conflict = "no free unlocked character";
				desired = lobby.SelectedCharacter;
				return false;
			}

			string holder;
			if (BotRoster.IsOccupied(iter, desired, LocalId, out holder))
			{
				conflict = BotRoster.NameOf(desired) + " taken by " + holder;
				return false;
			}
			if (!HasValid(iter, ours, desired))
			{
				conflict = BotRoster.NameOf(desired) + " is locked";
				return false;
			}
			return true;
		}

		private int DesiredColorIndex(int paletteCount, LobbyEntity lobby, PlayerCharacter desired, SimulationIteration iter, PlayerControllerEntity ours)
		{
			BotSlotConfig cfg = _config != null ? _config() : BotSlotConfig.Default();
			int want = cfg.Color;
			if (want < 1)
			{
				want = 1;
			}
			if (paletteCount < 1)
			{
				paletteCount = BotRoster.DefaultPaletteCount;
			}
			if (want > paletteCount)
			{
				want = ((want - 1) % paletteCount) + 1;
			}
			int idx = want - 1;
			try
			{
				if (lobby.SelectedCharacter == desired
				    && PlayerPickerHelper.IsPaletteTaken(iter, desired, idx, ours.NetID))
				{
					var avail = PlayerPickerHelper.GetAvaliablePalettes(iter, lobby.SelectedDescription, ours.NetID);
					if (avail != null && avail.Count > 0)
					{
						int pick = avail[0];
						OccupiedHint = "color " + want + " in use, using " + (pick + 1);
						BotLog.Info("P" + DisplaySlot + " Palette " + want + " taken; using free palette " + (pick + 1) + ".");
						return pick;
					}
				}
			}
			catch (Exception ex)
			{
				BotLog.Warn("P" + DisplaySlot + " palette availability check failed: " + ex.Message);
			}
			return idx;
		}

		private static bool HasValid(SimulationIteration iter, PlayerControllerEntity controller, PlayerCharacter character)
		{
			try
			{
				return controller != null && PlayerPickerHelper.HasValidData(iter, controller, character, false);
			}
			catch (Exception ex)
			{
				BotLog.Warn("HasValidData failed: " + ex.Message);
				return true;
			}
		}

		internal void Press(PlayerInput input)
		{
			if (Handle != null)
			{
				Handle.QueuePress(input);
			}
			Pulse(press: input);
		}

		internal void Hold(PlayerInput input, bool down)
		{
			if (Handle != null)
			{
				Handle.SetHold(input, down);
			}
			if (down)
			{
				Pulse(hold: input);
			}
		}

		internal void DoublePress(PlayerInput input)
		{
			if (Handle != null)
			{
				Handle.QueueDoublePress(input);
			}
			Pulse(doublePress: input);
		}

		internal void DoubleHold(PlayerInput input)
		{
			if (Handle != null)
			{
				Handle.SetDoubleHold(input, true);
				Handle.SetHold(input, true);
			}
			Pulse(hold: input, doubleHold: input);
		}

		internal void ClearMotion()
		{
			if (Handle != null)
			{
				Handle.ClearHolds();
			}
		}

		private void DriveInGame(SimulationIteration iter, PlayerControllerEntity ours)
		{
			PlayerEntity bot = ours.Player(iter) as PlayerEntity;
			PlayerControllerEntity p1 = FindController(iter, 0);
			PlayerEntity lead = p1 != null ? p1.Player(iter) as PlayerEntity : null;
			if (bot == null)
			{
				LiveAction = "waiting";
				return;
			}
			IniConfig cfg = Plugin.Instance != null ? Plugin.Instance.Config : null;
			string skill = cfg != null ? cfg.Skill : "Easy";
			bool autoContinue = cfg != null && cfg.AutoContinue;
			bool debug = cfg != null && cfg.DebugAI;
			LiveAction = BotAI.Tick(this, iter, bot, lead, skill, autoContinue, debug);
		}

		private void Pulse(PlayerInput? press = null, PlayerInput? hold = null, PlayerInput? doublePress = null, PlayerInput? doubleHold = null)
		{
			if (Handle == null)
			{
				return;
			}
			try
			{
				InputMasks mask = BoltLinker.GetControllerInput(Handle.PlayerID);
				if (press.HasValue)
				{
					mask.PressMask |= 1 << (int)press.Value;
				}
				if (hold.HasValue)
				{
					mask.HoldMask |= 1 << (int)hold.Value;
				}
				if (doublePress.HasValue)
				{
					mask.DoublePressMask |= 1 << (int)doublePress.Value;
					mask.DoublePressHoldMask |= 1 << (int)doublePress.Value;
				}
				if (doubleHold.HasValue)
				{
					mask.DoublePressHoldMask |= 1 << (int)doubleHold.Value;
					mask.HoldMask |= 1 << (int)doubleHold.Value;
				}
				BoltLinker.SetControllerInput(Handle.PlayerID, mask);
			}
			catch (Exception ex)
			{
				BotLog.Warn("P" + DisplaySlot + " SetControllerInput failed: " + ex.Message);
			}
		}

		private static PlayerControllerEntity FindController(SimulationIteration iter, int localId)
		{
			iter.GetEntities(out IRestrictedList<PlayerControllerEntity> list);
			if (list == null)
			{
				return null;
			}
			for (int i = 0; i < list.RestrictedCount; i++)
			{
				if (list[i] != null && list[i].LocalID == localId)
				{
					return list[i];
				}
			}
			return null;
		}

		private string DescribeDesired()
		{
			BotSlotConfig cfg = _config != null ? _config() : BotSlotConfig.Default();
			return (string.IsNullOrEmpty(cfg.Character) ? BotRoster.Auto : cfg.Character) + " color " + Math.Max(1, cfg.Color);
		}
	}
}
