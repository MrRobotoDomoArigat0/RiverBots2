using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.UI;
using Rewired;
using UnityEngine;
using RcgInputManager = RCG.UI.InputManager;
using RewiredPlayer = Rewired.Player;

namespace RiverBots
{
	internal static class Patches
	{
		private static readonly List<IHandleInput> Parked = new List<IHandleInput>();

		/// <summary>
		/// Apply each patch target on its own. Returns a short error summary if
		/// any target failed, or null if all succeeded. Failures are logged and
		/// do not stop the remaining patches.
		/// </summary>
		public static string Apply(Harmony harmony)
		{
			List<string> errors = new List<string>();
			TryPatch(harmony, errors, "InputManager.AddRewiredController",
				AccessTools.Method(typeof(RcgInputManager), "AddRewiredController"),
				prefix: AccessTools.Method(typeof(RcgInputManagerSafetyPatches), "AddPrefix"),
				postfix: AccessTools.Method(typeof(RcgInputManagerSafetyPatches), "AddPostfix"),
				finalizer: AccessTools.Method(typeof(RcgInputManagerSafetyPatches), "AddFinalizer"));
			TryPatch(harmony, errors, "InputManager.RemoveRewiredController",
				AccessTools.Method(typeof(RcgInputManager), "RemoveRewiredController"),
				prefix: AccessTools.Method(typeof(RcgInputManagerSafetyPatches), "RemovePrefix"),
				postfix: AccessTools.Method(typeof(RcgInputManagerSafetyPatches), "RemovePostfix"),
				finalizer: AccessTools.Method(typeof(RcgInputManagerSafetyPatches), "RemoveFinalizer"));
			TryPatch(harmony, errors, "InputManager.GetRewiredPlayer",
				AccessTools.Method(typeof(RcgInputManager), "GetRewiredPlayer", new Type[] { typeof(int) }),
				prefix: AccessTools.Method(typeof(RcgInputManagerSafetyPatches), "GetRewiredPlayerPrefix"));
			TryPatch(harmony, errors, "RCGRollback.StartServer",
				AccessTools.Method(typeof(RCGRollback), "StartServer"),
				prefix: AccessTools.Method(typeof(OnlineBlockPatches), "StartServerPrefix"));
			TryPatch(harmony, errors, "RCGRollback.StartClient",
				AccessTools.Method(typeof(RCGRollback), "StartClient"),
				prefix: AccessTools.Method(typeof(OnlineBlockPatches), "StartClientPrefix"));
			TryPatch(harmony, errors, "RCGAnalytics.ScreenHit",
				AccessTools.Method(typeof(RCGAnalytics), "ScreenHit"),
				prefix: AccessTools.Method(typeof(AnalyticsBlockPatches), "ScreenHitPrefix"));
			TryPatch(harmony, errors, "RCGAnalytics.Event(string)",
				AccessTools.Method(typeof(RCGAnalytics), "Event", new Type[] { typeof(string) }),
				prefix: AccessTools.Method(typeof(AnalyticsBlockPatches), "Event1Prefix"));
			TryPatch(harmony, errors, "RCGAnalytics.Event(string,string,string,int)",
				AccessTools.Method(typeof(RCGAnalytics), "Event", new Type[] { typeof(string), typeof(string), typeof(string), typeof(int) }),
				prefix: AccessTools.Method(typeof(AnalyticsBlockPatches), "Event4Prefix"));
			TryPatch(harmony, errors, "RCGAnalytics.Event(string,IDictionary)",
				AccessTools.Method(typeof(RCGAnalytics), "Event", new Type[] { typeof(string), typeof(IDictionary<string, object>) }),
				prefix: AccessTools.Method(typeof(AnalyticsBlockPatches), "EventDictPrefix"));
			TryPatch(harmony, errors, "Cursor.set_visible",
				AccessTools.PropertySetter(typeof(Cursor), "visible"),
				prefix: AccessTools.Method(typeof(CursorMenuPatches), "VisiblePrefix"));
			TryPatch(harmony, errors, "Cursor.set_lockState",
				AccessTools.PropertySetter(typeof(Cursor), "lockState"),
				prefix: AccessTools.Method(typeof(CursorMenuPatches), "LockPrefix"));
			TryPatch(harmony, errors, "InputManager.ButtonDown",
				AccessTools.Method(typeof(RcgInputManager), "ButtonDown"),
				prefix: AccessTools.Method(typeof(MenuInputPatches), "ButtonDownPrefix"));
			TryPatch(harmony, errors, "BoltLinker.CheckLocalPlayer",
				AccessTools.Method(typeof(BoltLinker), "CheckLocalPlayer"),
				postfix: AccessTools.Method(typeof(JoinLogPatches), "CheckLocalPlayerPostfix"));
			PatchMatchmaking(harmony, errors);

			// 0.9.0: read-only input recorder for P1 ("Record my moves"). If this patch fails the recorder
			// falls back to sampling the live input mask each frame (may miss one-frame presses).
			PlayerRecorder.PatchOk = TryPatch(harmony, errors, "PlayerControllerEntity.EvaluateInput (recorder)",
				AccessTools.Method(typeof(PlayerControllerEntity), "EvaluateInput"),
				postfix: AccessTools.Method(typeof(PlayerRecorderPatches), "EvaluatePostfix"));

			// 0.22.0: SaveGuard — blocks writing Default.sav while testing save states are loaded
			TryPatch(harmony, errors, "ProfileManager.SaveProfile (save guard)",
				AccessTools.Method(typeof(ProfileManager), "SaveProfile", new Type[] { typeof(bool) }),
				prefix: AccessTools.Method(typeof(SaveGuardPatches), "SaveProfilePrefix"));
			TryPatch(harmony, errors, "SaveManager_Windows.SaveFile (save guard)",
				AccessTools.Method(typeof(SaveManager_Windows), "SaveFile"),
				prefix: AccessTools.Method(typeof(SaveGuardPatches), "SaveFilePrefix"));


			if (errors.Count == 0)
			{
				return null;
			}
			string first = errors[0];
			if (errors.Count == 1)
			{
				return first;
			}
			return first + " (+" + (errors.Count - 1) + " more)";
		}

