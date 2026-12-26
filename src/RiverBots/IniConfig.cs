using System;
using System.IO;
using System.Text;
using RCG;
using UnityEngine;

namespace RiverBots
{
	internal sealed class IniConfig
	{
		public const int BotCount = 3;

		public BotSlotConfig[] Bots = new BotSlotConfig[BotCount];
		public const string CurrentIniVersion = "0.5b";

		public string Skill = "Normal";
		public bool AutoContinue = false;
		public bool DebugAI = false;
		public KeyCode MenuKey = KeyCode.F7;

		// 0.9.0: training logs (all local files under RiverBots\logs)
		public bool BotLogging = false;
		public bool RecordMoves = false;
		public int LogKeepSessions = 10;
		public int LogMaxFileMB = 10;
		public float SnapshotHz = 3f;
		// 0.20.0: how the bots wait around P1. Diamond = tight diamond behind P1 (default), Loose = the old wide spread.
		public bool FormationDiamond = true;
		// distances in character widths: X = how far P2 stands behind P1, Z = how far P3 / P4 stand above / below P1's lane
		public float FormationSpacingX = 2.2f;
		public float FormationSpacingZ = 1.3f;
		// 0.20.0: how far the far-back slot sits below P1's lane, as a fraction of FormationSpacingZ (0 = straight behind P1)
		public float FormationBackDrop = 0.45f;
		// 0.22.0: testing save/load states (off by default for public/tester builds)
		public bool TestingSaveStates = false;
		// Optional quick-save / quick-load hotkeys (default None; avoid F4-F11 since boss rooms use those as debug keys)
		public KeyCode SaveStateHotkey = KeyCode.None;
		public KeyCode LoadStateHotkey = KeyCode.None;
		// 0.30.0: stored healing items, unbought gear sharing, and combat aggression
		public bool BotStoreItems = true;
		public int ItemsToStore = 1;
		public int StoreMinHealth = 70;
		public int UseStoredBelowHealth = 40;
		public int BotItemMaxPrice = 50;
		public int BotItemMoneyReserve = 0;
		public bool BotBuyUnboughtGear = false;
		public string Aggression = "Normal";


		/// <summary>Version string found in the file ("" when the file predates 0.9.0).</summary>
		public string LoadedIniVersion = "";
		public string UpgradeNote = "";

		private string _path;

		public IniConfig()
		{
			for (int i = 0; i < BotCount; i++)
			{
				Bots[i] = BotSlotConfig.Default();
			}
		}

