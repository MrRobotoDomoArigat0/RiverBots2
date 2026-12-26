using System;
using System.Collections.Generic;
using RCG.Rollback.Components;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.20.0: slot geometry is an off-kilter diamond tilted down (see FormGeom). 0.18.0: the waiting formation around P1. Diamond (default) with P1 as the leader, P1 facing right:
	///
	///            P3 (behind P1, one lane up / far lane)
	///   P1  P2   .   (P2 straight behind P1, same lane)
	///            P4 (behind P1, one lane down / near lane)
	///
	/// P3 and P4 stand half way between P1 and P2 in x. Everything mirrors with P1's facing / travel direction, but only
	/// after P1 has faced or moved the new way for 0.5 s (hysteresis, so a turn-around or a stop does not make the bots
	/// jitter). Fighting, reviving, looting, shopping and climbing all run before the follow logic, so they keep priority;
	/// the bots walk back to their spots afterwards. Fewer bots: the spots are used in P2, P3, P4 order.
	/// </summary>
	internal static partial class BotAI
	{
		private static int _formDir = 1;
		private static int _formCand;
		private static float _formCandSince;
		private static float _formStamp = -1f;
		private static float _formLastT = -1f;
		private static float _formLastX;
		private static float _formVx;
		private static bool _formInit;
		private static string _formScene = "";
		private static float _zMin = 99f, _zMax = -99f;
		private static bool _zSeeded;
		private static bool _formCfgLogged;

		private const float FlipDelay = 0.5f;
		private static readonly float[] ShrinkScale = { 1f, 0.7f, 0.45f, 0.2f, 0.1f };

		// z range of the walkable lanes in each stage, from the player's own recordings (a lower bound: the range only grows as players walk)
		private static readonly Dictionary<string, float[]> _laneSeed = new Dictionary<string, float[]>
		{
			{ "World_2_Alleyway", new[] { -4.3f, 0.25f } },
			{ "World_2_BeanBallCourt", new[] { -5.35f, -0.87f } },
			{ "World_2_CapitalAveBridge", new[] { -7.12f, 1.89f } },
			{ "World_2_CapitalAveV2", new[] { -7.12f, 4.89f } },
			{ "World_2_FoodCourt", new[] { -10.73f, -0.27f } },
			{ "World_2_FrontGate", new[] { -3.58f, -1.62f } },
			{ "World_2_KyokosHouse", new[] { -5.12f, 2.09f } },
			{ "World_2_KyokosRoom", new[] { -2.69f, -0.99f } },
			{ "World_2_MallEntrance", new[] { -5.5f, -0.09f } },
			{ "World_2_MallLobby", new[] { -5.51f, -0.09f } },
			{ "World_2_MovieTheater", new[] { -7.12f, -2.19f } },
			{ "World_2_NorthRavineLane", new[] { -8.21f, 1.4f } },
			{ "World_2_SportsStore", new[] { -11.82f, -0.27f } },
			{ "World_2_StoreEntrances", new[] { -5.49f, -1.7f } },
			{ "World_2_TrainingGym", new[] { -4.05f, 3.83f } },
			{ "World_2_WWLeft", new[] { -7.65f, 0.96f } },
			{ "World_2_WWRight", new[] { -7.01f, 0.95f } },
			{ "World_2_WindingWay", new[] { -7.0f, 1.05f } }
		};

		internal static bool FormationOn()
		{
			try
			{
				Plugin p = Plugin.Instance;
				return p == null || p.Config == null || p.Config.FormationDiamond;
			}
			catch
			{
				return true;
			}
		}

		private static void FormSpacing(out float spX, out float spZ)
		{
			spX = 1.3f;
			spZ = 0.8f;
			try
			{
				Plugin p = Plugin.Instance;
				if (p != null && p.Config != null)
				{
					spX = p.Config.FormationSpacingX;
					spZ = p.Config.FormationSpacingZ;
				}
			}
			catch
			{
			}
		}

		// 0.20.0 geometry (P1 facing left in the sketch; "back" = away from P1's travel direction, + dz = up the screen / far lane).
		// back is in multiples of FormationSpacingX / 2 character widths, dz in multiples of FormationSpacingZ widths.
		//   slot 0 far-back   : back 2.4, dz = -FormationBackDrop (default 0.45), so it is not straight behind P1
		//   slot 1 upper-back : back 1.0, dz +0.9
		//   slot 2 lower-back : back 1.0, dz -1.25
		private const float FarBackMul = 2.4f;
		private const float UpDzMul = 0.9f;
		private const float DownDzMul = 1.25f;

		private static float FormBackDrop()
		{
			try
			{
				Plugin p = Plugin.Instance;
				if (p != null && p.Config != null)
				{
					return p.Config.FormationBackDrop;
				}
			}
			catch
			{
			}
			return 0.45f;
		}

		private static void FormGeom(int slot, out float backMul, out float dzMul)
		{
			if (slot == 1)
			{
				backMul = 1f;
				dzMul = UpDzMul;
			}
			else if (slot == 2)
			{
				backMul = 1f;
				dzMul = -DownDzMul;
			}
			else
			{
				backMul = FarBackMul;
				dzMul = -FormBackDrop();
			}
		}

		/// <summary>0 for the first active bot (P2 spot), 1 for the second (P3 spot), 2 for the third (P4 spot).</summary>
		private static int FormRank(int slotIndex)
		{
			int rank = 0;
			try
			{
				Plugin p = Plugin.Instance;
				if (p == null || p.Sessions == null)
				{
					return Mathf.Clamp(slotIndex, 0, 2);
				}
				for (int j = 0; j < slotIndex && j < p.Sessions.Length; j++)
				{
					if (p.Sessions[j] != null && p.Sessions[j].IsEnabled)
					{
						rank++;
					}
				}
			}
			catch
			{
				return Mathf.Clamp(slotIndex, 0, 2);
			}
			return Mathf.Clamp(rank, 0, 2);
		}

		/// <summary>Called every bot tick: keeps the lane range of this stage and P1's (debounced) travel direction.</summary>
		private static void FormObserve(PlayerEntity lead, PlayerEntity bot, float now, int slotIndex)
		{
			string scene = Telemetry.SceneName ?? "";
			if (scene != _formScene || !_zSeeded)
			{
				_formScene = scene;
				_zSeeded = true;
				_zMin = 99f;
				_zMax = -99f;
				float[] seed;
				if (_laneSeed.TryGetValue(scene, out seed))
				{
					_zMin = seed[0];
					_zMax = seed[1];
				}
				else if (lead != null)
				{
					// unknown stage: assume a little room either side of P1 until the players have walked around
					_zMin = lead.Position.z - 1.5f;
					_zMax = lead.Position.z + 1.5f;
				}
				_formInit = false;
				FormClearClaims();
				if (!_formCfgLogged)
				{
					_formCfgLogged = true;
					float ax, az;
					FormSpacing(out ax, out az);
					BotLog.Info("formation: " + (FormationOn() ? "Diamond" : "Loose") + ", spacing X=" + ax.ToString("0.##") + " Z=" + az.ToString("0.##") + " character widths");
				}
				BotLog.Info("formation lane range for " + scene + ": z " + _zMin.ToString("0.00") + " .. " + _zMax.ToString("0.00") + (_laneSeed.ContainsKey(scene) ? " (from your recordings)" : " (unknown stage, learning)"));
			}
			if (lead != null)
			{
				float lz = lead.Position.z;
				if (lz < _zMin) _zMin = lz;
				if (lz > _zMax) _zMax = lz;
			}
			if (bot != null)
			{
				float bz = bot.Position.z;
				if (bz < _zMin) _zMin = bz;
				if (bz > _zMax) _zMax = bz;
			}
			if (bot != null)
			{
				_fPos[slotIndex] = bot.Position;
				_fSeenAt[slotIndex] = now;
				_fW[slotIndex] = CharWidth(bot);
			}
			if (lead == null || Mathf.Approximately(now, _formStamp))
			{
				return;
			}
			_formStamp = now;
			FormUpdateDir(lead, now, slotIndex);
			FormAssign(lead, now);
		}

		private static void FormUpdateDir(PlayerEntity lead, float now, int slotIndex)
		{
			float dt = now - _formLastT;
			float x = lead.Position.x;
			if (!_formInit || dt <= 0.0001f || dt > 0.5f)
			{
				_formInit = true;
				_formVx = 0f;
				if (_formCand == 0)
				{
					_formDir = lead.FacingLeft ? -1 : 1;
				}
			}
			else
			{
				float vx = (x - _formLastX) / dt;
				_formVx = Mathf.Lerp(_formVx, vx, Mathf.Clamp01(dt * 8f));
			}
			_formLastT = now;
			_formLastX = x;
			int want = Mathf.Abs(_formVx) > 0.6f ? (_formVx < 0f ? -1 : 1) : (lead.FacingLeft ? -1 : 1);
			if (want == _formDir)
			{
				_formCand = 0;
				return;
			}
			if (want != _formCand)
			{
				_formCand = want;
				_formCandSince = now;
			}
			else if (now - _formCandSince >= FlipDelay)
			{
				_formDir = want;
				_formCand = 0;
				_fFlipPending = true;
				Telemetry.BotMark(slotIndex, "formation_flip", "formation now faces " + (want < 0 ? "left" : "right") + " (P1 " + (Mathf.Abs(_formVx) > 0.6f ? "moved" : "faced") + " that way for " + FlipDelay.ToString("0.0") + " s)");
			}
		}


		/// <summary>The wanted spot for this bot in the diamond.</summary>
		private static Vector3 FormationSlot(BotSession session, PlayerEntity lead, float width, float now, Memory mem)
		{
			float spX, spZ;
			FormSpacing(out spX, out spZ);
			int rank = FormSlotFor(session.SlotIndex);
			if (mem.FormShrink > 0 && now - mem.FormShrinkAt > 12f)
			{
				mem.FormShrink--;
				mem.FormShrinkAt = now;
			}
			int level = now < mem.SlotBlockedUntil ? 4 : mem.FormShrink;
			float scale = ShrinkScale[Mathf.Clamp(level, 0, 4)];
			Vector3 lp = lead.Position;
			float geoBack, geoDz;
			FormGeom(rank, out geoBack, out geoDz);
			float dzWanted = geoDz * spZ * width * scale;
			float zC = Mathf.Clamp(lp.z + dzWanted, _zMin, _zMax);
			float shortage = 0f;
			if (rank > 0)
			{
				float full = Mathf.Abs(dzWanted);
				shortage = full > 0.01f ? Mathf.Clamp01(1f - Mathf.Abs(zC - lp.z) / full) : 0f;
			}
			// upper / lower: unless the lane is too narrow for their up / down offset, then they line up further back behind the
			// far-back spot instead of piling on top of each other
			float backMul = rank == 0 ? geoBack : (rank == 1 ? geoBack + 2.6f * shortage : geoBack + 4.6f * shortage);
			float back = spX * 0.5f * width * backMul * scale;
			Vector3 p = lp;
			p.x = lp.x - _formDir * back;
			p.z = zC;
			p.y = lp.y;

			int stage = Telemetry.StageNo;
			bool changed = _formDir != mem.FormLastDir || rank != mem.FormLastRank || level != mem.FormLastShrink || stage != mem.FormLastStage;
			if (changed || now - mem.FormLogAt > 30f)
			{
				mem.FormLastDir = _formDir;
				mem.FormLastRank = rank;
				mem.FormLastShrink = level;
				mem.FormLastStage = stage;
				mem.FormLogAt = now;
				Telemetry.BotMark(session.SlotIndex, "formation", "Diamond slot " + SlotNames[rank] + " for P" + (session.SlotIndex + 2) + ", P1 faces " + (_formDir < 0 ? "left" : "right")
					+ ": back " + (back / Mathf.Max(width, 0.01f)).ToString("0.00") + " w, dz " + (zC - lp.z).ToString("0.00") + ", pulled in level " + level
					+ (shortage > 0.05f ? ", narrow lane (shortage " + shortage.ToString("0.00") + ")" : "")
					+ ", lane z " + _zMin.ToString("0.00") + ".." + _zMax.ToString("0.00") + ", slot x=" + p.x.ToString("0.00") + " z=" + p.z.ToString("0.00"));
			}
			return p;
		}

		/// <summary>Keeps a spot inside the walkable lanes and the camera view (moves it towards P1 until it fits).</summary>
		private static Vector3 FormClamp(Vector3 slot, Vector3 lead, float width)
		{
			slot.z = Mathf.Clamp(slot.z, Mathf.Min(_zMin, lead.z), Mathf.Max(_zMax, lead.z));
			try
			{
				if (CameraKnown() && OnScreen(lead, 0f) && !OnScreen(slot, -0.05f))
				{
					for (int i = 1; i <= 10; i++)
					{
						Vector3 q = Vector3.Lerp(slot, lead, i / 10f);
						if (OnScreen(q, -0.05f))
						{
							return q;
						}
					}
					return lead;
				}
			}
			catch
			{
			}
			return slot;
		}

		// ---------- 0.19.0 dynamic slots ----------
		// The diamond has three slots: 0 behind P1, 1 upper-back, 2 lower-back. With N bots on, slots 0..N-1 exist.
		// A bot that comes back to follow mode claims the nearest free slot; a settled bot keeps its slot (claims are locked for
		// 1.5 s and only released after the bot has been fighting / reviving / looting for 1.2 s). A returning bot only takes an
		// occupied slot when it is much closer to it and the owner is far away. When the diamond flips sides everybody is
		// re-assigned by nearest (best total distance, so nobody crosses through anybody).
		private static readonly string[] SlotNames = { "behind", "upper-back", "lower-back" };
		private static readonly int[] _fClaim = { -1, -1, -1 };
		private static readonly float[] _fLock = new float[3];
		private static readonly float[] _fFollowAt = { -99f, -99f, -99f };
		private static readonly float[] _fSeenAt = { -99f, -99f, -99f };
		private static readonly Vector3[] _fPos = new Vector3[3];
		private static readonly float[] _fW = { 0.7f, 0.7f, 0.7f };
		private static readonly int[] _fProsp = { 0, 1, 2 };
		private static bool _fFlipPending;
		private const float ClaimLock = 1.5f;

		private static void FormClearClaims()
		{
			for (int i = 0; i < 3; i++)
			{
				_fClaim[i] = -1;
				_fLock[i] = 0f;
				_fFollowAt[i] = -99f;
			}
			_fFlipPending = false;
		}

		internal static void FormReset(int slotIndex)
		{
			if (slotIndex >= 0 && slotIndex < 3)
			{
				_fClaim[slotIndex] = -1;
				_fSeenAt[slotIndex] = -99f;
				_fFollowAt[slotIndex] = -99f;
			}
		}

		/// <summary>Called with the action label of every bot tick: a bot counts as "in follow mode" while it is following P1.</summary>
		private static void FormNoteAction(int slotIndex, string label, float now)
		{
			if (slotIndex < 0 || slotIndex > 2 || label == null)
			{
				return;
			}
			if (label.StartsWith("following", StringComparison.Ordinal) || label == "sprinting")
			{
				_fFollowAt[slotIndex] = now;
			}
		}

		private static int FormSlotFor(int slotIndex)
		{
			int bi = Mathf.Clamp(slotIndex, 0, 2);
			int s = _fClaim[bi] >= 0 ? _fClaim[bi] : _fProsp[bi];
			return Mathf.Clamp(s, 0, 2);
		}

		private static int FormSlotCount()
		{
			int n = 0;
			try
			{
				Plugin p = Plugin.Instance;
				if (p != null && p.Sessions != null)
				{
					for (int j = 0; j < p.Sessions.Length && j < 3; j++)
					{
						if (p.Sessions[j] != null && p.Sessions[j].IsEnabled)
						{
							n++;
						}
					}
				}
			}
			catch
			{
			}
			return Mathf.Clamp(n, 1, 3);
		}

		/// <summary>Ideal (unclamped, unscaled) spot of a slot, used only to compare distances for the assignment.</summary>
		private static Vector3 FormSlotPos(int slot, PlayerEntity lead, int dir, float w)
		{
			float spX, spZ;
			FormSpacing(out spX, out spZ);
			Vector3 p = lead.Position;
			float gb, gd;
			FormGeom(slot, out gb, out gd);
			p.x -= dir * spX * 0.5f * w * gb;
			p.z += gd * spZ * w;
			p.z = Mathf.Clamp(p.z, Mathf.Min(_zMin, lead.Position.z), Mathf.Max(_zMax, lead.Position.z));
			return p;
		}

		private static float FormDist(int bot, int slot, PlayerEntity lead, int dir)
		{
			Vector3 sp = FormSlotPos(slot, lead, dir, _fW[bot]);
			Vector3 d = sp - _fPos[bot];
			d.y = 0f;
			return d.magnitude;
		}

		private static string FormClaimName(int bot)
		{
			return "P" + (bot + 2);
		}

		private static void FormSetClaim(int bot, int slot, float now, PlayerEntity lead, string why)
		{
			int old = _fClaim[bot];
			_fClaim[bot] = slot;
			_fLock[bot] = now + ClaimLock;
			if (old != slot)
			{
				Telemetry.BotMark(bot, "formation_claim", FormClaimName(bot) + " claims " + SlotNames[slot] + " (" + why + "), " + FormDist(bot, slot, lead, _formDir).ToString("0.00") + " away, locked " + ClaimLock.ToString("0.0") + " s; claims now: " + FormClaimSummary());
			}
		}

		private static string FormClaimSummary()
		{
			string t = "";
			for (int i = 0; i < 3; i++)
			{
				t += (i > 0 ? ", " : "") + FormClaimName(i) + "=" + (_fClaim[i] >= 0 ? SlotNames[_fClaim[i]] : "-");
			}
			return t;
		}

		private static void FormRelease(int bot, string why)
		{
			if (_fClaim[bot] >= 0)
			{
				Telemetry.BotMark(bot, "formation_claim", FormClaimName(bot) + " releases " + SlotNames[_fClaim[bot]] + " (" + why + ")");
				_fClaim[bot] = -1;
			}
		}

		private static bool FormFollowing(int bot, float now)
		{
			return now - _fFollowAt[bot] < 0.6f;
		}

		/// <summary>Best total distance for the given bots over the given slots (at most 3 x 3, so brute force). Returns the slot per bot (or -1).</summary>
		private static int[] FormMatch(List<int> bots, List<int> slots, PlayerEntity lead, int dir)
		{
			int[] best = new int[bots.Count];
			for (int i = 0; i < best.Length; i++) best[i] = -1;
			if (bots.Count == 0 || slots.Count == 0)
			{
				return best;
			}
			float bestCost = float.MaxValue;
			int[] cur = new int[bots.Count];
			bool[] used = new bool[slots.Count];
			FormMatchRec(bots, slots, lead, dir, 0, 0f, cur, used, ref bestCost, best);
			return best;
		}

		private static void FormMatchRec(List<int> bots, List<int> slots, PlayerEntity lead, int dir, int i, float cost, int[] cur, bool[] used, ref float bestCost, int[] best)
		{
			if (i == bots.Count)
			{
				// prefer matching more bots (unmatched costs a lot), then lower distance
				int unmatched = 0;
				for (int k = 0; k < cur.Length; k++) if (cur[k] < 0) unmatched++;
				float total = cost + unmatched * 1000f;
				if (total < bestCost)
				{
					bestCost = total;
					Array.Copy(cur, best, cur.Length);
				}
				return;
			}
			bool any = false;
			for (int j = 0; j < slots.Count; j++)
			{
				if (used[j])
				{
					continue;
				}
				any = true;
				used[j] = true;
				cur[i] = slots[j];
				float d = FormDist(bots[i], slots[j], lead, dir);
				FormMatchRec(bots, slots, lead, dir, i + 1, cost + d * d, cur, used, ref bestCost, best);
				used[j] = false;
			}
			if (!any || bots.Count > slots.Count)
			{
				cur[i] = -1;
				FormMatchRec(bots, slots, lead, dir, i + 1, cost, cur, used, ref bestCost, best);
			}
		}

		/// <summary>Runs once per frame (from the first bot that ticks): releases, re-assigns on a flip, hands out free slots, and sets the non-binding spots of busy bots.</summary>
		private static void FormAssign(PlayerEntity lead, float now)
		{
			int n = FormSlotCount();
			List<int> active = new List<int>();
			for (int b = 0; b < 3; b++)
			{
				bool on = false;
				try
				{
					Plugin p = Plugin.Instance;
					on = p != null && p.Sessions != null && b < p.Sessions.Length && p.Sessions[b] != null && p.Sessions[b].IsEnabled && now - _fSeenAt[b] < 1.5f;
				}
				catch
				{
				}
				if (on)
				{
					active.Add(b);
				}
				else if (_fClaim[b] >= 0)
				{
					FormRelease(b, "bot not active");
				}
			}
			// release: busy for a while (fighting, reviving, looting...) and the lock is over, or the slot no longer exists
			for (int i = 0; i < active.Count; i++)
			{
				int b = active[i];
				if (_fClaim[b] < 0)
				{
					continue;
				}
				if (_fClaim[b] >= n)
				{
					FormRelease(b, "fewer bots on");
				}
				else if (!FormFollowing(b, now) && now - _fFollowAt[b] > 1.2f && now > _fLock[b])
				{
					FormRelease(b, "busy, not following");
				}
			}
			// the diamond flipped sides: best total distance over everybody who is following or holds a slot
			if (_fFlipPending)
			{
				_fFlipPending = false;
				List<int> part = new List<int>();
				for (int i = 0; i < active.Count; i++)
				{
					int b = active[i];
					if (_fClaim[b] >= 0 || FormFollowing(b, now))
					{
						part.Add(b);
					}
				}
				List<int> all = new List<int>();
				for (int sIdx = 0; sIdx < n; sIdx++) all.Add(sIdx);
				int[] m = FormMatch(part, all, lead, _formDir);
				for (int i = 0; i < part.Count; i++)
				{
					if (m[i] >= 0)
					{
						int oldClaim = _fClaim[part[i]];
						_fClaim[part[i]] = -1;
						FormSetClaim(part[i], m[i], now, lead, "flip, nearest" + (oldClaim == m[i] ? ", same slot" : ""));
					}
				}
			}
			// a returning bot much closer to an occupied slot than its far-away owner takes it over (at most one per frame)
			List<int> freeBots = new List<int>();
			for (int i = 0; i < active.Count; i++)
			{
				if (_fClaim[active[i]] < 0 && FormFollowing(active[i], now))
				{
					freeBots.Add(active[i]);
				}
			}
			for (int i = 0; i < freeBots.Count; i++)
			{
				int r = freeBots[i];
				float bestFree = float.MaxValue;
				for (int sIdx = 0; sIdx < n; sIdx++)
				{
					bool taken = false;
					for (int o = 0; o < 3; o++) if (_fClaim[o] == sIdx) taken = true;
					if (!taken) bestFree = Mathf.Min(bestFree, FormDist(r, sIdx, lead, _formDir));
				}
				for (int o = 0; o < 3; o++)
				{
					int sIdx = _fClaim[o];
					if (sIdx < 0 || o == r || now <= _fLock[o])
					{
						continue;
					}
					float dO = FormDist(o, sIdx, lead, _formDir);
					float dR = FormDist(r, sIdx, lead, _formDir);
					if (dO > 3f * _fW[o] && dR < 0.5f * dO && dR < 0.6f * bestFree)
					{
						FormRelease(o, "taken over by " + FormClaimName(r) + " (it is " + dR.ToString("0.0") + " from it, the owner " + dO.ToString("0.0"));
						break;
					}
				}
			}
			// free, following bots claim the nearest free slots (best total distance)
			freeBots.Clear();
			for (int i = 0; i < active.Count; i++)
			{
				if (_fClaim[active[i]] < 0 && FormFollowing(active[i], now))
				{
					freeBots.Add(active[i]);
				}
			}
			List<int> freeSlots = new List<int>();
			for (int sIdx = 0; sIdx < n; sIdx++)
			{
				bool taken = false;
				for (int o = 0; o < 3; o++) if (_fClaim[o] == sIdx) taken = true;
				if (!taken) freeSlots.Add(sIdx);
			}
			if (freeBots.Count > 0)
			{
				int[] m2 = FormMatch(freeBots, freeSlots, lead, _formDir);
				for (int i = 0; i < freeBots.Count; i++)
				{
					if (m2[i] >= 0)
					{
						FormSetClaim(freeBots[i], m2[i], now, lead, "back in follow mode, nearest free slot");
						freeSlots.Remove(m2[i]);
					}
				}
			}
			// busy bots (no claim): where they will go when they come back = the nearest free slot, not binding
			for (int b = 0; b < 3; b++)
			{
				if (_fClaim[b] >= 0)
				{
					continue;
				}
				int pick = -1;
				float bd = float.MaxValue;
				for (int i = 0; i < freeSlots.Count; i++)
				{
					float d = FormDist(b, freeSlots[i], lead, _formDir);
					if (d < bd)
					{
						bd = d;
						pick = freeSlots[i];
					}
				}
				if (pick < 0)
				{
					pick = Mathf.Min(b, n - 1);
				}
				_fProsp[b] = pick;
			}
		}
	}
}