		private static bool TryPatch(Harmony harmony, List<string> errors, string label,
			MethodBase target, MethodInfo prefix = null, MethodInfo postfix = null, MethodInfo finalizer = null)
		{
			if (target == null)
			{
				string msg = label + ": target method not found";
				BotLog.Warn(msg);
				errors.Add(msg);
				return false;
			}
			try
			{
				harmony.Patch(target,
					prefix: prefix != null ? new HarmonyMethod(prefix) : null,
					postfix: postfix != null ? new HarmonyMethod(postfix) : null,
					finalizer: finalizer != null ? new HarmonyMethod(finalizer) : null);
				BotLog.Info("Patched " + label);
				return true;
			}
			catch (Exception ex)
			{
				string msg = label + ": " + Innermost(ex);
				BotLog.Error("Patch failed " + label + ": " + ex);
				errors.Add(msg);
				return false;
			}
		}

		internal static string Innermost(Exception ex)
		{
			Exception e = ex;
			while (e.InnerException != null)
			{
				e = e.InnerException;
			}
			string s = e.GetType().Name + ": " + e.Message;
			if (s.Length > 180)
			{
				s = s.Substring(0, 180);
			}
			return s;
		}

		private static void PatchMatchmaking(Harmony harmony, List<string> errors)
		{
			Type type = AccessTools.TypeByName("Bolt.Matchmaking.BoltMatchmaking");
			if (type == null)
			{
				BotLog.Warn("BoltMatchmaking type not found; will still block RCGRollback.StartServer/StartClient.");
				return;
			}
			MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic);
			int count = 0;
			for (int i = 0; i < methods.Length; i++)
			{
				string name = methods[i].Name;
				if (name == "JoinSession" || name == "CreateSession")
				{
					TryPatch(harmony, errors, type.FullName + "." + name, methods[i],
						prefix: AccessTools.Method(typeof(OnlineBlockPatches), nameof(OnlineBlockPatches.BlockIfBotActive)));
					count++;
				}
			}
			if (count == 0)
			{
				BotLog.Warn("No BoltMatchmaking JoinSession/CreateSession methods found to patch.");
			}
		}

