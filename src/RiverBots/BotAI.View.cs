using System;
using System.Collections.Generic;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.Rollback.Systems;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	/// <summary>
	/// 0.13.0 helpers that keep the bots honest, all from the test12 logs:
	///  - camera view: bots only pick enemies / loot that are on screen (plus a margin) or very close, and not too
	///    far from P1 (the user saw them chase enemies that were off screen);
	///  - a per-bot "dead list" of items that wasted time (hard time cap, cleared when the stage changes);
	///  - back-and-forth detection (the test12 loot loop moved only 0.3 units for 60 s, so the old
	///    "no progress" timer kept being reset by tiny moves);
	///  - pits learned from falls (test12 P3 fell into the same pit twice and died although PitEntity data existed).
	/// Nothing here sends anything anywhere; it only reads the camera object and the bot's own position.
	/// </summary>
	internal static partial class BotAI
	{
		// ---------- camera ----------

		private static Camera _cam;
		private static int _camFrame = -1;
		private static bool _camLogged;
		private static bool _camOk;

		/// <summary>The gameplay camera, or null when it cannot be read this frame (callers then use the leash only).</summary>
		private static Camera GameCam()
		{
			if (_camFrame == Time.frameCount)
			{
				return _camOk ? _cam : null;
			}
			_camFrame = Time.frameCount;
			_camOk = false;
			try
			{
				GameplayCamera gc = CameraSystem.active != null ? CameraSystem.active.CurrentCamera : null;
				Camera c = gc != null ? gc.Camera : null;
				if (c != null && c.enabled && c.pixelWidth > 100 && c.pixelHeight > 100)
				{
					_cam = c;
					_camOk = true;
					if (!_camLogged)
					{
						_camLogged = true;
						BotLog.Info("camera: " + c.name + " ortho=" + c.orthographic + " size=" + c.orthographicSize.ToString("0.00")
						            + " aspect=" + c.aspect.ToString("0.00") + " px=" + c.pixelWidth + "x" + c.pixelHeight
						            + " pos=" + c.transform.position + " - bots only target enemies inside this view.");
					}
				}
			}
			catch
			{
			}
			return _camOk ? _cam : null;
		}

		/// <summary>
		/// True when the world point is inside the camera view enlarged by marginFrac (0.05 = 5 % of the screen).
		/// When the camera cannot be read it returns true, so only the leash applies.
		/// </summary>
		internal static bool OnScreen(Vector3 world, float marginFrac)
		{
			Camera c = GameCam();
			if (c == null)
			{
				return true;
			}
			try
			{
				Vector3 v = c.WorldToViewportPoint(world);
				if (!c.orthographic && v.z < 0f)
				{
					return false;
				}
				return v.x >= -marginFrac && v.x <= 1f + marginFrac && v.y >= -marginFrac && v.y <= 1f + marginFrac;
			}
			catch
			{
				return true;
			}
		}

		internal static bool CameraKnown()
		{
			return GameCam() != null;
		}

		/// <summary>May this enemy / item be chased: on screen (or very near the bot) and within the leash of P1.</summary>
		private static bool InReach(Vector3 pos, PlayerEntity bot, PlayerEntity lead, float width, float leashWidths, float nearWidths)
		{
			float db = (Flatten(pos) - Flatten(bot.Position)).magnitude;
			if (db <= width * nearWidths)
			{
				return true;
			}
			if (lead != null)
			{
				float dl = (Flatten(pos) - Flatten(lead.Position)).magnitude;
				if (dl > width * leashWidths)
				{
					return false;
				}
				if (dl <= width * 5f)
				{
					return true; // right next to P1 counts as in view even if the camera read is off
				}
			}
			return OnScreen(pos, 0.05f);
		}

		// ---------- dead list (hard caps) ----------

		private static readonly List<Bounds> _learned = new List<Bounds>();
		private static int _learnedStage = -1;

		/// <summary>Per-stage reset of the dead lists. Called every tick; cheap.</summary>
		private static void StageCheck(Memory mem)
		{
			int s = Telemetry.StageNo;
			if (s != mem.StageSeen)
			{
				mem.StageSeen = s;
				mem.Dead.Clear();
				mem.PickSpent.Clear();
				mem.PitsLogged = false;
				mem.PosCount = 0;
				mem.StageSeenAt = Time.unscaledTime;
			}
		}

		private static bool IsDead(Memory mem, uint id)
		{
			float until;
			if (mem.Dead.TryGetValue(id, out until))
			{
				if (Time.unscaledTime < until)
				{
					return true;
				}
				mem.Dead.Remove(id);
			}
			return false;
		}

		private static void MarkDead(Memory mem, int slot, uint id, string why)
		{
			if (mem.Dead.Count > 80)
			{
				mem.Dead.Clear();
			}
			mem.Dead[id] = Time.unscaledTime + 900f;
			Telemetry.BotMark(slot, "give_up", why + " (blocked for this stage)");
		}

		// ---------- back-and-forth detection ----------

		/// <summary>Samples the bot's position every 0.4 s; call once per tick.</summary>
		private static void SamplePosition(PlayerEntity bot, float now, Memory mem)
		{
			if (now - mem.PosAt < 0.4f)
			{
				return;
			}
			mem.PosAt = now;
			Vector3 p = Flatten(bot.Position);
			if (mem.PosCount < mem.PosX.Length)
			{
				mem.PosX[mem.PosCount] = p.x;
				mem.PosZ[mem.PosCount] = p.z;
				mem.PosT[mem.PosCount] = now;
				mem.PosCount++;
			}
			else
			{
				for (int i = 1; i < mem.PosX.Length; i++)
				{
					mem.PosX[i - 1] = mem.PosX[i];
					mem.PosZ[i - 1] = mem.PosZ[i];
					mem.PosT[i - 1] = mem.PosT[i];
				}
				int k = mem.PosX.Length - 1;
				mem.PosX[k] = p.x;
				mem.PosZ[k] = p.z;
				mem.PosT[k] = now;
			}
		}

		/// <summary>
		/// True when over the last ~5 s the bot walked a lot (path length) but stayed in a small box: it is going back
		/// and forth (or pushing along a wall) instead of getting anywhere.
		/// </summary>
		private static bool Oscillating(Memory mem, float now, float width)
		{
			int n = mem.PosCount;
			if (n < 10)
			{
				return false;
			}
			int from = -1;
			for (int i = 0; i < n; i++)
			{
				if (now - mem.PosT[i] <= 5.2f)
				{
					from = i;
					break;
				}
			}
			if (from < 0 || n - from < 9)
			{
				return false;
			}
			float path = 0f, minX = 1e9f, maxX = -1e9f, minZ = 1e9f, maxZ = -1e9f;
			for (int i = from; i < n; i++)
			{
				minX = Mathf.Min(minX, mem.PosX[i]);
				maxX = Mathf.Max(maxX, mem.PosX[i]);
				minZ = Mathf.Min(minZ, mem.PosZ[i]);
				maxZ = Mathf.Max(maxZ, mem.PosZ[i]);
				if (i > from)
				{
					float dx = mem.PosX[i] - mem.PosX[i - 1], dz = mem.PosZ[i] - mem.PosZ[i - 1];
					path += Mathf.Sqrt(dx * dx + dz * dz);
				}
			}
			float diag = Mathf.Sqrt((maxX - minX) * (maxX - minX) + (maxZ - minZ) * (maxZ - minZ));
			// moved around a fair bit, but never left a small area
			return path > width * 1.2f && diag < width * 1.6f;
		}

		// ---------- pits learned from falls ----------

		/// <summary>Call every tick for the bot and for P1: records the spot where somebody fell into a pit.</summary>
		private static void LearnPit(PlayerEntity who, Memory mem, float width, float now, string name)
		{
			bool falling = false;
			try
			{
				falling = who.StateMachine.GetCurrentStateAs<PlayerEntityFallIntoPit>() != null;
			}
			catch
			{
			}
			if (!falling)
			{
				if (name == "P1")
				{
					mem.LeadFalling = false;
				}
				else
				{
					mem.SelfFalling = false;
				}
				return;
			}
			bool was = name == "P1" ? mem.LeadFalling : mem.SelfFalling;
			if (was)
			{
				return;
			}
			if (name == "P1")
			{
				mem.LeadFalling = true;
			}
			else
			{
				mem.SelfFalling = true;
			}
			// the XZ where the fall started is where the pit is (the body only drops straight down)
			Vector3 p = who.Position;
			Bounds b = new Bounds(new Vector3(p.x, 0f, p.z), new Vector3(width * 2.4f, 40f, width * 1.8f));
			if (_learned.Count < 16)
			{
				_learned.Add(b);
				_pits.Add(b);
			}
			Telemetry.BotMark(mem.Slot, "pit_fall", name + " fell at x=" + p.x.ToString("0.0") + " z=" + p.z.ToString("0.0")
			                  + "; PitEntity boxes known: " + _pits.Count + "; nearest: " + NearestPitText(p));
		}

		private static string NearestPitText(Vector3 p)
		{
			float best = 1e9f;
			string t = "none";
			for (int i = 0; i < _pits.Count; i++)
			{
				Bounds b = _pits[i];
				float dx = Mathf.Max(0f, Mathf.Max(b.min.x - p.x, p.x - b.max.x));
				float dz = Mathf.Max(0f, Mathf.Max(b.min.z - p.z, p.z - b.max.z));
				float d = Mathf.Sqrt(dx * dx + dz * dz);
				if (d < best)
				{
					best = d;
					t = "x " + b.min.x.ToString("0.0") + ".." + b.max.x.ToString("0.0") + " y " + b.min.y.ToString("0.0") + ".." + b.max.y.ToString("0.0")
					    + " z " + b.min.z.ToString("0.0") + ".." + b.max.z.ToString("0.0") + " dist " + d.ToString("0.0");
				}
			}
			return t;
		}

		/// <summary>Once per stage: how many pit boxes the game gave us (so the next log shows whether pit data exists).</summary>
		private static void LogPitsOnce(Memory mem)
		{
			if (mem.PitsLogged || (_pits.Count == 0 && Time.unscaledTime - mem.StageSeenAt < 4f))
			{
				return;
			}
			mem.PitsLogged = true;
			string first = "";
			if (_pits.Count > 0)
			{
				Bounds b = _pits[0];
				first = "; first: x " + b.min.x.ToString("0.0") + ".." + b.max.x.ToString("0.0") + " y " + b.min.y.ToString("0.0") + ".." + b.max.y.ToString("0.0")
				        + " z " + b.min.z.ToString("0.0") + ".." + b.max.z.ToString("0.0");
			}
			Telemetry.BotMark(mem.Slot, "pits", _pits.Count + " PitEntity boxes this stage" + first);
		}
	}
}
