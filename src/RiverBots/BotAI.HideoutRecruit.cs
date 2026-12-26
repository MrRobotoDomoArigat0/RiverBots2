using System;
using System.Collections.Generic;
using RCG;
using RCG.ResourceMaps;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.UI;
using RCG.UI.Screens;
using RCG.UI.Screens.Widgets;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.23.0 hideout Recruits station (library hideout, home hideout, any room that has a RecruitCloset).
	/// The station is RecruitClosetEntity (a DoorEntityBase): standing in its DetectionBounds and holding X for
	/// InteractionTime (0.5 s) calls OnDoorInteract, which sets the player's MenuType to UIMenu.Recruits. It refuses
	/// while any controller on the save slot already has a menu open, and MenuOpenSystem then opens UI_Recruits
	/// for that controller. In the list, A on an unlocked recruit (UI_Recruits_Selectable.Unlocked) opens the
	/// "Which Slot?" submenu (UI_Recruits_Slot_SubMenu), which starts on slot "one" (left); A confirms the
	/// highlighted slot. B backs out of the submenu, and B on the list closes the menu.
	/// A bot with an empty slot walks up, holds X, moves the cursor to an unlocked recruit that no player (P1-P4)
	/// has equipped, presses A, picks its empty slot with A, repeats for a second empty slot, then presses B.
	/// One bot at a time (shared turn lock), with timeouts and cooldowns so nobody gets stuck.
	/// </summary>
	internal static partial class BotAI
	{
		private static int _hrOwner = -1;
		private static float _hrOwnerUntil;
		private static string _hrScene = "";

		private static void HrLog(int slot, string mark, string text)
		{
			try
			{
				Telemetry.BotMark(slot, mark, text);
			}
			catch
			{
			}
			BotLog.Info("P" + (slot + 2) + " " + mark + ": " + text);
		}

		private static string RecruitName(int hash)
		{
			try
			{
				RecruitData d = RecruitDataMap.Instance.GetNow<RecruitData>(hash);
				if (d != null && !string.IsNullOrEmpty(d.m_recruitNameKey))
				{
					return d.m_recruitNameKey;
				}
			}
			catch
			{
			}
			return hash.ToString();
		}

		// ---------------- reading the slots ----------------

		/// <summary>Empty flags for this bot's two ally slots (hash 0 or no health left = empty, as the submenu shows them).</summary>
		private static bool HrOwnSlots(SimulationIteration iter, PlayerEntity bot, out bool empty1, out bool empty2)
		{
			empty1 = false;
			empty2 = false;
			try
			{
				PlayerControllerEntity pc = bot.Controller(iter) as PlayerControllerEntity;
				if (pc == null)
				{
					return false;
				}
				empty1 = pc.m_playerData.m_recruit1Hash == 0 || pc.m_playerData.m_recruit1Health <= 0;
				empty2 = pc.m_playerData.m_recruit2Hash == 0 || pc.m_playerData.m_recruit2Health <= 0;
				return true;
			}
			catch
			{
				return false;
			}
		}

		/// <summary>Every ally currently equipped by any player (P1-P4), so no two characters share one.</summary>
		private static HashSet<int> HrEquipped(SimulationIteration iter)
		{
			HashSet<int> set = new HashSet<int>();
			try
			{
				iter.GetEntities(out IRestrictedList<PlayerControllerEntity> list);
				if (list == null)
				{
					return set;
				}
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					PlayerControllerEntity c = list[i];
					if (c == null)
					{
						continue;
					}
					if (c.m_playerData.m_recruit1Hash != 0 && c.m_playerData.m_recruit1Health > 0)
					{
						set.Add(c.m_playerData.m_recruit1Hash);
					}
					if (c.m_playerData.m_recruit2Hash != 0 && c.m_playerData.m_recruit2Health > 0)
					{
						set.Add(c.m_playerData.m_recruit2Hash);
					}
				}
			}
			catch
			{
			}
			return set;
		}

		/// <summary>Unlocked recruits live in the save slot's singleton inventory (what the station and the menu check).</summary>
		private static SingletonHashedInventory HrInventory(SimulationIteration iter, PlayerEntity bot)
		{
			try
			{
				PlayerControllerEntity pc = bot.Controller(iter) as PlayerControllerEntity;
				SaveSlotEntity ss = pc != null ? pc.SaveSlot(iter) : null;
				return ss != null ? ss.m_data.m_singletonInventory : null;
			}
			catch
			{
				return null;
			}
		}

		private static bool HrUnlocked(SingletonHashedInventory inv, RecruitData d)
		{
			try
			{
				return inv != null && d != null && inv.Count(d.Hash) > 0;
			}
			catch
			{
				return false;
			}
		}

		/// <summary>An unlocked recruit nobody has equipped, or 0.</summary>
		private static int HrFindFree(SimulationIteration iter, PlayerEntity bot)
		{
			try
			{
				SingletonHashedInventory inv = HrInventory(iter, bot);
				if (inv == null)
				{
					return 0;
				}
				HashSet<int> used = HrEquipped(iter);
				List<RecruitData> all = RecruitDataMap.Instance.AllValues();
				for (int i = 0; i < all.Count; i++)
				{
					RecruitData d = all[i];
					if (d != null && HrUnlocked(inv, d) && !used.Contains(d.Hash))
					{
						return d.Hash;
					}
				}
			}
			catch
			{
			}
			return 0;
		}

		private static bool HrAnyMenuOpen(SimulationIteration iter)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<PlayerControllerEntity> list);
				if (list == null)
				{
					return false;
				}
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					if (list[i] != null && list[i].MenuType != UIMenu.None)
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

		private static RecruitClosetEntity HrFindStation(SimulationIteration iter)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<RecruitClosetEntity> list);
				if (list == null)
				{
					return null;
				}
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					RecruitClosetEntity c = list[i];
					if (c != null && c.InteractionActive)
					{
						return c;
					}
				}
			}
			catch
			{
			}
			return null;
		}

		private static void HrRelease(int slot)
		{
			if (_hrOwner == slot)
			{
				_hrOwner = -1;
			}
		}

		private static void HrEnd(Memory mem, int slot, float now, bool done, string why, float rest)
		{
			mem.HrMode = 0;
			mem.HrClosing = false;
			mem.HrRestUntil = now + rest;
			HrRelease(slot);
			HrLog(slot, done ? "hideout_recruit_done" : "hideout_recruit_abort", why + " (picked " + mem.HrPicks + ")");
		}

		// ---------------- walking to the station ----------------

		private static string HideoutRecruitTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem)
		{
			int slot = session.SlotIndex;
			try
			{
				string scene = Telemetry.SceneName ?? "";
				if (scene != _hrScene)
				{
					_hrScene = scene;
					_hrOwner = -1;
					mem.HrMode = 0;
					mem.HrRestUntil = 0f;
				}

				// someone else's recruits menu is open: stay out of the way
				if (mem.HrMode == 0)
				{
					try
					{
						ScreenManager sm0 = Singleton<ScreenManager>.instance;
						if (sm0 != null && sm0.Find<UI_Recruits>() != null)
						{
							return null;
						}
					}
					catch
					{
					}
				}

				if (mem.HrMode == 3)
				{
					session.Hold(PlayerInput.X, false);
					// menu should be open; if it never opened, give up
					if (now - mem.HrSince > 4f)
					{
						HrEnd(mem, slot, now, false, "menu did not open", 30f);
					}
					return "recruits (waiting for the menu)";
				}

				if (mem.HrMode == 0)
				{
					if (now < mem.HrRestUntil)
					{
						return null;
					}
					if (_hrOwner >= 0 && _hrOwner != slot && now < _hrOwnerUntil)
					{
						return null;
					}
					if (LeadBusyWithDoor(lead) || !bot.IsGrounded || bot.HeldWeapon(iter) != null || HrAnyMenuOpen(iter))
					{
						return null;
					}
					bool e1, e2;
					if (!HrOwnSlots(iter, bot, out e1, out e2) || (!e1 && !e2))
					{
						return null;
					}
					RecruitClosetEntity st = HrFindStation(iter);
					if (st == null)
					{
						return null;
					}
					if (HrFindFree(iter, bot) == 0)
					{
						mem.HrRestUntil = now + 20f;
						return null;
					}
					// 0.25.0: only head for the closet once a human player is close to it (never run off screen)
					if (!HumanNearSpot(iter, lead, st.DetectionBounds.center, PropNearDist))
					{
						return null;
					}
					_hrOwner = slot;
					_hrOwnerUntil = now + 45f;
					mem.HrMode = 1;
					mem.HrSince = now;
					mem.HrPicks = 0;
					mem.HrMenuSeen = false;
					mem.HrBest = float.MaxValue;
					mem.HrProgressAt = now;
					HrLog(slot, "hideout_recruit_start", "empty slots " + (e1 ? "1" : "") + (e1 && e2 ? "+" : "") + (e2 ? "2" : "") + " in " + scene);
				}

				if (_hrOwner != slot)
				{
					mem.HrMode = 0;
					return null;
				}
				_hrOwnerUntil = Mathf.Max(_hrOwnerUntil, now + 5f);

				if (LeadBusyWithDoor(lead) || CountNearbyEnemies(iter, bot, width * 8f) > 0)
				{
					HrEnd(mem, slot, now, false, "P1 leaving or a fight started", 15f);
					return null;
				}
				RecruitClosetEntity station = HrFindStation(iter);
				if (station == null)
				{
					HrEnd(mem, slot, now, false, "station gone or disabled", 20f);
					return null;
				}
				// 0.25.0: the human player walked away from the closet before the menu opened: follow them instead
				if (!HumanNearSpot(iter, lead, station.DetectionBounds.center, PropLeaveDist))
				{
					HrEnd(mem, slot, now, false, "player moved away from the station", 6f);
					return null;
				}
				if (now - mem.HrSince > 18f)
				{
					HrEnd(mem, slot, now, false, "could not reach or open the station in 18 s", 30f);
					return null;
				}

				Bounds db = station.DetectionBounds;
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
					if (!canUse)
					{
						return "recruits (waiting to land)";
					}
					if (mem.HrMode != 2)
					{
						mem.HrMode = 2;
						mem.HrSince = Mathf.Max(mem.HrSince, now - 12f); // at most ~6 s of holding
					}
					session.Hold(PlayerInput.X, true);
					return "recruits (holding X at the station)";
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
				if (dist < mem.HrBest - 0.1f)
				{
					mem.HrBest = dist;
					mem.HrProgressAt = now;
				}
				else if (now - mem.HrProgressAt > 8.5f)
				{
					HrEnd(mem, slot, now, false, "stuck walking to the station", 30f);
					return null;
				}
				MoveToward(session, bot, aim, width, now, mem, sprint: dist > width * 4f, jumpIfStuck: false);
				return "recruits (walking to the station)";
			}
			catch (Exception ex)
			{
				mem.HrMode = 0;
				HrRelease(slot);
				BotLog.Warn("hideout recruit tick failed: " + ex.Message);
				return null;
			}
		}

		/// <summary>
		/// 0.25.0: press a Recruits menu button and release it right away. UI_Recruits.ButtonInput(Up/Down) starts a
		/// hold-to-scroll timer (m_upDownButtonTimer) that only ButtonUp clears, so a press without a release made the
		/// game think the bot was holding the direction and auto-scrolled past the wanted ally (test24 log: Billy's
		/// cursor ping-ponged above Matsui). Sending ButtonUp straight after ButtonInput makes every press one step.
		/// </summary>
		private static void HrMenuPress(BotSession session, UIScreen screen, PlayerInput input)
		{
			bool sent = false;
			try
			{
				if (screen != null)
				{
					screen.ButtonInput(session.LocalId, input);
					sent = true;
					screen.ButtonUp(session.LocalId, input);
					return;
				}
			}
			catch (Exception ex)
			{
				if (sent)
				{
					BotLog.Warn("P" + session.DisplaySlot + " recruits menu release failed: " + ex.Message);
					return;
				}
				BotLog.Warn("P" + session.DisplaySlot + " recruits menu press via screen failed (" + ex.Message + "), using the pad");
			}
			session.Press(input);
		}

		// ---------------- the Recruits menu ----------------

		private static string HideoutRecruitMenuTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float now, Memory mem)
		{
			int slot = session.SlotIndex;
			ScreenManager sm;
			UI_Recruits menu;
			try
			{
				sm = Singleton<ScreenManager>.instance;
				menu = sm != null ? sm.Find<UI_Recruits>() : null;
			}
			catch
			{
				return null;
			}
			if (menu == null)
			{
				if (mem.HrMenuSeen)
				{
					mem.HrMenuSeen = false;
					if (mem.HrMode == 3 || mem.HrClosing)
					{
						HrEnd(mem, slot, now, mem.HrPicks > 0, mem.HrPicks > 0 ? "menu closed" : "menu closed without a pick", mem.HrPicks > 0 ? 25f : 30f);
					}
				}
				return null;
			}

			UIScreen mine = null;
			try
			{
				mine = sm.GetScreenForInput(session.LocalId);
			}
			catch
			{
			}
			UI_Recruits_Slot_SubMenu sub = mine as UI_Recruits_Slot_SubMenu;
			if (!(mine is UI_Recruits) && sub == null)
			{
				return "recruits (waiting, someone else is using the menu)";
			}
			if (mem.HrMode == 0 && !mem.HrClosing)
			{
				// the menu is open for this bot but we did not start it: leave it alone
				return null;
			}
			mem.HrMenuSeen = true;
			if (mem.HrMode == 3 && mem.HrSince < 0f)
			{
				mem.HrSince = now;
			}

			if (mem.HrMode == 1 || mem.HrMode == 2)
			{
				mem.HrMode = 3;
				mem.HrSince = now;
				mem.HrNext = now + 0.9f;
				mem.HrNavSteps = 0;
			}
			float t = now - mem.HrSince;
			if (now < mem.HrNext)
			{
				return "recruits menu (waiting)";
			}

			if (t > 22f || mem.HrClosing)
			{
				if (t > 30f)
				{
					// give up driving it; release the lock so others are not blocked
					HrEnd(mem, slot, now, mem.HrPicks > 0, "menu watchdog gave up after 30 s", 40f);
					return null;
				}
				if (!mem.HrClosing)
				{
					mem.HrClosing = true;
					HrLog(slot, "hideout_recruit_abort", "menu took over 22 s, backing out");
				}
				HrMenuPress(session, mine, PlayerInput.B);
				mem.HrNext = now + 0.6f;
				return "recruits menu (leaving)";
			}

			try
			{
				if (sub != null)
				{
					return HrSubMenu(session, iter, bot, sub, now, mem, slot);
				}
				return HrList(session, iter, bot, menu, now, mem, slot);
			}
			catch (Exception ex)
			{
				BotLog.Warn("hideout recruit menu failed: " + ex.Message);
				mem.HrClosing = true;
				mem.HrNext = now + 0.5f;
				return "recruits menu (error, leaving)";
			}
		}

		private static void HrBeginClose(Memory mem, float now)
		{
			mem.HrClosing = true;
			mem.HrNext = now + 0.3f;
		}

		private static string HrList(BotSession session, SimulationIteration iter, PlayerEntity bot, UI_Recruits menu, float now, Memory mem, int slot)
		{
			bool e1, e2;
			HrOwnSlots(iter, bot, out e1, out e2);
			if (!e1 && !e2)
			{
				HrBeginClose(mem, now);
				return "recruits menu (slots full, leaving)";
			}
			int want = HrFindFree(iter, bot);
			if (want == 0)
			{
				HrBeginClose(mem, now);
				return "recruits menu (no free ally left, leaving)";
			}
			if (mem.HrNavSteps > 60)
			{
				HrLog(slot, "hideout_recruit_abort", "could not reach an ally in the list: " + HrNavDiag(menu, HrCurrent(menu), want));
				HrBeginClose(mem, now);
				return "recruits menu (gave up navigating, leaving)";
			}

			object cur = HrCurrent(menu);
			int curHash;
			bool curOk = HrSelInfo(cur, out curHash);
			if (curOk && curHash == want)
			{
				mem.HrWantHash = want;
				mem.HrWantSlot = e1 ? 1 : 2;
				HrMenuPress(session, menu, PlayerInput.A);
				mem.HrNavSteps = 0;
				mem.HrNext = now + 0.7f;
				return "recruits menu (choosing " + RecruitName(want) + ")";
			}

			object target = null;
			Component[] all = menu.GetComponentsInChildren<Component>(true);
			for (int i = 0; i < all.Length; i++)
			{
				int h;
				if (all[i] != null && all[i].GetType().Name == "UI_Recruits_Selectable" && HrSelInfo(all[i], out h) && h == want)
				{
					target = all[i];
					break;
				}
			}
			PlayerInput dir = PlayerInput.Down;
			bool routed = cur != null && target != null && HrNextStep(cur, target, out dir);
			if (routed)
			{
				HrMenuPress(session, menu, dir);
				mem.HrLastDir = (int)dir;
				mem.HrLastCur = cur;
			}
			else
			{
				// 0.24.0: steer by screen position toward the target (UI Y goes up), and if the last press
				// did not move the cursor, try the other axis so a bot never gets stuck at the bottom.
				dir = HrSteer(cur, target, mem);
				HrMenuPress(session, menu, dir);
				mem.HrLastDir = (int)dir;
				mem.HrLastCur = cur;
			}
			mem.HrNavSteps++;
			mem.HrNext = now + 0.25f;
			return "recruits menu (moving to " + RecruitName(want) + ")";
		}

		private static string HrSubMenu(BotSession session, SimulationIteration iter, PlayerEntity bot, UI_Recruits_Slot_SubMenu sub, float now, Memory mem, int slot)
		{
			bool e1, e2;
			HrOwnSlots(iter, bot, out e1, out e2);
			int wantSlot = mem.HrWantSlot;
			// never overwrite a filled slot: use whichever is empty
			if (wantSlot == 1 && !e1) wantSlot = e2 ? 2 : 0;
			if (wantSlot == 2 && !e2) wantSlot = e1 ? 1 : 0;
			if (wantSlot == 0)
			{
				HrMenuPress(session, sub, PlayerInput.B);
				mem.HrNext = now + 0.6f;
				return "recruits menu (no empty slot, backing out)";
			}
			// re-check nobody equipped this ally meanwhile, and that we do not already have it
			HashSet<int> used = HrEquipped(iter);
			if (mem.HrWantHash != 0 && used.Contains(mem.HrWantHash))
			{
				HrMenuPress(session, sub, PlayerInput.B);
				mem.HrNext = now + 0.6f;
				return "recruits menu (ally taken, backing out)";
			}

			object curS = HrCurrent(sub);
			bool onLeft;
			bool isSlot = curS != null && curS.GetType().Name == "UI_Recruits_Slot";
			if (isSlot)
			{
				onLeft = HrLeftSlot(curS);
			}
			else
			{
				onLeft = HrMember(sub, "one") != null && object.ReferenceEquals(curS, HrMember(sub, "one"));
			}
			bool wantLeft = wantSlot == 1;
			if (onLeft != wantLeft)
			{
				if (mem.HrNavSteps > 6)
				{
					HrMenuPress(session, sub, PlayerInput.B);
					mem.HrNext = now + 0.6f;
					return "recruits menu (could not pick the slot, backing out)";
				}
				HrMenuPress(session, sub, onLeft ? PlayerInput.Right : PlayerInput.Left);
				mem.HrNavSteps++;
				mem.HrNext = now + 0.35f;
				return "recruits menu (moving to slot " + wantSlot + ")";
			}
			HrMenuPress(session, sub, PlayerInput.A);
			mem.HrPicks++;
			mem.HrNavSteps = 0;
			HrLog(slot, "hideout_recruit_pick", RecruitName(mem.HrWantHash) + " -> slot " + wantSlot);
			mem.HrWantHash = 0;
			mem.HrNext = now + 1.8f; // the confirm animation takes about 0.5 s plus the fly-in
			return "recruits menu (confirmed slot " + wantSlot + ")";
		}

		private static System.Reflection.MethodInfo[] _hrFind;

		private static object HrFind(object s, int dir)
		{
			if (_hrFind == null)
			{
				Type t = s.GetType();
				string[] names = { "FindSelectableOnUp", "FindSelectableOnDown", "FindSelectableOnLeft", "FindSelectableOnRight" };
				System.Reflection.MethodInfo[] m = new System.Reflection.MethodInfo[4];
				for (int k = 0; k < 4; k++)
				{
					Type tt = t;
					while (tt != null && m[k] == null)
					{
						m[k] = tt.GetMethod(names[k], System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, null, Type.EmptyTypes, null);
						tt = tt.BaseType;
					}
				}
				_hrFind = m;
			}
			System.Reflection.MethodInfo f = _hrFind[dir];
			return f != null ? f.Invoke(s, null) : null;
		}

		/// <summary>Breadth-first search over the menu's own navigation links; returns the first direction to press.</summary>
		private static bool HrNextStep(object from, object to, out PlayerInput dir)
		{
			dir = PlayerInput.Down;
			if (from == null || to == null)
			{
				return false;
			}
			Dictionary<object, PlayerInput> first = new Dictionary<object, PlayerInput>();
			Queue<object> q = new Queue<object>();
			HashSet<object> seen = new HashSet<object>();
			seen.Add(from);
			q.Enqueue(from);
			int guard = 0;
			while (q.Count > 0 && guard++ < 400)
			{
				object s = q.Dequeue();
				// FindSelectableOn* respects both explicit links and automatic navigation
				object[] next = { HrFind(s, 0), HrFind(s, 1), HrFind(s, 2), HrFind(s, 3) };
				PlayerInput[] dirs = { PlayerInput.Up, PlayerInput.Down, PlayerInput.Left, PlayerInput.Right };
				for (int i = 0; i < 4; i++)
				{
					object nx = next[i];
					if (nx == null || nx is UnityEngine.Object uo && uo == null || seen.Contains(nx))
					{
						continue;
					}
					seen.Add(nx);
					first[nx] = object.ReferenceEquals(s, from) ? dirs[i] : first[s];
					if (HrSame(nx, to))
					{
						dir = first[nx];
						return true;
					}
					q.Enqueue(nx);
				}
			}
			return false;
		}

		private static System.Reflection.PropertyInfo _hrCurProp;

		/// <summary>Reads UIScreen.CurrentSelection by reflection (its type Selectable lives in UnityEngine.UI, not referenced).</summary>
		private static object HrCurrent(object screen)
		{
			try
			{
				if (_hrCurProp == null)
				{
					for (Type t = screen.GetType(); t != null && _hrCurProp == null; t = t.BaseType)
					{
						_hrCurProp = t.GetProperty("CurrentSelection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
					}
				}
				return _hrCurProp != null ? _hrCurProp.GetValue(screen, null) : null;
			}
			catch
			{
				return null;
			}
		}


		private static object HrMember(object o, string name)
		{
			try
			{
				for (Type t = o.GetType(); t != null; t = t.BaseType)
				{
					var p = t.GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
					if (p != null) return p.GetValue(o, null);
					var f = t.GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
					if (f != null) return f.GetValue(o);
				}
			}
			catch { }
			return null;
		}

		/// <summary>True if the list entry is an unlocked recruit; hash of its RecruitData.</summary>
		private static bool HrSelInfo(object sel, out int hash)
		{
			hash = 0;
			if (sel == null || sel.GetType().Name != "UI_Recruits_Selectable") return false;
			object un = HrMember(sel, "Unlocked");
			if (!(un is bool) || !(bool)un) return false;
			RecruitData d = HrMember(sel, "Data") as RecruitData;
			if (d == null) return false;
			hash = d.Hash;
			return true;
		}

		private static bool HrLeftSlot(object slot)
		{
			object v = HrMember(slot, "m_leftSlot");
			return v is bool && (bool)v;
		}


		private static bool HrSame(object a, object b)
		{
			if (a == null || b == null) return false;
			if (object.ReferenceEquals(a, b)) return true;
			Component ca = a as Component;
			Component cb = b as Component;
			return ca != null && cb != null && ca.GetInstanceID() == cb.GetInstanceID();
		}

		private static Vector3 HrPos(object o)
		{
			Component c = o as Component;
			return c != null ? c.transform.position : Vector3.zero;
		}

		private static string HrName(object o)
		{
			Component c = o as Component;
			try { return c != null ? c.gameObject.name : (o == null ? "none" : o.GetType().Name); } catch { return "?"; }
		}

		/// <summary>Fallback steering: move along the axis with the larger gap; if the previous press did not move the cursor, use the other axis.</summary>
		private static PlayerInput HrSteer(object cur, object target, Memory mem)
		{
			if (cur == null || target == null)
			{
				return PlayerInput.Down;
			}
			Vector3 c = HrPos(cur);
			Vector3 t = HrPos(target);
			float dx = t.x - c.x;
			float dy = t.y - c.y;
			PlayerInput vert = dy > 0f ? PlayerInput.Up : PlayerInput.Down;
			PlayerInput horz = dx > 0f ? PlayerInput.Right : PlayerInput.Left;
			bool stuck = mem.HrLastCur != null && HrSame(mem.HrLastCur, cur);
			bool verticalFirst = Mathf.Abs(dy) >= Mathf.Abs(dx) * 0.5f && Mathf.Abs(dy) > 1f;
			if (Mathf.Abs(dy) <= 1f) verticalFirst = false;
			if (Mathf.Abs(dx) <= 1f) verticalFirst = true;
			PlayerInput first = verticalFirst ? vert : horz;
			PlayerInput second = verticalFirst ? horz : vert;
			if (stuck)
			{
				mem.HrStuckCount++;
				// alternate: other axis, then the opposite directions, so it can escape any corner
				switch (mem.HrStuckCount % 4)
				{
					case 1: return second;
					case 2: return first == PlayerInput.Up ? PlayerInput.Down : (first == PlayerInput.Down ? PlayerInput.Up : (first == PlayerInput.Left ? PlayerInput.Right : PlayerInput.Left));
					case 3: return second == PlayerInput.Up ? PlayerInput.Down : (second == PlayerInput.Down ? PlayerInput.Up : (second == PlayerInput.Left ? PlayerInput.Right : PlayerInput.Left));
					default: return first;
				}
			}
			mem.HrStuckCount = 0;
			return first;
		}

		private static string HrNavDiag(UI_Recruits menu, object cur, int want)
		{
			try
			{
				string tgt = "not found";
			Component[] all = menu.GetComponentsInChildren<Component>(true);
			for (int i = 0; i < all.Length; i++)
			{
				int h;
				if (all[i] != null && HrSelInfo(all[i], out h) && h == want)
				{
					Vector3 p = all[i].transform.position;
					tgt = all[i].gameObject.name + " at " + p.x.ToString("0") + "," + p.y.ToString("0") + (all[i].gameObject.activeInHierarchy ? "" : " (inactive)");
					break;
				}
			}
			Vector3 cp = HrPos(cur);
			return "want " + RecruitName(want) + " " + tgt + ", cursor " + HrName(cur) + " at " + cp.x.ToString("0") + "," + cp.y.ToString("0");
		}
			catch (Exception ex)
			{
				return "diag failed: " + ex.Message;
			}
		}

	}
}
