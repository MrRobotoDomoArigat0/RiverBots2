using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RiverBots
{
	/// <summary>
	/// Entry point used by the native loader (and by Bootstrap as a fallback)
	/// once UnityEngine.CoreModule / Assembly-CSharp is in the current domain.
	/// Creates the menu GameObject independently of Harmony, then Plugin.Awake
	/// applies patches with per-target error handling.
	/// </summary>
	public static class Loader
	{
		public static string Folder { get; private set; }
		internal static IniConfig Config { get; private set; }

		private static bool s_spawned;
		private static bool s_succeeded;
		private static bool s_inProgress;
		private static bool s_sceneHooked;

		public static void Schedule()
		{
			Init(null);
		}

		public static void Main()
		{
			Init(null);
		}

		public static void Init()
		{
			Init(null);
		}

		public static void Init(string folder)
		{
			lock (typeof(Loader))
			{
				if (s_succeeded)
				{
					if (!string.IsNullOrEmpty(Folder))
					{
						BotLog.Info("Loader.Init already succeeded; this later call is a no-op (folderArg=" + folder + ", thread=" + Thread.CurrentThread.ManagedThreadId + ")");
					}
					return;
				}
				if (s_inProgress)
				{
					BotLog.Info("Loader.Init re-entered while already in progress; skipping (folderArg=" + folder + ")");
					return;
				}
				s_inProgress = true;
			}

			try
			{
				Folder = ResolveFolder(folder);
				BotLog.Init(Folder);
				BotLog.Info("RiverBots.Loader.Init 0.5b, folder=" + Folder
				            + ", folderArg=" + folder
				            + ", thread=" + Thread.CurrentThread.ManagedThreadId
				            + ", threadName=" + Thread.CurrentThread.Name
				            + ", Location=" + SafeLocation());
				try
				{
					Config = IniConfig.Load(Path.Combine(Folder, "RiverBots.ini"));
					BotLog.Info("Config: Skill=" + Config.Skill + " AutoContinue=" + Config.AutoContinue + " DebugAI=" + Config.DebugAI + " BotLogging=" + Config.BotLogging + " RecordMoves=" + Config.RecordMoves + " MenuKey=" + Config.MenuKey + " Bot2=" + Config.Bots[0].Enabled + "/" + Config.Bots[0].Character + "/" + Config.Bots[0].Color + " Bot3=" + Config.Bots[1].Enabled + "/" + Config.Bots[1].Character + "/" + Config.Bots[1].Color + " Bot4=" + Config.Bots[2].Enabled + "/" + Config.Bots[2].Character + "/" + Config.Bots[2].Color);
					if (!string.IsNullOrEmpty(Config.UpgradeNote))
					{
						BotLog.Info("Config: " + Config.UpgradeNote + " (backup saved next to the ini as RiverBots.ini.bak-*)");
					}
				}
				catch (Exception ex)
				{
					BotLog.Error("IniConfig.Load failed: " + ex);
				}

				// Hook scene load without Harmony so the menu can appear even if patching fails.
				if (!s_sceneHooked)
				{
					SceneManager.sceneLoaded += OnSceneLoaded;
					s_sceneHooked = true;
					BotLog.Info("Registered SceneManager.sceneLoaded (no Harmony required for the menu)");
				}

				if (!IsBackgroundPoller())
				{
					Scene active = SceneManager.GetActiveScene();
					if (active.IsValid() && active.isLoaded)
					{
						SpawnRuntime("already-loaded " + active.name);
					}
				}
				else
				{
					BotLog.Info("Init ran on the bootstrap poller; waiting for sceneLoaded to spawn the menu");
				}

				lock (typeof(Loader))
				{
					s_succeeded = true;
				}
			}
			catch (Exception ex)
			{
				BotLog.Error("Loader.Init failed: " + ex);
			}
			finally
			{
				lock (typeof(Loader))
				{
					s_inProgress = false;
				}
			}
		}

		private static bool IsBackgroundPoller()
		{
			try
			{
				return Thread.CurrentThread.Name == "RiverBots-Bootstrap-Poll";
			}
			catch
			{
				return false;
			}
		}

		private static string SafeLocation()
		{
			try
			{
				return Assembly.GetExecutingAssembly().Location;
			}
			catch (Exception ex)
			{
				return "<Location threw: " + ex.GetType().Name + ">";
			}
		}

		private static string ResolveFolder(string folder)
		{
			if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
			{
				return Path.GetFullPath(folder);
			}

			try
			{
				string loc = Assembly.GetExecutingAssembly().Location;
				if (!string.IsNullOrEmpty(loc))
				{
					string dir = Path.GetDirectoryName(loc);
					if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
					{
						return Path.GetFullPath(dir);
					}
				}
			}
			catch
			{
			}

			try
			{
				string codeBase = Assembly.GetExecutingAssembly().CodeBase;
				if (!string.IsNullOrEmpty(codeBase))
				{
					Uri uri = new Uri(codeBase);
					if (uri.IsFile)
					{
						string dir = Path.GetDirectoryName(uri.LocalPath);
						if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
						{
							return Path.GetFullPath(dir);
						}
					}
				}
			}
			catch
			{
			}

			try
			{
				string exe = Process.GetCurrentProcess().MainModule.FileName;
				if (!string.IsNullOrEmpty(exe))
				{
					string candidate = Path.Combine(Path.GetDirectoryName(exe), "RiverBots");
					if (Directory.Exists(candidate))
					{
						return Path.GetFullPath(candidate);
					}
				}
			}
			catch
			{
			}

			return folder ?? "";
		}

		private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
		{
			SpawnRuntime("sceneLoaded " + scene.name);
		}

		private static void SpawnRuntime(string reason)
		{
			if (s_spawned)
			{
				return;
			}
			s_spawned = true;
			try
			{
				BotLog.UnityReady();
				BotLog.Info("Creating hidden GameObject 'RiverBots' (" + reason + ") on thread " + Thread.CurrentThread.ManagedThreadId);
				GameObject go = new GameObject("RiverBots");
				UnityEngine.Object.DontDestroyOnLoad(go);
				go.hideFlags = HideFlags.HideAndDontSave;
				go.AddComponent<Plugin>();
				BotLog.Info("GameObject created and Plugin component attached.");
			}
			catch (Exception ex)
			{
				s_spawned = false;
				BotLog.Error("Failed to create runtime GameObject: " + ex);
			}
		}
	}
}
