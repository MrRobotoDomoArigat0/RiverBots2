using System;
using System.Collections.Generic;
using RCG.Environment;
using RCG.Rollback;
using Tools.BinaryRollback;
using RCG.Rollback.Components;
using RCG.Rollback.Components.Environment;
using UnityEngine;

namespace RiverBots
{
	internal static partial class BotAI
	{
		// ---------- test28: Robot Club entrance electric floor panel dodge ----------

		private struct FloorPanel
		{
			public string Name;
			public Bounds B;
			public bool Dangerous;
			public bool Live;
		}

		private static readonly Dictionary<string, Bounds> _floorBoundsCache = new Dictionary<string, Bounds>();
		private static readonly List<FloorPanel> _floorPanels = new List<FloorPanel>();
		private static string _floorCacheScene = "";
		private static float _floorNextStateLog;
		private static string _floorLastState = "";

		/// <summary>Seconds before a panel switches on that it already counts as dangerous (lights blink about 2 s before).</summary>
		private const float FloorWarnLead = 2.0f;
		private const float FloorLoop = 30.983f;

		private static float _floorNextScan;

		private static bool now_ScanDue()
		{
			float t = Time.unscaledTime;
			if (t < _floorNextScan)
			{
				return false;
			}
			_floorNextScan = t + 2f;
			return true;
		}

		private static int FloorGroup(string name)
		{
			if (string.IsNullOrEmpty(name) || !name.StartsWith("E-Floor", StringComparison.Ordinal) || name.Length < 8)
			{
				return 0;
			}
			char c = name[7];
			return c >= '1' && c <= '4' ? c - '0' : 0;
		}

		/// <summary>Clip TemporaryElectricFloorIdle: group on windows, minus the warning lead.</summary>
		private static bool FloorGroupDangerousAt(int group, float t)
		{
			switch (group)
			{
				case 1: return t >= 7.633f - FloorWarnLead && t < 12.633f;
				case 2: return t >= 16.617f - FloorWarnLead && t < 21.633f;
				case 3: return t >= 25.617f - FloorWarnLead && t < 30.633f;
				default: return false;
			}
		}

