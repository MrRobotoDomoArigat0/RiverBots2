using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RCG;
using RCG.ResourceMaps;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.UI;
using Tools.AnimationProccessor;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.12.0 move book. The game keeps every character's moves in MoveDatabaseMap (the same data the in-game Move List
	/// phone app shows). A move is usable by a character when it is enabled, the character's level has reached
	/// MoveDescriptionData.m_levelUnlock, and (for dojo moves) the controller's inventory holds m_itemData - exactly the
	/// test ComboMove.IsUnlocked runs before the game lets a move fire. Bots read that same data every few seconds and
	/// only use moves they really own. Nothing is unlocked for them.
	/// The test11 logs show failed specials (31 of 42 B presses did not spend the meter); the likely cause is that a
	/// low-level character owns no special yet, so B did nothing. Now B is only pressed for a special the list says it has.
	/// </summary>
	internal static partial class BotAI
	{
		internal sealed class BotMove
		{
			public string Key;
			public string Name;
			public DisplayData.MoveType Type;
			public bool Unlocked;
			public int Level;
			public int ItemHash;
			public float Cost;
			public float GuardBreakCost;
			public bool Up, Down, Fwd, Back, Quick, Heavy, Special, Jump, Dash, Rapid, Charge;
			public int Presses;
			public string Buttons;

			public bool Plain
			{
				get { return !Up && !Down && !Fwd && !Back; }
			}
		}

		internal sealed class BotBook
		{
			public string Char = "";
			public int Level;
			public bool Valid;
			public float At = -99f;
			public string Sig = "";
			public readonly List<BotMove> Moves = new List<BotMove>();
		}

		private static readonly Dictionary<int, BotBook> _books = new Dictionary<int, BotBook>();
		private static bool _movesDumped;
		private static readonly Dictionary<string, string> _nameCache = new Dictionary<string, string>();

		private static string ButtonText(List<DisplayData.ButtonType> bs)
		{
			StringBuilder sb = new StringBuilder();
			for (int i = 0; bs != null && i < bs.Count; i++)
			{
				string t;
				switch (bs[i])
				{
					case DisplayData.ButtonType.Special: t = "Special(B)"; break;
					case DisplayData.ButtonType.Jump: t = "Jump(A)"; break;
					case DisplayData.ButtonType.Heavy: t = "Heavy(Y)"; break;
					case DisplayData.ButtonType.Quick: t = "Normal(X)"; break;
					case DisplayData.ButtonType.MoveUp: t = "Up"; break;
					case DisplayData.ButtonType.MoveDown: t = "Down"; break;
					case DisplayData.ButtonType.MoveLeft: t = "Back"; break;
					case DisplayData.ButtonType.MoveRight: t = "Forward"; break;
					case DisplayData.ButtonType.MoveHorizontal: t = "Left/Right"; break;
					case DisplayData.ButtonType.Rapidly: t = "rapidly"; break;
					case DisplayData.ButtonType.Charge: t = "hold"; break;
					case DisplayData.ButtonType.Dash: t = "Run"; break;
					case DisplayData.ButtonType.Plus: t = "+"; break;
					case DisplayData.ButtonType.Comma: t = ","; break;
					case DisplayData.ButtonType.LRecruit: t = "LT"; break;
					case DisplayData.ButtonType.RRecruit: t = "RT"; break;
					default: t = bs[i].ToString(); break;
				}
				if (sb.Length > 0 && t != "," && t != "+")
				{
					sb.Append(' ');
				}
				else if (t == "+")
				{
					sb.Append(' ');
				}
				sb.Append(t);
			}
			return sb.ToString();
		}

		private static BotMove ParseMove(MoveDescriptionData m, SingletonHashedInventory inv, int level)
		{
			DisplayData dd = m.m_displayData;
			BotMove bm = new BotMove();
			bm.Key = m.m_name;
			bm.Name = m.m_name;
			string cached;
			if (m.m_name != null && _nameCache.TryGetValue(m.m_name, out cached))
			{
				bm.Name = cached;
			}
			else
			{
				try
				{
					string loc = dd.GetMoveName();
					if (!string.IsNullOrEmpty(loc) && !loc.StartsWith("Sheet1/", StringComparison.Ordinal))
					{
						bm.Name = loc;
					}
				}
				catch
				{
				}
				if (m.m_name != null)
				{
					_nameCache[m.m_name] = bm.Name;
				}
			}
			bm.Type = dd.m_moveType;
			bm.Level = m.m_levelUnlock;
			bm.ItemHash = m.m_itemData;
			bm.Cost = m.SpecialCost;
			bm.GuardBreakCost = m.GuardBreakCost;
			for (int i = 0; dd.m_buttons != null && i < dd.m_buttons.Count; i++)
			{
				switch (dd.m_buttons[i])
				{
					case DisplayData.ButtonType.Special: bm.Special = true; bm.Presses++; break;
					case DisplayData.ButtonType.Jump: bm.Jump = true; break;
					case DisplayData.ButtonType.Heavy: bm.Heavy = true; break;
					case DisplayData.ButtonType.Quick: bm.Quick = true; break;
					case DisplayData.ButtonType.MoveUp: bm.Up = true; break;
					case DisplayData.ButtonType.MoveDown: bm.Down = true; break;
					case DisplayData.ButtonType.MoveLeft: bm.Back = true; break;
					case DisplayData.ButtonType.MoveRight: bm.Fwd = true; break;
					case DisplayData.ButtonType.MoveHorizontal: bm.Fwd = true; break;
					case DisplayData.ButtonType.Dash: bm.Dash = true; break;
					case DisplayData.ButtonType.Rapidly: bm.Rapid = true; break;
					case DisplayData.ButtonType.Charge: bm.Charge = true; break;
				}
			}
			bm.Buttons = ButtonText(dd.m_buttons);
			bool unlocked = m.m_enabled && m.m_levelUnlock <= level;
			if (unlocked && m.m_itemData != 0)
			{
				unlocked = inv != null && inv.Contains(m.m_itemData);
			}
			bm.Unlocked = unlocked;
			return bm;
		}

		private static List<BakedAnimationData> MoveListFor(PlayerEntity bot)
		{
			MoveDatabaseMap map = MoveDatabaseMap.Instance;
			if (map == null)
			{
				return null;
			}
			List<BakedAnimationData> list = null;
			try
			{
				list = map.FindDatabaseList(bot.ClassName);
			}
			catch
			{
			}
			if (list == null)
			{
				try
				{
					list = map.FindDatabaseList(bot.PlayerCharacter.ToString());
				}
				catch
				{
				}
			}
			return list;
		}

		private static BotBook GetBook(BotSession session, SimulationIteration iter, PlayerEntity bot, float now)
		{
			BotBook bk;
			if (!_books.TryGetValue(session.LocalId, out bk))
			{
				bk = new BotBook();
				_books[session.LocalId] = bk;
			}
			int level = 0;
			try { level = bot.m_baseData.Level; } catch { }
			if (now - bk.At < 4f && bk.Level == level)
			{
				return bk;
			}
			bk.At = now;
			bk.Level = level;
			try
			{
				List<BakedAnimationData> list = MoveListFor(bot);
				SingletonHashedInventory inv = null;
				try { inv = bot.Controller(iter) != null ? bot.Controller(iter).MovesUnlocked(iter) : null; } catch { }
				bk.Moves.Clear();
				if (list != null)
				{
					for (int i = 0; i < list.Count; i++)
					{
						MoveDescriptionData m = list[i] as MoveDescriptionData;
						if (m == null || !m.m_hasDisplay || m.m_displayData == null)
						{
							continue;
						}
						try
						{
							bk.Moves.Add(ParseMove(m, inv, level));
						}
						catch
						{
						}
					}
				}
				bk.Valid = bk.Moves.Count > 0;
				bk.Char = SafeClass(bot);
				StringBuilder sig = new StringBuilder();
				int usable = 0;
				for (int i = 0; i < bk.Moves.Count; i++)
				{
					if (bk.Moves[i].Unlocked)
					{
						usable++;
						sig.Append(bk.Moves[i].Key).Append(';');
					}
				}
				string s = level + "|" + sig;
				if (s != bk.Sig)
				{
					bool first = bk.Sig.Length == 0;
					bk.Sig = s;
					BotLog.Info("P" + session.DisplaySlot + " move book: " + bk.Char + " level " + level + ", " + usable + " of " + bk.Moves.Count + " listed moves usable" + (bk.Valid ? "" : " (NO MOVE DATA FOUND, using fallback)"));
					Telemetry.BotMark(session.SlotIndex, first ? "moves" : "moves_changed", bk.Char + " L" + level + ": " + usable + "/" + bk.Moves.Count + " usable");
					WriteBookLines(session, bk);
				}
			}
			catch (Exception ex)
			{
				bk.Valid = false;
				BotLog.Warn("move book failed: " + ex.Message);
			}
			DumpAllMoves();
			return bk;
		}

		private static string SafeClass(PlayerEntity bot)
		{
			try { return bot.ClassName; } catch { return "?"; }
		}

		private static void WriteBookLines(BotSession session, BotBook bk)
		{
			try
			{
				for (int i = 0; i < bk.Moves.Count; i++)
				{
					BotMove m = bk.Moves[i];
					BotLog.Info("  P" + session.DisplaySlot + " " + (m.Unlocked ? "[usable] " : "[locked ] ") + m.Type + " | " + m.Name + " | " + m.Buttons + " | level " + m.Level + (m.ItemHash != 0 ? " + bought" : "") + " | special cost " + m.Cost);
				}
			}
			catch
			{
			}
		}

		/// <summary>Writes every character's listed moves (from the game's own database) once per session.</summary>
		private static void DumpAllMoves()
		{
			// Release 0.5b: do not write the per-session moves list (those files were never rotated).
			return;
			if (_movesDumped || LogStore.Dir == null)
			{
				return;
			}
			_movesDumped = true;
			try
			{
				MoveDatabaseMap map = MoveDatabaseMap.Instance;
				if (map == null)
				{
					return;
				}
				StringBuilder sb = new StringBuilder();
				sb.AppendLine("River Bots " + Plugin.PluginVersion + " move reference, read from the game's own MoveDatabaseMap at runtime.");
				sb.AppendLine("Columns: type | name | inputs | level it unlocks at | bought in a dojo? | special cost | key");
				sb.AppendLine("A move is usable when enabled, level reached, and (if 'bought') the dojo item is owned. Same rule as the game's ComboMove.IsUnlocked.");
				sb.AppendLine();
				for (int c = 0; c < BotRoster.Names.Length; c++)
				{
					List<BakedAnimationData> list = null;
					try { list = map.FindDatabaseList(BotRoster.Names[c]); } catch { }
					sb.AppendLine("== " + BotRoster.Names[c] + (list == null ? " (no list under this class name)" : "") + " ==");
					if (list == null)
					{
						continue;
					}
					List<BotMove> rows = new List<BotMove>();
					for (int i = 0; i < list.Count; i++)
					{
						MoveDescriptionData m = list[i] as MoveDescriptionData;
						if (m == null || !m.m_hasDisplay || m.m_displayData == null)
						{
							continue;
						}
						try { rows.Add(ParseMove(m, null, 0)); } catch { }
					}
					rows.Sort((a, b) => a.Type != b.Type ? ((int)a.Type).CompareTo((int)b.Type) : a.Level.CompareTo(b.Level));
					for (int i = 0; i < rows.Count; i++)
					{
						BotMove r = rows[i];
						sb.AppendLine(r.Type + " | " + r.Name + " | " + r.Buttons + " | level " + r.Level + " | " + (r.ItemHash != 0 ? "bought in dojo" : "no purchase") + " | cost " + r.Cost + " | " + r.Key);
					}
					sb.AppendLine();
				}
				File.WriteAllText(Path.Combine(LogStore.Dir, "moves-" + LogStore.SessionId + ".txt"), sb.ToString());
				BotLog.Info("Wrote moves-" + LogStore.SessionId + ".txt (all characters' move lists, from the game's data).");
			}
			catch (Exception ex)
			{
				BotLog.Warn("move dump failed: " + ex.Message);
			}
		}

		// ---------- choosing moves ----------

		/// <summary>Strongest-or-rotating usable ground special the meter pays for. Null when there is none.</summary>
		private static BotMove PickGroundSpecial(BotBook bk, float meterAbs, Memory mem, bool strongest)
		{
			BotMove best = null;
			int n = 0;
			for (int i = 0; i < bk.Moves.Count; i++)
			{
				BotMove m = bk.Moves[i];
				if (!m.Unlocked || m.Type != DisplayData.MoveType.Special || !m.Special || m.Jump || m.Dash || m.Cost > meterAbs + 0.01f)
				{
					continue;
				}
				n++;
				if (best == null || (strongest ? m.Cost > best.Cost : m.Cost < best.Cost))
				{
					best = m;
				}
			}
			if (n > 1 && !strongest)
			{
				// rotate through the cheap ones so a bot shows more than one special
				int want = mem.SpecialRot++ % n;
				int k = 0;
				for (int i = 0; i < bk.Moves.Count; i++)
				{
					BotMove m = bk.Moves[i];
					if (!m.Unlocked || m.Type != DisplayData.MoveType.Special || !m.Special || m.Jump || m.Dash || m.Cost > meterAbs + 0.01f)
					{
						continue;
					}
					if (k++ == want)
					{
						return m;
					}
				}
			}
			return best;
		}

		private static BotMove FindUsable(BotBook bk, DisplayData.MoveType type, float meterAbs, Func<BotMove, bool> pred)
		{
			for (int i = 0; i < bk.Moves.Count; i++)
			{
				BotMove m = bk.Moves[i];
				if (m.Unlocked && m.Type == type && m.Cost <= meterAbs + 0.01f && (pred == null || pred(m)))
				{
					return m;
				}
			}
			return null;
		}

		/// <summary>Hold the direction(s) a move needs; "forward" is the way the bot faces its target.</summary>
		private static void HoldDirections(BotSession session, BotMove m, float dxToTarget)
		{
			if (m.Up)
			{
				session.Hold(PlayerInput.Up, true);
			}
			if (m.Down)
			{
				session.Hold(PlayerInput.Down, true);
			}
			if (m.Fwd || m.Back)
			{
				bool right = dxToTarget >= 0f;
				if (m.Back)
				{
					right = !right;
				}
				session.Hold(right ? PlayerInput.Right : PlayerInput.Left, true);
			}
		}

		/// <summary>0.26.0: Level-7+ Charged Heavy guard-breaker (hold Heavy/Y), or null if locked.</summary>
		private static BotMove FindChargedHeavy(BotBook bk)
		{
			if (bk == null || !bk.Valid)
			{
				return null;
			}
			for (int i = 0; i < bk.Moves.Count; i++)
			{
				BotMove m = bk.Moves[i];
				if (m.Unlocked && m.Charge && m.Heavy && !m.Special && !m.Jump && !m.Dash)
				{
					return m;
				}
			}
			return null;
		}

		/// <summary>0.26.0: True when the bot has enough GuardBreak meter to fire a Charged Heavy guard-break.</summary>
		private static bool HasGuardBreakMeter(SimulationIteration iter, PlayerEntity bot, BotMove ch)
		{
			try
			{
				float gb = bot.GetGuardBreak(iter);
				float need = ch != null && ch.GuardBreakCost > 0.01f ? ch.GuardBreakCost : 1f;
				return gb >= need - 0.01f;
			}
			catch
			{
				return false;
			}
		}

		/// <summary>0.26.0: Unlocked Up+Y or Down+Y launcher heavy attack, rotated when both are owned.</summary>
		private static BotMove FindLauncher(BotBook bk, Memory mem)
		{
			if (bk == null || !bk.Valid)
			{
				return null;
			}
			int n = 0;
			for (int i = 0; i < bk.Moves.Count; i++)
			{
				BotMove m = bk.Moves[i];
				if (m.Unlocked && m.Type == DisplayData.MoveType.Heavy && m.Heavy && !m.Jump && !m.Special && (m.Up || m.Down))
				{
					n++;
				}
			}
			if (n == 0)
			{
				return null;
			}
			int want = mem.LauncherRot++ % n;
			int k = 0;
			for (int i = 0; i < bk.Moves.Count; i++)
			{
				BotMove m = bk.Moves[i];
				if (m.Unlocked && m.Type == DisplayData.MoveType.Heavy && m.Heavy && !m.Jump && !m.Special && (m.Up || m.Down))
				{
					if (k++ == want)
					{
						return m;
					}
				}
			}
			return null;
		}

		/// <summary>0.26.0: Unlocked Jump + Special(B) + Heavy(Y) aerial finisher that the meter can pay for.</summary>
		private static BotMove FindAerialFinisher(BotBook bk, float meterAbs)
		{
			if (bk == null || !bk.Valid)
			{
				return null;
			}
			for (int i = 0; i < bk.Moves.Count; i++)
			{
				BotMove m = bk.Moves[i];
				if (m.Unlocked && m.Type == DisplayData.MoveType.Aerial && m.Jump && m.Special && m.Heavy && m.Cost <= meterAbs + 0.01f)
				{
					return m;
				}
			}
			return null;
		}

		/// <summary>Heavy attacks the character owns (plain Y, Heavy+Up, Heavy+Down ...), rotated through.</summary>
		private static BotMove NextHeavy(BotBook bk, Memory mem)
		{
			int n = 0;
			for (int i = 0; i < bk.Moves.Count; i++)
			{
				BotMove m = bk.Moves[i];
				if (m.Unlocked && m.Type == DisplayData.MoveType.Heavy && m.Heavy && !m.Jump && !m.Special)
				{
					n++;
				}
			}
			if (n == 0)
			{
				return null;
			}
			int want = mem.HeavyRot++ % n;
			int k = 0;
			for (int i = 0; i < bk.Moves.Count; i++)
			{
				BotMove m = bk.Moves[i];
				if (m.Unlocked && m.Type == DisplayData.MoveType.Heavy && m.Heavy && !m.Jump && !m.Special)
				{
					if (k++ == want)
					{
						return m;
					}
				}
			}
			return null;
		}

		// ---------- casting a special (0.13.0) ----------

		/// <summary>
		/// test12: 32 of 40 specials did nothing. The logs show the cast only works from a plain Idle / Walk state:
		/// 0 of 8 presses while Running (B there is a run special), 0 of 3 in the air, 0 while hit / knocked down / leaving
		/// a door / holding a weapon (B swings the weapon), and mid-combo only 1 of 3. So a special is now only pressed from
		/// Idle or Walk, grounded, with no weapon, with the target in front and in the same lane.
		/// </summary>
		private static bool CanCastSpecial(PlayerEntity bot, SimulationIteration iter, float dxAhead, float dz, float width, out string state)
		{
			state = "";
			try
			{
				state = Telemetry.StateName(bot.StateMachine);
				if (state != "Idle" && state != "Walk")
				{
					return false;
				}
				if (!bot.IsGrounded || bot.HeldWeapon(iter) != null)
				{
					return false;
				}
			}
			catch
			{
				return false;
			}
			return dxAhead > -0.1f * width && dxAhead < width * 2.6f && dz < width * 0.8f;
		}

		/// <summary>Holds B for charge ("hold B") specials and taps B again for multi-tap ones (Stone Hands = B, B, B).</summary>
		private static void SpecialFollowUp(BotSession session, PlayerEntity bot, float now, Memory mem)
		{
			if (now < mem.SpecialHoldUntil)
			{
				session.Hold(PlayerInput.B, true);
			}
			if (mem.SpecialMore > 0 && now >= mem.SpecialMoreAt)
			{
				string st = "";
				try { st = Telemetry.StateName(bot.StateMachine); } catch { }
				if (st.IndexOf("Attack", StringComparison.Ordinal) >= 0)
				{
					session.Press(PlayerInput.B);
					mem.SpecialMore--;
					mem.SpecialMoreAt = now + 0.32f;
				}
				else if (now > mem.SpecialMoreAt + 0.7f)
				{
					mem.SpecialMore = 0;
				}
			}
		}
	}
}
