using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Bolt;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using Tools.BinaryRollback;
using Tools.NFSM;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// Local-only training logs. Two independent switches (both in the ini and the menu/ini):
	///   BotLogging  - bot AI decisions, hits, damage, deaths, snapshots (only while a bot is ON)
	///   RecordMoves - what the human P1 does (see PlayerRecorder), also with bots off
	/// Nothing here touches the network. Nothing here changes how the bots play.
	/// Output: RiverBots\logs\bots-*.jsonl, player-*.csv, summary-*.json (see LogStore for rotation).
	/// </summary>
	internal static partial class Telemetry
	{
		public const string Version = "0.20.0";
		private const float MaxHpRefresh = 2.0f;

		private sealed class Part
		{
			public bool Present;
			public uint NetId;
			public PlayerEntity Pawn; // valid only during the current Tick
			public float Hp;
			public float Max = 1f;
			public float Special;
			public float MaxSpecial = 1f;
			public float NextMax;
			public string State = "";
			public string Anim = "";
			public bool Down;
			public bool Held;
			public float X, Y, Z;
			public string Character = "";
			public int Color;
			public bool Joined;
		}

		private sealed class ETrack
		{
			public float Hp;
			public float Max = 1f;
			public string Cls = "enemy";
			public int Seen;
		}

		private sealed class BotState
		{
			public string Cat = "";
			public string Label = "";
			public uint TgtId;
			public string TgtCls = "";
			public float TgtDist, TgtDx, TgtDz, LeadDist;
			public float CatSince;
			public bool Stuck;
			public float StuckSince;
			public float LastX, LastZ;
			public bool HasLast;
			public float Tokens = 10f;
			public float MarkTokens = 4f;
			public float HitTokens = 10f;
			public float LastTokenT;
			public int BurstLen;
			public float BurstStart, LastAtk, BurstDistSum;
			public string Seq = "";
			public uint ReviveTarget;
			public float ReviveAt = -100f;
			public float LastBotTickT = -100f;
		}

		// ---- state ----
		public static bool BotsActive;
		public static bool PlayerActive;
		private static bool _ready;
		private static bool _dead;
		private static bool _wasOn;
		private static bool _botHdr;
		private static bool _plHdr;
		private static int _errors;
		private static IniConfig _cfg;
		private static System.Diagnostics.Stopwatch _clock;
		private static DateTime _startedAt;
		private static long _maxBytes;

		private static CappedWriter _botW;
		private static CappedWriter _playerW;
		private static readonly JsonW _jw = new JsonW();
		private static readonly JsonW _sw = new JsonW();
		private static readonly StringBuilder _csv = new StringBuilder(256);

		private static readonly Part[] _parts = { new Part(), new Part(), new Part(), new Part() };
		private static readonly BotState[] _bs = { new BotState(), new BotState(), new BotState() };
		private static readonly Dictionary<uint, ETrack> _enemies = new Dictionary<uint, ETrack>();
		private static int _frame;
		private static IRestrictedList<EnemyNetworkEntity> _curEnemies;
		private static int _enemyAlive;

		private static BotCounters[] _botStage = NewBotCounters();
		private static BotCounters[] _botSession = NewBotCounters();
		private static PlayerCounters _plStage = new PlayerCounters();
		private static PlayerCounters _plSession = new PlayerCounters();
		private static readonly List<string> _stageBlobs = new List<string>();

		private static string _scene = "";
		internal static string SceneName { get { return _scene; } }
		private static string _sceneShort = "";
		private static int _stageNo;
		internal static int StageNo { get { return _stageNo; } }
		private static float _stageStart;
		private static float _nextStageCheck;
		private static float _nextFlush;
		private static float _nextSummary;
		private static float _nextSnap;
		private static float _nextPlayerSnap;

		// nearest enemy context for P1 (rebuilt every tick)
		private static bool _cHas;
		private static string _cCls = "";
		private static float _cDist, _cDx, _cDz, _cHp;
		private static string _cState = "";
		private static bool _cAtk;
		private static int _cN;

		private static readonly Dictionary<Type, string> _typeNames = new Dictionary<Type, string>();

		private static BotCounters[] NewBotCounters()
		{
			return new[] { new BotCounters(), new BotCounters(), new BotCounters() };
		}

		public static float Now
		{
			get { return _clock == null ? 0f : (float)(_clock.ElapsedMilliseconds / 1000.0); }
		}

		public static string StatusLine()
		{
			if (!_ready)
			{
				return "Logs: off";
			}
			if (_dead)
			{
				return "Logs: stopped (error, see RiverBots.log)";
			}
			long b = _botW != null ? _botW.Lines : 0;
			long p = _playerW != null ? _playerW.Lines : 0;
			string s = "Logs: bots " + b + " ev, you " + p + " rows";
			if ((_botW != null && _botW.Capped) || (_playerW != null && _playerW.Capped))
			{
				s += " (size cap hit)";
			}
			return s;
		}

		public static void Init(string folder, IniConfig cfg)
		{
			if (_ready)
			{
				return;
			}
			try
			{
				_cfg = cfg;
				_clock = System.Diagnostics.Stopwatch.StartNew();
				_startedAt = DateTime.Now;
				_maxBytes = Math.Max(1, cfg.LogMaxFileMB) * 1024L * 1024L;
				LogStore.Init(folder, cfg.LogKeepSessions);
				_botW = new CappedWriter(LogStore.PathFor("bots", "jsonl"), _maxBytes, null, "{\"ev\":\"log_capped\"}");
				_playerW = new CappedWriter(LogStore.PathFor("player", "csv"), _maxBytes, PlayerHeader, null);
				_ready = true;
				BotLog.Info("Telemetry ready: session " + LogStore.SessionId + ", logs in " + LogStore.Dir
					+ " (BotLogging=" + cfg.BotLogging + ", RecordMoves=" + cfg.RecordMoves + ", keep " + cfg.LogKeepSessions + " sessions, cap " + cfg.LogMaxFileMB + " MB/file). Local files only.");
			}
			catch (Exception ex)
			{
				_dead = true;
				BotLog.Error("Telemetry.Init failed: " + ex);
			}
		}

		public static void Shutdown()
		{
			if (!_ready || _dead)
			{
				return;
			}
			try
			{
				EndStage("quit", true);
				FlushAll();
				if (_botW != null) _botW.Close();
				if (_playerW != null) _playerW.Close();
				_ready = false;
			}
			catch
			{
			}
		}

		private static void FlushAll()
		{
			if (_botW != null) _botW.Flush();
			if (_playerW != null) _playerW.Flush();
		}

		/// <summary>Config change note (skill, record toggle...). Cheap; ignored when nothing is logging.</summary>
		public static void Note(string what, string value)
		{
			if (!_ready || _dead)
			{
				return;
			}
			try
			{
				if (BotsActive)
				{
					JsonW w = BeginBot("cfg", -1);
					w.S("k", what).S("v", value);
					EmitBot(w);
				}
				if (PlayerActive)
				{
					PRow("cfg", what, "", 0, value);
				}
			}
			catch
			{
			}
		}

		// ------------------------------------------------------------------
		// Per-frame tick (called from Plugin.Update, after the bot sessions)
		// ------------------------------------------------------------------
		public static void Tick()
		{
			if (!_ready || _dead)
			{
				return;
			}
			try
			{
				TickInner();
			}
			catch (Exception ex)
			{
				_errors++;
				if (_errors <= 5)
				{
					BotLog.Error("Telemetry tick error #" + _errors + ": " + ex);
				}
				if (_errors >= 50)
				{
					_dead = true;
					BotsActive = false;
					PlayerActive = false;
					PlayerRecorder.Active = false;
					BotLog.Error("Telemetry stopped for this session after repeated errors. Gameplay is unaffected.");
				}
			}
			finally
			{
				_curEnemies = null;
			}
		}

		private static void TickInner()
		{
			bool wantBots = _cfg.BotLogging && Plugin.IsBotActive;
			bool wantPlayer = _cfg.RecordMoves;
			BotsActive = wantBots;
			PlayerActive = wantPlayer;
			PlayerRecorder.Active = wantPlayer;
			float now = Now;

			if (!wantBots && !wantPlayer)
			{
				if (_wasOn)
				{
					_wasOn = false;
					EndStage("logging off", false);
					FlushAll();
				}
				return;
			}
			_wasOn = true;
			if (wantBots && !_botHdr)
			{
				_botHdr = true;
				JsonW hw = BeginBot("session", -1);
				hw.S("version", Version).S("session", LogStore.SessionId).S("skill", _cfg.Skill)
					.S("started", _startedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).N("snapshot_hz", _cfg.SnapshotHz);
				EmitBot(hw);
			}
			if (wantPlayer && !_plHdr)
			{
				_plHdr = true;
				PRow("session", Version, "", 0, "skill=" + _cfg.Skill + " session=" + LogStore.SessionId);
			}

			if (!BoltNetwork.IsRunning)
			{
				PlayerRecorder.Discard();
				return;
			}
			SimulationIteration iter = BoltLinker.OpenCurrentFrame();
			if (iter == null)
			{
				PlayerRecorder.Discard();
				return;
			}

			float dt = Mathf.Min(Time.unscaledDeltaTime, 0.25f);
			try
			{
				if (iter.GetFirst<PauseGameplayEntity>() != null)
				{
					dt = 0f;
				}
			}
			catch
			{
			}
			if (now >= _nextStageCheck)
			{
				_nextStageCheck = now + 0.5f;
				CheckStage(iter, now);
			}

			SampleWorld(iter, now, dt, wantBots, wantPlayer);

			if (now >= _nextFlush)
			{
				_nextFlush = now + 2f;
				FlushAll();
			}
			if (now >= _nextSummary)
			{
				_nextSummary = now + 60f;
				WriteSummary(false);
			}
		}

		// ------------------------------------------------------------------
		// World sampling: health deltas -> hits / hurt / KOs / deaths / revives
		// ------------------------------------------------------------------
		private static void SampleWorld(SimulationIteration iter, float now, float dt, bool wantBots, bool wantPlayer)
		{
			for (int i = 0; i < _parts.Length; i++)
			{
				_parts[i].Pawn = null;
			}
			iter.GetEntities(out IRestrictedList<PlayerControllerEntity> ctls);
			PlayerControllerEntity p1ctl = null;
			if (ctls != null)
			{
				for (int i = 0; i < ctls.RestrictedCount; i++)
				{
					PlayerControllerEntity ctl = ctls[i];
					if (ctl == null)
					{
						continue;
					}
					int id = ctl.LocalID;
					if (id < 0 || id > 3)
					{
						continue;
					}
					PlayerEntity pawn = null;
					try
					{
						pawn = ctl.Player(iter) as PlayerEntity;
					}
					catch
					{
					}
					if (pawn == null)
					{
						continue;
					}
					if (id == 0)
					{
						p1ctl = ctl;
					}
					_parts[id].Pawn = pawn;
				}
			}

			// Enemy list for this tick.
			iter.GetEntities(out IRestrictedList<EnemyNetworkEntity> enemies);
			_curEnemies = enemies;

			// First pass: update tracked players (so attackers resolve to the right slot).
			for (int id = 0; id < 4; id++)
			{
				Part p = _parts[id];
				if (p.Pawn == null)
				{
					if (p.Present)
					{
						p.Present = false;
						p.Joined = false;
					}
					continue;
				}
				if (id > 0 && !wantBots)
				{
					p.Present = false;
					continue;
				}
				UpdatePart(iter, id, p, now);
			}

			// Enemy health deltas.
			_frame++;
			_enemyAlive = 0;
			if (enemies != null)
			{
				for (int i = 0; i < enemies.RestrictedCount; i++)
				{
					EnemyNetworkEntity e = enemies[i];
					if (e == null)
					{
						continue;
					}
					try
					{
						if (e.IsRecruit)
						{
							continue;
						}
					}
					catch
					{
					}
					float raw = e.m_baseData.Stamina;
					ETrack t;
					if (!_enemies.TryGetValue(e.NetID, out t))
					{
						t = new ETrack { Hp = raw, Max = SafeMax(e, iter), Cls = SafeName(e) };
						if (t.Max < raw)
						{
							t.Max = raw;
						}
						_enemies[e.NetID] = t;
					}
					else if (raw < t.Hp - 0.01f && t.Hp > 0f)
					{
						float dmg = t.Hp - Mathf.Max(raw, 0f);
						bool ko = raw <= 0f;
						t.Hp = raw;
						EnemyDamaged(iter, e, t, dmg, ko, now);
					}
					else
					{
						if (raw > t.Max)
						{
							t.Max = raw;
						}
						t.Hp = raw;
					}
					t.Seen = _frame;
					if (raw > 0f)
					{
						_enemyAlive++;
					}
				}
			}
			if (_enemies.Count > 0)
			{
				List<uint> stale = null;
				foreach (KeyValuePair<uint, ETrack> kv in _enemies)
				{
					if (kv.Value.Seen != _frame)
					{
						if (stale == null)
						{
							stale = new List<uint>();
						}
						stale.Add(kv.Key);
					}
				}
				if (stale != null)
				{
					for (int i = 0; i < stale.Count; i++)
					{
						_enemies.Remove(stale[i]);
					}
				}
			}

			// Context for P1 (nearest enemy).
			_cHas = false;
			_cN = 0;
			if (_parts[0].Pawn != null)
			{
				BuildP1Context(_parts[0].Pawn);
			}

			// Per-bot accounting that needs the sampler (position, snapshots).
			if (wantBots)
			{
				BotSnapshots(iter, now);
			}

			// Stage activity clock + player recorder.
			if (wantPlayer && _parts[0].Pawn != null)
			{
				_plStage.ActiveSec += dt;
			}
			if (wantPlayer && _parts[0].Pawn != null)
			{
				PlayerRecorder.Tick(now, dt, _parts[0].Pawn, p1ctl);
			}
			else
			{
				PlayerRecorder.Discard();
			}
		}

		private static void UpdatePart(SimulationIteration iter, int id, Part p, float now)
		{
			PlayerEntity pawn = p.Pawn;
			float raw = pawn.m_baseData.Stamina;
			string state = StateName(pawn.StateMachine);
			string anim = AnimName(pawn);
			Vector3 pos = pawn.Position;
			bool alive = raw > 0f;

			if (now >= p.NextMax || !p.Present)
			{
				p.NextMax = now + MaxHpRefresh;
				p.Max = Mathf.Max(1f, SafeMax(pawn, iter));
				try
				{
					p.MaxSpecial = Mathf.Max(1f, pawn.MaxSpecial(iter));
				}
				catch
				{
				}
			}

			if (!p.Present || p.NetId != pawn.NetID)
			{
				p.Present = true;
				p.NetId = pawn.NetID;
				p.Hp = raw;
				p.Special = pawn.m_baseData.Special;
				p.State = state;
				p.Anim = anim;
				p.Down = state == "DeathLie_Down";
				p.Held = HasWeapon(pawn, iter);
				p.Character = BotRoster.NameOf(pawn.PlayerCharacter);
				p.Color = 0;
				try
				{
					p.Color = pawn.RenderVariation + 1;
				}
				catch
				{
				}
				p.Joined = false;
			}
			else
			{
				if (raw < p.Hp - 0.01f && p.Hp > 0f)
				{
					float dmg = p.Hp - Mathf.Max(raw, 0f);
					bool died = raw <= 0f;
					p.Hp = raw;
					PlayerDamaged(iter, id, p, dmg, died, now);
				}
				else if (raw > p.Hp + 0.5f)
				{
					float gain = raw - p.Hp;
					p.Hp = raw;
					if (id > 0 && BotsActive)
					{
						_botStage[id - 1].Heals++;
						JsonW w = BeginBot("heal", id - 1);
						w.N("amt", gain).N("hp", Pct(raw, p.Max));
						EmitBot(w);
					}
				}
				else
				{
					p.Hp = raw;
				}

				bool nowDown = state == "DeathLie_Down";
				if (p.Down && !nowDown && alive)
				{
					OnRevived(id, p, now);
				}
				p.Down = nowDown;

				bool held = HasWeapon(pawn, iter);
				if (held && !p.Held && id > 0 && BotsActive)
				{
					_botStage[id - 1].WeaponsGot++;
					JsonW w = BeginBot("weapon", id - 1);
					w.S("cat", _bs[id - 1].Cat);
					EmitBot(w);
				}
				p.Held = held;
				p.Special = pawn.m_baseData.Special;
				p.State = state;
				p.Anim = anim;
			}
			p.X = pos.x;
			p.Y = pos.y;
			p.Z = pos.z;

			if (id > 0 && BotsActive)
			{
				BotCounters c = _botStage[id - 1];
				c.Character = p.Character;
				c.Color = p.Color;
				float hp = Pct(raw, p.Max);
				if (hp < c.MinHp)
				{
					c.MinHp = hp;
				}
				if (!p.Joined)
				{
					p.Joined = true;
					JsonW w = BeginBot("join", id - 1);
					w.S("character", p.Character).I("color", p.Color).N("hp", hp);
					EmitBot(w);
				}
			}
		}

		private static void OnRevived(int id, Part p, float now)
		{
			if (!BotsActive)
			{
				return;
			}
			for (int b = 0; b < 3; b++)
			{
				BotState bs = _bs[b];
				if (bs.ReviveTarget == p.NetId && now - bs.ReviveAt < 8f)
				{
					_botStage[b].RevivesOk++;
					bs.ReviveTarget = 0;
					JsonW w = BeginBot("revive_ok", b);
					w.S("who", id == 0 ? "P1" : "P" + (id + 1));
					EmitBot(w);
					return;
				}
			}
		}

		private static void EnemyDamaged(SimulationIteration iter, EnemyNetworkEntity e, ETrack t, float dmg, bool ko, float now)
		{
			int aslot; string acls; string amove; string astate;
			ResolveAttacker(iter, e, e.Position, true, out aslot, out acls, out amove, out astate);
			float hpPct = Pct(Mathf.Max(t.Hp, 0f), t.Max);
			if (aslot == 0)
			{
				if (PlayerActive)
				{
					_plStage.Hits++;
					_plStage.DmgDealt += dmg;
					StatUtil.Bump(_plStage.MoveHits, amove, 1);
					StatUtil.Bump(_plStage.MoveDmg, amove, dmg);
					if (ko)
					{
						_plStage.Kos++;
					}
					PRow("hit", amove, "", dmg, (ko ? "KO " : "") + t.Cls + " hp=" + hpPct.ToString("0.00", CultureInfo.InvariantCulture) + " by_state=" + astate);
				}
			}
			else if (aslot >= 1 && aslot <= 3 && BotsActive)
			{
				int b = aslot - 1;
				BotCounters c = _botStage[b];
				c.Hits++;
				c.DmgDealt += dmg;
				StatUtil.Bump(c.MoveHits, amove, 1);
				StatUtil.Bump(c.MoveDmg, amove, dmg);
				BotState bs = _bs[b];
				RefillTokens(bs, now);
				if (bs.HitTokens >= 1f)
				{
					bs.HitTokens -= 1f;
					JsonW w = BeginBot("hit", b);
					w.S("tgt", t.Cls).N("dmg", dmg).N("tgt_hp", hpPct).S("move", amove).S("state", astate).N("d", bs.TgtDist);
					EmitBot(w);
				}
				if (ko)
				{
					c.Kos++;
					JsonW w = BeginBot("ko", b);
					w.S("tgt", t.Cls).S("move", amove);
					EmitBot(w);
				}
			}
		}

		private static void PlayerDamaged(SimulationIteration iter, int id, Part p, float dmg, bool died, float now)
		{
			int aslot; string acls; string amove; string astate;
			ResolveAttacker(iter, p.Pawn, p.Pawn.Position, false, out aslot, out acls, out amove, out astate);
			string by = aslot >= 0 ? (aslot == 0 ? "P1(friendly)" : "P" + (aslot + 1) + "(friendly)") : acls;
			float hpPct = Pct(Mathf.Max(p.Hp, 0f), p.Max);
			if (id == 0)
			{
				if (PlayerActive)
				{
					_plStage.HitsTaken++;
					_plStage.DmgTaken += dmg;
					StatUtil.Bump(_plStage.DmgFrom, by, dmg);
					if (died)
					{
						_plStage.Deaths++;
					}
					PRow(died ? "death" : "hurt", amove, "", dmg, by + " state=" + p.State);
				}
				return;
			}
			if (!BotsActive)
			{
				return;
			}
			int b = id - 1;
			BotCounters c = _botStage[b];
			c.HitsTaken++;
			c.DmgTaken += dmg;
			StatUtil.Bump(c.DmgFrom, by, dmg);
			BotState bs = _bs[b];
			int near = CountEnemiesNear(p.Pawn.Position, 6f);
			JsonW w = BeginBot(died ? "death" : "hurt", b);
			w.N("dmg", dmg).N("hp", hpPct).S("by", by).S("move", amove).S("cat", bs.Cat).S("state", p.State).N("d", bs.TgtDist).I("near", near);
			w.N("x", p.X).N("z", p.Z);
			EmitBot(w);
			if (died)
			{
				c.Deaths++;
			}
		}

		/// <summary>Who hit this entity last? Slot 0..3 for players, -1 otherwise.</summary>
		private static void ResolveAttacker(SimulationIteration iter, CombatEntity victim, Vector3 vpos, bool victimIsEnemy,
			out int aslot, out string acls, out string amove, out string astate)
		{
			aslot = -1;
			acls = "?";
			amove = "";
			astate = "";
			GameplayEntity a = null;
			try
			{
				a = victim.m_baseData.m_lastAttacker(iter);
			}
			catch
			{
			}
			bool combat = false;
			if (a != null)
			{
				for (int k = 0; k < 4; k++)
				{
					if (_parts[k].Present && _parts[k].NetId == a.NetID)
					{
						aslot = k;
						break;
					}
				}
				CombatEntity ce = a as CombatEntity;
				if (ce != null)
				{
					combat = true;
					acls = aslot >= 0 ? "player" : SafeName(ce);
					amove = AnimName(ce);
					astate = StateName(ce.StateMachine);
				}
				else
				{
					acls = a.GetType().Name;
				}
			}
			if (a == null && !victimIsEnemy)
			{
				// 0.14.0: test13 had 34 hits "by ?" (5 damage each, 0.15 s apart, 170 total): the attacker entity was already gone.
				// Say what was around instead: a bullet, a panic-firing bodyguard, or the boss with his state.
				string detail;
				acls = GuessUnseenSource(iter, vpos, out detail);
				amove = detail;
			}
			if (aslot < 0 && !combat && victimIsEnemy)
			{
				// Thrown objects / projectiles: credit the nearest player within reach, marked as a guess.
				float best = 3.5f;
				for (int k = 0; k < 4; k++)
				{
					if (!_parts[k].Present)
					{
						continue;
					}
					float dx = _parts[k].X - vpos.x;
					float dz = _parts[k].Z - vpos.z;
					float d = Mathf.Sqrt(dx * dx + dz * dz);
					if (d < best)
					{
						best = d;
						aslot = k;
					}
				}
				if (aslot >= 0)
				{
					amove = "~" + acls;
				}
			}
		}

		/// <summary>The attacker entity is gone (a projectile that vanished on impact): guess from what is near the victim.</summary>
		private static string GuessUnseenSource(SimulationIteration iter, Vector3 vpos, out string detail)
		{
			detail = "";
			string res = "?";
			try
			{
				iter.GetEntities(out IRestrictedList<BulletEntity> bl);
				if (bl != null)
				{
					float best = 5f;
					for (int i = 0; i < bl.RestrictedCount; i++)
					{
						BulletEntity b = bl[i];
						if (b == null)
						{
							continue;
						}
						float d = (b.Position - vpos).magnitude;
						if (d < best)
						{
							best = d;
							res = "?" + b.GetType().Name;
							detail = "bullet " + d.ToString("0.0", CultureInfo.InvariantCulture) + "u";
						}
					}
				}
			}
			catch
			{
			}
			try
			{
				iter.GetEntities(out IRestrictedList<RCG.Rollback.Components.Bosses.Ken.BodyguardEntity> bgs);
				if (bgs != null)
				{
					for (int i = 0; i < bgs.RestrictedCount; i++)
					{
						var g = bgs[i];
						if (g == null)
						{
							continue;
						}
						string s = StateName(g.StateMachine);
						if (s.IndexOf("PanicFire", StringComparison.OrdinalIgnoreCase) >= 0)
						{
							if (res == "?")
							{
								res = "?bodyguard-fire";
							}
							detail += (detail.Length > 0 ? "; " : "") + "bodyguard " + s + " z" + g.Position.z.ToString("0.0", CultureInfo.InvariantCulture);
							break;
						}
					}
				}
			}
			catch
			{
			}
			try
			{
				iter.GetEntities(out IRestrictedList<EnemyNetworkEntity> es);
				if (es != null)
				{
					for (int i = 0; i < es.RestrictedCount; i++)
					{
						EnemyNetworkEntity e = es[i];
						if (e != null && SafeName(e) == "Ken")
						{
							detail += (detail.Length > 0 ? "; " : "") + "Ken " + StateName(e.StateMachine);
							break;
						}
					}
				}
			}
			catch
			{
			}
			return res;
		}

		private static void BuildP1Context(PlayerEntity p1)
		{
			if (_curEnemies == null)
			{
				return;
			}
			Vector3 pp = p1.Position;
			int face = p1.FacingLeft ? -1 : 1;
			float best = float.MaxValue;
			EnemyNetworkEntity bestE = null;
			for (int i = 0; i < _curEnemies.RestrictedCount; i++)
			{
				EnemyNetworkEntity e = _curEnemies[i];
				if (e == null || e.m_baseData.Stamina <= 0f)
				{
					continue;
				}
				try
				{
					if (e.IsRecruit)
					{
						continue;
					}
				}
				catch
				{
				}
				Vector3 ep = e.Position;
				float dx = ep.x - pp.x;
				float dz = ep.z - pp.z;
				float d = Mathf.Sqrt(dx * dx + dz * dz);
				if (d <= 6f)
				{
					_cN++;
				}
				if (d < best)
				{
					best = d;
					bestE = e;
					_cDx = dx * face;
					_cDz = dz;
				}
			}
			if (bestE == null)
			{
				return;
			}
			_cHas = true;
			_cDist = best;
			_cCls = SafeName(bestE);
			_cState = StateName(bestE.StateMachine);
			ETrack t;
			_cHp = _enemies.TryGetValue(bestE.NetID, out t) ? Pct(Mathf.Max(t.Hp, 0f), t.Max) : 1f;
			_cAtk = false;
			try
			{
				_cAtk = bestE.IsAboutToOrIsAttackingSomeone();
			}
			catch
			{
			}
		}

		private static int CountEnemiesNear(Vector3 p, float radius)
		{
			int n = 0;
			if (_curEnemies == null)
			{
				return 0;
			}
			for (int i = 0; i < _curEnemies.RestrictedCount; i++)
			{
				EnemyNetworkEntity e = _curEnemies[i];
				if (e == null || e.m_baseData.Stamina <= 0f)
				{
					continue;
				}
				float dx = e.Position.x - p.x;
				float dz = e.Position.z - p.z;
				if (dx * dx + dz * dz <= radius * radius)
				{
					n++;
				}
			}
			return n;
		}

		// ------------------------------------------------------------------
		// Stages + summary
		// ------------------------------------------------------------------
		private static void CheckStage(SimulationIteration iter, float now)
		{
			string name = null;
			try
			{
				ServerStateEntity sse = ServerStateEntity.Singleton(iter);
				if (sse != null)
				{
					name = BoltLinker.GetSceneNameFromIndex(sse.m_serverData.CurrentSceneBuildIndex);
				}
			}
			catch
			{
			}
			if (string.IsNullOrEmpty(name) || name == _scene)
			{
				return;
			}
			if (!string.IsNullOrEmpty(_scene))
			{
				EndStage("scene change to " + name, false);
			}
			_scene = name;
			_sceneShort = name.Length > 28 ? name.Substring(0, 28) : name;
			_stageNo++;
			_stageStart = now;
			if (BotsActive)
			{
				JsonW w = BeginBot("stage", -1);
				w.S("scene", name).I("n", _stageNo);
				EmitBot(w);
			}
			if (PlayerActive)
			{
				PRow("stage", name, "", _stageNo, "");
			}
		}

		private static string BuildStageJson(bool inProgress, string reason, float now)
		{
			JsonW w = _sw;
			w.Reset();
			w.Begin();
			w.I("n", _stageNo).S("scene", _scene).N("start_sec", _stageStart).N("end_sec", now).N("duration_sec", now - _stageStart);
			w.S("reason", reason).B("in_progress", inProgress).S("skill", _cfg.Skill);
			w.Begin("bots");
			for (int i = 0; i < 3; i++)
			{
				if (_botStage[i].HasActivity())
				{
					_botStage[i].Write(w, "P" + (i + 2));
				}
			}
			w.End();
			if (_plStage.HasActivity())
			{
				_plStage.Write(w, "player");
			}
			w.End();
			return w.ToString();
		}

		private static bool StageHasActivity()
		{
			if (_plStage.HasActivity())
			{
				return true;
			}
			for (int i = 0; i < 3; i++)
			{
				if (_botStage[i].HasActivity())
				{
					return true;
				}
			}
			return false;
		}

		private static void EndStage(string reason, bool final)
		{
			float now = Now;
			for (int b = 0; b < 3; b++)
			{
				CloseBurst(b, _bs[b], now);
			}
			PlayerRecorder.FlushCombo(now);
			if (StageHasActivity())
			{
				string blob = BuildStageJson(false, reason, now);
				_stageBlobs.Add(blob);
				LogStageDigest(reason, now);
				for (int i = 0; i < 3; i++)
				{
					_botSession[i].Add(_botStage[i]);
				}
				_plSession.Add(_plStage);
			}
			_botStage = NewBotCounters();
			_plStage = new PlayerCounters();
			WriteSummary(final);
			FlushAll();
		}

		private static void LogStageDigest(string reason, float now)
		{
			try
			{
				StringBuilder sb = new StringBuilder();
				sb.Append("[stats] stage ").Append(_stageNo).Append(' ').Append(_scene).Append(" (").Append(((int)(now - _stageStart)).ToString(CultureInfo.InvariantCulture)).Append("s, ").Append(reason).Append(")");
				if (_plStage.HasActivity())
				{
					sb.Append(" | you: hits ").Append(_plStage.Hits).Append(" dmg ").Append(Math.Round(_plStage.DmgDealt)).Append(" taken ").Append(Math.Round(_plStage.DmgTaken)).Append(" KOs ").Append(_plStage.Kos).Append(" deaths ").Append(_plStage.Deaths);
				}
				for (int i = 0; i < 3; i++)
				{
					BotCounters c = _botStage[i];
					if (!c.HasActivity())
					{
						continue;
					}
					sb.Append(" | P").Append(i + 2).Append(' ').Append(c.Character).Append(": hits ").Append(c.Hits).Append(" dmg ").Append(Math.Round(c.DmgDealt))
						.Append(" taken ").Append(Math.Round(c.DmgTaken)).Append(" KOs ").Append(c.Kos).Append(" deaths ").Append(c.Deaths)
						.Append(" stuck ").Append(c.StuckSec.ToString("0.0", CultureInfo.InvariantCulture)).Append("s idle ").Append(c.IdleWithEnemiesSec.ToString("0.0", CultureInfo.InvariantCulture)).Append('s');
				}
				BotLog.Info(sb.ToString());
			}
			catch
			{
			}
		}

		private static void WriteSummary(bool final)
		{
			if (!_ready || _dead)
			{
				return;
			}
			try
			{
				bool cur = StageHasActivity();
				if (_stageBlobs.Count == 0 && !cur)
				{
					return;
				}
				float now = Now;
				JsonW w = _sw;
				string curBlob = cur ? BuildStageJson(true, "in progress", now) : null;
				w.Reset();
				w.Begin();
				w.S("version", Version).S("session", LogStore.SessionId).S("skill", _cfg.Skill);
				w.S("started", _startedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
				w.S("updated", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
				w.N("duration_sec", now).B("final", final);
				w.BeginArr("stages");
				for (int i = 0; i < _stageBlobs.Count; i++)
				{
					w.ArrRaw(_stageBlobs[i]);
				}
				if (curBlob != null)
				{
					w.ArrRaw(curBlob);
				}
				w.End();
				w.Begin("totals");
				w.Begin("bots");
				for (int i = 0; i < 3; i++)
				{
					BotCounters sum = new BotCounters();
					sum.Add(_botSession[i]);
					sum.Add(_botStage[i]);
					if (sum.HasActivity())
					{
						sum.Write(w, "P" + (i + 2));
					}
				}
				w.End();
				PlayerCounters ps = new PlayerCounters();
				ps.Add(_plSession);
				ps.Add(_plStage);
				if (ps.HasActivity())
				{
					ps.Write(w, "player");
				}
				w.End();
				w.End();
				string path = LogStore.PathFor("summary", "json");
				File.WriteAllText(path, w.ToString());
			}
			catch (Exception ex)
			{
				BotLog.Warn("Writing summary failed: " + ex.Message);
			}
		}

		// ------------------------------------------------------------------
		// Helpers
		// ------------------------------------------------------------------
		internal static string StateName(INfsm sm)
		{
			if (sm == null)
			{
				return "";
			}
			try
			{
				INFSMState s = sm.GetCurrentStateAs<INFSMState>();
				if (s == null)
				{
					return "";
				}
				Type t = s.GetType();
				string n;
				if (!_typeNames.TryGetValue(t, out n))
				{
					n = t.Name;
					if (n.StartsWith("PlayerEntity", StringComparison.Ordinal))
					{
						n = n.Substring(12);
					}
					else if (n.StartsWith("EnemyEntity", StringComparison.Ordinal))
					{
						n = n.Substring(11);
					}
					int tick = n.IndexOf('`');
					if (tick > 0)
					{
						n = n.Substring(0, tick);
					}
					_typeNames[t] = n;
				}
				return n;
			}
			catch
			{
				return "";
			}
		}

		internal static string AnimName(CombatEntity e)
		{
			try
			{
				return e.Animation != null && e.Animation.m_name != null ? e.Animation.m_name : "";
			}
			catch
			{
				return "";
			}
		}

		internal static string SafeName(CombatEntity e)
		{
			try
			{
				string n = e.ClassName;
				return string.IsNullOrEmpty(n) ? "enemy" : n;
			}
			catch
			{
				return "enemy";
			}
		}

		private static float SafeMax(CombatEntity e, SimulationIteration iter)
		{
			try
			{
				float m = e.MaxStamina(iter);
				return m > 0f ? m : 1f;
			}
			catch
			{
				return 1f;
			}
		}

		private static bool HasWeapon(PlayerEntity p, SimulationIteration iter)
		{
			try
			{
				return p.HeldWeapon(iter) != null;
			}
			catch
			{
				return false;
			}
		}

		internal static float Pct(float hp, float max)
		{
			if (max <= 0.0001f)
			{
				return 0f;
			}
			return Mathf.Clamp01(hp / max);
		}

		internal static string Sk(string s)
		{
			return s ?? "";
		}
	}
}
