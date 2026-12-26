using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.Rollback.Components.Meta;
using RCG.Rollback.Events.Meta;
using RCG.Rollback.Systems;
using RCG.UI;
using RCG.UI.Screens;
using Tools.BinaryRollback;
using UnityEngine;
using RcgInputManager = RCG.UI.InputManager;

namespace RiverBots
{
	/// <summary>
	/// 0.22.0: Testing save/load states backed by RCG2's rollback SimulationFrame (64 KB).
	/// Saves to RiverBots\savestates\slotN.rbs and never touches the user's real Default.sav
	/// (backs up Default.sav before first load and blocks SaveProfile/SaveFile while active).
	/// </summary>
	internal static class SaveStateManager
	{
		public const int SlotCount = 5;
		private const string Magic = "RBSV";
		private const ushort FormatVersion = 1;
		private const int FrameSize = 65536;

		public struct SlotMeta
		{
			public bool Exists;
			public bool Corrupt;
			public string SceneName;
			public int SceneIndex;
			public long SavedUtcTicks;
			public string Summary;
			public string ModVersion;
		}

		public static bool SaveGuardActive { get; private set; }
		public static string LastMessage { get; private set; } = "";

		private static string _dir;
		private static bool _backedUpRealSave;
		private static readonly SlotMeta[] _slots = new SlotMeta[SlotCount];
		private static readonly MethodInfo _checkLocalPlayer =
			AccessTools.Method(typeof(BoltLinker), "CheckLocalPlayer", new Type[] { typeof(int) });

		public static void Init(string modFolder)
		{
			_dir = Path.Combine(modFolder, "savestates");
			RefreshAll();
		}

		public static void RefreshAll()
		{
			for (int i = 1; i <= SlotCount; i++)
			{
				RefreshSlot(i);
			}
		}

		public static SlotMeta GetMeta(int slot)
		{
			if (slot < 1 || slot > SlotCount)
			{
				return default(SlotMeta);
			}
			return _slots[slot - 1];
		}

		public static string SlotDescription(int slot)
		{
			SlotMeta m = GetMeta(slot);
			if (!m.Exists)
			{
				return "Empty";
			}
			if (m.Corrupt)
			{
				return "Corrupt file";
			}
			string room = ShortScene(m.SceneName);
			string when = "";
			if (m.SavedUtcTicks > 0)
			{
				try
				{
					DateTime local = new DateTime(m.SavedUtcTicks, DateTimeKind.Utc).ToLocalTime();
					when = local.ToString("MM-dd HH:mm");
				}
				catch
				{
				}
			}
			string parts = room;
			if (!string.IsNullOrEmpty(m.Summary))
			{
				parts += " " + m.Summary;
			}
			if (!string.IsNullOrEmpty(when))
			{
				parts += " (" + when + ")";
			}
			return parts;
		}