		/// <summary>
		/// Reads the floor panels. Returns false when the panel state cannot be read (caller uses the stay-close fallback).
		/// Live panels: HazardEntity.ActiveAttack. Coming soon: ElectricGrid AnimatedEntity time against the clip schedule.
		/// </summary>
		private static bool ReadFloorPanels(SimulationIteration iter, out bool haveTime, out float animTime)
		{
			haveTime = false;
			animTime = 0f;
			_floorPanels.Clear();
			string scene = Telemetry.SceneName ?? "";
			if (scene != _floorCacheScene)
			{
				_floorCacheScene = scene;
				_floorBoundsCache.Clear();
			}
			try
			{
				iter.GetEntities(out IRestrictedList<AnimatedEntity> anims);
				if (anims != null)
				{
					for (int i = 0; i < anims.RestrictedCount; i++)
					{
						AnimatedEntity a = anims[i];
						AnimatedObject ao = a != null && a.m_data != null ? a.m_data.m_sceneRef as AnimatedObject : null;
						if (ao != null && ao.gameObject != null && ao.gameObject.name == "ElectricGrid")
						{
							animTime = a.m_data.m_animationTime;
							haveTime = a.m_data.m_isPlaying && !float.IsNaN(animTime) && animTime >= 0f;
							break;
						}
					}
				}
			}
			catch
			{
				haveTime = false;
			}
			if (haveTime && animTime > FloorLoop)
			{
				animTime = animTime % FloorLoop;
			}

			// Panel bounds from the scene objects too, so a panel that is switched off (and maybe has no entity) is still known.
			if (now_ScanDue())
			{
				try
				{
					Hazard[] all = Resources.FindObjectsOfTypeAll<Hazard>();
					if (all != null)
					{
						for (int i = 0; i < all.Length; i++)
						{
							Hazard hz0 = all[i];
							if (hz0 == null || hz0.gameObject == null || !hz0.gameObject.scene.IsValid())
							{
								continue;
							}
							string nm = hz0.gameObject.name;
							if (FloorGroup(nm) == 0)
							{
								continue;
							}
							Bounds bb = hz0.Bounds;
							if (bb.size.x > 0.3f && (bb.size.z > 0.3f || bb.size.y > 0.3f))
							{
								_floorBoundsCache[nm] = bb;
							}
						}
					}
				}
				catch
				{
				}
			}

			int found = 0;
			int usable = 0;
			try
			{
				iter.GetEntities(out IRestrictedList<HazardEntity> hz);
				if (hz == null)
				{
					return false;
				}
				for (int i = 0; i < hz.RestrictedCount; i++)
				{
					HazardEntity h = hz[i];
					if (h == null || h.m_data == null)
					{
						continue;
					}
					Hazard src = h.m_data.m_sceneRef;
					if (src == null || src.gameObject == null)
					{
						continue;
					}
					string name = src.gameObject.name;
					int group = FloorGroup(name);
					if (group == 0)
					{
						continue;
					}
					found++;
					Bounds b = default(Bounds);
					bool ok = false;
					try
					{
						b = h.AttackBounds;
						ok = b.size.x > 0.3f && (b.size.z > 0.3f || b.size.y > 0.3f);
					}
					catch
					{
						ok = false;
					}
					if (ok)
					{
						_floorBoundsCache[name] = b;
					}
					else if (!_floorBoundsCache.TryGetValue(name, out b))
					{
						continue;
					}
					usable++;
					bool live = false;
					try { live = h.ActiveAttack; } catch { }
					bool soon = haveTime && FloorGroupDangerousAt(group, animTime);
					FloorPanel p;
					p.Name = name;
					p.B = b;
					p.Live = live;
					p.Dangerous = live || soon;
					_floorPanels.Add(p);
				}
			}
			catch
			{
				return false;
			}
			// Panels that are switched off may have no entity. Use their cached bounds, dangerous only by the schedule.
			foreach (KeyValuePair<string, Bounds> kv in _floorBoundsCache)
			{
				bool seen = false;
				for (int i = 0; i < _floorPanels.Count; i++)
				{
					if (_floorPanels[i].Name == kv.Key)
					{
						seen = true;
						break;
					}
				}
				if (seen)
				{
					continue;
				}
				int g = FloorGroup(kv.Key);
				if (g == 0)
				{
					continue;
				}
				FloorPanel q;
				q.Name = kv.Key;
				q.B = kv.Value;
				q.Live = false;
				q.Dangerous = haveTime && FloorGroupDangerousAt(g, animTime);
				_floorPanels.Add(q);
			}
			// all three groups exist in the scene (6 hazard halves); require most of them with usable bounds
			return _floorPanels.Count >= 4;
		}

		private static bool FloorInside(Bounds b, Vector3 p, float margin)
		{
			if (p.x < b.min.x - margin || p.x > b.max.x + margin)
			{
				return false;
			}
			bool zThin = b.size.z < 0.3f;
			if (zThin)
			{
				return p.y >= b.min.y - margin && p.y <= b.max.y + margin;
			}
			return p.z >= b.min.z - margin && p.z <= b.max.z + margin;
		}

		private static bool FloorDangerAt(Vector3 p, float margin, out string panel)
		{
			panel = "";
			for (int i = 0; i < _floorPanels.Count; i++)
			{
				FloorPanel f = _floorPanels[i];
				if (f.Dangerous && FloorInside(f.B, p, margin))
				{
					panel = f.Name + (f.Live ? " (on)" : " (soon)");
					return true;
				}
			}
			return false;
		}

		private static bool FloorSafeSpot(Vector3 p, float margin)
		{
			string dummy;
			if (FloorDangerAt(p, margin, out dummy))
			{
				return false;
			}
			try
			{
				if (OverPit(p, 0.4f))
				{
					return false;
				}
			}
			catch
			{
			}
			return true;
		}