		internal static void ParkNonRewired(RcgInputManager manager)
		{
			Parked.Clear();
			if (manager == null)
			{
				return;
			}
			List<IHandleInput> snapshot = new List<IHandleInput>();
			try
			{
				foreach (IHandleInput handle in manager)
				{
					snapshot.Add(handle);
				}
			}
			catch (Exception ex)
			{
				BotLog.Warn("Failed to snapshot input handles: " + ex.Message);
				return;
			}
			for (int i = 0; i < snapshot.Count; i++)
			{
				IHandleInput handle = snapshot[i];
				if (handle != null && !(handle is RewiredInputHandle))
				{
					Parked.Add(handle);
					try
					{
						manager.RemoveExternalHandle(handle);
					}
					catch (Exception ex)
					{
						BotLog.Warn("Park RemoveExternalHandle failed: " + ex.Message);
					}
				}
			}
		}

		internal static void Unpark(RcgInputManager manager)
		{
			if (manager == null || Parked.Count == 0)
			{
				Parked.Clear();
				return;
			}
			for (int i = 0; i < Parked.Count; i++)
			{
				try
				{
					manager.AddExternalHandle(Parked[i]);
				}
				catch (Exception ex)
				{
					BotLog.Warn("Unpark AddExternalHandle failed: " + ex.Message);
				}
			}
			Parked.Clear();
		}

		[HarmonyPatch(typeof(RcgInputManager))]
		private static class RcgInputManagerSafetyPatches
		{
			[HarmonyPrefix]
			[HarmonyPatch("AddRewiredController")]
			private static void AddPrefix(RcgInputManager __instance)
			{
				ParkNonRewired(__instance);
			}

			[HarmonyPostfix]
			[HarmonyPatch("AddRewiredController")]
			private static void AddPostfix(RcgInputManager __instance)
			{
				Unpark(__instance);
			}

			[HarmonyFinalizer]
			[HarmonyPatch("AddRewiredController")]
			private static Exception AddFinalizer(Exception __exception, RcgInputManager __instance)
			{
				Unpark(__instance);
				return __exception;
			}

			[HarmonyPrefix]
			[HarmonyPatch("RemoveRewiredController")]
			private static void RemovePrefix(RcgInputManager __instance)
			{
				ParkNonRewired(__instance);
			}

			[HarmonyPostfix]
			[HarmonyPatch("RemoveRewiredController")]
			private static void RemovePostfix(RcgInputManager __instance)
			{
				Unpark(__instance);
			}

			[HarmonyFinalizer]
			[HarmonyPatch("RemoveRewiredController")]
			private static Exception RemoveFinalizer(Exception __exception, RcgInputManager __instance)
			{
				Unpark(__instance);
				return __exception;
			}

			[HarmonyPrefix]
			[HarmonyPatch("GetRewiredPlayer")]
			private static bool GetRewiredPlayerPrefix(RcgInputManager __instance, int playerID, ref RewiredPlayer __result)
			{
				IHandleInput handle = __instance.GetHandle(playerID);
				if (handle is RewiredInputHandle rewired)
				{
					__result = rewired.m_rewiredPlayer;
					return false;
				}
				if (handle != null)
				{
					__result = null;
					return false;
				}
				return true;
			}
		}

		[HarmonyPatch(typeof(RCGRollback))]
		private static class OnlineBlockPatches
		{
			public static bool BlockIfBotActive()
			{
				if (!Plugin.IsBotActive)
				{
					return true;
				}
				BotLog.Info("Blocked online call because the bot is active.");
				return false;
			}

