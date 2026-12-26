using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.ResourceMaps;
using RCG.UI;
using Tools.AnimationProccessor;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.15.0 REVIVE, rebuilt from the game's code (test14: ~25 attack presses at P1's body, zero hits counted).
	/// What the code says:
	///  - The target is the BODY (PlayerEntityDeathLie_Down); the angel is only a picture that floats up for ~9 s
	///    (PlayerAngelEntity.DeathTime = 1/9 per second). Each counted hit pushes it back by 0.25 (about 4 hits).
	///  - A hit only counts when the attack move has DamageInfo._ToRevivePlayer and the body is in DeathLie_Down
	///    (CombatEntity.RunDefendAction). While the body shows its "hit" reaction (DeathLie_GetHit) the next hit is refused.
	///  - The player's normal punches do not have that flag as far as the code shows; there is a special combo move that
	///    is only offered while the player is next to a dying player (NextToDyingPlayerCondition: |dx| and |dz| inside
	///    the body's DefenceBounds + the player's own collider). The bots now look that move up in each character's move data
	///    at run time (name, button, flag; logged as the "revive_move" mark), stand inside exactly that box, face the body
	///    and press that button.
	/// Not verified in the game yet: which button the combo uses is read from the data, and the log will show whether
	/// DeathLie_GetHit (a counted hit) follows (marks revive_contact / revive_done).
	/// </summary>
	internal static partial class BotAI
	{
		private sealed class ReviveMove
		{
			public bool Found;
			public string Parent = "";
			public string Name = "";
			public PlayerInput Input = PlayerInput.X;
			public InputDirectionModifier Dir = InputDirectionModifier.None;
			public bool Flag;
			public string Info = "";
		}

		private static readonly Dictionary<string, ReviveMove> _reviveMoves = new Dictionary<string, ReviveMove>();

		private static PlayerInput ToInput(ComboInputs ci)
		{
			switch (ci)
			{
				case ComboInputs.Heavy: return PlayerInput.Y;
				case ComboInputs.Special: return PlayerInput.B;
				case ComboInputs.Jump: return PlayerInput.A;
				default: return PlayerInput.X;
			}
		}

		/// <summary>
		/// Looks the "next to a dying player" combos up in the character's move data (once per character) and LOGS ALL of them.
		/// test15 took the first one found (Stomp offered from the Brick Breaker windup on X) and pressed X from Idle, which only
		/// starts the normal light combo. The user then found by hand that the revive is HEAVY ATTACK (Y) next to the body, so the
		/// Heavy-input combo is preferred (a Stomp, if the list has one); Y is also the fallback.
		/// </summary>
		private static ReviveMove FindReviveMove(BotSession session, PlayerEntity bot)
		{
			string cls = SafeClass(bot);
			ReviveMove rm;
			if (_reviveMoves.TryGetValue(cls, out rm))
			{
				return rm;
			}
			rm = new ReviveMove();
			StringBuilder flagged = new StringBuilder();
			StringBuilder all = new StringBuilder();
			ReviveMove heavyStomp = null, heavyAny = null, first = null;
			try
			{
				List<BakedAnimationData> list = MoveListFor(bot);
				for (int i = 0; list != null && i < list.Count; i++)
				{
					MoveDescriptionData m = list[i] as MoveDescriptionData;
					if (m == null)
					{
						continue;
					}
					try
					{
						if (m.DamageInfo != null && m.DamageInfo._ToRevivePlayer)
						{
							flagged.Append(m.m_name).Append(' ');
						}
					}
					catch
					{
					}
					if (m.ComboList == null)
					{
						continue;
					}
					for (int c = 0; c < m.ComboList.Count; c++)
					{
						ComboMove cm = m.ComboList[c];
						if (cm == null || cm.Conditions == null)
						{
							continue;
						}
						bool dying = false;
						InputCondition ic = null;
						for (int k = 0; k < cm.Conditions.Count; k++)
						{
							if (cm.Conditions[k] is NextToDyingPlayerCondition)
							{
								dying = true;
							}
							else if (cm.Conditions[k] is InputCondition)
							{
								ic = (InputCondition)cm.Conditions[k];
							}
						}
						if (!dying)
						{
							continue;
						}
						ReviveMove c1 = new ReviveMove();
						c1.Found = true;
						c1.Parent = m.m_name;
						c1.Name = cm.MoveName;
						if (ic != null)
						{
							c1.Input = ToInput(ic.ComboInputs);
							c1.Dir = ic.DirectionModifier;
						}
						try
						{
							MoveDescriptionData md = cm.MoveData;
							c1.Flag = md != null && md.DamageInfo != null && md.DamageInfo._ToRevivePlayer;
						}
						catch
						{
						}
						all.Append("[").Append(m.m_name).Append(" -> ").Append(cm.MoveName).Append(" on ").Append(c1.Input);
						if (c1.Dir != InputDirectionModifier.None)
						{
							all.Append("+").Append(c1.Dir);
						}
						all.Append(" prio ").Append(cm.Priority).Append(" flag ").Append(c1.Flag).Append("] ");
						if (first == null)
						{
							first = c1;
						}
						if (c1.Input == PlayerInput.Y && c1.Dir == InputDirectionModifier.None)
						{
							if (heavyStomp == null && c1.Name != null && c1.Name.IndexOf("Stomp", StringComparison.OrdinalIgnoreCase) >= 0)
							{
								heavyStomp = c1;
							}
							if (heavyAny == null)
							{
								heavyAny = c1;
							}
						}
					}
				}
			}
			catch (Exception ex)
			{
				BotLog.Warn("revive move search failed: " + ex.Message);
			}
			ReviveMove pick = heavyStomp ?? heavyAny;
			if (pick != null)
			{
				rm = pick;
			}
			else
			{
				// confirmed by the user in the game (test15): Heavy attack (Y) next to the body revives
				rm.Found = false;
				rm.Input = PlayerInput.Y;
				rm.Dir = InputDirectionModifier.None;
			}
			rm.Info = (pick != null ? "using combo '" + rm.Name + "' (from '" + rm.Parent + "') on " + rm.Input + ", revive flag " + rm.Flag : "no Heavy-input 'next to dying player' combo in the data, using Heavy (Y) as the user confirmed")
				+ "; all such combos: " + (all.Length > 0 ? all.ToString().Trim() : "none") + "; moves with the revive flag: " + (flagged.Length > 0 ? flagged.ToString().Trim() : "none");
			_reviveMoves[cls] = rm;
			BotLog.Info("P" + session.DisplaySlot + " revive move for " + cls + ": " + rm.Info);
			Telemetry.BotMark(session.SlotIndex, "revive_move", cls + ": " + rm.Info);
			return rm;
		}

		/// <summary>The game's own range test for the revive combo (NextToDyingPlayerCondition), with a small safety margin.</summary>
		private static bool InReviveBox(PlayerEntity bot, PlayerEntity body, float margin, out float exx, out float ezz)
		{
			exx = 0.9f;
			ezz = 0.6f;
			try
			{
				exx = body.DefenceBounds.extents.x + bot.WorldColliderBounds.extents.x;
				ezz = body.DefenceBounds.extents.z + bot.WorldColliderBounds.extents.z;
			}
			catch
			{
			}
			return Mathf.Abs(bot.Position.x - body.Position.x) <= exx * margin && Mathf.Abs(bot.Position.z - body.Position.z) <= ezz * margin;
		}

		private static string F2(float v)
		{
			return v.ToString("0.00", CultureInfo.InvariantCulture);
		}

		private static void ReviveEnded(BotSession session, SimulationIteration iter, Memory mem, float now)
		{
			if (mem.ReviveId == 0)
			{
				return;
			}
			string res = "body gone";
			bool done = false;
			try
			{
				PlayerEntity b = iter.GetEntity<PlayerEntity>(mem.ReviveId);
				if (b != null && b.GetStamina(iter) > 0f)
				{
					done = true;
					res = "back on its feet (state " + Telemetry.StateName(b.StateMachine) + ")";
				}
			}
			catch
			{
			}
			Telemetry.BotMark(session.SlotIndex, done ? "revive_done" : "revive_end",
				res + " after " + F2(now - mem.ReviveStartedAt) + " s, " + mem.RevivePresses + " presses, " + mem.ReviveContacts + " counted hits");
			mem.ReviveId = 0;
		}

		/// <summary>Health at or under this: the bot is about to die, so it stops reviving.</summary>
		private const float ReviveAbortHp = 0.08f;

		private static bool IsRevivableBody(PlayerEntity p)
		{
			try
			{
				return p.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie_Down>() != null
				    || p.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie_GetHit>() != null;
			}
			catch
			{
				return false;
			}
		}

		/// <summary>The body this bot is already reviving, while it is still down (DeathLie_Down / DeathLie_GetHit).</summary>
		private static PlayerEntity CurrentReviveBody(SimulationIteration iter, PlayerEntity bot, Memory mem)
		{
			if (mem.ReviveId == 0)
			{
				return null;
			}
			try
			{
				PlayerEntity b = iter.GetEntity<PlayerEntity>(mem.ReviveId);
				if (b != null && b != bot && IsRevivableBody(b))
				{
					return b;
				}
			}
			catch
			{
			}
			return null;
		}

		/// <summary>True while this bot is reviving a body that is still down and it is not about to die (used to keep defence from pulling it off the body).</summary>
		private static bool ReviveInProgress(SimulationIteration iter, PlayerEntity bot, Memory mem, float hp, float now)
		{
			return hp > ReviveAbortHp && now >= mem.ReviveGiveUpUntil && CurrentReviveBody(iter, bot, mem) != null;
		}

		/// <summary>Reviving = hitting the downed body with the revive combo, standing inside the body's box, facing it.</summary>
		private static string ReviveTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float width, float now, Memory mem, float hp)
		{
			bool boss = FindBoss(iter) != null;
			float reach = width * (boss ? 45f : 32f);
			PlayerEntity nearest = FindDownedTeammate(iter, bot, reach);
			// test28 Provie loss: the revive always went to the nearest body, so when Jimmy fell both bots left Billy's body,
			// and Billy faded. A bot that already started on a body stays with it while that body can still be revived.
			PlayerEntity body = CurrentReviveBody(iter, bot, mem);
			if (body != null)
			{
				if (nearest != null && nearest.NetID != body.NetID && now >= mem.ReviveStayLogAt)
				{
					mem.ReviveStayLogAt = now + 5f;
					Telemetry.BotMark(session.SlotIndex, "revive_stay", "staying with " + NameOf(body) + "'s body, not switching to " + NameOf(nearest) + " (" + F2(now - mem.ReviveStartedAt) + " s on this body)");
				}
			}
			else
			{
				body = nearest;
			}
			if (body == null)
			{
				ReviveEnded(session, iter, mem, now);
				mem.WasBodyHit = false;
				return null;
			}
			if (now < mem.ReviveGiveUpUntil)
			{
				return null;
			}
			if (mem.ReviveId != body.NetID)
			{
				mem.ReviveId = body.NetID;
				mem.ReviveSince = now;
				mem.ReviveStartedAt = now;
				mem.ReviveProgressAt = now;
				mem.ReviveBest = 999f;
				mem.ReviveHits = 0;
				mem.ReviveContacts = 0;
				mem.RevivePresses = 0;
				mem.WasBodyHit = false;
				mem.ReviveAimLogged = false;
				mem.ReviveHp0 = hp;
				Telemetry.BotRevive(session.SlotIndex, body.NetID);
			}
			ReviveMove rm = FindReviveMove(session, bot);
			if (mem.ReviveHp0 < 0f)
			{
				mem.ReviveHp0 = hp;
			}

			// counted hits: the body goes DeathLie_Down -> DeathLie_GetHit each time one lands
			bool hitNow = false;
			try
			{
				hitNow = body.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie_GetHit>() != null;
			}
			catch
			{
			}
			if (hitNow && !mem.WasBodyHit)
			{
				mem.ReviveContacts++;
				Telemetry.BotMark(session.SlotIndex, "revive_contact", NameOf(body) + ": counted hit #" + mem.ReviveContacts + " after " + mem.RevivePresses + " presses, " + F2(now - mem.ReviveStartedAt) + " s");
			}
			mem.WasBodyHit = hitNow;

			// Losing some health at the body no longer stops the revive (test28 Provie: Marian stopped at 21% and the bodies faded).
			// Only stop when the bot is about to die: 8% health or less.
			if (hp <= ReviveAbortHp)
			{
				mem.ReviveGiveUpUntil = now + (boss ? 3.5f : 6f);
				ReviveEnded(session, iter, mem, now);
				mem.ReviveHp0 = -1f;
				Telemetry.BotMark(session.SlotIndex, "give_up", "about to die at the body (" + ((int)(hp * 100f)) + "%)");
				return null;
			}
			// the spirit leaves after about 9 s, so there is no point in trying much longer than that
			if (now - mem.ReviveSince > 14f)
			{
				mem.ReviveGiveUpUntil = now + (boss ? 4f : 8f);
				ReviveEnded(session, iter, mem, now);
				Telemetry.BotMark(session.SlotIndex, "give_up", "revive took too long");
				return null;
			}
			// (the old "under 10% in a boss with an enemy close: leave the body" check is gone; the 8% check above covers it)

			string who = NameOf(body);
			Vector3 bpos = body.Position;
			float exx, ezz;
			bool inBox = InReviveBox(bot, body, 0.92f, out exx, out ezz) && Mathf.Abs(bpos.y - bot.Position.y) < 1.2f;
			float dxs = bpos.x - bot.Position.x;
			if (!mem.ReviveAimLogged)
			{
				mem.ReviveAimLogged = true;
				Telemetry.BotMark(session.SlotIndex, "revive_target", who + " body at x=" + F2(bpos.x) + " z=" + F2(bpos.z) + ", me x=" + F2(bot.Position.x) + " z=" + F2(bot.Position.z)
					+ ", box +-" + F2(exx) + " x +-" + F2(ezz) + " z, " + (rm.Found ? "combo " + rm.Name + " on " + rm.Input : "press " + rm.Input));
			}

			if (inBox)
			{
				mem.ReviveActiveAt = now;
				mem.ReviveProgressAt = now;
				// face the body (a direction hold) and press the revive button
				bool facingOk = bot.FacingLeft == (dxs < 0f);
				if (!facingOk)
				{
					FaceToward(session, dxs);
					return "reviving " + who + " (turning to the body)";
				}
				if (rm.Dir == InputDirectionModifier.Forward)
				{
					session.Hold(bot.FacingLeft ? PlayerInput.Left : PlayerInput.Right, true);
				}
				else if (rm.Dir == InputDirectionModifier.Back)
				{
					session.Hold(bot.FacingLeft ? PlayerInput.Right : PlayerInput.Left, true);
				}
				else if (rm.Dir == InputDirectionModifier.Up)
				{
					session.Hold(PlayerInput.Up, true);
				}
				else if (rm.Dir == InputDirectionModifier.Down)
				{
					session.Hold(PlayerInput.Down, true);
				}
				string bst = Telemetry.StateName(bot.StateMachine);
				bool busy = bst.IndexOf("Attack", StringComparison.OrdinalIgnoreCase) >= 0 || bst.IndexOf("Stomp", StringComparison.OrdinalIgnoreCase) >= 0;
				if (busy)
				{
					if (mem.ReviveBusySince < 0f)
					{
						mem.ReviveBusySince = now;
					}
				}
				else
				{
					mem.ReviveBusySince = -1f;
				}
				// press Heavy from a free state; if an attack animation has run for over 0.8 s, press again anyway
				bool canPress = !busy || (now - mem.ReviveBusySince) > 0.8f;
				if (now >= mem.RevivePressAt && !hitNow && canPress)
				{
					session.Press(rm.Input);
					mem.RevivePressAt = now + 0.30f;
					mem.RevivePresses++;
					mem.ReviveHits++;
					if (mem.RevivePresses <= 2 || mem.RevivePresses % 6 == 0)
					{
						Telemetry.BotMark(session.SlotIndex, "revive_press", "press " + mem.RevivePresses + " " + rm.Input + " in state " + bst + ", dx=" + F2(bpos.x - bot.Position.x) + " dz=" + F2(bpos.z - bot.Position.z));
					}
				}
				return "reviving " + who + " (hitting the body)";
			}

			// walk into the box: aim at the body's own lane and half way into its x range on our side
			mem.ReviveActiveAt = now;
			float dist = (Flatten(bpos) - Flatten(bot.Position)).magnitude;
			if (dist < mem.ReviveBest - 0.25f)
			{
				mem.ReviveBest = dist;
				mem.ReviveProgressAt = now;
			}
			else if (now - mem.ReviveProgressAt > 8f)
			{
				mem.ReviveGiveUpUntil = now + (boss ? 3f : 6f);
				ReviveEnded(session, iter, mem, now);
				Telemetry.BotMark(session.SlotIndex, "give_up", "cannot reach the body (8 s without getting closer)");
				return null;
			}
			Vector3 aim = bpos;
			aim.x += (bot.Position.x >= bpos.x ? 1f : -1f) * exx * 0.45f;
			MoveExact(session, bot, aim, 0.12f, 0.09f, dist > width * 3f, now, mem);
			return "reviving " + who;
		}
	}
}