		/// <summary>
		/// Panel dodge for World_3_RobotClubEntrance. Returns an action label while moving to a safe spot, otherwise null.
		/// When the panel state cannot be read, falls back to staying close to P1.
		/// </summary>
		private static string FloorPanelTick(BotSession session, SimulationIteration iter, PlayerEntity bot, PlayerEntity lead, float width, float now, Memory mem)
		{
			if (!ElectricFloorScene())
			{
				return null;
			}
			bool haveTime;
			float animTime;
			bool readable = false;
			try
			{
				readable = ReadFloorPanels(iter, out haveTime, out animTime);
			}
			catch
			{
				readable = false;
				haveTime = false;
				animTime = 0f;
			}
			if (!readable)
			{
				if (now >= _floorNextStateLog && _floorLastState != "unreadable")
				{
					_floorLastState = "unreadable";
					_floorNextStateLog = now + 5f;
					BotLog.Info("floor_panels: state not readable, using stay close to P1");
				}
				return ElectricFloorCloseTick(session, iter, bot, lead, width, now, mem);
			}
			if (now >= _floorNextStateLog && _floorLastState != "readable")
			{
				_floorLastState = "readable";
				_floorNextStateLog = now + 5f;
				string s = "";
				for (int i = 0; i < _floorPanels.Count; i++)
				{
					FloorPanel f = _floorPanels[i];
					s += f.Name + (f.Dangerous ? "!" : "") + " x " + f.B.min.x.ToString("0.0") + ".." + f.B.max.x.ToString("0.0")
						+ " z " + f.B.min.z.ToString("0.0") + ".." + f.B.max.z.ToString("0.0") + "; ";
				}
				BotLog.Info("floor_panels: readable, animation " + (haveTime ? animTime.ToString("0.0") + " s" : "time not read") + ": " + s);
			}

			Vector3 bp = bot.Position;
			float margin = width * 0.35f;
			string panel;
			bool here = FloorDangerAt(bp, margin, out panel);
			// heading into danger: look a short step ahead along the current movement
			bool ahead = false;
			if (!here && mem.FloorLastPosValid)
			{
				Vector3 v = bp - mem.FloorLastPos;
				v.y = 0f;
				if (v.magnitude > 0.01f)
				{
					Vector3 look = bp + v.normalized * width * 1.2f;
					ahead = FloorDangerAt(look, margin, out panel);
				}
			}
			mem.FloorLastPos = bp;
			mem.FloorLastPosValid = true;

			if (!here && !ahead)
			{
				mem.FloorDodgeSince = -1f;
				// safe here: keep the stay-close behaviour, but never walk toward P1 if that spot is dangerous
				if (lead != null)
				{
					float d = (Flatten(lead.Position) - Flatten(bp)).magnitude;
					if (d > width * 2.5f && !FloorSafeSpot(lead.Position, margin))
					{
						return null;
					}
				}
				return ElectricFloorCloseTick(session, iter, bot, lead, width, now, mem);
			}

			if (mem.FloorDodgeSince < 0f)
			{
				mem.FloorDodgeSince = now;
			}

			// search candidate spots around the bot; nearest first, with a pull toward P1
			Vector3 best = bp;
			float bestScore = float.MaxValue;
			bool foundSpot = false;
			float[] radii = { 1.0f, 1.8f, 2.6f, 3.6f, 4.8f, 6.2f };
			for (int ri = 0; ri < radii.Length && !(foundSpot && ri > 2); ri++)
			{
				float r = radii[ri] * width;
				for (int k = 0; k < 16; k++)
				{
					float ang = k * Mathf.PI * 2f / 16f;
					Vector3 c = bp;
					c.x += Mathf.Cos(ang) * r;
					c.z += Mathf.Sin(ang) * r * 0.6f;
					if (!FloorSafeSpot(c, margin + width * 0.25f))
					{
						continue;
					}
					float score = (Flatten(c) - Flatten(bp)).magnitude;
					if (lead != null)
					{
						score += 0.35f * (Flatten(c) - Flatten(lead.Position)).magnitude;
					}
					if (score < bestScore)
					{
						bestScore = score;
						best = c;
						foundSpot = true;
					}
				}
			}
			if (!foundSpot)
			{
				// nowhere safe found: keep moving toward P1 rather than standing still
				if (lead != null)
				{
					MoveToward(session, bot, lead.Position, width, now, mem, sprint: false, jumpIfStuck: false);
				}
				return "electric floor (no safe spot found)";
			}
			if (now >= mem.NextFloorDodgeLog)
			{
				mem.NextFloorDodgeLog = now + 3f;
				BotLog.Info("P" + session.DisplaySlot + " floor_dodge: " + (here ? "standing on " : "heading into ") + panel
					+ ", moving to x " + best.x.ToString("0.0") + " z " + best.z.ToString("0.0")
					+ (haveTime ? ", animation " + animTime.ToString("0.0") + " s" : ""));
			}
			MoveToward(session, bot, best, width, now, mem, sprint: true, jumpIfStuck: false);
			return "dodging electric floor " + panel;
		}
	}
}