		public static IniConfig Load(string path)
		{
			IniConfig cfg = new IniConfig { _path = path };
			if (!File.Exists(path))
			{
				cfg.Save();
				return cfg;
			}
			bool sawBot2Enabled = false;
			bool legacyEnabled = false;
			bool sawSkill = false;
			string[] lines = File.ReadAllLines(path);
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i].Trim();
				if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[')
				{
					continue;
				}
				int eq = line.IndexOf('=');
				if (eq <= 0)
				{
					continue;
				}
				string key = line.Substring(0, eq).Trim();
				string value = line.Substring(eq + 1).Trim();
				if (key.Equals("BotEnabled", StringComparison.OrdinalIgnoreCase))
				{
					legacyEnabled = ParseBool(value, false);
				}
				else if (key.Equals("UnlockAllCharacters", StringComparison.OrdinalIgnoreCase))
				{
					// Removed in 0.6.0; ignore leftover keys.
				}
				else if (key.Equals("IniVersion", StringComparison.OrdinalIgnoreCase))
				{
					cfg.LoadedIniVersion = value;
				}
				else if (key.Equals("Skill", StringComparison.OrdinalIgnoreCase))
				{
					cfg.Skill = value.Equals("Normal", StringComparison.OrdinalIgnoreCase) ? "Normal" : "Easy";
					sawSkill = true;
				}
				else if (key.Equals("BotLogging", StringComparison.OrdinalIgnoreCase))
				{
					cfg.BotLogging = ParseBool(value, false);
				}
				else if (key.Equals("RecordMoves", StringComparison.OrdinalIgnoreCase))
				{
					cfg.RecordMoves = ParseBool(value, false);
				}
				else if (key.Equals("LogKeepSessions", StringComparison.OrdinalIgnoreCase))
				{
					int n;
					if (int.TryParse(value, out n))
					{
						cfg.LogKeepSessions = Math.Max(1, Math.Min(50, n));
					}
				}
				else if (key.Equals("LogMaxFileMB", StringComparison.OrdinalIgnoreCase))
				{
					int n;
					if (int.TryParse(value, out n))
					{
						cfg.LogMaxFileMB = Math.Max(1, Math.Min(100, n));
					}
				}
				else if (key.Equals("Formation", StringComparison.OrdinalIgnoreCase))
				{
					cfg.FormationDiamond = !value.Equals("Loose", StringComparison.OrdinalIgnoreCase);
				}
				else if (key.Equals("FormationSpacingX", StringComparison.OrdinalIgnoreCase))
				{
					float fx;
					if (float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fx))
					{
						cfg.FormationSpacingX = Math.Max(0.8f, Math.Min(4f, fx));
					}
				}
				else if (key.Equals("FormationSpacingZ", StringComparison.OrdinalIgnoreCase))
				{
					float fz;
					if (float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fz))
					{
						cfg.FormationSpacingZ = Math.Max(0.4f, Math.Min(3f, fz));
					}
				}
				else if (key.Equals("FormationBackDrop", StringComparison.OrdinalIgnoreCase))
				{
					float fd;
					if (float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fd))
					{
						cfg.FormationBackDrop = Math.Max(0f, Math.Min(1.5f, fd));
					}
				}
				else if (key.Equals("SnapshotHz", StringComparison.OrdinalIgnoreCase))
				{
					float f;
					if (float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f))
					{
						cfg.SnapshotHz = Math.Max(1f, Math.Min(4f, f));
					}
				}
				else if (key.Equals("AutoContinue", StringComparison.OrdinalIgnoreCase))
				{
					cfg.AutoContinue = ParseBool(value, false);
				}
				else if (key.Equals("DebugAI", StringComparison.OrdinalIgnoreCase))
				{
					cfg.DebugAI = ParseBool(value, false);
				}
				else if (key.Equals("MenuKey", StringComparison.OrdinalIgnoreCase))
				{
					KeyCode keyCode;
					if (Enum.TryParse(value, true, out keyCode))
					{
						cfg.MenuKey = keyCode;
					}
				}
				else if (key.Equals("TestingSaveStates", StringComparison.OrdinalIgnoreCase))
				{
					cfg.TestingSaveStates = ParseBool(value, false);
				}
				else if (key.Equals("SaveStateHotkey", StringComparison.OrdinalIgnoreCase))
				{
					KeyCode hk;
					if (Enum.TryParse(value, true, out hk))
					{
						cfg.SaveStateHotkey = hk;
					}
				}
				else if (key.Equals("LoadStateHotkey", StringComparison.OrdinalIgnoreCase))
				{
					KeyCode hk;
					if (Enum.TryParse(value, true, out hk))
					{
						cfg.LoadStateHotkey = hk;
					}
				}
				else if (key.Equals("BotStoreItems", StringComparison.OrdinalIgnoreCase))
				{
					cfg.BotStoreItems = ParseBool(value, true);
				}
				else if (key.Equals("ItemsToStore", StringComparison.OrdinalIgnoreCase))
				{
					int n;
					if (int.TryParse(value, out n))
					{
						cfg.ItemsToStore = Math.Max(1, Math.Min(10, n));
					}
				}
				else if (key.Equals("StoreMinHealth", StringComparison.OrdinalIgnoreCase))
				{
					int n;
					if (int.TryParse(value, out n))
					{
						cfg.StoreMinHealth = Math.Max(10, Math.Min(100, n));
					}
				}
				else if (key.Equals("UseStoredBelowHealth", StringComparison.OrdinalIgnoreCase))
				{
					int n;
					if (int.TryParse(value, out n))
					{
						cfg.UseStoredBelowHealth = Math.Max(5, Math.Min(95, n));
					}
				}
				else if (key.Equals("BotItemMaxPrice", StringComparison.OrdinalIgnoreCase))
				{
					int n;
					if (int.TryParse(value, out n))
					{
						cfg.BotItemMaxPrice = Math.Max(1, Math.Min(9999, n));
					}
				}
				else if (key.Equals("BotItemMoneyReserve", StringComparison.OrdinalIgnoreCase))
				{
					int n;
					if (int.TryParse(value, out n))
					{
						cfg.BotItemMoneyReserve = Math.Max(0, Math.Min(99999, n));
					}
				}
				else if (key.Equals("BotBuyUnboughtGear", StringComparison.OrdinalIgnoreCase))
				{
					cfg.BotBuyUnboughtGear = ParseBool(value, false);
				}
				else if (key.Equals("Aggression", StringComparison.OrdinalIgnoreCase))
				{
					if (value.Equals("Low", StringComparison.OrdinalIgnoreCase))
					{
						cfg.Aggression = "Low";
					}
					else if (value.Equals("High", StringComparison.OrdinalIgnoreCase))
					{
						cfg.Aggression = "High";
					}
					else
					{
						cfg.Aggression = "Normal";
					}
				}
				else
				{
					ParseBotKey(cfg, key, value, ref sawBot2Enabled);
				}
			}
			if (legacyEnabled && !sawBot2Enabled)
			{
				BotSlotConfig s = cfg.Bots[0];
				s.Enabled = true;
				cfg.Bots[0] = s;
			}
			if (!sawSkill)
			{
				cfg.Skill = "Normal";
			}
			if (!string.Equals(cfg.LoadedIniVersion, CurrentIniVersion, StringComparison.Ordinal))
			{
				// Upgrade from an older River Bots ini: keep every setting (bots, characters, colors, ...),
				// add the new 0.9.0 keys, and move the old default skill (Easy) to Normal once, because
				// 0.9.0 is the Normal-mode training build. Pick Easy again in the menu any time; it sticks.
				string from = string.IsNullOrEmpty(cfg.LoadedIniVersion) ? "pre-0.9.0" : cfg.LoadedIniVersion;
				cfg.UpgradeNote = "ini upgraded from " + from + " to " + CurrentIniVersion;
				// 0.20.0: the 0.20.0 defaults (1.3 / 0.8) were too bunched up; a file that still has exactly those gets the new defaults
				if (Math.Abs(cfg.FormationSpacingX - 1.3f) < 0.01f && Math.Abs(cfg.FormationSpacingZ - 0.8f) < 0.01f)
				{
					cfg.FormationSpacingX = 2.2f;
					cfg.FormationSpacingZ = 1.3f;
					cfg.UpgradeNote += "; formation spacing 1.3/0.8 -> 2.2/1.3 (new defaults)";
				}
				if (string.IsNullOrEmpty(cfg.LoadedIniVersion) && cfg.Skill == "Easy")
				{
					cfg.Skill = "Normal";
					cfg.UpgradeNote += "; Skill Easy -> Normal (one-time)";
				}
				try
				{
					string bak = path + ".bak-" + from;
					if (!File.Exists(bak))
					{
						File.Copy(path, bak);
					}
				}
				catch
				{
				}
				cfg.Save();
			}
			// Release 0.5b: training logs, AI debug lines and testing save states stay off,
			// even if an older ini still has them turned on.
			cfg.BotLogging = false;
			cfg.RecordMoves = false;
			cfg.DebugAI = false;
			cfg.TestingSaveStates = false;
			return cfg;
		}

		private static void ParseBotKey(IniConfig cfg, string key, string value, ref bool sawBot2Enabled)
		{
			for (int n = 2; n <= 4; n++)
			{
				int idx = n - 2;
				string prefix = "Bot" + n;
				if (key.Equals(prefix + "Enabled", StringComparison.OrdinalIgnoreCase))
				{
					BotSlotConfig s = cfg.Bots[idx];
					s.Enabled = ParseBool(value, false);
					cfg.Bots[idx] = s;
					if (n == 2)
					{
						sawBot2Enabled = true;
					}
					return;
				}
				if (key.Equals(prefix + "Character", StringComparison.OrdinalIgnoreCase))
				{
					BotSlotConfig s = cfg.Bots[idx];
					if (BotRoster.TryParse(value, out _, out bool auto))
					{
						s.Character = auto ? BotRoster.Auto : value;
						// Canonicalize casing for named characters.
						if (!auto)
						{
							PlayerCharacter ch;
							BotRoster.TryParse(value, out ch, out _);
							s.Character = BotRoster.NameOf(ch);
						}
					}
					else
					{
						s.Character = BotRoster.Auto;
					}
					cfg.Bots[idx] = s;
					return;
				}
				if (key.Equals(prefix + "Color", StringComparison.OrdinalIgnoreCase))
				{
					BotSlotConfig s = cfg.Bots[idx];
					int c;
					if (int.TryParse(value, out c) && c >= 1)
					{
						s.Color = c;
					}
					cfg.Bots[idx] = s;
					return;
				}
			}
		}

		public void Save()
		{
			if (string.IsNullOrEmpty(_path))
			{
				return;
			}
			StringBuilder sb = new StringBuilder();
			sb.AppendLine("; River Bots 2 0.5b");
			sb.AppendLine("; By MrRobotoDomoArigato");
			sb.AppendLine("; All bots default to off. Character=Auto picks a free unique character.");
			sb.AppendLine("; Color is the in-game palette number (1-based; most characters have 4).");
			sb.AppendLine("; Skill is Easy or Normal (Normal is the default).");
			sb.AppendLine("; AutoContinue confirms Continue on Game Over when a bot is on (default off).");
			sb.AppendLine("; DebugAI=true also writes throttled AI decisions into RiverBots.log.");
			sb.AppendLine("; BotLogging=true writes logs\\bots-<time>.jsonl + logs\\summary-<time>.json while a bot is ON.");
			sb.AppendLine("; RecordMoves=true writes logs\\player-<time>.csv: what YOU do in a level (also with bots off).");
			sb.AppendLine(";   Both logs are local files only (nothing is sent anywhere) and never change how the bots play.");
			sb.AppendLine("; Formation=Diamond (default) keeps the bots in a tight diamond behind P1: P2 straight behind, P3 behind and up, P4 behind and down. Formation=Loose is the old wide spread.");
			sb.AppendLine(";   FormationSpacingX = how far P2 stands behind P1 (P3 / P4 stand half that far back); FormationSpacingZ = how far P3 / P4 stand above / below P1's lane.");
			sb.AppendLine(";   Both in character widths (about 0.9 world units each). Defaults 2.2 and 1.3; allowed 0.8-4 and 0.4-3.");
			sb.AppendLine(";   FormationBackDrop = how far the far-back spot sits below P1's lane, as a fraction of FormationSpacingZ (default 0.45, 0 = straight behind P1, allowed 0-1.5).");
			sb.AppendLine("; LogKeepSessions = how many play sessions of logs to keep (older ones are deleted).");
			sb.AppendLine("; LogMaxFileMB = size cap per log file. SnapshotHz = bot position snapshots per second (1-4).");
			sb.AppendLine("; TestingSaveStates is ignored in this release (testing save states are off).");
			sb.AppendLine(";   SaveStateHotkey / LoadStateHotkey = optional hotkeys (default None; avoid F4-F11, e.g. F2 / F3).");
			sb.AppendLine("; BotStoreItems=true lets bots buy a healing item in food shops and STORE IT for later (default true).");
			sb.AppendLine(";   ItemsToStore = max bot-stored healing items per character (1-10, default 1; never stores into a full bag of 10).");
			sb.AppendLine(";   StoreMinHealth = minimum health % to store instead of eating in the shop (10-100, default 70).");
			sb.AppendLine(";   UseStoredBelowHealth = use a bot-stored item via right stick at or below this health % (5-95, default 40).");
			sb.AppendLine(";   BotItemMaxPrice = max price in dollars for a stored healing item (default 50).");
			sb.AppendLine(";   BotItemMoneyReserve = minimum dollars a bot keeps unspent (default 0).");
			sb.AppendLine("; BotBuyUnboughtGear=true lets the richest bot buy unbought gear/accessories left over after P1's shop turn (default false).");
			sb.AppendLine("; Aggression = Low, Normal, or High (default Normal; Normal keeps standard fighting).");
			sb.AppendLine();
			sb.AppendLine("[General]");
			sb.AppendLine("IniVersion=" + CurrentIniVersion);
			sb.AppendLine("Skill=" + Skill);
			sb.AppendLine("AutoContinue=" + (AutoContinue ? "true" : "false"));
			sb.AppendLine("DebugAI=" + (DebugAI ? "true" : "false"));
			sb.AppendLine("MenuKey=" + MenuKey);
			sb.AppendLine("BotLogging=" + (BotLogging ? "true" : "false"));
			sb.AppendLine("RecordMoves=" + (RecordMoves ? "true" : "false"));
			sb.AppendLine("Formation=" + (FormationDiamond ? "Diamond" : "Loose"));
			sb.AppendLine("FormationSpacingX=" + FormationSpacingX.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
			sb.AppendLine("FormationSpacingZ=" + FormationSpacingZ.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
			sb.AppendLine("FormationBackDrop=" + FormationBackDrop.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
			sb.AppendLine("LogKeepSessions=" + LogKeepSessions);
			sb.AppendLine("LogMaxFileMB=" + LogMaxFileMB);
			sb.AppendLine("SnapshotHz=" + SnapshotHz.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
			sb.AppendLine("TestingSaveStates=" + (TestingSaveStates ? "true" : "false"));
			sb.AppendLine("SaveStateHotkey=" + SaveStateHotkey);
			sb.AppendLine("LoadStateHotkey=" + LoadStateHotkey);
			sb.AppendLine("BotStoreItems=" + (BotStoreItems ? "true" : "false"));
			sb.AppendLine("ItemsToStore=" + ItemsToStore);
			sb.AppendLine("StoreMinHealth=" + StoreMinHealth);
			sb.AppendLine("UseStoredBelowHealth=" + UseStoredBelowHealth);
			sb.AppendLine("BotItemMaxPrice=" + BotItemMaxPrice);
			sb.AppendLine("BotItemMoneyReserve=" + BotItemMoneyReserve);
			sb.AppendLine("BotBuyUnboughtGear=" + (BotBuyUnboughtGear ? "true" : "false"));
			sb.AppendLine("Aggression=" + Aggression);
			for (int i = 0; i < BotCount; i++)
			{
				int n = i + 2;
				sb.AppendLine();
				sb.AppendLine("[Bot" + n + "]");
				sb.AppendLine("Bot" + n + "Enabled=" + (Bots[i].Enabled ? "true" : "false"));
				sb.AppendLine("Bot" + n + "Character=" + (string.IsNullOrEmpty(Bots[i].Character) ? BotRoster.Auto : Bots[i].Character));
				sb.AppendLine("Bot" + n + "Color=" + Math.Max(1, Bots[i].Color));
			}
			File.WriteAllText(_path, sb.ToString());
		}

		private static bool ParseBool(string value, bool fallback)
		{
			if (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1" || value.Equals("yes", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
			if (value.Equals("false", StringComparison.OrdinalIgnoreCase) || value == "0" || value.Equals("no", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
			return fallback;
		}
	}
}
