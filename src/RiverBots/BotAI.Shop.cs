using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using RCG;
using RCG.Buffs.Actions;
using RCG.ResourceMaps;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.UI;
using RCG.UI.Screens;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.12.0 / 0.30.0: shop and dojo menus + stored healing items + unbought gear sharing.
	/// Players take turns ("Now Shopping: Jimmy"); the shop only accepts input from the player whose turn it is.
	///
	/// On its own turn a bot uses the same menu inputs as a human (Down/Up to browse, A to pick, B to leave):
	///  - food shop:
	///      * if health < 70%: buys ONE healing item and chooses EAT IT (existing behavior),
	///      * else if BotStoreItems=true, health >= StoreMinHealth%, bag < 10, stored count < ItemsToStore,
	///        price <= BotItemMaxPrice and money - price >= BotItemMoneyReserve: buys ONE cheap useful healing item
	///        and chooses STORE IT (never stores into a full bag of 10, because that sends to the shared stash),
	///  - gear shop (EquipmentData, e.g. Attire Fire):
	///      * if BotBuyUnboughtGear=true and after P1's turn, for each unbought gear item (no checkmark),
	///        the richest remaining bot that can afford it buys it with its own money (a poorer earlier bot leaves it
	///        if a later bot has more money),
	///  - dojo: buys ONE available affordable move, cheapest first,
	///  - otherwise presses B. A watchdog presses B every 0.6 s after 24 s no matter what.
	/// It never touches P1's money.
	/// </summary>
	internal static partial class BotAI
	{
		private const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
		private static FieldInfo _fQueue, _fSlots, _fCur, _fUse, _fPrice;
		private static readonly HashSet<string> _seenScreens = new HashSet<string>();

		private const int ShopActionNone = 0;
		private const int ShopActionEat = 1;
		private const int ShopActionStore = 2;
		private const int ShopActionMove = 3;
		private const int ShopActionGear = 4;

		// Tracks item NameHashes that a bot itself bought & stored, keyed by CharacterDescription.NameHash.
		// Bots will only use items from this list via the quick-item slot, never items the player stored.
		private static readonly Dictionary<int, List<int>> _botStoredItems = new Dictionary<int, List<int>>();

		private static T GetF<T>(object o, ref FieldInfo cache, string name)
		{
			try
			{
				if (cache == null)
				{
					cache = o.GetType().GetField(name, AnyInst);
				}
				if (cache == null)
				{
					return default(T);
				}
				object v = cache.GetValue(o);
				return v is T ? (T)v : default(T);
			}
			catch
			{
				return default(T);
			}
		}

		private static string FmtDollars(float cents)
		{
			return "$" + (cents / 100f).ToString("0.00", CultureInfo.InvariantCulture);
		}

		private static bool IsActiveBotLocalId(int localPlayerId)
		{
			try
			{
				Plugin p = Plugin.Instance;
				if (p == null || p.Sessions == null)
				{
					return false;
				}
				for (int i = 0; i < p.Sessions.Length; i++)
				{
					BotSession s = p.Sessions[i];
					if (s != null && s.IsEnabled && s.LocalId == localPlayerId)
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

		private static int CharHashOf(PlayerEntity bot)
		{
			try
			{
				return bot != null && bot.m_baseData.CharacterDescription != null
					? bot.m_baseData.CharacterDescription.NameHash
					: 0;
			}
			catch
			{
				return 0;
			}
		}

		private static SaveSlotEntity.CharacterData GetCharBag(SimulationIteration iter, PlayerEntity bot, List<InventoryData> outBag)
		{
			outBag.Clear();
			try
			{
				PlayerControllerEntity pce = bot.Controller(iter) as PlayerControllerEntity;
				if (pce == null)
				{
					return null;
				}
				SaveSlotEntity save = pce.SaveSlot(iter);
				int charHash = CharHashOf(bot);
				if (save == null || charHash == 0)
				{
					return null;
				}
				SaveSlotEntity.CharacterData cd = save.GetCharacterData(charHash, false);
				if (cd != null)
				{
					cd.m_inventory.ExpandInto(outBag, ItemData_Database.Instance);
				}
				return cd;
			}
			catch
			{
				return null;
			}
		}

		private static void RecordBotStoredItem(PlayerEntity bot, int itemHash)
		{
			int charHash = CharHashOf(bot);
			if (charHash == 0 || itemHash == 0)
			{
				return;
			}
			List<int> list;
			if (!_botStoredItems.TryGetValue(charHash, out list))
			{
				list = new List<int>();
				_botStoredItems[charHash] = list;
			}
			list.Add(itemHash);
		}

		private static void ConsumeBotStoredItem(PlayerEntity bot, int itemHash)
		{
			int charHash = CharHashOf(bot);
			List<int> list;
			if (charHash == 0 || !_botStoredItems.TryGetValue(charHash, out list))
			{
				return;
			}
			int idx = list.IndexOf(itemHash);
			if (idx >= 0)
			{
				list.RemoveAt(idx);
			}
		}

		/// <summary>
		/// Counts how many bot-stored items are still in this character's bag and prunes any that are no longer there.
		/// </summary>
		private static int BotStoredCountInBag(PlayerEntity bot, List<InventoryData> bag)
		{
			int charHash = CharHashOf(bot);
			List<int> tracked;
			if (charHash == 0 || !_botStoredItems.TryGetValue(charHash, out tracked) || tracked.Count == 0)
			{
				return 0;
			}
			// Count available copies of each hash in the actual bag
			Dictionary<int, int> avail = new Dictionary<int, int>();
			for (int i = 0; i < bag.Count; i++)
			{
				if (bag[i] == null)
				{
					continue;
				}
				int h = bag[i].NameHash;
				int c;
				avail.TryGetValue(h, out c);
				avail[h] = c + 1;
			}
			// Keep only tracked entries that still have a matching copy in the bag
			for (int i = tracked.Count - 1; i >= 0; i--)
			{
				int h = tracked[i];
				int c;
				if (avail.TryGetValue(h, out c) && c > 0)
				{
					avail[h] = c - 1;
				}
				else
				{
					tracked.RemoveAt(i);
				}
			}
			return tracked.Count;
		}

		/// <summary>
		/// Finds the bag index of a bot-stored healing item (prefers one that heals well without wasting).
		/// Returns -1 if no bot-stored healing item is in the bag.
		/// </summary>
		private static int FindBotStoredHealIndex(PlayerEntity bot, List<InventoryData> bag, float maxHp)
		{
			int charHash = CharHashOf(bot);
			List<int> tracked;
			if (charHash == 0 || !_botStoredItems.TryGetValue(charHash, out tracked) || tracked.Count == 0)
			{
				return -1;
			}
			int count = BotStoredCountInBag(bot, bag);
			if (count <= 0)
			{
				return -1;
			}
			int bestIdx = -1;
			float bestHeal = 0f;
			for (int i = 0; i < bag.Count; i++)
			{
				ItemData item = bag[i] as ItemData;
				if (item == null || !tracked.Contains(item.NameHash))
				{
					continue;
				}
				float heal = HealOf(item, maxHp);
				if (heal > 0.01f && (bestIdx < 0 || heal > bestHeal))
				{
					bestIdx = i;
					bestHeal = heal;
				}
			}
			return bestIdx;
		}

		/// <summary>
		/// 0.30.0: Uses a bot-stored healing item via right-stick cycle + right-stick click when health is low.
		/// Non-blocking: presses RightStickLeft/Right or RightStick without interrupting movement/retreat.
		/// Never eats items the player stored for that character.
		/// </summary>
		private static void QuickItemTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float hp, float now, Memory mem)
		{
			IniConfig cfg = Plugin.Instance != null ? Plugin.Instance.Config : null;
			if (cfg == null)
			{
				return;
			}
			float useBelow = Mathf.Clamp(cfg.UseStoredBelowHealth, 5, 95) / 100f;
			if (hp <= 0f || hp > useBelow || now < mem.NextQuickItem)
			{
				return;
			}
			try
			{
				if (bot.IsDying || bot.StateMachine.GetCurrentStateAs<PlayerEntityGetHit>() != null)
				{
					return;
				}
				PlayerControllerEntity pce = bot.Controller(iter) as PlayerControllerEntity;
				if (pce == null || pce.QuickItemDisabled || pce.QuickSlotCooldown > 0f)
				{
					return;
				}
				List<InventoryData> bag = new List<InventoryData>();
				SaveSlotEntity.CharacterData cd = GetCharBag(iter, bot, bag);
				if (cd == null || bag.Count == 0)
				{
					return;
				}
				int targetIdx = FindBotStoredHealIndex(bot, bag, bot.MaxStamina(iter));
				if (targetIdx < 0)
				{
					return;
				}
				int curIdx = pce.QuickItemIndex;
				if (curIdx >= bag.Count)
				{
					curIdx = bag.Count - 1;
				}
				if (curIdx != targetIdx)
				{
					int fwd = ((targetIdx - curIdx) % bag.Count + bag.Count) % bag.Count;
					session.Press(fwd <= bag.Count / 2 ? PlayerInput.RightStickRight : PlayerInput.RightStickLeft);
					mem.NextQuickItem = now + 0.22f;
					return;
				}
				ItemData chosen = bag[targetIdx] as ItemData;
				string itemName = chosen != null ? chosen.name : "item";
				session.Press(PlayerInput.RightStick);
				if (chosen != null)
				{
					ConsumeBotStoredItem(bot, chosen.NameHash);
				}
				mem.NextQuickItem = now + 1.25f;
				BotLog.Info("P" + session.DisplaySlot + " use_stored_item: " + itemName + " at " + (int)(hp * 100f) + "% health");
				Telemetry.BotMark(session.SlotIndex, "use_stored_item", itemName + " (" + (int)(hp * 100f) + "% hp)");
			}
			catch
			{
			}
		}

		/// <summary>
		/// Presses a menu button for this bot. It calls the open screen's own ButtonInput(playerID, button) - the very method the
		/// game's InputManager calls for a human's pad press - so it works the same way and does not depend on the pad
		/// queue. Falls back to the virtual pad if that call throws.
		/// </summary>
		private static void MenuPress(BotSession session, UIScreen screen, PlayerInput input)
		{
			try
			{
				if (screen != null)
				{
					screen.ButtonInput(session.LocalId, input);
					return;
				}
			}
			catch (Exception ex)
			{
				BotLog.Warn("P" + session.DisplaySlot + " menu press via screen failed (" + ex.Message + "), using the pad");
			}
			session.Press(input);
		}

		private static void ResetShop(Memory mem)
		{
			mem.ShopSince = -1f;
			mem.ShopPlan = -2;
			mem.ShopBought = false;
			mem.ShopAnyBought = false;
			mem.ShopAction = ShopActionNone;
			mem.ShopItemHash = 0;
			mem.ShopGearBuys = 0;
			mem.ShopAttempts = 0;
			mem.ShopNav = 0;
			mem.ShopSubSince = -1f;
			mem.ShopSubTries = 0;
			mem.ShopLastSub = null;
		}

		/// <summary>Returns a label while a shop is open (own turn: it acts; other's turn: it waits), otherwise null.</summary>
		private static string ShopTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float now, Memory mem)
		{
			ScreenManager sm;
			UI_Shop shop;
			try
			{
				sm = Singleton<ScreenManager>.instance;
				shop = sm != null ? sm.Find<UI_Shop>() : null;
			}
			catch
			{
				return null;
			}
			if (shop == null)
			{
				if (mem.ShopSince >= 0f)
				{
					Telemetry.BotMark(session.SlotIndex, "shop_exit", mem.ShopAnyBought ? "bought something" : ("bought nothing: " + mem.ShopWhy));
					ResetShop(mem);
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
			UI_Store_OptionMenu sub = mine as UI_Store_OptionMenu;
			if (!(mine is UI_Shop) && sub == null)
			{
				if (mine != null && _seenScreens.Add(mine.GetType().Name))
				{
					Telemetry.BotMark(session.SlotIndex, "menu_screen", mine.GetType().Name);
				}
				if (mem.ShopSince >= 0f)
				{
					Telemetry.BotMark(session.SlotIndex, "shop_exit", mem.ShopAnyBought ? "bought something" : ("bought nothing: " + mem.ShopWhy));
					ResetShop(mem);
				}
				return "shop (waiting for my turn)";
			}

			float hp = SafeRatio(bot.GetStamina(iter), bot.MaxStamina(iter));
			if (mem.ShopSince < 0f)
			{
				mem.ShopSince = now;
				mem.ShopNext = now + 1.1f;
				mem.ShopPlan = -2;
				mem.ShopBought = false;
				mem.ShopAnyBought = false;
				mem.ShopAction = ShopActionNone;
				mem.ShopItemHash = 0;
				mem.ShopGearBuys = 0;
				mem.ShopAttempts = 0;
				mem.ShopNav = 0;
				mem.ShopSubSince = -1f;
				mem.ShopLastSub = null;
				mem.ShopWhy = "";
				mem.ShopMoney0 = bot.m_baseData.Money;
				Telemetry.BotMark(session.SlotIndex, "shop_turn", "money " + FmtDollars(mem.ShopMoney0) + ", health " + (int)(hp * 100f) + "%");
			}
			float t = now - mem.ShopSince;
			if (t > 24f)
			{
				if (now >= mem.ShopNext)
				{
					MenuPress(session, mine, PlayerInput.B);
					mem.ShopNext = now + 0.6f;
					if (t < 25f)
					{
						Telemetry.BotMark(session.SlotIndex, "shop_watchdog", "turn took over 24 s, pressing B");
					}
				}
				return "shopping (leaving: watchdog)";
			}
			if (now < mem.ShopNext)
			{
				return "shopping (waiting)";
			}

			if (!mem.ShopBought && mem.ShopPlan >= 0 && bot.m_baseData.Money < mem.ShopMoney0)
			{
				mem.ShopAnyBought = true;
				string buyMsg = mem.ShopWhy + " (money " + FmtDollars(mem.ShopMoney0) + " -> " + FmtDollars(bot.m_baseData.Money) + ")";
				Telemetry.BotMark(session.SlotIndex, "shop_buy", buyMsg);
				if (mem.ShopAction == ShopActionStore && mem.ShopItemHash != 0)
				{
					RecordBotStoredItem(bot, mem.ShopItemHash);
					BotLog.Info("P" + session.DisplaySlot + " shop_store: " + buyMsg);
				}
				else if (mem.ShopAction == ShopActionGear)
				{
					BotLog.Info("P" + session.DisplaySlot + " shop_gear_buy: " + buyMsg);
				}

				if (mem.ShopAction == ShopActionGear && mem.ShopGearBuys < 9)
				{
					// Gear shop: re-plan in case there is another unbought gear item this bot should still buy
					mem.ShopGearBuys++;
					mem.ShopMoney0 = bot.m_baseData.Money;
					mem.ShopPlan = -2;
					mem.ShopAction = ShopActionNone;
					mem.ShopItemHash = 0;
					mem.ShopAttempts = 0;
					mem.ShopNav = 0;
					mem.ShopBought = false;
					mem.ShopNext = now + 1.1f;
					return "shopping (bought gear, checking next)";
				}
				mem.ShopBought = true;
			}

			if (sub != null)
			{
				if (mem.ShopSubSince < 0f || !object.ReferenceEquals(mem.ShopLastSub, sub))
				{
					mem.ShopLastSub = sub;
					mem.ShopSubSince = now;
					mem.ShopSubTries = 0;
				}
				bool wantConfirm = mem.ShopPlan >= 0 && !mem.ShopBought && mem.ShopAttempts <= 3 && now - mem.ShopSubSince < 5f;
				if (!wantConfirm)
				{
					MenuPress(session, mine, PlayerInput.B);
					mem.ShopNext = now + 0.6f;
					return "shopping (backing out of a question)";
				}
				UI_Store_OptionMenu useMenu = GetF<UI_Store_OptionMenu>(shop, ref _fUse, "m_useMenu");
				bool isUseMenu = useMenu != null && object.ReferenceEquals(sub, useMenu);
				bool pickTwo = isUseMenu && mem.ShopAction == ShopActionStore;
				try
				{
					object cur = typeof(UIScreen).GetProperty("CurrentSelection", AnyInst).GetValue(sub, null);
					object target = typeof(UI_Store_OptionMenu).GetField(pickTwo ? "m_two" : "m_one", AnyInst).GetValue(sub);
					if (cur != null && target != null && !object.ReferenceEquals(cur, target) && mem.ShopSubTries < 4)
					{
						PlayerInput[] tries = { PlayerInput.Down, PlayerInput.Right, PlayerInput.Up, PlayerInput.Left };
						MenuPress(session, mine, tries[mem.ShopSubTries % 4]);
						mem.ShopSubTries++;
						mem.ShopNext = now + 0.35f;
						return pickTwo ? "shopping (choosing store it)" : "shopping (choosing yes/eat)";
					}
				}
				catch
				{
				}
				MenuPress(session, mine, InputManager.Confirm);
				mem.ShopNext = now + 0.85f;
				return pickTwo ? "shopping (storing item)" : "shopping (confirming)";
			}
			mem.ShopSubSince = -1f;
			mem.ShopLastSub = null;

			if (mem.ShopPlan == -2)
			{
				string why;
				int action;
				int itemHash;
				mem.ShopPlan = PlanShop(session, iter, shop, bot, hp, bot.MaxStamina(iter), out action, out itemHash, out why);
				mem.ShopAction = action;
				mem.ShopItemHash = itemHash;
				mem.ShopWhy = why;
				Telemetry.BotMark(session.SlotIndex, "shop_plan", mem.ShopPlan >= 0 ? why : "nothing: " + why);
			}
			if (mem.ShopBought || mem.ShopPlan < 0 || mem.ShopAttempts >= 3 || mem.ShopNav > 40)
			{
				MenuPress(session, mine, PlayerInput.B);
				mem.ShopNext = now + 0.7f;
				return "shopping (leaving)";
			}
			IList slots = GetF<IList>(shop, ref _fSlots, "m_slots");
			int count = slots != null ? slots.Count : 0;
			int curIdx = GetF<int>(shop, ref _fCur, "_CurrentItem");
			if (count == 0 || mem.ShopPlan >= count)
			{
				mem.ShopPlan = -1;
				return "shopping (nothing to pick)";
			}
			if (curIdx != mem.ShopPlan)
			{
				int fwd = ((mem.ShopPlan - curIdx) % count + count) % count;
				MenuPress(session, mine, fwd <= count / 2 ? PlayerInput.Down : PlayerInput.Up);
				mem.ShopNav++;
				mem.ShopNext = now + 0.28f;
				return "shopping (browsing)";
			}
			MenuPress(session, mine, InputManager.Confirm);
			mem.ShopAttempts++;
			mem.ShopNext = now + 0.9f;
			return "shopping (buying)";
		}

		private static float SlotPrice(UI_Store_Item slot)
		{
			try
			{
				if (_fPrice == null)
				{
					_fPrice = typeof(UI_Store_Item).GetField("m_price", AnyInst);
				}
				if (_fPrice != null)
				{
					object v = _fPrice.GetValue(slot);
					if (v is float)
					{
						float f = (float)v;
						if (f > 0f)
						{
							return f;
						}
					}
				}
			}
			catch
			{
			}
			return slot.Data != null ? slot.Data.m_itemPrice : 9999999f;
		}

		/// <summary>Fraction of max health an item restores (0 when it is not a healing item).</summary>
		private static float HealOf(ItemData data, float maxStamina)
		{
			ConsumableData cd = data as ConsumableData;
			if (cd == null || cd.m_actions == null)
			{
				return 0f;
			}
			float heal = 0f;
			for (int i = 0; i < cd.m_actions.Count; i++)
			{
				ConsumableData.Actions a = cd.m_actions[i];
				if (a == null || (a.m_stat != AddStatValue.StatType.Stamina && a.m_stat != AddStatValue.StatType.CurrentStamina))
				{
					continue;
				}
				float v = a.m_value;
				if (a.m_percentage)
				{
					heal += v > 1.5f ? v / 100f : v;
				}
				else if (maxStamina > 1f)
				{
					heal += v / maxStamina;
				}
			}
			return heal;
		}

		/// <summary>
		/// True if any later bot in the shop queue (after this bot's turn) has strictly more money than this bot.
		/// </summary>
		private static bool LaterBotIsRicher(UI_Shop shop, int myLocalId, int myMoney)
		{
			try
			{
				List<UI_Shop.PlayerStateCached> queue = GetF<List<UI_Shop.PlayerStateCached>>(shop, ref _fQueue, "PlayerQueueCached");
				if (queue == null || queue.Count <= 1)
				{
					return false;
				}
				int cur = shop.CurrentPlayer;
				for (int i = cur + 1; i < queue.Count; i++)
				{
					UI_Shop.PlayerStateCached ps = queue[i];
					if (ps == null || ps.LocalPlayerID == myLocalId || ps.m_state == PlayerEntityInShop.ShopState.Finished)
					{
						continue;
					}
					if (IsActiveBotLocalId(ps.LocalPlayerID) && ps.m_money > myMoney)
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

		private static bool IsAfterHumanTurn(UI_Shop shop)
		{
			try
			{
				List<UI_Shop.PlayerStateCached> queue = GetF<List<UI_Shop.PlayerStateCached>>(shop, ref _fQueue, "PlayerQueueCached");
				if (queue == null || queue.Count == 0)
				{
					return true;
				}
				int cur = shop.CurrentPlayer;
				for (int i = cur; i < queue.Count; i++)
				{
					UI_Shop.PlayerStateCached ps = queue[i];
					if (ps != null && ps.m_state != PlayerEntityInShop.ShopState.Finished && !IsActiveBotLocalId(ps.LocalPlayerID))
					{
						// A human player still has their turn now or later
						return false;
					}
				}
			}
			catch
			{
			}
			return true;
		}

		/// <summary>Picks the slot index to buy (or -1 for nothing) and says why.</summary>
		private static int PlanShop(BotSession session, SimulationIteration iter, UI_Shop shop, PlayerEntity bot, float hp, float maxHp, out int action, out int itemHash, out string why)
		{
			action = ShopActionNone;
			itemHash = 0;
			why = "no list";
			IList slots = GetF<IList>(shop, ref _fSlots, "m_slots");
			if (slots == null || slots.Count == 0)
			{
				return -1;
			}
			IniConfig cfg = Plugin.Instance != null ? Plugin.Instance.Config : null;
			int money = bot.m_baseData.Money;
			int reserveCents = cfg != null ? Math.Max(0, cfg.BotItemMoneyReserve) * 100 : 0;
			int maxPriceCents = cfg != null ? Math.Max(1, cfg.BotItemMaxPrice) * 100 : 5000;

			bool dojo = false;
			bool hasGear = false;
			bool hasFood = false;
			for (int i = 0; i < slots.Count; i++)
			{
				UI_Store_Item s = slots[i] as UI_Store_Item;
				if (s != null && s.Data != null)
				{
					if (s.Data is MoveData)
					{
						dojo = true;
					}
					else if (s.Data is EquipmentData)
					{
						hasGear = true;
					}
					else if (HealOf(s.Data, maxHp) > 0.01f)
					{
						hasFood = true;
					}
				}
			}

			// 1. Dojo (moves)
			if (dojo)
			{
				int best = -1;
				float bestPrice = float.MaxValue;
				string bestName = "";
				int bestHash = 0;
				int affordable = 0;
				for (int i = 0; i < slots.Count; i++)
				{
					UI_Store_Item s = slots[i] as UI_Store_Item;
					if (s == null || !(s.Data is MoveData) || !s.m_validPurchase)
					{
						continue;
					}
					float price = SlotPrice(s);
					if (price > money)
					{
						continue;
					}
					affordable++;
					if (price < bestPrice)
					{
						bestPrice = price;
						best = i;
						bestName = s.Data.name;
						bestHash = s.Data.NameHash;
					}
				}
				if (best >= 0)
				{
					action = ShopActionMove;
					itemHash = bestHash;
					why = "move " + bestName + " " + FmtDollars(bestPrice);
					return best;
				}
				why = affordable == 0 ? "no move it can afford and use right now (money " + FmtDollars(money) + ")" : "nothing suitable";
				return -1;
			}

			// 2. Gear shop (EquipmentData, e.g. Attire Fire): buy unbought gear left over after P1's turn
			if (hasGear)
			{
				if (cfg != null && cfg.BotBuyUnboughtGear && IsAfterHumanTurn(shop))
				{
					int unbought = 0;
					int best = -1;
					float bestPrice = float.MaxValue;
					string bestName = "";
					int bestHash = 0;
					for (int i = 0; i < slots.Count; i++)
					{
						UI_Store_Item s = slots[i] as UI_Store_Item;
						if (s == null || !(s.Data is EquipmentData) || !s.m_validPurchase)
						{
							continue;
						}
						unbought++;
						float price = SlotPrice(s);
						if (price <= money && (money - price) >= reserveCents)
						{
							if (price < bestPrice)
							{
								bestPrice = price;
								best = i;
								bestName = s.Data.name;
								bestHash = s.Data.NameHash;
							}
						}
					}
					if (best >= 0 && !LaterBotIsRicher(shop, session.LocalId, money))
					{
						action = ShopActionGear;
						itemHash = bestHash;
						why = "gear " + bestName + " " + FmtDollars(bestPrice);
						return best;
					}
					if (!hasFood)
					{
						if (unbought == 0) why = "all gear already owned";
						else if (best < 0) why = "cannot afford unbought gear (money " + FmtDollars(money) + ")";
						else why = "leaving unbought gear for a richer bot (my money " + FmtDollars(money) + ")";
						return -1;
					}
				}
				else if (!hasFood)
				{
					why = (cfg == null || !cfg.BotBuyUnboughtGear) ? "gear shop (BotBuyUnboughtGear is off)" : "waiting for human turn";
					return -1;
				}
			}

			// 3. Food shop: eat now if hurt (< 70%)
			if (hp < 0.70f)
			{
				int best = -1;
				float bestKey = float.MaxValue;
				string bestName = "";
				float bestPrice = 0f;
				int bestHash = 0;
				int affordable = 0;
				float need = 1f - hp;
				for (int i = 0; i < slots.Count; i++)
				{
					UI_Store_Item s = slots[i] as UI_Store_Item;
					if (s == null || s.Data == null || !s.m_validPurchase)
					{
						continue;
					}
					float price = SlotPrice(s);
					if (price > money)
					{
						continue;
					}
					affordable++;
					float heal = HealOf(s.Data, maxHp);
					if (heal <= 0.01f)
					{
						continue;
					}
					float key = heal >= need * 0.8f ? price : 100000f + (1f - heal) * 10000f + price * 0.01f;
					if (key < bestKey)
					{
						bestKey = key;
						best = i;
						bestName = s.Data.name;
						bestPrice = price;
						bestHash = s.Data.NameHash;
					}
				}
				if (best >= 0)
				{
					action = ShopActionEat;
					itemHash = bestHash;
					why = "food " + bestName + " " + FmtDollars(bestPrice);
					return best;
				}
				why = affordable == 0 ? "cannot afford any (money " + FmtDollars(money) + ")" : "no healing item";
				return -1;
			}

			// 4. Food shop: store a healing item for later when healthy
			if (cfg == null || !cfg.BotStoreItems)
			{
				why = "health is fine (" + (int)(hp * 100f) + "%)";
				return -1;
			}
			float storeMinHp = Mathf.Clamp(cfg.StoreMinHealth, 10, 100) / 100f;
			if (hp < storeMinHp)
			{
				why = "health " + (int)(hp * 100f) + "% below StoreMinHealth (" + cfg.StoreMinHealth + "%)";
				return -1;
			}
			List<InventoryData> bag = new List<InventoryData>();
			SaveSlotEntity.CharacterData cd = GetCharBag(iter, bot, bag);
			if (cd == null)
			{
				why = "could not read character bag";
				return -1;
			}
			if (bag.Count >= 10)
			{
				why = "bag is full (10/10, skipping to avoid shared stash)";
				return -1;
			}
			int storedNow = BotStoredCountInBag(bot, bag);
			int wantStore = Math.Max(1, Math.Min(10, cfg.ItemsToStore));
			if (storedNow >= wantStore)
			{
				why = "already stored " + storedNow + "/" + wantStore + " healing item(s)";
				return -1;
			}
			int storeBest = -1;
			float storeBestKey = float.MaxValue;
			string storeBestName = "";
			float storeBestPrice = 0f;
			int storeBestHash = 0;
			for (int i = 0; i < slots.Count; i++)
			{
				UI_Store_Item s = slots[i] as UI_Store_Item;
				if (s == null || s.Data == null || !s.m_validPurchase || s.Data.IsSingleton)
				{
					continue;
				}
				float price = SlotPrice(s);
				if (price > maxPriceCents || price > money || (money - price) < reserveCents)
				{
					continue;
				}
				float heal = HealOf(s.Data, maxHp);
				if (heal <= 0.01f)
				{
					continue;
				}
				// Prefer a cheap useful healing item (at least 15% heal preferred, cheapest first; tie-break stronger heal)
				float key = (heal >= 0.15f ? 0f : 100000f) + price - heal * 10f;
				if (key < storeBestKey)
				{
					storeBestKey = key;
					storeBest = i;
					storeBestName = s.Data.name;
					storeBestPrice = price;
					storeBestHash = s.Data.NameHash;
				}
			}
			if (storeBest >= 0)
			{
				action = ShopActionStore;
				itemHash = storeBestHash;
				why = "store " + storeBestName + " " + FmtDollars(storeBestPrice);
				return storeBest;
			}
			why = "no healing item within price cap " + FmtDollars(maxPriceCents) + " / reserve " + FmtDollars(reserveCents) + " (money " + FmtDollars(money) + ")";
			return -1;
		}
	}
}