			[HarmonyPrefix]
			[HarmonyPatch("StartServer")]
			private static bool StartServerPrefix()
			{
				if (!Plugin.IsBotActive)
				{
					return true;
				}
				BotLog.Info("Blocked RCGRollback.StartServer (online host) while bot is active.");
				return false;
			}

			[HarmonyPrefix]
			[HarmonyPatch("StartClient")]
			private static bool StartClientPrefix()
			{
				if (!Plugin.IsBotActive)
				{
					return true;
				}
				BotLog.Info("Blocked RCGRollback.StartClient (online join) while bot is active.");
				return false;
			}
		}

		[HarmonyPatch(typeof(RCGAnalytics))]
		private static class AnalyticsBlockPatches
		{
			[HarmonyPrefix]
			[HarmonyPatch("ScreenHit")]
			private static bool ScreenHitPrefix(string sceneName)
			{
				if (!Plugin.IsBotActive)
				{
					return true;
				}
				BotLog.Info("Blocked RCGAnalytics.ScreenHit(" + sceneName + ") while bot is active.");
				return false;
			}

			[HarmonyPrefix]
			[HarmonyPatch("Event", new Type[] { typeof(string) })]
			private static bool Event1Prefix(string eventName)
			{
				if (!Plugin.IsBotActive)
				{
					return true;
				}
				BotLog.Info("Blocked RCGAnalytics.Event(" + eventName + ") while bot is active.");
				return false;
			}

			[HarmonyPrefix]
			[HarmonyPatch("Event", new Type[] { typeof(string), typeof(string), typeof(string), typeof(int) })]
			private static bool Event4Prefix(string eventName, string action)
			{
				if (!Plugin.IsBotActive)
				{
					return true;
				}
				BotLog.Info("Blocked RCGAnalytics.Event(" + eventName + ", " + action + ") while bot is active.");
				return false;
			}

			[HarmonyPrefix]
			[HarmonyPatch("Event", new Type[] { typeof(string), typeof(IDictionary<string, object>) })]
			private static bool EventDictPrefix(string eventName)
			{
				if (!Plugin.IsBotActive)
				{
					return true;
				}
				BotLog.Info("Blocked RCGAnalytics.Event(dict " + eventName + ") while bot is active.");
				return false;
			}
		}

	}

	internal static class CursorMenuPatches
	{
		public static void VisiblePrefix(ref bool value)
		{
			if (Plugin.MenuIsOpen)
			{
				value = true;
			}
		}

		public static void LockPrefix(ref CursorLockMode value)
		{
			if (Plugin.MenuIsOpen)
			{
				value = CursorLockMode.None;
			}
		}
	}

	internal static class MenuInputPatches
	{
		public static bool ButtonDownPrefix(int playerID, PlayerInput input)
		{
			return !Plugin.TryConsumeMenuInput(playerID, input);
		}
	}

	internal static class JoinLogPatches
	{
		public static void CheckLocalPlayerPostfix(int LocalPlayerID)
		{
			BotLog.Info("BoltLinker.CheckLocalPlayer LocalPlayerID=" + LocalPlayerID + " (P" + (LocalPlayerID + 1) + ")");
		}
	}

	internal static class SaveGuardPatches
	{
		public static bool SaveProfilePrefix(bool force)
		{
			if (!SaveStateManager.SaveGuardActive)
			{
				return true;
			}
			BotLog.Info("state_saveguard blocked ProfileManager.SaveProfile(force=" + force + ")");
			return false;
		}

		public static bool SaveFilePrefix(string file)
		{
			if (!SaveStateManager.SaveGuardActive)
			{
				return true;
			}
			BotLog.Info("state_saveguard blocked SaveManager_Windows.SaveFile(file=" + (file ?? "") + ")");
			return false;
		}
	}
}
