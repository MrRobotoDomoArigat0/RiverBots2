using System;
using System.IO;

namespace RiverBots
{
	internal static class BotLog
	{
		private static readonly object Gate = new object();
		private static string _folder;
		private static bool _unityReady;

		public static void Init(string folder)
		{
			try
			{
				_folder = folder;
				TrimOld(Path.Combine(folder, "RiverBots.log"));
				Info("==== River Bots 2 0.5b log start " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====");
			}
			catch
			{
			}
		}

		// Release 0.5b: RiverBots.log rotates at 512 KB, keeping one previous file (RiverBots.log.old).
		private const long RotateBytes = 512 * 1024;

		/// <summary>Past 512 KB the file becomes .old (one generation).</summary>
		private static void TrimOld(string path)
		{
			try
			{
				FileInfo fi = new FileInfo(path);
				if (fi.Exists && fi.Length > RotateBytes)
				{
					string old = path + ".old";
					if (File.Exists(old))
					{
						File.Delete(old);
					}
					File.Move(path, old);
				}
			}
			catch
			{
			}
		}

		public static void UnityReady()
		{
			_unityReady = true;
		}

		// Release 0.5b: keep RiverBots.log small. Warnings and errors are always written.
		// Info lines are written only for startup, settings, bot on/off, joining, stage changes,
		// menu open/close, blocked online/analytics calls, and ini upgrades.
		private static readonly string[] ReleaseInfoKeep = new[]
		{
			"log start",
			"loaded. Menu key",
			"Loader.Init ",
			"Config:",
			"Config Bot",
			"bot toggle",
			"Join complete",
			"Status -> off",
			"Harmony patches applied",
			"[stats] stage",
			"Menu opened",
			"Menu closed",
			"Skill change",
			"Blocked ",
			"ini upgraded",
		};

		private static bool KeepReleaseInfo(string message)
		{
			if (string.IsNullOrEmpty(message))
			{
				return false;
			}
			for (int i = 0; i < ReleaseInfoKeep.Length; i++)
			{
				if (message.IndexOf(ReleaseInfoKeep[i], StringComparison.Ordinal) >= 0)
				{
					return true;
				}
			}
			return false;
		}

		public static void Info(string message)
		{
			if (!KeepReleaseInfo(message))
			{
				return;
			}
			Write("INFO", message);
		}

		public static void Warn(string message)
		{
			Write("WARN", message);
		}

		public static void Error(string message)
		{
			Write("ERROR", message);
		}

		private static void Write(string level, string message)
		{
			string line = DateTime.Now.ToString("HH:mm:ss.fff") + " [" + level + "] " + message + Environment.NewLine;
			if (_unityReady)
			{
				try
				{
					UnityEngine.Debug.Log("[RiverBots] " + message);
				}
				catch
				{
				}
			}
			lock (Gate)
			{
				if (string.IsNullOrEmpty(_folder))
				{
					return;
				}
				string main = Path.Combine(_folder, "RiverBots.log");
				TrimOld(main);
				AppendShare(main, line);
			}
		}

		private static void AppendShare(string path, string text)
		{
			try
			{
				using (FileStream fs = new FileStream(path, FileMode.Append, FileAccess.Write,
					FileShare.ReadWrite | FileShare.Delete))
				using (StreamWriter sw = new StreamWriter(fs))
				{
					sw.Write(text);
					sw.Flush();
				}
			}
			catch
			{
			}
		}

		public static void Close()
		{
			Info("==== log end ====");
		}
	}
}
