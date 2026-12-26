using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HarmonyLib;
using RCG;
using RCG.Rollback.Components;
using RCG.UI;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// "Record my moves": watches P1 (the human) and writes RiverBots\logs\player-*.csv.
	/// Inputs come from the game's own per-step input evaluation (a read-only Harmony postfix on
	/// PlayerControllerEntity.EvaluateInput for local player 0). Nothing is sent anywhere and nothing
	/// here changes how the bots play; the recording is for hand analysis.
	/// </summary>
	internal static class PlayerRecorder
	{
		public static bool Active;
		public static bool PatchOk;

		private static readonly object Gate = new object();
		private static int _pressAcc;
		private static int _dpressAcc;
		private static int _hold;
		private static int _dhold;

		private static readonly float[] HoldStart = new float[(int)PlayerInput.Count];
		private static readonly bool[] Holding = new bool[(int)PlayerInput.Count];

		private static string _lastState = "";
		private static string _lastAnim = "";
		private static float _lastSpecial = -1f;

		// X/Y chain tracking
		private static int _chain;
		private static float _chainStart;
		private static float _chainLast;
		private static readonly StringBuilder _seq = new StringBuilder(32);

		private const float ChainGap = 0.8f;

		private static readonly HashSet<string> Quiet = new HashSet<string>
		{
			"Idle", "Walk", "PassiveIdle", "PassiveIdle_Loop", ""
		};

		public static void Capture(PlayerControllerEntity inst, InputMasks m)
		{
			if (!Active || inst == null)
			{
				return;
			}
			try
			{
				if (inst.LocalID != 0)
				{
					return;
				}
			}
			catch
			{
				return;
			}
			CaptureMask(m);
		}

		private static void CaptureMask(InputMasks m)
		{
			int up = m.ButtonUpMask;
			lock (Gate)
			{
				_pressAcc |= m.PressMask & ~up;
				_dpressAcc |= m.DoublePressMask & ~up;
				_hold = (m.HoldMask | m.PressMask) & ~up;
				_dhold = m.DoublePressHoldMask & ~up;
			}
		}

		/// <summary>Drop any buffered input (menus, lobby, loading) so it is not attributed to gameplay.</summary>
		public static void Discard()
		{
			lock (Gate)
			{
				_pressAcc = 0;
				_dpressAcc = 0;
				_hold = 0;
				_dhold = 0;
			}
			for (int i = 0; i < Holding.Length; i++)
			{
				Holding[i] = false;
			}
			_lastState = "";
			_lastAnim = "";
			_lastSpecial = -1f;
			_chain = 0;
		}

		public static void FlushCombo(float now)
		{
			if (_chain <= 0)
			{
				return;
			}
			int len = _chain;
			string seq = _seq.ToString();
			_chain = 0;
			_seq.Length = 0;
			Telemetry.RecordCombo(len, seq, _chainLast - _chainStart);
		}

		private static readonly string[] DirNames = BuildDirNames();
		private static readonly string[] BitNames = BuildBitNames();

		private static string[] BuildDirNames()
		{
			string[] t = new string[32];
			for (int m = 0; m < 32; m++)
			{
				string s = "";
				if ((m & 1) != 0) s += "U";
				if ((m & 2) != 0) s += "D";
				if ((m & 4) != 0) s += "L";
				if ((m & 8) != 0) s += "R";
				if ((m & 16) != 0) s += "!";
				t[m] = s;
			}
			return t;
		}

		private static string[] BuildBitNames()
		{
			string[] t = new string[(int)PlayerInput.Count];
			for (int i = 0; i < t.Length; i++)
			{
				t[i] = ((PlayerInput)i).ToString();
			}
			return t;
		}

		/// <summary>Held directions as text: U/D/L/R, plus "!" while a left/right double-tap run is held.</summary>
		private static string DirString(int hold, int dhold)
		{
			int m = 0;
			if ((hold & (1 << (int)PlayerInput.Up)) != 0) m |= 1;
			if ((hold & (1 << (int)PlayerInput.Down)) != 0) m |= 2;
			if ((hold & (1 << (int)PlayerInput.Left)) != 0) m |= 4;
			if ((hold & (1 << (int)PlayerInput.Right)) != 0) m |= 8;
			if ((dhold & ((1 << (int)PlayerInput.Left) | (1 << (int)PlayerInput.Right))) != 0) m |= 16;
			return DirNames[m];
		}

		private static bool IsDir(int bit)
		{
			return bit == (int)PlayerInput.Left || bit == (int)PlayerInput.Right || bit == (int)PlayerInput.Up || bit == (int)PlayerInput.Down;
		}

		private static bool IsHoldTracked(int bit)
		{
			return bit == (int)PlayerInput.X || bit == (int)PlayerInput.Y || bit == (int)PlayerInput.A || bit == (int)PlayerInput.B
				|| bit == (int)PlayerInput.LBumper || bit == (int)PlayerInput.RBumper || bit == (int)PlayerInput.LBumper2 || bit == (int)PlayerInput.RBumper2;
		}

		/// <summary>Map a P1 state name to an action class ("" = not worth a row).</summary>
		internal static string Classify(string state)
		{
			switch (state)
			{
				case "Run": return "sprint";
				case "Jump": return "jump";
				case "JumpAttack": return "jump_attack";
				case "Attack":
				case "GroundAttack":
				case "AnimMoverAttack":
				case "AttackBase": return "attack";
				case "BlockIdle": return "block";
				case "BlockParry": return "parry";
				case "BlockReact":
				case "Blocked": return "block_hit";
				case "Dodge": return "dodge";
				case "MasterAttack":
				case "MasterIdle":
				case "MasterIntro":
				case "MasterRapidAttack_ToNelson": return "grab";
				case "MasterThrow": return "throw";
				case "SlaveIdle":
				case "SlaveThrow": return "grabbed";
				case "PickupObject":
				case "PickupNothing":
				case "CatchObject": return "pickup";
				case "ObjectSwing":
				case "ObjectSwingInAir":
				case "ObjectThrow": return "weapon";
				case "WallJumpIntro": return "wall_jump";
				case "GetHit":
				case "GetHitBasic":
				case "Groggy":
				case "Blownback":
				case "Wallhit":
				case "Groundhit":
				case "Heldhit":
				case "Knockdown":
				case "KnockdownBounce":
				case "KnockdownHover":
				case "Knockdown_OnFire":
				case "Knockdown_OnShock":
				case "Bounce": return "hurt_state";
				case "Lie":
				case "Getup": return "down";
				case "Fall": return "fall";
				case "Resurrect": return "revive";
				case "BreakHold": return "break_hold";
				case "BlockOutro": return "block_end";
			}
			if (state.StartsWith("DeathLie", StringComparison.Ordinal) || state == "Dead" || state == "Fadeout")
			{
				return "ko";
			}
			if (state.StartsWith("Climb", StringComparison.Ordinal))
			{
				return "climb";
			}
			return "other";
		}

		/// <summary>Called once per Update while P1 is in a level.</summary>
		public static void Tick(float now, float dt, PlayerEntity pawn, PlayerControllerEntity p1ctl)
		{
			if (!PatchOk && p1ctl != null)
			{
				// Fallback if the Harmony postfix is not installed: sample the live mask (may miss 1-frame presses).
				try
				{
					CaptureMask(p1ctl.m_playerData.m_input);
				}
				catch
				{
				}
			}

			int press, dpress, hold, dhold;
			lock (Gate)
			{
				press = _pressAcc;
				dpress = _dpressAcc;
				hold = _hold;
				dhold = _dhold;
				_pressAcc = 0;
				_dpressAcc = 0;
			}

			string state = Telemetry.StateName(pawn.StateMachine);
			string anim = Telemetry.AnimName(pawn);
			string dirs = DirString(hold, dhold);
			Telemetry.P1Dirs = dirs;

			Telemetry.AddP1StateTime(state, dt);

			// combo chain timeout
			if (_chain > 0 && now - _chainLast > ChainGap)
			{
				FlushCombo(now);
			}

			// presses
			for (int bit = 0; bit < (int)PlayerInput.Count; bit++)
			{
				int flag = 1 << bit;
				if ((press & flag) != 0 && !IsDir(bit))
				{
					string name = BitNames[bit];
					Telemetry.P1Count("press", name);
					Telemetry.PRow("press", name, "", 0, "");
					if (bit == (int)PlayerInput.X || bit == (int)PlayerInput.Y)
					{
						char c = bit == (int)PlayerInput.X ? 'X' : 'Y';
						if (!pawn.IsGrounded)
						{
							c = bit == (int)PlayerInput.X ? 'J' : 'y';
						}
						if (_chain == 0)
						{
							_chainStart = now;
							_seq.Length = 0;
						}
						_chain++;
						_chainLast = now;
						if (_seq.Length < 24)
						{
							_seq.Append(c);
						}
					}
				}
				if ((dpress & flag) != 0)
				{
					string name = BitNames[bit];
					Telemetry.P1Count("press", "dbl_" + name);
					Telemetry.PRow("dpress", name, "", 0, "");
				}
			}

			// hold tracking (jump height, block length...)
			for (int bit = 0; bit < (int)PlayerInput.Count; bit++)
			{
				if (!IsHoldTracked(bit))
				{
					continue;
				}
				bool down = (hold & (1 << bit)) != 0;
				if (down && !Holding[bit])
				{
					Holding[bit] = true;
					HoldStart[bit] = now;
				}
				else if (!down && Holding[bit])
				{
					Holding[bit] = false;
					float dur = now - HoldStart[bit];
					if (dur >= 0.25f)
					{
						string name = BitNames[bit];
						Telemetry.PRow("hold", name, "", dur, "");
						Telemetry.P1HoldSample(bit, dur);
					}
				}
			}

			// state / animation transitions
			if (state != _lastState || (anim != _lastAnim && Classify(state) == "attack"))
			{
				string cls = Classify(state);
				bool stateChanged = state != _lastState;
				_lastState = state;
				_lastAnim = anim;
				if (!Quiet.Contains(state) && cls != "hurt_state" && cls != "other")
				{
					Telemetry.P1Count("action", cls);
					Telemetry.PRow("action", anim.Length > 0 ? anim : state, cls, 0, "state=" + state + (stateChanged ? "" : " (new move)"));
					Telemetry.P1ActionContext(cls);
				}
				else if (cls == "hurt_state" && stateChanged)
				{
					Telemetry.P1Count("action", "got_hit_state");
				}
			}
			else
			{
				_lastAnim = anim;
			}

			// special meter spend
			float sp = pawn.m_baseData.Special;
			if (_lastSpecial >= 0f && sp < _lastSpecial - 0.15f * Telemetry.P1MaxSpecial)
			{
				Telemetry.P1Count("action", "special");
				Telemetry.PRow("special", anim, "special", _lastSpecial - sp, "state=" + state);
				Telemetry.P1ActionContext("special");
			}
			_lastSpecial = sp;

			Telemetry.P1Snapshot(now, dirs);
		}
	}

	internal static class PlayerRecorderPatches
	{
		public static void EvaluatePostfix(PlayerControllerEntity __instance, InputMasks __result)
		{
			PlayerRecorder.Capture(__instance, __result);
		}
	}
}
