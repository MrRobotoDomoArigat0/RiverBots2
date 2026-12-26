using System;
using System.Collections.Generic;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.Rollback.Components.Bosses.Sabu;
using RCG.UI;
using RCG.UI.Screens;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// In-game brain: spaced follow slots, fighting, pickups, revives, and auto-continue.
	/// Inputs are applied through <see cref="BotSession"/> using the same masks the game reads.
	/// </summary>
	internal static partial class BotAI
	{
		private const float DebugInterval = 1.5f;

		private static readonly Dictionary<int, Memory> _mem = new Dictionary<int, Memory>();
		private static readonly BotMove FallbackSpecial = new BotMove { Name = "Special", Buttons = "Special(B)", Special = true, Type = DisplayData.MoveType.Special };
		private static float _lastAutoContinue = -10f;

		private sealed class Memory
		{
			public string LastAction = "";
			public float LastDebug;
			public float NextAttack;
			public int ComboStep;
			public float JumpUntil;
			public float NextJump;
			public float StuckSince = -1f;
			public Vector3 LastPos;
			public uint TargetId;
			// 0.9.0 logging context (valid for the current tick only)
			public EnemyNetworkEntity Target;
			public float TDist;
			public float TDx;
			public float TDz;
			public bool StuckActive;
			public int Slot;
			// 0.10.0
			public float SlotBlockedUntil;
			// 0.18.0 formation
			public bool FormResting;
			public int FormShrink;
			public float FormShrinkAt = -99f;
			public float FormShrinkBumpAt = -99f;
			public int FormLastDir;
			public int FormLastRank = -1;
			public int FormLastShrink;
			public int FormLastStage = -1;
			public float FormLogAt = -99f;
			public bool FormDead;
			public int StuckJumps;
			public float StuckJumpWindow;
			public Vector3 StuckJumpPos;
			public float GiveUpJumpsUntil;
			public float BlockHoldUntil;
			public uint ParryThreatId;
			public float ParryLead;
			public bool ParryTried;
			public bool WasParry;
			public bool WasBlockReact;
			public bool WasCatch;
			public bool WasInDoor;
			public float LeadNotInDoorSince = -1f;
			public float NextCancel;
			public float DoorSince = -1f;
			public float DoorGiveUpUntil;
			public float NextDodge;
			public bool ParryEasyAttempt = true;
			// 0.11.0
			public readonly Dictionary<uint, float> Ban = new Dictionary<uint, float>();
			public float NextParry;
			public float ParryWinStart;
			public int ParryWinCount;
			public bool ParrySkipLogged;
			public float NextBlock;
			public float NextSpecial;
			public float SpecialCheckAt;
			public float SpecialBefore;
			public float SpecialOffUntil;
			public int SpecialFails;
			public uint ApproachId;
			public float ApproachBest;
			public float ApproachAt;
			public uint SwingId;
			public int SwingCount;
			public float SwingHp;
			public uint PickId;
			public float PickSince;
			public float PickProgressAt;
			public float PickBest;
			public float PickOverlapSince;
			public float NextPickPress;
			public int PickPresses;
			public uint ReviveId;
			public float ReviveHp0 = -1f;
			public float ReviveSince;
			public float ReviveStayLogAt;
			public float HeatJumpUntil;
			public float NextHeatMark;
			public float ReviveGiveUpUntil;
			public float ReviveProgressAt;
			public float ReviveBest;
			public float FleeUntil;
			public float FleeBlockedUntil;
			// 0.14.0 boss fights: lane dodging, committed retreat, ally strafe cap
			public float AvoidUntil;
			public float AvoidZ;
			public float AvoidHalf;
			public float AvoidX0;
			public float AvoidX1;
			public float SideUntil;
			public float SideGoalZ;
			public int SideDir = 1;
			public float SideFlipUntil;
			public float SideLastZ;
			public float SideStuckSince = -1f;
			public float NextLaneRoll;
			public float NextLaneMark;
			public bool RetreatSet;
			public float RetreatThreatAt;
			public Vector3 RetreatGoal;
			public float RetreatUntil;
			public float RetreatSince = -1f;
			public string RetreatKind = "";
			public float NextLowBlock;
			public float LowBlockUntil;
			public float RepoSince = -1f;
			public float PunchUntil;
			public float RepoBlockUntil;
			public int RepoDir;
			public float FleeStuckSince = -1f;
			public float CrowdUntil;
			public float CrowdCooldownUntil;
			public float NextHoldHit;
			public int HoldHits;
			public float NextReleaseHold;
			public int ReviveHits;
			// 0.15.0 revive
			public int ReviveContacts;
			public bool WasBodyHit;
			public float ReviveActiveAt = -99f;
			public float ReviveBusySince = -1f;
			public float RevivePressAt;
			public float ReviveSeenAt;
			public float ReviveStartedAt;
			public int RevivePresses;
			public bool ReviveAimLogged;
			// 0.12.0 steering (hysteresis / wall slide / pits)
			public int SteerX;
			public int SteerZ;
			public float SteerXAt;
			public float SteerZAt;
			public float SlideUntil;
			public int SlideSign = 1;
			public bool SlideAxisX;
			public int SlideTries;
			public float SlideWindowAt;
			public float PitBlockedSince = -1f;
			public float PitJumpUntil;
			public float PitJumpNext;
			public int PitJumps;
			public float TargetSince;
			// 0.12.0 shop / menus
			public float ShopSince = -1f;
			public float ShopNext;
			public int ShopPlan = -2;
			public int ShopMoney0;
			public int ShopAttempts;
			public int ShopNav;
			public bool ShopBought;
			public bool ShopLogged;
			public float ShopSubSince = -1f;
			public int ShopSubTries;
			public string ShopWhy = "";
			public bool ShopAnyBought;
			public int ShopAction;
			public int ShopItemHash;
			public int ShopGearBuys;
			public object ShopLastSub;
			public float NextQuickItem;
			// 0.12.0 world: breakables / ledge / loot / recruits
			public uint BreakId;
			public float BreakSince;
			public float BreakProgressAt;
			public float BreakHealth;
			public float BreakBest;
			public float BreakNextHit;
			// 0.23.0 props: bed bouncing / punching bag
			public int PropMode;
			public float PropSince;
			public float PropProgressAt;
			public float PropBest;
			public int BedIndex;
			public int BedBounces;
			public int BedGoal;
			public bool BedWasBounce;
			public float BedJumpAt;
			public float BedSide;
			public float BedRestUntil;
			public uint BagId;
			public int BagHits;
			public float BagNextHit;
			public float BagBest;
			public float BagRestUntil;
			// 0.23.0 hideout recruit station
			public int HrMode;
			public float HrSince;
			public float HrNext;
			public float HrRestUntil;
			public float HrBest;
			public float HrProgressAt;
			public int HrPicks;
			public int HrWantSlot;
			public int HrWantHash;
			public int HrNavSteps;
			public bool HrMenuSeen;
			public bool HrClosing;
			public int HrLastDir;
			public object HrLastCur;
			public int HrStuckCount;
			public int BreakHits;
			public uint LedgeId;
			public float LedgeSince;
			public float LedgeNextJump;
			public int LedgeJumps;
			public float LedgeBest;
			public float LedgeProgressAt;
			public uint LootId;
			public float NextWorldScan;
			public float LedgeClaimCheck;
			public uint BegId;
			public uint BegWalkLogId;
			public float BegSince;
			public float RecruitNext;
			public int RecruitTries;
			public float RecruitDoneUntil;
			// 0.27.0 carried enemy throw + minigame state
			public uint CarryThrowLogId;
			public float NextCarryThrow;
			// carried enemy: when this carry started, when the throw-away aim started
			public uint CarryId;
			public float CarrySince;
			public float CarryThrowSince = -1f;
			public bool CarryFightLogged;
			// recruit skip logging (once per reason change)
			public string RecruitSkipKey = "";
			// electric floor scene: stay close to P1
			public float NextFloorCloseLog;
			// test28 electric floor panel dodge
			public Vector3 FloorLastPos;
			public bool FloorLastPosValid;
			public float FloorDodgeSince = -1f;
			public float NextFloorDodgeLog;
			public int DansuRound = -1;
			public int DansuLastIdx = -1;
			public string MinigameLogTag = "";
			public float NextHazardLog;
			// 0.12.0 moves
			public float MovesAt;
			public string MovesSig = "";
			public float NextAerialSpecial;
			public float NextRunSpecial;
			public float NextGrabSpecial;
			public int HeavyRot;
			public int SpecialRot;
			public float NextDirSpecial;
			// 0.26.0 Phase A bosses, charged heavy guard-break, launcher->aerial finisher
			public float ChargeHeavyUntil;
			public float NextGuardBreakLog;
			public float NextAerialFinisher;
			public int LauncherRot;
			public float NextBossLog;
			public float LeadDist;
			public string CharSeen = "";
			// 0.13.0
			public int StageSeen = -1;
			public float StageSeenAt;
			public bool PitsLogged;
			public readonly Dictionary<uint, float> Dead = new Dictionary<uint, float>();
			public readonly Dictionary<uint, float> PickSpent = new Dictionary<uint, float>();
			public float PickLastAt;
			public float PosAt;
			public int PosCount;
			public readonly float[] PosX = new float[16];
			public readonly float[] PosZ = new float[16];
			public readonly float[] PosT = new float[16];
			public float OscMarkAt;
			public bool LeadFalling;
			public bool SelfFalling;
			public int Whiffs;
			public float NextJumpAtkMark;
			public float NextOffscreenMark;
			public float SpecialBusyUntil;
			public float SpecialHoldUntil;
			public int SpecialMore;
			public float SpecialMoreAt;
			public float NextAllyCall;
			public string SpecialState = "";
			public float NextTurn;
		}

		private static Memory Mem(int localId)
		{
			Memory m;
			if (!_mem.TryGetValue(localId, out m))
			{
				m = new Memory();
				m.Slot = localId - 1;
				_mem[localId] = m;
			}
			return m;
		}

		public static void Reset(int localId)
		{
			_mem.Remove(localId);
			FormReset(localId - 1);
		}

		public static string Tick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, string skill, bool autoContinue, bool debug)
		{
			if (session == null || iter == null || bot == null)
			{
				return "waiting";
			}
			Memory m0 = Mem(session.LocalId);
			m0.Target = null;
			m0.TDist = 0f;
			m0.TDx = 0f;
			m0.TDz = 0f;
			m0.StuckActive = false;
			string cls = SafeClass(bot);
			if (cls != m0.CharSeen)
			{
				m0.CharSeen = cls;
				BotLog.Info("P" + session.DisplaySlot + " (local id " + session.LocalId + ") is playing " + cls);
				Telemetry.BotMark(session.SlotIndex, "who", cls + " (local id " + session.LocalId + ")");
			}
			string label = TickCore(session, iter, bot, lead, skill, autoContinue, debug);
			FormNoteAction(session.SlotIndex, label, Time.unscaledTime);
			if (Telemetry.BotsActive)
			{
				try
				{
					Vector3 bp = bot.Position;
					float leadDist = lead != null ? (Flatten(lead.Position) - Flatten(bp)).magnitude : -1f;
					EnemyNetworkEntity t = m0.Target;
					Telemetry.BotTick(session.SlotIndex, label, t != null ? NameOf(t) : "", t != null ? t.NetID : 0u,
						m0.TDist, m0.TDx, m0.TDz, m0.StuckActive, bp.x, bp.z, leadDist);
				}
				catch
				{
				}
			}
			m0.Target = null;
			return label;
		}

		private static int AggressionLevel()
		{
			try
			{
				IniConfig cfg = Plugin.Instance != null ? Plugin.Instance.Config : null;
				if (cfg != null && !string.IsNullOrEmpty(cfg.Aggression))
				{
					if (cfg.Aggression.Equals("Low", StringComparison.OrdinalIgnoreCase)) return -1;
					if (cfg.Aggression.Equals("High", StringComparison.OrdinalIgnoreCase)) return 1;
				}
			}
			catch
			{
			}
			return 0;
		}

		private static string TickCore(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, string skill, bool autoContinue, bool debug)
		{

			session.ClearMotion();
			Memory mem = Mem(session.LocalId);
			bool normal = skill != null && skill.Equals("Normal", StringComparison.OrdinalIgnoreCase);
			float now = Time.unscaledTime;

			try
			{
				if (TryAutoContinue(autoContinue, session.DisplaySlot == 2, now))
				{
					LogMaybe(debug, session, mem, now, "auto-continue");
					return "auto-continue";
				}

				// 0.12.0: shop / dojo menus are per player. On the bot's own turn it picks (or skips) and leaves; never stuck.
				string shopAct = ShopTick(session, iter, bot, now, mem);
				if (shopAct != null)
				{
					LogMaybe(debug, session, mem, now, shopAct);
					return shopAct;
				}

				// 0.23.0: hideout Recruits menu (before WorldLockedReason, like the shop)
				string hrAct = HideoutRecruitMenuTick(session, iter, bot, now, mem);
				if (hrAct != null)
				{
					LogMaybe(debug, session, mem, now, hrAct);
					return hrAct;
				}

				string locked = WorldLockedReason(iter, lead, bot);
				if (locked != null)
				{
					// log a skipped begging enemy while a menu / phone / dialog holds the bots
					try
					{
						EnemyNetworkEntity lockedBeg = FindBeggingEnemy(iter, bot, CharWidth(bot) * 14f);
						if (lockedBeg != null)
						{
							RecruitSkipLog(session, mem, lockedBeg, "bots are paused by: " + locked);
						}
					}
					catch
					{
					}
					LogMaybe(debug, session, mem, now, locked);
					return locked;
				}

				// 0.27.0: minigame guard (Ultra Dance select/play/spectate, Weightlifting, Try Again prompts; exempts Beanball)
				string mgAct = MinigameTick(session, iter, bot, now, mem);
				if (mgAct != null)
				{
					LogMaybe(debug, session, mem, now, mgAct);
					return mgAct;
				}

				if (bot.GetStamina(iter) <= 0f
				    || bot.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie>() != null
				    || bot.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie_Down>() != null)
				{
					LogMaybe(debug, session, mem, now, "downed");
					return "downed";
				}

				float width = CharWidth(bot);
				RefreshPits(iter);
				StageCheck(mem);
				SamplePosition(bot, now, mem);
				LearnPit(bot, mem, width, now, "self");
				if (lead != null)
				{
					LearnPit(lead, mem, width, now, "P1");
				}
				// 0.27.0: remember where P1 jumped up onto ledges (trucks, crates, couches...)
				RecordLeadStepUps(lead, now);
				LogPitsOnce(mem);
				mem.LeadDist = lead != null ? (Flatten(lead.Position) - Flatten(bot.Position)).magnitude : 0f;
				bool diamond = FormationOn();
				mem.FormDead = diamond;
				FormObserve(lead, bot, now, session.SlotIndex);
				Vector3 slot = diamond ? FormationSlot(session, lead, width, now, mem) : FollowSlot(lead, session.SlotIndex, width);
				slot = Separate(iter, bot, slot, width, diamond ? 1.3f : 1.6f);
				// 0.12.0: never wait over a pit (test11: Billy's spot was above a hole and he kept falling in)
				slot = SafeSlot(slot, lead.Position, width);
				// 0.14.0/0.26.0: boss fight: the waiting spots are spread wider across the depth lanes
				if (FindBoss(iter) != null)
				{
					slot.z = lead.Position.z + (slot.z - lead.Position.z) * 1.7f;
					slot = SafeSlot(slot, lead.Position, width);
				}
				if (diamond)
				{
					slot = FormClamp(slot, lead.Position, width);
				}
				// 0.32.0 warehouse: a conveyor belt is only about 0.7 deep, narrower than the formation depth spacing.
				// Wait on P1's own depth so the slot is not off the belt.
				if (lead != null && IsWarehouse())
				{
					slot.z = lead.Position.z;
				}

				float hp = SafeRatio(bot.GetStamina(iter), bot.MaxStamina(iter));
				float special = SafeRatio(bot.GetSpecial(iter), bot.MaxSpecial(iter));
				int agg = AggressionLevel();
				float lowHpCut = (normal ? 0.30f : 0.38f) - agg * 0.08f;
				bool lowHp = hp < lowHpCut;

				CheckSpecialResult(session, mem, special, now);
				SpecialFollowUp(session, bot, now, mem);

				// 0.11.0: holding a grabbed enemy: attack it / throw it (or recruit a begging one).
				string holding = HoldTick(session, iter, bot, lead, width, now, mem);
				if (holding != null)
				{
					LogMaybe(debug, session, mem, now, holding);
					return holding;
				}

				// Provie's ground laser (heat wave) covers the whole depth, so jump over it instead of sidestepping
				string heatAct = HeatWaveJumpTick(session, iter, bot, width, now, mem);
				if (heatAct != null)
				{
					LogMaybe(debug, session, mem, now, heatAct);
					return heatAct;
				}

				// 0.14.0: out of the lane of a charging bodyguard / Ken's dash / bullets / gunmen (test13: 13 + 5 + 34 hits)
				string laneAct = LaneDodgeTick(session, iter, bot, width, now, mem);
				if (laneAct != null)
				{
					LogMaybe(debug, session, mem, now, laneAct);
					return laneAct;
				}

				// 0.15.0: Bean Ball Blitz (dodgeball minigame): fetch a ball, line up, throw; the brawl logic is off while it is on
				string bean = BeanballTick(session, iter, bot, lead, width, normal, now, mem, hp);
				if (bean != null)
				{
					LogMaybe(debug, session, mem, now, bean);
					return bean;
				}

				// Reviving a body: ordinary blocks / parries / dodge rolls no longer pull the bot off it (test28 Provie loss).
				// A dodge roll that is already under way is left to finish; Provie's ground laser is jumped by HeatWaveJumpTick above.
				bool reviveBusy = ReviveInProgress(iter, bot, mem, hp, now);
				bool rolling = false;
				if (reviveBusy)
				{
					try
					{
						rolling = bot.StateMachine.GetCurrentStateAs<PlayerEntityDodge>() != null;
					}
					catch
					{
					}
				}
				string defend = (reviveBusy && !rolling) ? null : DefenseTick(session, iter, bot, width, normal, now, mem, hp);
				if (defend != null)
				{
					LogMaybe(debug, session, mem, now, defend);
					return defend;
				}

				// 0.26.0: active boss gimmicks (Marian acid platforms, Sabu KiBlast/clones, Primo getup burst, Helicopter grenades)
				string bossAct = BossTick(session, iter, bot, lead, width, normal, now, mem, hp);
				if (bossAct != null)
				{
					LogMaybe(debug, session, mem, now, bossAct);
					return bossAct;
				}

				// 0.15.0: P1 is on a higher ledge and walking does not get there: probe for a wall and wall-jump up
				// 0.27.0: skipped while the ledge-follow climb wants to run (it gets its turn after the fight check)
				string climbAct = LedgeClimbWanted(session, iter, bot, lead, width, now, hp) ? null : ClimbTick(session, iter, bot, lead, width, now, mem, hp);
				if (climbAct != null)
				{
					LogMaybe(debug, session, mem, now, climbAct);
					return climbAct;
				}

				// 0.30.0: World_3_Nightclub upstairs exit: finish climbing onto the top floor before walking to the door
				if (IsNightclubTopClimb(bot, lead) && CountNearbyEnemies(iter, bot, width * 5f) == 0)
				{
					string clubClimb = LedgeFollowTick(session, iter, bot, lead, width, now, mem, hp);
					if (clubClimb != null)
					{
						LogMaybe(debug, session, mem, now, clubClimb);
						return clubClimb;
					}
				}

				string doorAct = DoorTick(session, iter, bot, lead, width, now, mem);
				if (doorAct != null)
				{
					LogMaybe(debug, session, mem, now, doorAct);
					return doorAct;
				}

				// Electric floor scene (Robot Club entrance): stay close to P1 (fallback, panel avoidance not built yet)
				string floorClose = FloorPanelTick(session, iter, bot, lead, width, now, mem);
				if (floorClose != null)
				{
					LogMaybe(debug, session, mem, now, floorClose);
					return floorClose;
				}

				// 0.11.0: "Don't die on me": a downed player is revived by hitting the body, so this comes before fighting.
				string revive = ReviveTick(session, iter, bot, width, now, mem, hp);
				if (revive != null)
				{
					LogMaybe(debug, session, mem, now, revive);
					return revive;
				}

				// 0.31.0: player one is on "Please wait..." (revive chance gone). Go to an unlocked exit once the fight lock is gone.
				bool pleaseWait = LeadPleaseWait(iter, lead);
				NotePleaseWait(session, pleaseWait);
				if (pleaseWait)
				{
					string exitAct = PleaseWaitExitTick(session, iter, bot, width, now, mem);
					if (exitAct != null)
					{
						LogMaybe(debug, session, mem, now, exitAct);
						return exitAct;
					}
				}

				// 0.11.0: eat when hurt. Food is picked up by touching it (no button), so walk onto it exactly.
				if (hp < 0.65f)
				{
					PickupEntity food = FindFood(iter, bot, width * (hp < 0.4f ? 16f : 10f), mem, now);
					if (food != null)
					{
						float fd = (Flatten(food.Position) - Flatten(bot.Position)).magnitude;
						int adj = CountNearbyEnemies(iter, bot, width * 1.8f);
						if (hp < 0.4f || adj == 0 || fd < width * 2.5f)
						{
							string act = ReachItem(session, bot, food.NetID, food.DetectionBounds, width, now, mem, "grabbing food", false, 10f);
							if (act != null)
							{
								LogMaybe(debug, session, mem, now, act);
								return act;
							}
						}
					}
				}

				// 0.30.0: if still low health and no ground food grabbed, cycle right stick to a bot-stored healing item and click R3
				QuickItemTick(session, iter, bot, hp, now, mem);

				// 0.31.0: low-health retreat and crowded retreat removed. Bots keep fighting.
				// The Primo burst dodge stays in BossTick.

				// 0.11.0: weapons only when nobody is on top of us; every attempt is time boxed and bannable.
				// 0.27.0: no weapon pickups while P1 is up on a ledge (test26 screenshot: Marian grabbed the couch P1 used as a step)
				if (bot.HeldWeapon(iter) == null && CountNearbyEnemies(iter, bot, width * 5f) == 0
				    && !LedgeClimbWanted(session, iter, bot, lead, width, now, hp))
				{
					WeaponEntity weapon = FindFreeWeapon(iter, bot, width * 7f, mem, now);
					if (weapon != null)
					{
						string act = ReachItem(session, bot, weapon.NetID, weapon.DetectionBounds, width, now, mem, "picking up weapon", true, 7f);
						if (act != null)
						{
							LogMaybe(debug, session, mem, now, act);
							return act;
						}
					}
				}

				// 0.12.0: quiet-time jobs (recruit a begging enemy, loose money, ledge items, breakables)
				// 0.27.0: quiet-time jobs wait while we are following P1 up a ledge
				if (hp < 0.3f || LedgeClimbWanted(session, iter, bot, lead, width, now, hp))
				{
					EnemyNetworkEntity gatedBeg = FindBeggingEnemy(iter, bot, width * 14f);
					if (gatedBeg != null)
					{
						RecruitSkipLog(session, mem, gatedBeg, hp < 0.3f ? "bot health is under 30 %, quiet-time jobs (recruiting) wait" : "following P1 up a ledge, quiet-time jobs (recruiting) wait");
					}
				}
				if (hp >= 0.3f && !LedgeClimbWanted(session, iter, bot, lead, width, now, hp))
				{
					string job = WorldTasks(session, iter, bot, lead, width, now, mem, hp);
					if (job != null)
					{
						LogMaybe(debug, session, mem, now, job);
						return job;
					}
				}

				// 0.13.0: call in the bot's own recruited ally (LT / RT) when a fight is on
				CallAllyTick(session, iter, bot, width, now, mem, hp);

				uint prevTarget = mem.TargetId;
				EnemyNetworkEntity target = PickTarget(iter, bot, lead, session.SlotIndex, width, mem, now);
				_slotTarget[Mathf.Clamp(session.SlotIndex, 0, 2)] = target != null ? target.NetID : 0u;
				if (target != null && Targetable(iter, target))
				{
					mem.Target = target;
					if (Telemetry.BotsActive && target.NetID != prevTarget)
					{
						Vector3 td = target.Position - bot.Position;
						td.y = 0f;
						Telemetry.BotTarget(session.SlotIndex, NameOf(target), target.NetID, td.magnitude, CountNearbyEnemies(iter, bot, width * 6f));
					}
					// 0.31.0: low health no longer stays with the leader or holds back. Fight the target.
					string fight = Fight(session, iter, bot, lead, target, width, special, lowHp, normal, now, mem, slot);
					LogMaybe(debug, session, mem, now, fight);
					return fight;
				}

				// 0.31.0: player one on "Please wait..." and no exit to take yet: do not follow the body.
				if (pleaseWait)
				{
					LogMaybe(debug, session, mem, now, "please wait (not following)");
					return "please wait (not following)";
				}

				// 0.27.0: no target: if P1 is standing on a ledge above us, climb up after P1 instead of waiting below
				string ledgeUp = LedgeFollowTick(session, iter, bot, lead, width, now, mem, hp);
				if (ledgeUp != null)
				{
					LogMaybe(debug, session, mem, now, ledgeUp);
					return ledgeUp;
				}

				string follow = FollowSlotMove(session, bot, slot, width, now, mem, "following", lead);
				LogMaybe(debug, session, mem, now, follow);
				return follow;
			}
			catch (Exception ex)
			{
				BotLog.Error("P" + session.DisplaySlot + " AI tick failed: " + ex);
				return "error";
			}
		}

		private static void LogMaybe(bool debug, BotSession session, Memory mem, float now, string action)
		{
			if (action != mem.LastAction)
			{
				mem.LastAction = action ?? "";
				if (debug)
				{
					BotLog.Info("P" + session.DisplaySlot + " AI " + mem.LastAction);
					mem.LastDebug = now;
				}
				return;
			}
			if (debug && now - mem.LastDebug >= DebugInterval)
			{
				BotLog.Info("P" + session.DisplaySlot + " AI " + mem.LastAction);
				mem.LastDebug = now;
			}
		}

		private static bool TryAutoContinue(bool enabled, bool isLeadBot, float now)
		{
			if (!enabled || !isLeadBot || now - _lastAutoContinue < 1.25f)
			{
				return false;
			}
			try
			{
				ScreenManager sm = Singleton<ScreenManager>.instance;
				if (sm == null)
				{
					return false;
				}
				UI_Game_GameOver go = sm.Find<UI_Game_GameOver>();
				if (go == null || go.m_confirmSelection)
				{
					return false;
				}
				go.m_option = GameOverUIEntity.Option.Continue;
				go.ButtonInput(0, InputManager.Confirm);
				_lastAutoContinue = now;
				BotLog.Info("Auto-continue: confirmed Continue on the Game Over prompt.");
				return true;
			}
			catch (Exception ex)
			{
				BotLog.Error("Auto-continue failed: " + ex.Message);
				return false;
			}
		}

		private static string WorldLockedReason(SimulationIteration iter, PlayerEntity lead, PlayerEntity bot)
		{
			try
			{
				ScreenManager sm = Singleton<ScreenManager>.instance;
				if (sm != null)
				{
					if (sm.Find<UI_Cinematic>() != null || sm.Find<UI_CinematicBlocker>() != null)
					{
						return "cinematic";
					}
					if (sm.Find<UI_Dialog>() != null)
					{
						return "dialog";
					}
					if (sm.Find<UI_Shop>() != null)
					{
						return "shop";
					}
					if (sm.Find<UI_Tutorial>() != null)
					{
						return "tutorial";
					}
					if (sm.Find<UI_Iris>() != null || sm.Find<UI_Loading>() != null)
					{
						return "transition";
					}
					if (sm.Find<UI_CellPhone>() != null)
					{
						return "phone";
					}
					if (sm.Find<UI_Game_GameOver>() != null)
					{
						return "game over";
					}
				}
			}
			catch
			{
			}

			try
			{
				if (iter.GetFirst<GameOverUIEntity>() != null)
				{
					return "game over";
				}
				if (iter.GetFirst<PauseGameplayEntity>() != null)
				{
					return "paused";
				}
			}
			catch
			{
			}

			try
			{
				IController leadCtl = lead != null ? lead.Controller(iter) : null;
				IController botCtl = bot != null ? bot.Controller(iter) : null;
				if ((leadCtl != null && leadCtl.MenuType != 0) || (botCtl != null && botCtl.MenuType != 0))
				{
					return "menu";
				}
			}
			catch
			{
			}
			return null;
		}

		internal static float CharWidth(PlayerEntity ent)
		{
			try
			{
				float w = ent.WorldColliderBounds.size.x;
				if (w > 0.15f && w < 8f)
				{
					return w;
				}
			}
			catch
			{
			}
			return 0.9f;
		}

		internal static Vector3 FollowSlot(PlayerEntity lead, int slotIndex, float width)
		{
			// ~1.5-3 character widths, different depth lanes and sides.
			float side, depth, back;
			switch (slotIndex)
			{
				case 0: // P2: right, slightly forward in Z
					side = 2.2f;
					depth = 1.4f;
					back = 0.15f;
					break;
				case 1: // P3: left, slightly back in Z
					side = -2.2f;
					depth = -1.4f;
					back = 0.15f;
					break;
				default: // P4: further depth, mild side, a bit behind
					side = 0.55f;
					depth = 2.4f;
					back = 0.8f;
					break;
			}
			int face = lead.FacingLeft ? -1 : 1;
			Vector3 p = lead.Position;
			p.x += (-face * back + side * 0.15f) * width + side * width;
			p.z += depth * width;
			return p;
		}

		private static Vector3 Separate(SimulationIteration iter, PlayerEntity self, Vector3 slot, float width, float minWidths)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<PlayerEntity> list);
				if (list == null)
				{
					return slot;
				}
				Vector3 push = Vector3.zero;
				float min = width * minWidths;
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					PlayerEntity other = list[i];
					if (other == null || other == self)
					{
						continue;
					}
					Vector3 d = slot - other.Position;
					d.y = 0f;
					float mag = d.magnitude;
					if (mag < 0.01f)
					{
						d = new Vector3(0.4f, 0f, (self.NetID % 2 == 0) ? 0.6f : -0.6f);
						mag = d.magnitude;
					}
					if (mag < min)
					{
						push += d.normalized * (min - mag);
					}
				}
				slot += push;
			}
			catch
			{
			}
			return slot;
		}

		private static string Fight(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, EnemyNetworkEntity target, float width, float special, bool lowHp, bool normal, float now, Memory mem, Vector3 fallbackSlot)
		{
			Vector3 tp = target.Position;
			Vector3 bp = bot.Position;
			Vector3 delta = tp - bp;
			delta.y = 0f;
			float dx = Mathf.Abs(delta.x);
			float dz = Mathf.Abs(delta.z);
			float dy = Mathf.Abs(tp.y - bp.y);
			float dist = delta.magnitude;
			string name = NameOf(target);
			mem.TDist = dist;
			mem.TDx = delta.x * (bot.FacingLeft ? -1f : 1f);
			mem.TDz = delta.z;

			int closeEnemies = CountNearbyEnemies(iter, bot, width * 3.2f);
			int agg = AggressionLevel();
			BotBook book = GetBook(session, iter, bot, now);
			float maxSp = 100f;
			try { maxSp = Mathf.Max(1f, bot.MaxSpecial(iter)); } catch { }
			float spAbs = special * maxSp;
			// 0.13.0: a cast in progress (windup / multi-tap / charge) is not interrupted by other buttons
			if (now < mem.SpecialBusyUntil)
			{
				return "special (casting) " + name;
			}
			// 0.26.0: Charged Heavy guard-break hold in progress (~0.5 s hold Y, then release)
			if (now < mem.ChargeHeavyUntil)
			{
				session.Hold(PlayerInput.Y, true);
				FaceToward(session, delta.x);
				return "charging guard break " + name;
			}
			// 0.27.0: never swing/cast near unsolved VR chess pieces (resets sequence) or attached unsolved boiler valves
			Vector3 hazardPos;
			string hazardReason;
			if (AttackHazardNearby(iter, bot, width, out hazardPos, out hazardReason))
			{
				float awayX = bp.x >= hazardPos.x ? 1f : -1f;
				session.Hold(awayX < 0f ? PlayerInput.Left : PlayerInput.Right, true);
				if (now >= mem.NextHazardLog)
				{
					mem.NextHazardLog = now + 3f;
					Telemetry.BotMark(session.SlotIndex, "minigame_avoid", hazardReason);
				}
				return "avoiding " + hazardReason;
			}

			string spState;
			bool castOk = CanCastSpecial(bot, iter, mem.TDx, dz, width, out spState);
			if (dist < width * 3.5f && now >= mem.SpecialOffUntil && now >= mem.NextSpecial && castOk)
			{
				// 0.12.0: only specials this character owns (level reached / bought in a dojo) and can pay for.
				// With no move data at all, fall back to the old "B when the meter is full".
				BotMove sm = null;
				bool crowd = closeEnemies >= Math.Max(1, (normal ? 2 : 3) - (agg < 0 ? -1 : 0));
				float soloSpecialCut = agg > 0 ? 0.65f : (agg < 0 ? 0.98f : 0.9f);
				if (book.Valid)
				{
					if (crowd || (closeEnemies >= 1 && special >= soloSpecialCut))
					{
						sm = PickGroundSpecial(book, spAbs, mem, crowd);
					}
				}
				else if (special >= 0.95f && crowd)
				{
					sm = FallbackSpecial;
				}
				if (sm != null)
				{
					// one press, then check that the meter really dropped (test10 pressed B ~1300 times and never cast one).
					if (!sm.Back)
					{
						FaceToward(session, delta.x);
					}
					HoldDirections(session, sm, delta.x);
					session.Press(PlayerInput.B);
					mem.NextSpecial = now + 1.5f;
					mem.SpecialBefore = special;
					mem.SpecialCheckAt = now + 0.8f;
					mem.SpecialState = spState;
					mem.SpecialBusyUntil = now + (sm.Charge ? 0.55f : 0.7f);
					mem.SpecialHoldUntil = sm.Charge ? now + 0.30f : 0f;
					mem.SpecialMore = (!sm.Charge && sm.Presses > 1) ? Mathf.Min(sm.Presses, 3) - 1 : 0;
					mem.SpecialMoreAt = now + 0.30f;
					Telemetry.BotMark(session.SlotIndex, "special", sm.Name + " (" + sm.Buttons + "), " + closeEnemies + " close, from " + spState);
					return "special vs " + name;
				}
			}

			// 0.13.0/0.26.0: jump attacks only against self-jumping enemies OR enemies explicitly in EnemyKnockdownHover
			// (launched juggle window). Never jump at ordinary falling / knocked-down enemies.
			bool airborne = false;
			bool enemyJumping = EnemyJumping(target);
			bool hoverJuggle = EnemyInKnockdownHover(target);
			try
			{
				airborne = (enemyJumping && tp.y > bp.y + 0.55f) || hoverJuggle;
			}
			catch
			{
			}

			bool canGrab = false;
			try
			{
				canGrab = target.CanBeGrabbed && bot.CanGrab && bot.HeldWeapon(iter) == null;
			}
			catch
			{
			}

			// 0.13.0: the reach shrinks after missed swings (whiffs: no damage since the last press), so a bot that keeps
			// whiffing steps in closer and lines up in the lane instead of swinging from the edge of its range.
			int wh = mem.SwingId == target.NetID ? Mathf.Min(mem.Whiffs, 4) : 0;
			float attackX = width * (1.25f - 0.12f * wh);
			float attackZ = width * (0.50f - 0.03f * wh);
			bool inPunch = dx <= attackX && dz <= attackZ && dy < 1.0f;
			// 0.14.0: Ken with his gun out / right after a dash: never from the front (his bullets and his dash), only
			// from the side he is not facing.
			// 0.14.0: hysteresis at the edge of the punch box (test13: approach/fight flip-flops of 0.1 s all over the log)
			if (inPunch)
			{
				mem.PunchUntil = now + 0.35f;
			}
			else if (now < mem.PunchUntil && dx <= attackX * 1.3f && dz <= attackZ * 1.4f && dy < 1.0f)
			{
				inPunch = true;
			}
			int bossKind = BossKind(target);
			int kenFace = 1;
			try { kenFace = target.FacingLeft ? -1 : 1; } catch { }
			bool inFront = bossKind == BossBack && (bp.x - tp.x) * kenFace > -0.2f;
			if (inFront)
			{
				inPunch = false;
			}

			if (canGrab && inPunch)
			{
				// Dizzy / grab-ready enemy: walk into it. Once grabbed, HoldTick presses X (attack) and Y (throw).
				MoveToward(session, bot, tp, width, now, mem, sprint: false, jumpIfStuck: false);
				Telemetry.BotMark(session.SlotIndex, "grab_try", name);
				return "grabbing " + name;
			}

			if (airborne && dx < width * 2.2f && dz < width * 1.0f)
			{
				if (bot.IsGrounded && now >= mem.NextJump)
				{
					session.Press(PlayerInput.A);
					session.Hold(PlayerInput.A, true);
					mem.JumpUntil = now + (normal ? 0.42f : 0.32f);
					mem.NextJump = now + 0.7f;
					mem.NextAttack = now + (normal ? 0.12f : 0.2f);
					Telemetry.BotMark(session.SlotIndex, "jump", "for airborne target");
				}
				else if (!bot.IsGrounded && hoverJuggle && book.Valid && now >= mem.NextAerialFinisher && now >= mem.SpecialOffUntil
				         && FindAerialFinisher(book, spAbs) != null)
				{
					BotMove fin = FindAerialFinisher(book, spAbs);
					session.Press(PlayerInput.B);
					session.Press(PlayerInput.Y);
					mem.NextAerialFinisher = now + 2.5f;
					mem.NextAttack = now + 0.45f;
					Telemetry.BotMark(session.SlotIndex, "aerial_finisher", fin.Name + " vs " + name);
					FaceToward(session, delta.x);
					return "aerial finisher " + name;
				}
				else if (!bot.IsGrounded && book.Valid && now >= mem.NextAerialSpecial && now >= mem.SpecialOffUntil
				         && FindUsable(book, DisplayData.MoveType.Aerial, spAbs, m => m.Special && !m.Heavy) != null)
				{
					BotMove am = FindUsable(book, DisplayData.MoveType.Aerial, spAbs, m => m.Special && !m.Heavy);
					session.Press(PlayerInput.B);
					mem.NextAerialSpecial = now + 4f;
					Telemetry.BotMark(session.SlotIndex, "aerial_special", am.Name);
				}
				else if (now >= mem.NextAttack)
				{
					session.Press(PlayerInput.X);
					Telemetry.BotAttack(session.SlotIndex, "J", dist);
					if (now >= mem.NextJumpAtkMark)
					{
						mem.NextJumpAtkMark = now + 3f;
						Telemetry.BotMark(session.SlotIndex, "jump_attack", "vs jumping " + name);
					}
					mem.NextAttack = now + (normal ? 0.16f : 0.28f);
					CountSwing(session, iter, target, now, mem);
				}
				FaceToward(session, delta.x);
				if (now < mem.JumpUntil)
				{
					session.Hold(PlayerInput.A, true);
				}
				return "jump attack " + name;
			}

			if (inPunch)
			{
				mem.ApproachId = 0;
				// 0.13.0: never swing at the back of the head: turn first (test12: many bursts started with the enemy behind)
				if (mem.TDx < 0f && Mathf.Abs(delta.x) > 0.3f)
				{
					if (mem.NextTurn <= 0f || now - mem.NextTurn > 1.5f)
					{
						mem.NextTurn = now;
					}
					if (now - mem.NextTurn < 0.6f)
					{
						FaceToward(session, delta.x);
						return "fighting (turning) " + name;
					}
				}
				else
				{
					mem.NextTurn = 0f;
				}
				// 0.14.0: the strafe is capped (test13: Billy flipped between "repositioning" and "approaching" every 0.1 s
				// next to Ken and never threw a punch). 0.6 s of side-stepping, then punch anyway for 3 s.
				if (now >= mem.RepoBlockUntil && AllyInTheWay(iter, bot, target, width))
				{
					if (mem.RepoSince < 0f || now - mem.RepoSince > 2.5f)
					{
						mem.RepoSince = now;
						mem.RepoDir = delta.z >= 0f ? -1 : 1;
					}
					if (now - mem.RepoSince < 0.6f)
					{
						// Strafe on Z (same direction for the whole 0.6 s) to avoid punching a teammate.
						session.Hold(mem.RepoDir < 0 ? PlayerInput.Down : PlayerInput.Up, true);
						return "repositioning vs " + name;
					}
					mem.RepoBlockUntil = now + 3f;
					mem.RepoSince = -1f;
				}
				if (now >= mem.NextAttack)
				{
					bool weapon = false;
					try { weapon = bot.HeldWeapon(iter) != null; } catch { }
					if (!weapon && EnemyBlocking(target))
					{
						// 0.26.0: prefer level-7+ Charged Heavy (hold Y ~0.5 s) when unlocked and GuardBreak meter is available
						BotMove ch = book.Valid ? FindChargedHeavy(book) : null;
						string bst = "";
						try { bst = Telemetry.StateName(bot.StateMachine); } catch { }
						bool canCharge = ch != null && bot.IsGrounded && (bst == "Idle" || bst == "Walk") && HasGuardBreakMeter(iter, bot, ch);
						if (canCharge)
						{
							session.Hold(PlayerInput.Y, true);
							mem.ChargeHeavyUntil = now + 0.52f;
							mem.NextAttack = now + 0.72f;
							if (now >= mem.NextGuardBreakLog)
							{
								mem.NextGuardBreakLog = now + 2.5f;
								BotLog.Info("P" + session.DisplaySlot + " guard_break: " + ch.Name + " vs " + name);
								Telemetry.BotMark(session.SlotIndex, "guard_break", ch.Name + " vs " + name);
							}
							FaceToward(session, delta.x);
							return "charging guard break " + name;
						}
						// fallback: plain heavy attack
						session.Press(PlayerInput.Y);
						Telemetry.BotAttack(session.SlotIndex, "Y", dist);
						mem.NextAttack = now + 0.5f;
						CountSwing(session, iter, target, now, mem);
						FaceToward(session, delta.x);
						return "fighting (guard break) " + name;
					}
					if (!weapon && mem.ComboStep >= 2 && mem.ComboStep % 3 == 0)
					{
						// 0.26.0: after 2-3 X hits on a grounded target, prefer an unlocked Up+Y / Down+Y launcher to set up an aerial juggle
						BotMove hv = null;
						if (book.Valid && SafeGrounded(target))
						{
							hv = FindLauncher(book, mem);
						}
						if (hv == null && book.Valid)
						{
							hv = NextHeavy(book, mem);
						}
						if (hv != null)
						{
							HoldDirections(session, hv, delta.x);
						}
						session.Press(PlayerInput.Y);
						Telemetry.BotAttack(session.SlotIndex, "Y", dist);
					}
					else
					{
						session.Press(PlayerInput.X);
						Telemetry.BotAttack(session.SlotIndex, "X", dist);
					}
					mem.ComboStep++;
					float baseAtkCd = normal ? 0.16f : 0.30f;
					mem.NextAttack = now + (agg > 0 ? baseAtkCd * 0.80f : (agg < 0 ? baseAtkCd + 0.08f : baseAtkCd));
					CountSwing(session, iter, target, now, mem);
				}
				FaceToward(session, delta.x);
				if (now < mem.JumpUntil)
				{
					session.Hold(PlayerInput.A, true);
				}
				return "fighting " + name;
			}

			// 0.11.0: no progress towards this target for a while (wall, hedge, other lane): give up on it for a bit.
			if (mem.ApproachId != target.NetID)
			{
				mem.ApproachId = target.NetID;
				mem.ApproachBest = dist;
				mem.ApproachAt = now;
			}
			else if (dist < mem.ApproachBest - 0.35f)
			{
				mem.ApproachBest = dist;
				mem.ApproachAt = now;
			}
			else if (now - mem.ApproachAt > 3.0f)
			{
				BanId(mem, session.SlotIndex, target.NetID, now, 8f, "no way to reach " + name);
				mem.ApproachId = 0;
				return FollowSlotMove(session, bot, fallbackSlot, width, now, mem, "following", lead);
			}

			// Approach on the same depth lane, then close X at a slight side angle. Each bot aims for its own spot
			// around the target so three bots do not end up on the same pixel (test10: all three took the same hits).
			Vector3 aim = tp;
			float shrink = Mathf.Min(wh, 4) / 4f;
			float zOff = (session.SlotIndex == 0 ? 0.32f : (session.SlotIndex == 1 ? -0.32f : 0f)) * width * (1f - shrink);
			float xOff = width * (session.SlotIndex == 2 ? 0.8f : 1.0f) * (1f - 0.35f * shrink);
			aim.x += (tp.x >= bp.x) ? -xOff : xOff;
			if (bossKind == BossBack)
			{
				aim.x = tp.x - kenFace * xOff; // behind him
			}
			aim.z += zOff + TeammateStackShift(iter, bot, width);
			bool far = dist > width * 4.5f;
			bool jumpGap = tp.y > bp.y + 1.0f && SafeGrounded(target);
			if (jumpGap && bot.IsGrounded && now >= mem.NextJump)
			{
				session.Press(PlayerInput.A);
				session.Hold(PlayerInput.A, true);
				mem.JumpUntil = now + 0.45f;
				mem.NextJump = now + 0.85f;
				Telemetry.BotMark(session.SlotIndex, "jump", "gap/height to target");
			}
			// 0.12.0: a running special (Run, Special) while sprinting at a target in the same lane, if owned and affordable
			if (far && book.Valid && dz < width * 0.8f && dist < width * 10f && now >= mem.NextRunSpecial && now >= mem.SpecialOffUntil)
			{
				bool running = false;
				try { running = bot.StateMachine.GetCurrentStateAs<PlayerEntityRun>() != null; } catch { }
				BotMove rm = running ? FindUsable(book, DisplayData.MoveType.Running, spAbs, m => m.Special) : null;
				if (rm != null)
				{
					session.Press(PlayerInput.B);
					mem.NextRunSpecial = now + 5f;
					Telemetry.BotMark(session.SlotIndex, "run_special", rm.Name);
				}
			}
			// 0.11.0: no stuck-jumping in combat: a blocked approach bans the target instead (see above).
			MoveToward(session, bot, aim, width, now, mem, sprint: far && dist < width * 9f, jumpIfStuck: false);
			if (now < mem.JumpUntil)
			{
				session.Hold(PlayerInput.A, true);
			}
			return (far ? "sprinting to " : "approaching ") + name;
		}

		private static string FollowSlotMove(BotSession session, PlayerEntity bot, Vector3 slot, float width, float now, Memory mem, string label, PlayerEntity lead)
		{
			// 0.10.0: no "copy the leader's jump". The leader's height is ignored; a bot only jumps when
			// it is really blocked (stuck) and still far from the leader, or in combat.
			float toLead = lead != null ? (Flatten(lead.Position) - Flatten(bot.Position)).magnitude : 99f;
			// A ledge: the leader is standing (not jumping) clearly higher than us. That is a real obstacle.
			bool ledgeAbove = false;
			try
			{
				ledgeAbove = lead != null && lead.IsGrounded && lead.Position.y > bot.Position.y + 1.0f;
			}
			catch
			{
			}
			bool nearLead = toLead < width * 3.6f && !ledgeAbove;
			if (now < mem.SlotBlockedUntil && !mem.FormDead)
			{
				// The spread-out slot is blocked (wall, door frame, edge of the lane): stay put if we are already
				// next to the leader, otherwise head for the leader itself.
				if (nearLead)
				{
					UpdateStuck(bot, now, mem, moving: false);
					return label;
				}
				if (lead != null)
				{
					slot = lead.Position;
				}
			}
			Vector3 d = slot - bot.Position;
			d.y = 0f;
			float dist = d.magnitude;
			if (mem.FormDead)
			{
				// 0.18.0 dead zone: a bot that has settled in its slot only moves again once it is clearly off it
				if (mem.FormResting ? dist < width * 0.75f : dist < width * 0.35f)
				{
					mem.FormResting = true;
					UpdateStuck(bot, now, mem, moving: false);
					return label;
				}
				mem.FormResting = false;
			}
			else if (dist < width * 0.55f)
			{
				UpdateStuck(bot, now, mem, moving: false);
				return label;
			}
			bool stuck = MoveToward(session, bot, slot, width, now, mem, sprint: dist > width * 4.2f, jumpIfStuck: !nearLead);
			if (stuck && nearLead)
			{
				if (mem.FormDead && mem.FormShrink < 3 && now - mem.FormShrinkBumpAt > 1.5f)
				{
					// formation slot is blocked: pull it in towards P1 a step at a time (nearest free point)
					mem.FormShrink++;
					mem.FormShrinkAt = now;
					mem.FormShrinkBumpAt = now;
					Telemetry.BotMark(session.SlotIndex, "formation_blocked", "slot blocked at x=" + bot.Position.x.ToString("0.00") + " z=" + bot.Position.z.ToString("0.00") + ", pulling it in to level " + mem.FormShrink);
				}
				else
				{
					mem.SlotBlockedUntil = now + 5f;
				}
			}
			if (now < mem.JumpUntil)
			{
				session.Hold(PlayerInput.A, true);
			}
			return dist > width * 4.2f ? "sprinting" : label;
		}

		/// <summary>
		/// Fallback for the electric floor room, World_3_RobotClubEntrance (neon room, chain borders, blue floor panels).
		/// The panels are RCG.Environment.Hazard objects (E-Floor1A/B, 2A/B, 3A/B) switched on by the ElectricGrid animation.
		/// Until panel avoidance is built and tested, bots that drift more than 2.5 character widths from P1 walk back to P1,
		/// and enemies more than 4 widths from P1 are not chased. Quiet-time jobs (loot, recruiting) are skipped there too.
		/// </summary>
		private static bool ElectricFloorScene()
		{
			string scene = Telemetry.SceneName ?? "";
			return scene == "World_3_RobotClubEntrance";
		}

		private static bool ElectricFloorFarFromLead(EnemyNetworkEntity e, PlayerEntity lead, float width)
		{
			if (lead == null || e == null || !ElectricFloorScene())
			{
				return false;
			}
			try
			{
				return (Flatten(e.Position) - Flatten(lead.Position)).magnitude > width * 4f;
			}
			catch
			{
				return false;
			}
		}

		private static string ElectricFloorCloseTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem)
		{
			if (lead == null || !ElectricFloorScene())
			{
				return null;
			}
			try
			{
				if (!LeadAlive(iter, lead))
				{
					return null;
				}
			}
			catch
			{
				return null;
			}
			float d = (Flatten(lead.Position) - Flatten(bot.Position)).magnitude;
			if (d <= width * 2.5f)
			{
				return null;
			}
			if (now >= mem.NextFloorCloseLog)
			{
				mem.NextFloorCloseLog = now + 4f;
				BotLog.Info("P" + session.DisplaySlot + " floor_close: " + d.ToString("0.0") + " from P1 in " + Telemetry.SceneName + ", moving back to P1");
			}
			Vector3 spot = lead.Position;
			spot.x += (session.SlotIndex == 0 ? 1.0f : (session.SlotIndex == 1 ? -1.0f : 0f)) * width;
			spot.z += (session.SlotIndex == 2 ? 0.6f : (session.SlotIndex == 0 ? 0.3f : -0.3f)) * width;
			MoveToward(session, bot, spot, width, now, mem, sprint: d > width * 5f, jumpIfStuck: false);
			return "staying close to P1 (electric floor)";
		}

		private static EnemyNetworkEntity PickTarget(SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, int slotIndex, float width, Memory mem, float now)
		{
			iter.GetEntities(out IRestrictedList<EnemyNetworkEntity> list);
			if (list == null)
			{
				return null;
			}
			EnemyNetworkEntity best = null;
			float bestScore = float.MaxValue;
			int skippedFar = 0;
			// 0.12.0: keep a target for at least 1.2 s (no flip-flopping between two enemies at similar distance)
			if (mem.TargetId != 0 && now - mem.TargetSince < 1.2f && !IsBanned(mem, mem.TargetId, now))
			{
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					EnemyNetworkEntity k = list[i];
					if (k != null && k.NetID == mem.TargetId && Targetable(iter, k) && BossKind(k) != BossAvoid && InReach(k.Position, bot, lead, width, 12f, 3.5f)
						&& !ElectricFloorFarFromLead(k, lead, width))
					{
						return k;
					}
				}
			}
			for (int i = 0; i < list.RestrictedCount; i++)
			{
				EnemyNetworkEntity e = list[i];
				// 0.11.0: begging (P1 recruits those), spawning-in, hidden, held and dead enemies are never targets.
				if (e == null || !Targetable(iter, e) || IsBanned(mem, e.NetID, now))
				{
					continue;
				}
				// 0.14.0: Ken in a dash / cower / tornado kick state is not a target (he cannot be reached or punished then)
				int bossKind = BossKind(e);
				if (bossKind == BossAvoid)
				{
					continue;
				}
				Vector3 d = e.Position - bot.Position;
				float dy = Mathf.Abs(d.y);
				d.y = 0f;
				float dist = d.magnitude;
				if (dist > width * 18f)
				{
					continue;
				}
				// 0.13.0: only enemies on screen (or right next to the bot) and within the leash of P1 (user: "my characters
				// are targeting bad guys off screen")
				if (!InReach(e.Position, bot, lead, width, 12f, 3.5f))
				{
					skippedFar++;
					continue;
				}
				if (e is SabuCloneEntity && HasTargetableRealSabu(iter))
				{
					continue;
				}
				// Electric floor scene: do not chase enemies that are away from P1
				if (ElectricFloorFarFromLead(e, lead, width))
				{
					continue;
				}
				float score = dist;
				if (lead != null)
				{
					// prefer enemies near P1: the bots fight where the player is
					score += (Flatten(e.Position) - Flatten(lead.Position)).magnitude * 0.25f;
				}
				if (bossKind == BossOpen)
				{
					score -= width * 5f; // 0.14.0: Ken is open (tired / dizzy / down / staggered): everybody punishes
				}
				else if (bossKind == BossBack)
				{
					score += width * 1.5f; // gun / post-dash: adds first, Ken only from behind
				}
				try
				{
					if (e.IsAboutToOrIsAttackingSomeone())
					{
						score -= width * 3f;
					}
				}
				catch
				{
				}
				if (e.NetID == mem.TargetId)
				{
					score -= width * 1.8f;
				}
				// Spread: do not pile onto what a teammate bot already fights.
				for (int s = 0; s < 3; s++)
				{
					if (s != slotIndex && _slotTarget[s] == e.NetID)
					{
						score += bossKind == BossOpen ? 0f : width * 1.8f;
					}
				}
				// Standing enemies first; a dizzy one is worth a grab.
				try
				{
					if (e.StateMachine.GetCurrentStateAs<EnemyEntityLie>() != null || e.StateMachine.GetCurrentStateAs<EnemyEntityGetup>() != null)
					{
						score += width * 2.5f;
					}
					else if (e.StateMachine.GetCurrentStateAs<EnemyEntityGroggy>() != null && bot.HeldWeapon(iter) == null)
					{
						score -= width * 1.5f;
					}
				}
				catch
				{
				}
				if (dy > 1.2f)
				{
					score += width * 3f;
				}
				if (lead != null)
				{
					float toLead = (Flatten(e.Position) - Flatten(lead.Position)).magnitude;
					if (toLead > width * 16f && bossKind != BossOpen)
					{
						score += width * 8f;
					}
				}
				if (score < bestScore)
				{
					bestScore = score;
					best = e;
				}
			}
			if (best != null)
			{
				if (best.NetID != mem.TargetId)
				{
					mem.TargetSince = now;
				}
				mem.TargetId = best.NetID;
			}
			else if (skippedFar > 0 && now >= mem.NextOffscreenMark)
			{
				mem.NextOffscreenMark = now + 10f;
				Telemetry.BotMark(slotIndex, "offscreen_skip", skippedFar + " enemies off screen / beyond the leash ignored; camera " + (CameraKnown() ? "read" : "unavailable (leash only)"));
			}
			return best;
		}

		/// <summary>An enemy that jumped by itself (jump, jump attack, super jump, assist jump-in), not one that was launched.</summary>
		private static bool EnemyJumping(EnemyNetworkEntity e)
		{
			try
			{
				var sm = e.StateMachine;
				return sm.GetCurrentStateAs<EnemyEntityJump>() != null
				       || sm.GetCurrentStateAs<EnemyEntityJumpAttack>() != null
				       || sm.GetCurrentStateAs<EnemyEntitySuperJumpStart>() != null
				       || sm.GetCurrentStateAs<EnemyEntitySuperJumpEnd>() != null;
			}
			catch
			{
				return false;
			}
		}

		private static bool EnemyInKnockdownHover(EnemyNetworkEntity e)
		{
			try
			{
				return e.StateMachine.GetCurrentStateAs<EnemyKnockdownHover>() != null;
			}
			catch
			{
				return false;
			}
		}

		private static bool EnemyBlocking(EnemyNetworkEntity e)
		{
			try
			{
				return e.StateMachine.GetCurrentStateAs<EnemyEntityBlockBase>() != null;
			}
			catch
			{
				return false;
			}
		}

		private static bool SafeGrounded(EnemyNetworkEntity e)
		{
			try
			{
				return e.IsGrounded;
			}
			catch
			{
				return true;
			}
		}

		private static int CountNearbyEnemies(SimulationIteration iter, PlayerEntity bot, float radius)
		{
			int n = 0;
			try
			{
				iter.GetEntities(out IRestrictedList<EnemyNetworkEntity> list);
				if (list == null)
				{
					return 0;
				}
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					EnemyNetworkEntity e = list[i];
					if (e != null && (Flatten(e.Position) - Flatten(bot.Position)).magnitude <= radius && Targetable(iter, e))
					{
						n++;
					}
				}
			}
			catch
			{
			}
			return n;
		}

		private static bool AllyInTheWay(SimulationIteration iter, PlayerEntity bot, EnemyNetworkEntity target, float width)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<PlayerEntity> list);
				if (list == null)
				{
					return false;
				}
				Vector3 from = Flatten(bot.Position);
				Vector3 to = Flatten(target.Position);
				Vector3 fwd = to - from;
				float span = fwd.magnitude;
				if (span < 0.01f)
				{
					return false;
				}
				fwd /= span;
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					PlayerEntity p = list[i];
					if (p == null || p == bot)
					{
						continue;
					}
					Vector3 rel = Flatten(p.Position) - from;
					float along = Vector3.Dot(rel, fwd);
					if (along <= 0.05f || along >= span)
					{
						continue;
					}
					float side = (rel - fwd * along).magnitude;
					if (side < width * 0.7f)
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

		private static PlayerEntity FindDownedTeammate(SimulationIteration iter, PlayerEntity self, float maxDist)
		{
			try
			{
				iter.GetEntities(out IRestrictedList<PlayerEntity> list);
				if (list == null)
				{
					return null;
				}
				PlayerEntity best = null;
				float bestD = maxDist;
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					PlayerEntity p = list[i];
					if (p == null || p == self)
					{
						continue;
					}
					if (p.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie_Down>() == null
					    && p.StateMachine.GetCurrentStateAs<PlayerEntityDeathLie_GetHit>() == null)
					{
						continue;
					}
					float d = (Flatten(p.Position) - Flatten(self.Position)).magnitude;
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

		private static bool Alive(SimulationIteration iter, EnemyNetworkEntity e)
		{
			try
			{
				if (e.GetStamina(iter) <= 0f)
				{
					return false;
				}
			}
			catch
			{
			}
			return true;
		}

		private static string NameOf(CombatEntity e)
		{
			try
			{
				string n = e.ClassName;
				if (!string.IsNullOrEmpty(n))
				{
					return n;
				}
			}
			catch
			{
			}
			return "enemy";
		}

		private static Vector3 Flatten(Vector3 p)
		{
			p.y = 0f;
			return p;
		}

		private static float SafeRatio(float a, float b)
		{
			if (b <= 0.0001f)
			{
				return 0f;
			}
			return Mathf.Clamp01(a / b);
		}
	}
}
