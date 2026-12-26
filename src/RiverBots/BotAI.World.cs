using System;
using System.Collections.Generic;
using RCG;
using RCG.ResourceMaps;
using RCG.Buffs.Actions;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.UI;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.12.0 "things lying around": loose money, items on ledges, street breakables, and begging enemies.
	/// All of it only runs when no enemy is close, every task is time boxed, and anything that goes wrong
	/// puts the target on the bot's blacklist (give_up mark) instead of looping.
	/// </summary>
	internal static partial class BotAI
	{
		// one bot at a time per job (slot index + expiry)
		private static uint _ledgeClaimId;
		private static int _ledgeClaimSlot = -1;
		private static float _ledgeClaimUntil;
		private static readonly Dictionary<uint, float> _ledgeFail = new Dictionary<uint, float>();
		private static readonly uint[] _breakClaim = new uint[3];
		private static int _recruitClaimSlot = -1;
		private static float _recruitClaimUntil;
		private static uint _begSkipLoggedId;

		private static bool LeadAlive(SimulationIteration iter, PlayerEntity lead)
		{
			try
			{
				return lead != null && lead.GetStamina(iter) > 0f && lead.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie_Down>() == null;
			}
			catch
			{
				return lead != null;
			}
		}

		/// <summary>Quiet-time jobs. Returns an action label when a job is running, otherwise null.</summary>
		private static string WorldTasks(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem, float hp)
		{
			// Electric floor scene fallback: no quiet-time jobs that pull bots away from P1
			if (ElectricFloorScene())
			{
				return null;
			}
			if (CountNearbyEnemies(iter, bot, width * 8f) > 0)
			{
				EnemyNetworkEntity fightBeg = FindBeggingEnemy(iter, bot, width * 14f);
				if (fightBeg != null)
				{
					RecruitSkipLog(session, mem, fightBeg, "enemies are within 8 widths, so quiet-time jobs (recruiting) wait");
				}
				// keep claims short when a fight starts
				if (_ledgeClaimSlot == session.SlotIndex)
				{
					_ledgeClaimSlot = -1;
				}
				mem.BreakId = 0;
				_breakClaim[Mathf.Clamp(session.SlotIndex, 0, 2)] = 0;
				return null;
			}
			if (lead != null && mem.LeadDist > width * 18f)
			{
				EnemyNetworkEntity farLeadBeg = FindBeggingEnemy(iter, bot, width * 14f);
				if (farLeadBeg != null)
				{
					RecruitSkipLog(session, mem, farLeadBeg, "P1 is more than 18 widths away, so quiet-time jobs (recruiting) wait");
				}
				return null;
			}

			string act = RecruitTick(session, iter, bot, lead, width, now, mem);
			if (act != null)
			{
				return act;
			}
			act = LootTick(session, iter, bot, width, now, mem, hp);
			if (act != null)
			{
				return act;
			}
			act = LedgeTick(session, iter, bot, lead, width, now, mem, hp);
			if (act != null)
			{
				return act;
			}
			// 0.23.0: hideout Recruits station - fill empty ally slots with unique allies
			act = HideoutRecruitTick(session, iter, bot, lead, width, now, mem);
			if (act != null)
			{
				return act;
			}
			// 0.23.0: bed bouncing / punching bag in quiet rooms (before street breakables)
			act = PropsTick(session, iter, bot, lead, width, now, mem);
			if (act != null)
			{
				return act;
			}
			return BreakTick(session, iter, bot, lead, width, now, mem);
		}

		// ---------- loose money / food on the ground ----------

		private static StatPickupEntity FindLoot(SimulationIteration iter, PlayerEntity bot, float maxDist, Memory mem, float now, float hp)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<PickupEntity> list);
				if (list == null)
				{
					return null;
				}
				StatPickupEntity best = null;
				float bestD = maxDist;
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					StatPickupEntity p = list[i] as StatPickupEntity;
					if (p == null || !p.InteractionActive || IsBanned(mem, p.NetID, now) || IsDead(mem, p.NetID))
					{
						continue;
					}
					bool money = p.m_stat == AddStatValue.StatType.Money;
					bool food = p.m_stat == AddStatValue.StatType.Stamina && hp < 0.92f;
					if (!money && !food)
					{
						continue;
					}
					if (Mathf.Abs(p.Position.y - bot.Position.y) > 1.2f || OverPit(p.Position, 0.6f))
					{
						continue;
					}
					float d = (Flatten(p.Position) - Flatten(bot.Position)).magnitude;
					if (d < bestD)
					{
						bestD = d;
						best = p;
					}
				}
				return best;
			}
			catch
			{
				return null;
			}
		}

		private static string LootTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float width, float now, Memory mem, float hp)
		{
			StatPickupEntity loot = FindLoot(iter, bot, width * 7f, mem, now, hp);
			if (loot == null)
			{
				return null;
			}
			if (!OnScreen(loot.Position, 0.03f) && (Flatten(loot.Position) - Flatten(bot.Position)).magnitude > width * 3f)
			{
				return null;
			}
			return ReachItem(session, bot, loot.NetID, loot.DetectionBounds, width, now, mem, "grabbing loot", false, 8f);
		}

		// ---------- items on ledges ----------

		private static PickupEntity FindLedgeItem(SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, Memory mem, float now, float hp, int slot)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<PickupEntity> list);
				if (list == null)
				{
					return null;
				}
				PickupEntity best = null;
				float bestD = width * 10f;
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					StatPickupEntity p = list[i] as StatPickupEntity;
					if (p == null || !p.InteractionActive || IsBanned(mem, p.NetID, now))
					{
						continue;
					}
					bool money = p.m_stat == AddStatValue.StatType.Money;
					bool food = p.m_stat == AddStatValue.StatType.Stamina && hp < 0.9f;
					if (!money && !food)
					{
						continue;
					}
					float dy = p.Position.y - bot.Position.y;
					if (dy < 1.0f || dy > 4.5f)
					{
						continue;
					}
					float until;
					if (_ledgeFail.TryGetValue(p.NetID, out until) && now < until)
					{
						continue;
					}
					if (_ledgeClaimSlot >= 0 && _ledgeClaimSlot != slot && now < _ledgeClaimUntil && _ledgeClaimId == p.NetID)
					{
						continue;
					}
					if (_ledgeClaimSlot >= 0 && _ledgeClaimSlot != slot && now < _ledgeClaimUntil)
					{
						// somebody else is already working on a ledge item: only one bot at a time
						return null;
					}
					if (lead != null)
					{
						float leadD = (Flatten(lead.Position) - Flatten(p.Position)).magnitude;
						// P1 gets first pick: skip when P1 is on / next to it
						if (leadD < width * 3.5f || (Mathf.Abs(lead.Position.y - p.Position.y) < 1.0f && leadD < width * 9f))
						{
							continue;
						}
					}
					float d = (Flatten(p.Position) - Flatten(bot.Position)).magnitude;
					if (d < bestD)
					{
						bestD = d;
						best = p;
					}
				}
				return best;
			}
			catch
			{
				return null;
			}
		}

		private static string LedgeTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem, float hp)
		{
			int slot = session.SlotIndex;
			PickupEntity item = FindLedgeItem(iter, bot, lead, width, mem, now, hp, slot);
			if (item == null)
			{
				if (mem.LedgeId != 0)
				{
					mem.LedgeId = 0;
					if (_ledgeClaimSlot == slot)
					{
						_ledgeClaimSlot = -1;
					}
				}
				return null;
			}
			if (mem.LedgeId != item.NetID)
			{
				mem.LedgeId = item.NetID;
				mem.LedgeSince = now;
				mem.LedgeJumps = 0;
				mem.LedgeBest = 999f;
				mem.LedgeProgressAt = now;
				mem.LedgeNextJump = now + 0.4f;
				_ledgeClaimId = item.NetID;
				_ledgeClaimSlot = slot;
				Telemetry.BotMark(slot, "ledge_try", "item " + (item.Position.y - bot.Position.y).ToString("0.0") + " up");
			}
			_ledgeClaimUntil = now + 4f;
			Vector3 ip = item.Position;
			Vector3 bp = bot.Position;
			float dist = (Flatten(ip) - Flatten(bp)).magnitude;
			if (dist < mem.LedgeBest - 0.25f)
			{
				mem.LedgeBest = dist;
				mem.LedgeProgressAt = now;
			}
			if (now - mem.LedgeSince > 14f || mem.LedgeJumps >= 4 || now - mem.LedgeProgressAt > 6f)
			{
				_ledgeFail[item.NetID] = now + 120f;
				BanId(mem, slot, item.NetID, now, 120f, "ledge item: could not reach it");
				if (_ledgeClaimSlot == slot)
				{
					_ledgeClaimSlot = -1;
				}
				mem.LedgeId = 0;
				return null;
			}
			bool up = bp.y >= ip.y - 0.6f;
			if (up || dist < width * 0.9f && Mathf.Abs(bp.y - ip.y) < 1.0f)
			{
				// we are on the ledge (or in the air next to the item): walk onto it
				MoveExact(session, bot, ip, width * 0.1f, 0.05f, false, now, mem);
				if (now < mem.JumpUntil)
				{
					session.Hold(PlayerInput.A, true);
				}
				return "ledge item (walking onto it)";
			}
			bool grounded = true;
			try { grounded = bot.IsGrounded; } catch { }
			float dx = ip.x - bp.x;
			float dz = ip.z - bp.z;
			if (grounded && Mathf.Abs(dx) < width * 2.4f && Mathf.Abs(dz) < width * 0.7f && now >= mem.LedgeNextJump)
			{
				// a proper high jump: A pressed and HELD for the whole rise, steering towards the item
				session.Press(PlayerInput.A);
				session.Hold(PlayerInput.A, true);
				mem.JumpUntil = now + 0.7f;
				mem.LedgeNextJump = now + 1.7f;
				mem.LedgeJumps++;
				Telemetry.BotMark(slot, "ledge_jump", "try " + mem.LedgeJumps);
			}
			if (now < mem.JumpUntil)
			{
				session.Hold(PlayerInput.A, true);
				if (Mathf.Abs(dx) > width * 0.3f)
				{
					session.Hold(dx < 0f ? PlayerInput.Left : PlayerInput.Right, true);
				}
				return "ledge item (jumping)";
			}
			bool blocked = MoveExact(session, bot, new Vector3(ip.x - Mathf.Sign(dx) * width * 1.2f, bp.y, ip.z), width * 0.35f, width * 0.25f, dist > width * 5f, now, mem);
			if (blocked)
			{
				// jump from here instead of grinding against the wall
				mem.LedgeNextJump = Mathf.Min(mem.LedgeNextJump, now);
			}
			return "ledge item (walking to it)";
		}

		// ---------- breakable street objects ----------

		private static WorldBreakableEntity FindBreakable(SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, Memory mem, float now, int slot)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<WorldBreakableEntity> list);
				if (list == null)
				{
					return null;
				}
				WorldBreakableEntity best = null;
				float bestD = width * 9f;
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					WorldBreakableEntity b = list[i];
					if (b == null || b.IsDead || !b.ActiveDefence || b.m_health <= 0f || b.m_dropTableHash == 0 || IsBanned(mem, b.NetID, now))
					{
						continue;
					}
					Bounds db = b.DefenceBounds;
					if (db.size.x < 0.05f || db.size.x > 14f || Mathf.Abs(db.center.y - bot.Position.y) > 1.8f)
					{
						continue;
					}
					bool claimed = false;
					for (int s = 0; s < 3; s++)
					{
						if (s != slot && _breakClaim[s] == b.NetID)
						{
							claimed = true;
						}
					}
					if (claimed)
					{
						continue;
					}
					if (lead != null && (Flatten(db.center) - Flatten(lead.Position)).magnitude > width * 16f)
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

		private static string BreakTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem)
		{
			Vector3 hp;
			string hr;
			if (AttackHazardNearby(iter, bot, width, out hp, out hr))
			{
				return null;
			}
			int slot = session.SlotIndex;
			int ci = Mathf.Clamp(slot, 0, 2);
			WorldBreakableEntity br = FindBreakable(iter, bot, lead, width, mem, now, slot);
			if (br == null)
			{
				if (mem.BreakId != 0)
				{
					mem.BreakId = 0;
					_breakClaim[ci] = 0;
				}
				return null;
			}
			if (mem.BreakId != br.NetID)
			{
				mem.BreakId = br.NetID;
				mem.BreakSince = now;
				mem.BreakProgressAt = now;
				mem.BreakHealth = br.m_health;
				mem.BreakHits = 0;
				mem.BreakNextHit = now;
				mem.BreakBest = 999f;
				_breakClaim[ci] = br.NetID;
				Telemetry.BotMark(slot, "break_start", "health " + (int)br.m_health);
			}
			Bounds b = br.DefenceBounds;
			Vector3 bp = bot.Position;
			float cx = b.center.x;
			float gapX = Mathf.Max(0f, Mathf.Abs(bp.x - cx) - b.extents.x);
			float gapZ = Mathf.Max(0f, Mathf.Abs(bp.z - b.center.z) - b.extents.z);
			float dist = (Flatten(b.center) - Flatten(bp)).magnitude;

			if (br.m_health < mem.BreakHealth - 0.01f)
			{
				mem.BreakHealth = br.m_health;
				mem.BreakProgressAt = now;
			}
			if (dist < mem.BreakBest - 0.3f)
			{
				mem.BreakBest = dist;
				mem.BreakProgressAt = now;
			}
			if (now - mem.BreakSince > 16f || now - mem.BreakProgressAt > (mem.BreakHits > 0 ? 4.0f : 3.0f))
			{
				BanId(mem, slot, br.NetID, now, 150f, "breakable: " + (mem.BreakHits > 0 ? "hits do nothing" : "cannot get to it"));
				mem.BreakId = 0;
				_breakClaim[ci] = 0;
				return null;
			}
			bool inReach = gapX <= width * 1.15f && gapZ <= width * 0.55f;
			if (inReach)
			{
				if (now >= mem.BreakNextHit)
				{
					session.Press(PlayerInput.X);
					mem.BreakNextHit = now + 0.32f;
					mem.BreakHits++;
					if (mem.BreakHits == 1)
					{
						Telemetry.BotAttack(slot, "X", dist);
					}
				}
				FaceToward(session, cx - bp.x);
				UpdateStuck(bot, now, mem, moving: false);
				return "breaking object";
			}
			Vector3 aim = bp;
			float side = bp.x < cx ? -1f : 1f;
			aim.x = cx + side * (b.extents.x + width * 0.95f);
			aim.z = Mathf.Clamp(bp.z, b.min.z + 0.05f, b.max.z - 0.05f);
			if (OverPit(aim, 0.6f))
			{
				BanId(mem, slot, br.NetID, now, 150f, "breakable: next to a pit");
				mem.BreakId = 0;
				_breakClaim[ci] = 0;
				return null;
			}
			bool blocked = MoveExact(session, bot, aim, width * 0.25f, width * 0.2f, dist > width * 5f, now, mem);
			if (blocked)
			{
				BanId(mem, slot, br.NetID, now, 150f, "breakable: blocked on the way");
				mem.BreakId = 0;
				_breakClaim[ci] = 0;
				return null;
			}
			return "breaking object (walking to it)";
		}

		// ---------- begging enemies: a bot may recruit them into its own slots ----------

		private static bool SlotsFree(SimulationIteration iter, PlayerEntity p, out bool free1)
		{
			free1 = false;
			try
			{
				PlayerControllerEntity pc = p.Controller(iter) as PlayerControllerEntity;
				if (pc == null)
				{
					return false;
				}
				free1 = pc.m_playerData.m_recruit1Hash == 0;
				return free1 || pc.m_playerData.m_recruit2Hash == 0;
			}
			catch
			{
				return false;
			}
		}

		internal static EnemyNetworkEntity FindBeggingEnemy(SimulationIteration iter, PlayerEntity bot, float maxDist)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<BeggingIconEntity> icons);
				if (icons == null)
				{
					return null;
				}
				EnemyNetworkEntity best = null;
				float bestD = maxDist;
				for (int i = 0; i < icons.RestrictedCount; i++)
				{
					EnemyNetworkEntity e = icons[i] != null ? icons[i].m_enemy(iter) : null;
					if (e == null || e.IsRecruit)
					{
						continue;
					}
					float d = (Flatten(e.Position) - Flatten(bot.Position)).magnitude;
					if (d < bestD)
					{
						bestD = d;
						best = e;
					}
				}
				return best;
			}
			catch
			{
				return null;
			}
		}

		/// <summary>True when a begging-icon exists for this (possibly already held) enemy.</summary>
		internal static bool IsBeggingNow(SimulationIteration iter, EnemyNetworkEntity en)
		{
			if (en == null)
			{
				return false;
			}
			if (IsBegging(en))
			{
				return true;
			}
			try
			{
				iter.GetEntities(out IRestrictedList<BeggingIconEntity> icons);
				if (icons == null)
				{
					return false;
				}
				for (int i = 0; i < icons.RestrictedCount; i++)
				{
					if (icons[i] != null && icons[i].m_enemyNetID == en.NetID)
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

		private static readonly uint[] _begLastId = new uint[3];
		private static readonly string[] _begLastMark = new string[3];
		private static readonly string[] _begLastText = new string[3];

		private static void BegLog(int slot, uint targetId, string mark, string text)
		{
			int ci = Mathf.Clamp(slot, 0, 2);
			if (_begLastId[ci] == targetId && _begLastMark[ci] == mark && _begLastText[ci] == text)
			{
				return;
			}
			_begLastId[ci] = targetId;
			_begLastMark[ci] = mark;
			_begLastText[ci] = text;
			try
			{
				Telemetry.BotMark(slot, mark, text);
			}
			catch
			{
			}
			BotLog.Info("P" + (slot + 2) + " " + mark + ": " + text);
		}

		private static string RecruitDataName(EnemyNetworkEntity en)
		{
			try
			{
				RecruitData d = en.m_enemyData.m_recruitData;
				if (d != null)
				{
					return d.name;
				}
			}
			catch
			{
			}
			return NameOf(en);
		}

		/// <summary>
		/// 0.26.0: is this begging enemy's recruit already unlocked in the roster? The roster is the save slot's
		/// singleton inventory (the same list PlayerEntityMasterIdle adds to when LT / RT recruits a begging enemy).
		/// Returns 1 = unlocked, 0 = not unlocked, -1 = could not read.
		/// </summary>
		private static int RecruitUnlockedState(SimulationIteration iter, PlayerEntity bot, EnemyNetworkEntity en)
		{
			try
			{
				RecruitData d = en.m_enemyData.m_recruitData;
				PlayerControllerEntity pc = bot.Controller(iter) as PlayerControllerEntity;
				SaveSlotEntity ss = pc != null ? pc.SaveSlot(iter) : null;
				SingletonHashedInventory inv = ss != null ? ss.m_data.m_singletonInventory : null;
				if (d == null || inv == null)
				{
					return -1;
				}
				return inv.Count(d.Hash) > 0 ? 1 : 0;
			}
			catch
			{
				return -1;
			}
		}

		/// <summary>Fallback when the roster cannot be read: is any player (human or bot) carrying this recruit?</summary>
		private static bool RecruitEquippedByAnyone(SimulationIteration iter, EnemyNetworkEntity en)
		{
			try
			{
				int hash = en.m_enemyData.m_recruitData.Hash;
				iter.GetEntities(out IRestrictedList<PlayerEntity> list);
				if (list == null)
				{
					return false;
				}
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					PlayerEntity p = list[i];
					PlayerControllerEntity pc = p != null ? p.Controller(iter) as PlayerControllerEntity : null;
					if (pc != null && pc.m_playerData != null && (pc.m_playerData.m_recruit1Hash == hash || pc.m_playerData.m_recruit2Hash == hash))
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

		/// <summary>0.26.0: Only yield a begging enemy to P1 if P1 is holding it or P1 has an empty ally slot and is nearby.</summary>
		private static bool LeaveForLead(SimulationIteration iter, PlayerEntity lead, EnemyNetworkEntity beg, float width)
		{
			if (!LeadAlive(iter, lead) || beg == null)
			{
				return false;
			}
			try
			{
				IMaster mi = lead.StateMachine != null ? lead.StateMachine.GetCurrentStateAs<IMaster>() : null;
				if (mi != null && mi.Slave(iter) == beg)
				{
					return true;
				}
			}
			catch
			{
			}
			bool leadFree1;
			if (!SlotsFree(iter, lead, out leadFree1))
			{
				return false;
			}
			float leadD = (Flatten(lead.Position) - Flatten(beg.Position)).magnitude;
			return leadD < width * 10f;
		}

		/// <summary>0.26.0: Choose LT/RT to recruit a begging enemy (empty slot, or RT to unlock a newly unlockable recruit).</summary>
		private static bool PickRecruitButton(SimulationIteration iter, PlayerEntity bot, EnemyNetworkEntity en, out PlayerInput btn, out string why)
		{
			btn = PlayerInput.RBumper2;
			why = "";
			if (en == null)
			{
				return false;
			}
			try
			{
				if (!en.CanBeRecruited() || en.m_enemyData.m_recruitData == null)
				{
					return false;
				}
			}
			catch
			{
				return false;
			}
			bool free1;
			if (SlotsFree(iter, bot, out free1))
			{
				btn = free1 ? PlayerInput.LBumper2 : PlayerInput.RBumper2;
				why = free1 ? "slot 1 (LT)" : "slot 2 (RT)";
				return true;
			}
			int unlocked = RecruitUnlockedState(iter, bot, en);
			if (unlocked == 0 || (unlocked < 0 && !RecruitEquippedByAnyone(iter, en)))
			{
				btn = PlayerInput.RBumper2;
				why = "unlock new recruit (RT)";
				return true;
			}
			return false;
		}

		/// <summary>Logs why a begging enemy is not being recruited, once per bot each time the reason (or the enemy) changes.</summary>
		private static void RecruitSkipLog(BotSession session, Memory mem, EnemyNetworkEntity beg, string reason)
		{
			string key = (beg != null ? beg.NetID.ToString() : "0") + "|" + reason;
			if (mem.RecruitSkipKey == key)
			{
				return;
			}
			mem.RecruitSkipKey = key;
			string text = (beg != null ? RecruitDataName(beg) + ": " : "") + reason;
			BotLog.Info("P" + session.DisplaySlot + " recruit_skip: " + text);
			try
			{
				Telemetry.BotMark(session.SlotIndex, "recruit_skip", text);
			}
			catch
			{
			}
		}

		private static string RecruitTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem)
		{
			int slot = session.SlotIndex;
			EnemyNetworkEntity beg = FindBeggingEnemy(iter, bot, width * 14f);
			if (beg == null)
			{
				mem.BegId = 0;
				mem.BegWalkLogId = 0;
				EnemyNetworkEntity farBeg = FindBeggingEnemy(iter, bot, 9999f);
				if (farBeg != null)
				{
					RecruitSkipLog(session, mem, farBeg, "begging enemy is farther than 14 character widths");
				}
				else
				{
					mem.RecruitSkipKey = "";
				}
				return null;
			}
			PlayerInput btn;
			string why;
			if (!PickRecruitButton(iter, bot, beg, out btn, out why))
			{
				string r = "no recruit button: ";
				try
				{
					if (!beg.CanBeRecruited() || beg.m_enemyData.m_recruitData == null)
					{
						r += "it cannot be recruited";
					}
					else
					{
						r += "both ally slots are full and this recruit is already unlocked";
					}
				}
				catch
				{
					r += "recruit data could not be read";
				}
				RecruitSkipLog(session, mem, beg, r);
				return null;
			}
			if (mem.BegId != beg.NetID)
			{
				mem.BegId = beg.NetID;
				mem.BegSince = now;
				mem.RecruitTries = 0;
			}
			if (IsBanned(mem, beg.NetID, now) || now < mem.RecruitDoneUntil)
			{
				RecruitSkipLog(session, mem, beg, IsBanned(mem, beg.NetID, now) ? "this begging enemy is banned for a while (earlier recruit attempt failed)" : "waiting after a recruit");
				return null;
			}
			if (LeaveForLead(iter, lead, beg, width))
			{
				RecruitSkipLog(session, mem, beg, "leaving it for P1 (P1 is holding it, or P1 has an empty ally slot and is within 10 widths)");
				return null;
			}
			bool leadHasSlot = false;
			try
			{
				bool lf1;
				leadHasSlot = LeadAlive(iter, lead) && SlotsFree(iter, lead, out lf1);
			}
			catch
			{
			}
			float waitSec = leadHasSlot ? 1.6f : 0.4f;
			if (now - mem.BegSince < waitSec)
			{
				RecruitSkipLog(session, mem, beg, "waiting " + waitSec.ToString("0.0") + " s before going (P1 " + (leadHasSlot ? "has" : "has no") + " free ally slot)");
				return null;
			}
			if (_recruitClaimSlot >= 0 && _recruitClaimSlot != slot && now < _recruitClaimUntil)
			{
				RecruitSkipLog(session, mem, beg, "another bot (P" + (_recruitClaimSlot + 2) + ") is already going for it");
				return null;
			}
			_recruitClaimSlot = slot;
			_recruitClaimUntil = now + 3f;
			if (now - mem.BegSince > 14f)
			{
				BanId(mem, slot, beg.NetID, now, 40f, "recruit: could not grab it");
				RecruitSkipLog(session, mem, beg, "gave up: could not grab it within 14 s");
				return null;
			}
			Vector3 tp = beg.Position;
			Vector3 d = tp - bot.Position;
			d.y = 0f;
			if (mem.ApproachId != beg.NetID)
			{
				mem.ApproachId = beg.NetID;
				mem.ApproachBest = d.magnitude;
				mem.ApproachAt = now;
			}
			else if (d.magnitude < mem.ApproachBest - 0.3f)
			{
				mem.ApproachBest = d.magnitude;
				mem.ApproachAt = now;
			}
			else if (now - mem.ApproachAt > 4f)
			{
				BanId(mem, slot, beg.NetID, now, 40f, "recruit: cannot reach it");
				RecruitSkipLog(session, mem, beg, "gave up: no progress toward it for 4 s");
				return null;
			}
			bool blocked = MoveToward(session, bot, tp, width, now, mem, sprint: d.magnitude > width * 4f, jumpIfStuck: false);
			if (blocked)
			{
				BanId(mem, slot, beg.NetID, now, 40f, "recruit: blocked on the way");
				RecruitSkipLog(session, mem, beg, "gave up: blocked on the way");
				return null;
			}
			mem.RecruitSkipKey = "";
			if (mem.BegWalkLogId != beg.NetID)
			{
				mem.BegWalkLogId = beg.NetID;
				BegLog(slot, beg.NetID, "recruit_begging", "walking up to " + RecruitDataName(beg) + " (" + why + ")");
			}
			return "recruiting " + NameOf(beg);
		}

		/// <summary>Called by HoldTick when the held enemy is begging. Returns an action label (null = let it go).</summary>
		private static string RecruitHeld(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, EnemyNetworkEntity en, float now, Memory mem)
		{
			if (mem.RecruitTries >= 6)
			{
				return null;
			}
			PlayerInput btn;
			string why;
			if (!PickRecruitButton(iter, bot, en, out btn, out why))
			{
				return null;
			}
			if (LeaveForLead(iter, lead, en, width) && (Flatten(lead.Position) - Flatten(bot.Position)).magnitude < width * 5f)
			{
				return null;
			}
			if (now >= mem.RecruitNext)
			{
				session.Press(btn);
				mem.RecruitNext = now + 0.45f;
				mem.RecruitTries++;
				BegLog(session.SlotIndex, en.NetID, "recruit_begging", "recruiting held " + RecruitDataName(en) + " via " + why);
			}
			return "recruiting (calling " + NameOf(en) + " over)";
		}

		// ---------- calling the bot's own ally ----------

		/// <summary>
		/// A bot that recruited an ally (grabbed a begging enemy, LT / RT) calls it in like a player: PlayerControllerEntity
		/// spawns the recruit when LBumper2 / RBumper2 is pressed, the slot has a recruit with health, the cooldown is 0, the
		/// character stands on the ground, is not in a door or holding somebody, and has health. The bot waits for a real fight
		/// (2+ enemies close, or 1 close and its health under half) so the recruit is not wasted.
		/// </summary>
		private static void CallAllyTick(BotSession session, SimulationIteration iter, PlayerEntity bot, float width, float now, Memory mem, float hp)
		{
			if (now < mem.NextAllyCall)
			{
				return;
			}
			try
			{
				PlayerControllerEntity pc = bot.Controller(iter) as PlayerControllerEntity;
				if (pc == null || pc.m_playerData == null)
				{
					return;
				}
				bool r1 = pc.m_playerData.m_recruit1Hash != 0 && pc.m_playerData.m_recruit1Health > 0 && pc.m_playerData.m_recruit1Cooldown <= 0f && pc.m_recruit1(iter) == null;
				bool r2 = pc.m_playerData.m_recruit2Hash != 0 && pc.m_playerData.m_recruit2Health > 0 && pc.m_playerData.m_recruit2Cooldown <= 0f && pc.m_recruit2(iter) == null;
				if (!r1 && !r2)
				{
					return;
				}
				if (!bot.IsGrounded || bot.IsInDoor || bot.StateMachine.GetCurrentStateAs<IMaster>() != null)
				{
					return;
				}
				int close = CountNearbyEnemies(iter, bot, width * 2f);
				if (close < 2 && !(close >= 1 && hp < 0.5f))
				{
					return;
				}
				session.Press(r1 ? PlayerInput.LBumper2 : PlayerInput.RBumper2);
				mem.NextAllyCall = now + 3f;
				Telemetry.BotMark(session.SlotIndex, "ally_call", "calling recruit " + (r1 ? "1 (LT)" : "2 (RT)") + ", " + close + " enemies close");
			}
			catch
			{
			}
		}
	}
}