		public static bool SaveSlot(int slot)
		{
			if (slot < 1 || slot > SlotCount)
			{
				return Refuse("save", slot, "invalid slot");
			}
			string reason;
			SimulationIteration iter;
			ServerStateEntity sse;
			int sceneIndex;
			string sceneName;
			if (!CheckCanOperate(false, out reason, out iter, out sse, out sceneIndex, out sceneName))
			{
				return Refuse("save", slot, reason);
			}

			try
			{
				EnsureDir();
				SimulationFrame snap = new SimulationFrame(FrameSize);
				iter.WriteToFrame(snap);

				int playerCount = 0;
				try
				{
					iter.GetEntities(out IRestrictedList<PlayerEntity> players);
					if (players != null)
					{
						playerCount = players.RestrictedCount;
					}
				}
				catch
				{
				}
				string summary = playerCount + "P";

				string finalPath = SlotPath(slot);
				string tmpPath = finalPath + ".tmp";
				long nowUtc = DateTime.UtcNow.Ticks;

				using (FileStream fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
				using (BinaryWriter bw = new BinaryWriter(fs, Encoding.UTF8))
				{
					bw.Write((byte)Magic[0]);
					bw.Write((byte)Magic[1]);
					bw.Write((byte)Magic[2]);
					bw.Write((byte)Magic[3]);
					bw.Write(FormatVersion);
					bw.Write(Plugin.PluginVersion ?? "");
					bw.Write(Application.version ?? "");
					bw.Write(sceneIndex);
					bw.Write(sceneName ?? "");
					bw.Write(nowUtc);
					bw.Write(summary);
					bw.Write(snap.Raw.Length);
					bw.Write(snap.Raw);
				}

				if (File.Exists(finalPath))
				{
					File.Delete(finalPath);
				}
				File.Move(tmpPath, finalPath);

				RefreshSlot(slot);
				LastMessage = "Saved slot " + slot + ": " + ShortScene(sceneName) + " (" + summary + ")";
				BotLog.Info("state_save slot=" + slot + " scene=" + sceneName + " idx=" + sceneIndex + " summary=" + summary + " bytes=" + snap.Raw.Length + " file=" + finalPath);
				return true;
			}
			catch (Exception ex)
			{
				LastMessage = "Save failed: " + ex.Message;
				BotLog.Error("state_save failed slot=" + slot + ": " + ex);
				return false;
			}
		}

		public static bool LoadSlot(int slot)
		{
			if (slot < 1 || slot > SlotCount)
			{
				return Refuse("load", slot, "invalid slot");
			}
			string path = SlotPath(slot);
			if (!File.Exists(path))
			{
				return Refuse("load", slot, "slot " + slot + " is empty");
			}

			string reason;
			SimulationIteration liveIter;
			ServerStateEntity liveSse;
			int liveSceneIndex;
			string liveSceneName;
			if (!CheckCanOperate(true, out reason, out liveIter, out liveSse, out liveSceneIndex, out liveSceneName))
			{
				return Refuse("load", slot, reason);
			}

			string savedModVersion;
			string savedGameVersion;
			int savedSceneIndex;
			string savedSceneName;
			long savedUtcTicks;
			string savedSummary;
			byte[] frameBytes;
			if (!ReadSlotFile(path, out savedModVersion, out savedGameVersion, out savedSceneIndex, out savedSceneName, out savedUtcTicks, out savedSummary, out frameBytes, out string readErr))
			{
				return Refuse("load", slot, readErr);
			}

			int targetScene = savedSceneIndex;
			if (!string.IsNullOrEmpty(savedSceneName))
			{
				int byName = BoltLinker.GetSceneIndex(savedSceneName);
				if (byName > 0)
				{
					targetScene = byName;
				}
			}
			if (targetScene <= 0)
			{
				return Refuse("load", slot, "unknown scene " + savedSceneName);
			}

			try
			{
				BackupRealSaveOnce();
				if (!SaveGuardActive)
				{
					SaveGuardActive = true;
					BotLog.Info("state_saveguard enabled=true reason=state_load (blocking ProfileManager.SaveProfile and SaveManager_Windows.SaveFile)");
				}

				SimulationFrame snap = new SimulationFrame(FrameSize);
				Array.Copy(frameBytes, snap.Raw, Math.Min(frameBytes.Length, snap.Raw.Length));

				int serverFrame = RCGRollback.MainSimulation.ServerFrame;
				BoltLinker.Instance.InputFrame = serverFrame;

				int fromScene;
				int toDoor;
				using (SimulationIteration iter = RCGRollback.MigrateAndOpenFrame(snap, serverFrame))
				{
					ServerStateEntity sse = ServerStateEntity.Singleton(iter);
					if (sse == null)
					{
						return Refuse("load", slot, "restored frame missing ServerStateEntity");
					}

					sse.cacheVersion++;
					sse.m_serverData.CurrentSceneBuildIndex = targetScene;
					fromScene = sse.m_serverData.LastSceneBuildIndex;
					toDoor = sse.m_serverData.ToDoorHash;
					sse.m_serverData.SetDoorCountDown(-1f);
					if (ProfileManager.Profile != null && ProfileManager.Profile.ProfileSettings != null)
					{
						sse.VoLanguage = ProfileManager.Profile.ProfileSettings.VoiceOverLanguage;
					}

					// Re-check local players (same as BoltLinker.LoadCachedState, without PlayerDeathToll)
					try
					{
						if (Singleton<RcgInputManager>.HasInstance() && _checkLocalPlayer != null)
						{
							List<IHandleInput> activeInputs = new List<IHandleInput>();
							Singleton<RcgInputManager>.instance.FillActiveInputs(activeInputs);
							for (int i = 0; i < activeInputs.Count; i++)
							{
								_checkLocalPlayer.Invoke(BoltLinker.Instance, new object[] { activeInputs[i].PlayerID });
							}
						}
					}
					catch (Exception ex)
					{
						BotLog.Warn("state_load CheckLocalPlayer warning: " + ex.Message);
					}

					// Clear any stale transition entities from the snapshot
					DestroyAll<LoadingScreenEntity>(iter);
					DestroyAll<ForceReloadEntity>(iter);
					DestroyAll<SceneChangeEntity>(iter);

					// Mark as cache-loaded so UI_Loading.ServerLoadSceneToSimualtion preserves
					// our exact entities and positions instead of resetting the room
					if (iter.GetFirst<LoadFromCacheEntity>() == null)
					{
						iter.CreateEntity<LoadFromCacheEntity>();
					}

					sse.m_time.m_main = 1f;
					iter.Write(RCGRollback.MainSimulation[iter.WriteFrame]);
					RCGRollback.MainTimeFrames.CurrentSimulate =
						RCGRollback.MainTimeFrames.MinimumFrame =
						RCGRollback.MainTimeFrames.MaxSimulated =
						RCGRollback.MainTimeFrames.LastChecksumFrame = iter.WriteFrame;
				}

				try
				{
					if (Singleton<ScreenManager>.HasInstance())
					{
						foreach (ScreenManager.MenuScope scope in Singleton<ScreenManager>.instance)
						{
							foreach (UIScreen screen in scope)
							{
								screen.OnSceneLoaded();
							}
						}
					}
				}
				catch (Exception ex)
				{
					BotLog.Warn("state_load OnSceneLoaded warning: " + ex.Message);
				}

				try
				{
					if (CameraSystem.active != null && CameraSystem.active.CurrentCamera != null)
					{
						CameraSystem.active.CurrentCamera.Snap();
					}
				}
				catch (Exception ex)
				{
					BotLog.Warn("state_load Camera.Snap warning: " + ex.Message);
				}

				MetaServerState meta = RCGRollback.MetaIteration.GetFirst<MetaServerState>();
				if (meta == null)
				{
					return Refuse("load", slot, "MetaServerState missing");
				}
				BoltLinker.AddMetaEvent(new SetMetaServerLevelState
				{
					m_levelState = meta.m_levelState + 1
				});
				BoltLinker.AddMetaEvent(new SetMetaServerStateLevelData
				{
					m_level = targetScene,
					m_fromLevel = fromScene,
					m_toDoor = toDoor
				});

				LastMessage = "Loaded slot " + slot + ": " + ShortScene(savedSceneName) + " (save guard ON)";
				BotLog.Info("state_load slot=" + slot + " scene=" + savedSceneName + " idx=" + targetScene
					+ " fromLive=" + liveSceneName + " serverFrame=" + serverFrame
					+ " savedMod=" + savedModVersion + " summary=" + savedSummary + " saveGuard=true");
				return true;
			}
			catch (Exception ex)
			{
				LastMessage = "Load failed: " + ex.Message;
				BotLog.Error("state_load failed slot=" + slot + ": " + ex);
				return false;
			}
		}

		public static bool DeleteSlot(int slot)
		{
			if (slot < 1 || slot > SlotCount)
			{
				return false;
			}
			try
			{
				string path = SlotPath(slot);
				if (!File.Exists(path))
				{
					LastMessage = "Slot " + slot + " is already empty";
					return false;
				}
				File.Delete(path);
				RefreshSlot(slot);
				LastMessage = "Deleted slot " + slot;
				BotLog.Info("state_delete slot=" + slot + " file=" + path);
				return true;
			}
			catch (Exception ex)
			{
				LastMessage = "Delete failed: " + ex.Message;
				BotLog.Error("state_delete failed slot=" + slot + ": " + ex);
				return false;
			}
		}

		public static void ResumeNormalSaving()
		{
			if (!SaveGuardActive)
			{
				LastMessage = "Normal saving is already active";
				return;
			}
			SaveGuardActive = false;
			LastMessage = "Normal saving resumed";
			BotLog.Info("state_saveguard enabled=false reason=user_resumed");
		}

		private static bool CheckCanOperate(bool isLoad, out string reason,
			out SimulationIteration iter, out ServerStateEntity sse, out int sceneIndex, out string sceneName)
		{
			reason = "";
			iter = null;
			sse = null;
			sceneIndex = -1;
			sceneName = "";

			if (!BoltNetwork.IsRunning || !BoltNetwork.IsSinglePlayer || !BoltNetwork.IsServer)
			{
				reason = "must be in local single-player gameplay";
				return false;
			}
			if (BoltLinker.Instance == null || RCGRollback.MainSimulation == null || RCGRollback.MetaIteration == null)
			{
				reason = "simulation not ready";
				return false;
			}

			if (Singleton<ScreenManager>.HasInstance())
			{
				ScreenManager sm = Singleton<ScreenManager>.instance;
				if (sm.Find<UI_Loading>() != null || sm.Find<UI_Iris>() != null)
				{
					reason = "loading screen active";
					return false;
				}
				if (sm.Find<UI_Cinematic>() != null)
				{
					reason = "cutscene active";
					return false;
				}
				if (sm.Find<UI_Shop>() != null)
				{
					reason = "shop is open";
					return false;
				}
				if (sm.Find<UI_Dialog>() != null || sm.Find<UI_Dialog_PrimoConfessional>() != null)
				{
					reason = "dialog active";
					return false;
				}
				if (sm.Find<UI_Game_GameOver>() != null)
				{
					reason = "game over screen active";
					return false;
				}
				if (sm.Find<UI_Lobby>() != null || sm.Find<UI_Title>() != null || sm.Find<UI_MainMenu>() != null)
				{
					reason = "not in gameplay";
					return false;
				}
			}

			iter = BoltLinker.OpenCurrentFrame();
			if (iter == null)
			{
				reason = "no active simulation frame";
				return false;
			}
			sse = ServerStateEntity.Singleton(iter);
			if (sse == null)
			{
				reason = "no ServerStateEntity";
				return false;
			}

			sceneIndex = sse.m_serverData.CurrentSceneBuildIndex;
			sceneName = BoltLinker.GetSceneNameFromIndex(sceneIndex) ?? "";
			if (sceneIndex <= 0 || string.IsNullOrEmpty(sceneName) || sceneName == "MainMenu")
			{
				reason = "not in a gameplay room";
				return false;
			}

			if (iter.GetFirst<LoadingScreenEntity>() != null
				|| iter.GetFirst<SceneChangeEntity>() != null
				|| iter.GetFirst<ForceReloadEntity>() != null)
			{
				reason = "room transition active";
				return false;
			}
			if (iter.GetFirst<CinematicEntity>() != null)
			{
				reason = "cutscene active";
				return false;
			}
			if (iter.GetFirst<PortraitDialogEntity>() != null)
			{
				reason = "dialog active";
				return false;
			}
			if (iter.GetFirst<ShopEntity>() != null)
			{
				reason = "shop active";
				return false;
			}
			if (iter.GetFirst<GameOverUIEntity>() != null || iter.GetFirst<GameOverIrisEntity>() != null)
			{
				reason = "game over active";
				return false;
			}
			if (iter.GetFirst<PlayerEntity>() == null)
			{
				reason = "no active player in room";
				return false;
			}

			return true;
		}

		private static bool Refuse(string op, int slot, string reason)
		{
			LastMessage = "Cannot " + op + ": " + reason;
			BotLog.Info("state_refused op=" + op + " slot=" + slot + " reason=" + reason);
			return false;
		}

		private static void DestroyAll<T>(SimulationIteration iter) where T : GameplayEntity
		{
			T ent = iter.GetFirst<T>();
			int guard = 0;
			while (ent != null && guard < 16)
			{
				iter.Destroy(ent);
				ent = iter.GetFirst<T>();
				guard++;
			}
		}

		private static void BackupRealSaveOnce()
		{
			if (_backedUpRealSave)
			{
				return;
			}
			_backedUpRealSave = true;
			try
			{
				string realSave = Path.Combine(Path.Combine(Application.persistentDataPath, "_savedata"), "Default.sav");
				if (!File.Exists(realSave))
				{
					BotLog.Info("state_saveguard backup skipped: Default.sav not found at " + realSave);
					return;
				}
				EnsureDir();
				string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
				string dest = Path.Combine(_dir, "Default.sav.backup-" + stamp);
				File.Copy(realSave, dest, true);
				BotLog.Info("state_saveguard backup created: " + dest + " (from " + realSave + ")");
			}
			catch (Exception ex)
			{
				BotLog.Warn("state_saveguard backup failed: " + ex.Message);
			}
		}

		private static void EnsureDir()
		{
			if (!string.IsNullOrEmpty(_dir) && !Directory.Exists(_dir))
			{
				Directory.CreateDirectory(_dir);
			}
		}

		private static string SlotPath(int slot)
		{
			return Path.Combine(_dir, "slot" + slot + ".rbs");
		}

		private static void RefreshSlot(int slot)
		{
			SlotMeta m = default(SlotMeta);
			if (string.IsNullOrEmpty(_dir))
			{
				_slots[slot - 1] = m;
				return;
			}
			string path = SlotPath(slot);
			if (!File.Exists(path))
			{
				_slots[slot - 1] = m;
				return;
			}
			m.Exists = true;
			try
			{
				using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
				using (BinaryReader br = new BinaryReader(fs, Encoding.UTF8))
				{
					byte[] magic = br.ReadBytes(4);
					if (magic.Length != 4 || magic[0] != Magic[0] || magic[1] != Magic[1] || magic[2] != Magic[2] || magic[3] != Magic[3])
					{
						m.Corrupt = true;
						_slots[slot - 1] = m;
						return;
					}
					ushort ver = br.ReadUInt16();
					if (ver != FormatVersion)
					{
						m.Corrupt = true;
						_slots[slot - 1] = m;
						return;
					}
					m.ModVersion = br.ReadString();
					br.ReadString(); // game version
					m.SceneIndex = br.ReadInt32();
					m.SceneName = br.ReadString();
					m.SavedUtcTicks = br.ReadInt64();
					m.Summary = br.ReadString();
				}
			}
			catch
			{
				m.Corrupt = true;
			}
			_slots[slot - 1] = m;
		}

		private static bool ReadSlotFile(string path,
			out string modVersion, out string gameVersion,
			out int sceneIndex, out string sceneName,
			out long utcTicks, out string summary,
			out byte[] frameBytes, out string error)
		{
			modVersion = "";
			gameVersion = "";
			sceneIndex = -1;
			sceneName = "";
			utcTicks = 0;
			summary = "";
			frameBytes = null;
			error = "";

			try
			{
				using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
				using (BinaryReader br = new BinaryReader(fs, Encoding.UTF8))
				{
					byte[] magic = br.ReadBytes(4);
					if (magic.Length != 4 || magic[0] != Magic[0] || magic[1] != Magic[1] || magic[2] != Magic[2] || magic[3] != Magic[3])
					{
						error = "invalid save state header";
						return false;
					}
					ushort ver = br.ReadUInt16();
					if (ver != FormatVersion)
					{
						error = "unsupported save state version " + ver;
						return false;
					}
					modVersion = br.ReadString();
					gameVersion = br.ReadString();
					sceneIndex = br.ReadInt32();
					sceneName = br.ReadString();
					utcTicks = br.ReadInt64();
					summary = br.ReadString();
					int len = br.ReadInt32();
					if (len <= 0 || len > FrameSize)
					{
						error = "invalid frame size " + len;
						return false;
					}
					frameBytes = br.ReadBytes(len);
					if (frameBytes.Length != len)
					{
						error = "truncated save state file";
						return false;
					}
					return true;
				}
			}
			catch (Exception ex)
			{
				error = "read error: " + ex.Message;
				return false;
			}
		}

		private static string ShortScene(string sceneName)
		{
			if (string.IsNullOrEmpty(sceneName))
			{
				return "?";
			}
			if (sceneName.StartsWith("World_", StringComparison.Ordinal) && sceneName.Length > 8)
			{
				int idx = sceneName.IndexOf('_', 6);
				if (idx > 0 && idx + 1 < sceneName.Length)
				{
					return sceneName.Substring(idx + 1);
				}
			}
			return sceneName;
		}
	}
}
