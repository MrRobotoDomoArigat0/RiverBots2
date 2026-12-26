using System;
using HarmonyLib;
using RCG.UI;
using UnityEngine;

namespace RiverBots
{
	public class Plugin : MonoBehaviour
	{
		public const string PluginGuid = "com.mrrobotodomoarigato.riverbots";
		public const string PluginName = "River Bots 2";
		public const string PluginVersion = "0.5b";
		public const string Author = "MrRobotoDomoArigato";

		private const int BaseRows = 13;
		private const int StateRows = 5;
		private const int MaxRows = BaseRows + StateRows;
		// Release 0.5b: the F7 menu shows only the rows above Auto-continue (P2-P4 bot, character, color, and Bot skill).
		private int RowCount { get { return 10; } }
		private int CloseRow { get { return RowCount - 1; } }
		// 0.34.0: map debug level list row, just above Close.
		private int MapDebugRow { get { return RowCount - 2; } }
		private bool _mapListOpen;
		private int _mapWorld;
		private int _mapSel;
		private readonly Rect[] _mapRowRects = new Rect[64];
		private int _mapRowRectCount;
		private int _stateSlot = 1;

		public static Plugin Instance { get; private set; }

		internal IniConfig Config;
		internal Harmony Harmony;
		internal BotSession[] Sessions;
		internal bool ShowMenu;
		private bool _loggedFirstUpdate;
		private bool _eventsHooked;
		private InputManager _hookedInput;

		private bool _cursorOverridden;
		private bool _savedCursorVisible;
		private CursorLockMode _savedCursorLock;

		private int _focus;
		private int _navFrame = -1;
		private int _clickFrame = -1;
		private float _scale = 1.15f;

		private Rect _panelRect;
		private readonly Rect[] _rowRects = new Rect[MaxRows + 1];

		private Texture2D _panelTex;
		private Texture2D _whiteTex;
		private Font _mono;
		private GUIStyle _titleStyle;
		private GUIStyle _bodyStyle;
		private GUIStyle _dimStyle;
		private GUIStyle _goldStyle;
		private GUIStyle _focusStyle;
		private GUIStyle _hintStyle;

		public static bool MenuIsOpen
		{
			get { return Instance != null && Instance.ShowMenu; }
		}

		private void Awake()
		{
			try
			{
				Instance = this;
				Config = Loader.Config ?? IniConfig.Load(System.IO.Path.Combine(Loader.Folder, "RiverBots.ini"));
				Telemetry.Init(Loader.Folder, Config);
				SaveStateManager.Init(Loader.Folder);
				Sessions = new BotSession[IniConfig.BotCount];
				for (int i = 0; i < IniConfig.BotCount; i++)
				{
					int idx = i;
					Sessions[i] = new BotSession(i + 1, () => Config.Bots[idx]);
				}

				try
				{
					Harmony = new Harmony(PluginGuid);
					string patchError = Patches.Apply(Harmony);
					if (patchError != null)
					{
						BotLog.Error("Some Harmony patches failed: " + patchError);
					}
					else
					{
						BotLog.Info("Harmony patches applied.");
					}
				}
				catch (Exception ex)
				{
					BotLog.Error("Failed to apply Harmony patches: " + ex);
				}

				for (int i = 0; i < Sessions.Length; i++)
				{
					if (Config.Bots[i].Enabled)
					{
						BotLog.Info("Config Bot" + (i + 2) + "Enabled was true on load; starting bot.");
						Sessions[i].Enable();
					}
				}
				BotLog.Info("River Bots 2 " + PluginVersion + " loaded. Menu key: " + Config.MenuKey);
			}
			catch (Exception ex)
			{
				BotLog.Error("Plugin.Awake failed: " + ex);
			}
		}

		private void OnDestroy()
		{
			UnhookInputEvents();
			if (Sessions != null)
			{
				for (int i = 0; i < Sessions.Length; i++)
				{
					try
					{
						if (Sessions[i] != null && Sessions[i].IsEnabled)
						{
							Sessions[i].Disable("plugin unload");
						}
					}
					catch (Exception ex)
					{
						BotLog.Error("Error disabling P" + (i + 2) + " on unload: " + ex);
					}
				}
			}
			try
			{
				Harmony?.UnpatchSelf();
			}
			catch
			{
			}
			RestoreCursor();
			DestroyTex(ref _panelTex);
			DestroyTex(ref _whiteTex);
			Telemetry.Shutdown();
			BotLog.Close();
		}

		private static void DestroyTex(ref Texture2D tex)
		{
			if (tex != null)
			{
				UnityEngine.Object.Destroy(tex);
				tex = null;
			}
		}

		private void Update()
		{
			if (!_loggedFirstUpdate)
			{
				_loggedFirstUpdate = true;
				BotLog.Info("Plugin.Update is running on the main thread. Menu key is " + Config.MenuKey + ".");
			}
			if (Input.GetKeyDown(Config.MenuKey))
			{
				SetMenuVisible(!ShowMenu, "F7");
			}
			if (Config != null && Config.TestingSaveStates)
			{
				if (Config.SaveStateHotkey != KeyCode.None && Input.GetKeyDown(Config.SaveStateHotkey))
				{
					SaveStateManager.SaveSlot(_stateSlot);
				}
				else if (Config.LoadStateHotkey != KeyCode.None && Input.GetKeyDown(Config.LoadStateHotkey))
				{
					SaveStateManager.LoadSlot(_stateSlot);
				}
			}

			if (ShowMenu)
			{
				ApplyCursorOverride();
				if (_mapListOpen)
				{
					PollMapListKeyboard();
				}
				else
				{
					PollKeyboardNav();
				}
				if (Input.GetMouseButtonDown(0))
				{
					if (_mapListOpen)
					{
						HandleMapListClick(GuiMouseFromScreen());
					}
					else
					{
						HandlePointerClick(GuiMouseFromScreen(), "Input.GetMouseButtonDown");
					}
				}
			}

			HookInputEvents();
			if (Sessions != null)
			{
				for (int i = 0; i < Sessions.Length; i++)
				{
					try
					{
						Sessions[i].Tick();
					}
					catch (Exception ex)
					{
						BotLog.Error("P" + (i + 2) + " tick error: " + ex);
						Sessions[i].SetError(ex.Message);
					}
				}
			}
			Telemetry.Tick();
		}

		private void OnApplicationQuit()
		{
			Telemetry.Shutdown();
		}

		private void LateUpdate()
		{
			if (ShowMenu)
			{
				ApplyCursorOverride();
			}
			else
			{
				RestoreCursor();
			}
		}

		private void OnGUI()
		{
			if (!ShowMenu)
			{
				return;
			}

			ApplyCursorOverride();
			EnsureStyles();
			_scale = Mathf.Clamp(Screen.height / 1080f * 1.15f, 1.0f, 1.3f);
			Matrix4x4 prev = GUI.matrix;
			Color prevColor = GUI.color;
			GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(_scale, _scale, 1f));

			float width = (Config != null && Config.TestingSaveStates) ? 500f : 430f;
			const float x = 14f;
			const float y = 12f;
			const float line = 17f;
			// 3 header + hint + where + slots + blank + 3*(toggle+char+color+game) + skill + auto-continue + record + log status + [optional 7 save-state lines] + close + pad
			float extraLines = ((Config != null && Config.TestingSaveStates) ? 8.2f : 0f) + 1f;
			float height = 16f + line * 20f; // release menu shows only the rows above Auto-continue
			if (_mapListOpen)
			{
				width = 560f;
				height = 16f + line * (MapDebugTravel.Nodes[_mapWorld].Length + 9f);
			}
			_panelRect = new Rect(x, y, width, height);
			if (_mapListOpen)
			{
				DrawMapList(_panelRect, line);
			}
			else
			{
				DrawMenu(_panelRect, line);
			}

			Event ev = Event.current;
			if (_mapListOpen && ev != null && ev.type == EventType.MouseDown && ev.button == 0)
			{
				if (HandleMapListClick(ev.mousePosition))
				{
					ev.Use();
				}
			}
			else if (ev != null && ev.type == EventType.MouseDown && ev.button == 0)
			{
				if (HandlePointerClick(ev.mousePosition, "OnGUI MouseDown"))
				{
					ev.Use();
				}
			}

			GUI.color = prevColor;
			GUI.matrix = prev;
		}

		private Vector2 GuiMouseFromScreen()
		{
			Vector3 mp = Input.mousePosition;
			float sy = Screen.height - mp.y;
			return new Vector2(mp.x / _scale, sy / _scale);
		}

		private bool HandlePointerClick(Vector2 guiPos, string source)
		{
			if (_clickFrame == Time.frameCount)
			{
				return false;
			}
			if (!_panelRect.Contains(guiPos))
			{
				return false;
			}
			for (int i = 0; i < RowCount; i++)
			{
				if (_rowRects[i].Contains(guiPos))
				{
					_clickFrame = Time.frameCount;
					BotLog.Info("Menu click row " + i + " (" + RowName(i) + ") via " + source + " at " + guiPos);
					_focus = i;
					ActivateOrCycle(i, 1, source + " click");
					return true;
				}
			}
			_clickFrame = Time.frameCount;
			BotLog.Info("Menu click inside panel but not on a row (" + source + ") at " + guiPos);
			return true;
		}

		private void PollKeyboardNav()
		{
			if (Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W))
			{
				MoveFocus(-1, "keyboard Up");
			}
			else if (Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.S))
			{
				MoveFocus(1, "keyboard Down");
			}
			else if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.A))
			{
				ActivateOrCycle(_focus, -1, "keyboard Left");
			}
			else if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D))
			{
				ActivateOrCycle(_focus, 1, "keyboard Right");
			}
			else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)
			         || Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.JoystickButton0)
			         || Input.GetKeyDown(KeyCode.Joystick1Button0))
			{
				ActivateOrCycle(_focus, 0, "keyboard/joystick Enter");
			}
		}

		internal static bool TryConsumeMenuInput(int playerID, PlayerInput input)
		{
			if (Instance == null || !Instance.ShowMenu)
			{
				return false;
			}
			if (playerID >= 1 && playerID <= 3)
			{
				return false;
			}
			if (Instance._mapListOpen)
			{
				return Instance.MapListInput(input, "P" + (playerID + 1));
			}
			switch (input)
			{
				case PlayerInput.Up:
					Instance.MoveFocus(-1, "P" + (playerID + 1) + " Up");
					return true;
				case PlayerInput.Down:
					Instance.MoveFocus(1, "P" + (playerID + 1) + " Down");
					return true;
				case PlayerInput.Left:
					Instance.ActivateOrCycle(Instance._focus, -1, "P" + (playerID + 1) + " Left");
					return true;
				case PlayerInput.Right:
					Instance.ActivateOrCycle(Instance._focus, 1, "P" + (playerID + 1) + " Right");
					return true;
				case PlayerInput.A:
					Instance.ActivateOrCycle(Instance._focus, 0, "P" + (playerID + 1) + " A");
					return true;
				default:
					return false;
			}
		}

		private void MoveFocus(int delta, string source)
		{
			if (!BeginNav())
			{
				return;
			}
			int next = (_focus + delta + RowCount) % RowCount;
			_focus = next;
			BotLog.Info("Menu focus -> " + RowName(_focus) + " (" + source + ")");
		}

		private bool BeginNav()
		{
			if (_navFrame == Time.frameCount)
			{
				return false;
			}
			_navFrame = Time.frameCount;
			return true;
		}

		private static string RowName(int row)
		{
			switch (row)
			{
				case 0: return "P2 bot";
				case 1: return "P2 Character";
				case 2: return "P2 Color";
				case 3: return "P3 bot";
				case 4: return "P3 Character";
				case 5: return "P3 Color";
				case 6: return "P4 bot";
				case 7: return "P4 Character";
				case 8: return "P4 Color";
				case 9: return "Bot skill";
				case 10: return "Auto-continue";
				case 11: return "Record my moves";
				case 12: return (Instance != null && Instance.Config != null && Instance.Config.TestingSaveStates) ? "State slot" : "Map debug";
				case 13: return "Save state";
				case 14: return "Load state";
				case 15: return "Delete state";
				case 16: return "Save guard";
				case 17: return "Map debug";
				case 18: return "Close";
				default: return "row " + row;
			}
		}

		private void ActivateOrCycle(int row, int dir, string source)
		{
			if (!BeginNav() && !source.Contains("click"))
			{
				return;
			}
			// Release 0.5b: Auto-continue and every row below it are not in the menu.
			if (row >= 10)
			{
				return;
			}
			if (false && row == CloseRow)
			{
				SetMenuVisible(false, source);
				return;
			}
			if (false && row == MapDebugRow)
			{
				OpenMapList(source);
				return;
			}
			if (false && Config != null && Config.TestingSaveStates)
			{
				if (row == 12)
				{
					int step = dir < 0 ? -1 : 1;
					_stateSlot = ((_stateSlot - 1 + step + SaveStateManager.SlotCount) % SaveStateManager.SlotCount) + 1;
					BotLog.Info("State slot -> " + _stateSlot + " (" + source + ")");
					return;
				}
				if (row == 13)
				{
					SaveStateManager.SaveSlot(_stateSlot);
					return;
				}
				if (row == 14)
				{
					if (SaveStateManager.LoadSlot(_stateSlot))
					{
						SetMenuVisible(false, "state_load");
					}
					return;
				}
				if (row == 15)
				{
					SaveStateManager.DeleteSlot(_stateSlot);
					return;
				}
				if (row == 16)
				{
					SaveStateManager.ResumeNormalSaving();
					return;
				}
			}
			if (row == 11)
			{
				bool nextRec = !Config.RecordMoves;
				if (dir < 0) nextRec = false;
				if (dir > 0) nextRec = true;
				if (Config.RecordMoves != nextRec)
				{
					BotLog.Info("Record my moves " + Config.RecordMoves + " -> " + nextRec + " (" + source + ")");
					Config.RecordMoves = nextRec;
					Config.Save();
					Telemetry.Note("record_moves", nextRec ? "on" : "off");
				}
				return;
			}
			if (row == 10)
			{
				bool next = !Config.AutoContinue;
				if (dir < 0) next = false;
				if (dir > 0) next = true;
				if (dir == 0) next = !Config.AutoContinue;
				if (Config.AutoContinue != next)
				{
					BotLog.Info("Auto-continue " + Config.AutoContinue + " -> " + next + " (" + source + ")");
					Config.AutoContinue = next;
					Config.Save();
				}
				return;
			}
			if (row == 9)
			{
				string next = string.Equals(Config.Skill, "Easy", StringComparison.OrdinalIgnoreCase) ? "Normal" : "Easy";
				if (dir < 0)
				{
					next = "Easy";
				}
				if (dir > 0)
				{
					next = "Normal";
				}
				if (!string.Equals(Config.Skill, next, StringComparison.OrdinalIgnoreCase))
				{
					BotLog.Info("Skill change: " + Config.Skill + " -> " + next + " (" + source + ")");
					Config.Skill = next;
					Config.Save();
					Telemetry.Note("skill", next);
				}
				return;
			}

			int bot = row / 3;
			int kind = row % 3;
			BotSlotConfig slot = Config.Bots[bot];
			if (kind == 0)
			{
				SetBotEnabled(bot, !slot.Enabled, source);
				return;
			}
			if (kind == 1)
			{
				int step = dir == 0 ? 1 : dir;
				string next = BotRoster.CycleCharacter(slot.Character, step);
				BotLog.Info("P" + (bot + 2) + " Character " + slot.Character + " -> " + next + " (" + source + ")");
				slot.Character = next;
				Config.Bots[bot] = slot;
				Config.Save();
				return;
			}
			int known = BotRoster.PaletteCountFor(slot.Character);
			if (Sessions != null && Sessions[bot] != null && Sessions[bot].GameColor > known)
			{
				known = Sessions[bot].GameColor;
			}
			if (slot.Color > known)
			{
				known = slot.Color;
			}
			known = Mathf.Clamp(known, 1, BotRoster.MaxPaletteCount);
			int stepC = dir == 0 ? 1 : dir;
			int color = BotRoster.CycleColor(slot.Color, stepC, known);
			BotLog.Info("P" + (bot + 2) + " Color " + slot.Color + " -> " + color + " (" + source + ")");
			slot.Color = color;
			Config.Bots[bot] = slot;
			Config.Save();
		}

		private void SetBotEnabled(int bot, bool on, string source)
		{
			BotSlotConfig slot = Config.Bots[bot];
			BotLog.Info("P" + (bot + 2) + " toggle " + slot.Enabled + " -> " + on + " (" + source + ")");
			slot.Enabled = on;
			Config.Bots[bot] = slot;
			Config.Save();
			if (on)
			{
				Sessions[bot].Enable();
			}
			else
			{
				Sessions[bot].Disable("toggled off via " + source);
			}
		}

		private void SetMenuVisible(bool open, string source)
		{
			if (ShowMenu == open)
			{
				return;
			}
			ShowMenu = open;
			if (!open)
			{
				_mapListOpen = false;
			}
			BotLog.Info("Menu " + (open ? "opened" : "closed") + " (" + source + "). Cursor.visible was " + Cursor.visible + ", lockState was " + Cursor.lockState);
			if (open)
			{
				ApplyCursorOverride();
			}
			else
			{
				RestoreCursor();
			}
		}

		private void ApplyCursorOverride()
		{
			try
			{
				if (!_cursorOverridden)
				{
					_savedCursorVisible = Cursor.visible;
					_savedCursorLock = Cursor.lockState;
					_cursorOverridden = true;
					BotLog.Info("Forcing cursor visible and unlocked (saved visible=" + _savedCursorVisible + ", lock=" + _savedCursorLock + ")");
				}
				Cursor.lockState = CursorLockMode.None;
				Cursor.visible = true;
			}
			catch (Exception ex)
			{
				BotLog.Warn("ApplyCursorOverride failed: " + ex.Message);
			}
		}

		private void RestoreCursor()
		{
			if (!_cursorOverridden)
			{
				return;
			}
			try
			{
				Cursor.lockState = _savedCursorLock;
				Cursor.visible = _savedCursorVisible;
				BotLog.Info("Restored cursor visible=" + _savedCursorVisible + ", lock=" + _savedCursorLock);
			}
			catch (Exception ex)
			{
				BotLog.Warn("RestoreCursor failed: " + ex.Message);
			}
			_cursorOverridden = false;
		}

		private void EnsureStyles()
		{
			if (_panelTex == null)
			{
				_panelTex = MakeTex(new Color(0.05f, 0.05f, 0.07f, 0.88f));
				_whiteTex = MakeTex(Color.white);
			}
			if (_titleStyle != null)
			{
				return;
			}
			if (_mono == null)
			{
				_mono = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "Courier New", "Lucida Console", "Liberation Mono" }, 14);
			}
			Color gold = new Color(0.93f, 0.78f, 0.28f, 1f);
			Color body = new Color(0.90f, 0.90f, 0.88f, 1f);
			Color dim = new Color(0.62f, 0.62f, 0.64f, 1f);
			Color yellow = new Color(1f, 0.92f, 0.28f, 1f);
			_titleStyle = MakeStyle(16, gold, FontStyle.Bold);
			_bodyStyle = MakeStyle(13, body, FontStyle.Normal);
			_dimStyle = MakeStyle(13, dim, FontStyle.Normal);
			_goldStyle = MakeStyle(13, gold, FontStyle.Normal);
			_focusStyle = MakeStyle(13, yellow, FontStyle.Bold);
			_hintStyle = MakeStyle(12, dim, FontStyle.Normal);
		}

		private GUIStyle MakeStyle(int size, Color color, FontStyle fs)
		{
			GUIStyle s = new GUIStyle(GUI.skin.label)
			{
				fontSize = size,
				fontStyle = fs,
				alignment = TextAnchor.MiddleLeft,
				richText = false,
				clipping = TextClipping.Clip,
				normal = { textColor = color },
				hover = { textColor = color },
				active = { textColor = color }
			};
			if (_mono != null)
			{
				s.font = _mono;
			}
			return s;
		}

		private static Texture2D MakeTex(Color color)
		{
			Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false)
			{
				hideFlags = HideFlags.HideAndDontSave,
				wrapMode = TextureWrapMode.Clamp,
				filterMode = FilterMode.Point,
				name = "RiverBotsUI"
			};
			t.SetPixels(new[] { color, color, color, color });
			t.Apply();
			return t;
		}

		private void DrawBorder(Rect rect, Color color)
		{
			Color prev = GUI.color;
			GUI.color = color;
			GUI.DrawTexture(new Rect(rect.x, rect.y, rect.width, 1f), _whiteTex);
			GUI.DrawTexture(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), _whiteTex);
			GUI.DrawTexture(new Rect(rect.x, rect.y, 1f, rect.height), _whiteTex);
			GUI.DrawTexture(new Rect(rect.xMax - 1f, rect.y, 1f, rect.height), _whiteTex);
			GUI.color = prev;
		}

		private void DrawMenu(Rect panel, float line)

		{
			GUI.DrawTexture(panel, _panelTex);
			DrawBorder(panel, new Color(0.93f, 0.78f, 0.28f, 0.95f));

			float pad = 10f;
			float x = panel.x + pad;
			float w = panel.width - pad * 2f;
			float y = panel.y + 8f;

			GUI.Label(new Rect(x, y, w, 20f), "RIVER BOTS 2  v" + PluginVersion, _titleStyle);
			y += 18f;
			GUI.Label(new Rect(x, y, w, line), "By: " + Author, _dimStyle);
			y += line;
			GUI.Label(new Rect(x, y, w, line), "F7 close, arrows, Enter", _hintStyle);
			y += line + 2f;
			GUI.Label(new Rect(x, y, w, line), "Where: " + BotRoster.WhereLabel(), _bodyStyle);
			y += line;
			GUI.Label(new Rect(x, y, w, line), "Slots: " + SlotsLine(), _bodyStyle);
			y += line + 4f;

			for (int bot = 0; bot < 3; bot++)
			{
				int r0 = bot * 3;
				DrawRow(x, ref y, w, line, r0, "P" + (bot + 2) + " bot: " + BotLine(bot), false);
				DrawRow(x, ref y, w, line, r0 + 1, "  Character: " + CharacterLine(bot), false);
				DrawRow(x, ref y, w, line, r0 + 2, "  Color: " + ColorLine(bot), false);
				GUI.Label(new Rect(x + 18f, y, w - 18f, line), GameLine(bot), _dimStyle);
				y += line + 2f;
			}

			DrawRow(x, ref y, w, line, 9, "Bot skill: " + Config.Skill, false);
			// Release 0.5b: Auto-continue, Record my moves, save states, Map debug and Close are left out of the menu.
			// F7 still opens and closes the menu.
		}


		// ---- 0.34.0 map debug level list ----

		private void OpenMapList(string source)
		{
			_mapListOpen = true;
			_mapSel = 0;
			try
			{
				string cur = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
				if (cur.Length > 6 && cur.StartsWith("World_", StringComparison.Ordinal))
				{
					int w;
					if (int.TryParse(cur.Substring(6, 1), out w) && w >= 1 && w <= MapDebugTravel.Nodes.Length)
					{
						_mapWorld = w - 1;
					}
				}
				string[] nodes = MapDebugTravel.Nodes[_mapWorld];
				for (int i = 0; i < nodes.Length; i++)
				{
					if (MapDebugTravel.IsHere(nodes[i]))
					{
						_mapSel = i;
						break;
					}
				}
			}
			catch
			{
			}
			MapDebugTravel.LastMessage = "";
			BotLog.Info("map_debug list opened (" + source + "), world " + (_mapWorld + 1));
		}

		private void CloseMapList(string source)
		{
			_mapListOpen = false;
			BotLog.Info("map_debug list closed (" + source + ")");
		}

		private void MapMoveSel(int delta)
		{
			int n = MapDebugTravel.Nodes[_mapWorld].Length;
			_mapSel = (_mapSel + delta + n) % n;
		}

		private void MapShiftWorld(int delta)
		{
			int n = MapDebugTravel.Nodes.Length;
			_mapWorld = (_mapWorld + delta + n) % n;
			_mapSel = 0;
		}

		private void MapLoadSelected(string source)
		{
			string node = MapDebugTravel.Nodes[_mapWorld][_mapSel];
			BotLog.Info("map_debug select " + node + " (" + source + ")");
			if (MapDebugTravel.Load(node))
			{
				SetMenuVisible(false, "map_debug_load");
			}
		}

		private void PollMapListKeyboard()
		{
			if (Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W))
			{
				MapMoveSel(-1);
			}
			else if (Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.S))
			{
				MapMoveSel(1);
			}
			else if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.A) || Input.GetKeyDown(KeyCode.PageUp) || Input.GetKeyDown(KeyCode.Q))
			{
				MapShiftWorld(-1);
			}
			else if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D) || Input.GetKeyDown(KeyCode.PageDown) || Input.GetKeyDown(KeyCode.E))
			{
				MapShiftWorld(1);
			}
			else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)
			         || Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.JoystickButton0)
			         || Input.GetKeyDown(KeyCode.Joystick1Button0))
			{
				MapLoadSelected("keyboard/joystick Enter");
			}
			else if (Input.GetKeyDown(KeyCode.Backspace) || Input.GetKeyDown(KeyCode.Escape))
			{
				CloseMapList("keyboard Back");
			}
		}

		private bool MapListInput(PlayerInput input, string who)
		{
			switch (input)
			{
				case PlayerInput.Up:
					MapMoveSel(-1);
					return true;
				case PlayerInput.Down:
					MapMoveSel(1);
					return true;
				case PlayerInput.Left:
				case PlayerInput.LBumper:
					MapShiftWorld(-1);
					return true;
				case PlayerInput.Right:
				case PlayerInput.RBumper:
					MapShiftWorld(1);
					return true;
				case PlayerInput.A:
					MapLoadSelected(who + " A");
					return true;
				case PlayerInput.B:
					CloseMapList(who + " B");
					return true;
				default:
					return false;
			}
		}

		private bool HandleMapListClick(Vector2 guiPos)
		{
			if (_clickFrame == Time.frameCount)
			{
				return false;
			}
			if (!_panelRect.Contains(guiPos))
			{
				return false;
			}
			_clickFrame = Time.frameCount;
			for (int i = 0; i < _mapRowRectCount; i++)
			{
				if (!_mapRowRects[i].Contains(guiPos))
				{
					continue;
				}
				int n = MapDebugTravel.Nodes[_mapWorld].Length;
				if (i < n)
				{
					if (_mapSel == i)
					{
						MapLoadSelected("mouse click");
					}
					else
					{
						_mapSel = i;
					}
				}
				else if (i == n)
				{
					MapShiftWorld(-1);
				}
				else if (i == n + 1)
				{
					MapShiftWorld(1);
				}
				else
				{
					CloseMapList("mouse click");
				}
				return true;
			}
			return true;
		}

		private void DrawMapList(Rect panel, float line)
		{
			GUI.DrawTexture(panel, _panelTex);
			DrawBorder(panel, new Color(0.93f, 0.78f, 0.28f, 0.95f));
			float pad = 10f;
			float x = panel.x + pad;
			float w = panel.width - pad * 2f;
			float y = panel.y + 8f;
			GUI.Label(new Rect(x, y, w, 20f), "RIVER BOTS - MAP DEBUG", _titleStyle);
			y += 20f;
			GUI.Label(new Rect(x, y, w, line), "Up/Down pick, Left/Right world, Enter load, Backspace back", _hintStyle);
			y += line;
			string[] nodes = MapDebugTravel.Nodes[_mapWorld];
			GUI.Label(new Rect(x, y, w, line), "< World " + (_mapWorld + 1) + "/8: " + MapDebugTravel.WorldNames[_mapWorld] + "  (" + nodes.Length + " spots) >", _goldStyle);
			y += line + 2f;
			_mapRowRectCount = 0;
			for (int i = 0; i < nodes.Length && i < _mapRowRects.Length - 3; i++)
			{
				string node = nodes[i];
				bool here = MapDebugTravel.IsHere(node);
				bool visited = MapDebugTravel.IsVisited(node);
				string text = (i == _mapSel ? "> " : "  ") + MapDebugTravel.ShortName(node)
					+ (here ? "   [here]" : (visited ? "   [visited]" : "   [not visited]"));
				Rect r = new Rect(x, y, w, line);
				_mapRowRects[_mapRowRectCount++] = r;
				GUIStyle style = i == _mapSel ? _focusStyle : (visited || here ? _bodyStyle : _dimStyle);
				GUI.Label(r, text, style);
				y += line;
			}
			y += 4f;
			Rect prev = new Rect(x, y, w * 0.5f, line);
			Rect next = new Rect(x + w * 0.5f, y, w * 0.5f, line);
			_mapRowRects[_mapRowRectCount++] = prev;
			_mapRowRects[_mapRowRectCount++] = next;
			GUI.Label(prev, "  < Previous world", _bodyStyle);
			GUI.Label(next, "  Next world >", _bodyStyle);
			y += line;
			Rect back = new Rect(x, y, w, line);
			_mapRowRects[_mapRowRectCount++] = back;
			GUI.Label(back, "  Back to River Bots menu", _bodyStyle);
			y += line;
			string msg = string.IsNullOrEmpty(MapDebugTravel.LastMessage)
				? "Debug travel. Unvisited spots stay hidden on the map."
				: MapDebugTravel.LastMessage;
			GUI.Label(new Rect(x, y, w, line), msg, _dimStyle);
		}

		private void DrawRow(float x, ref float y, float w, float line, int row, string text, bool dim)
		{
			Rect r = new Rect(x, y, w, line);
			_rowRects[row] = r;
			bool focused = _focus == row;
			string prefix = focused ? "> " : "  ";
			GUIStyle style = focused ? _focusStyle : (dim ? _dimStyle : _bodyStyle);
			GUI.Label(r, prefix + text, style);
			y += line;
		}

		private string BotLine(int bot)
		{
			return Config.Bots[bot].Enabled ? Sessions[bot].ShortStatus() : "OFF";
		}

		private string CharacterLine(int bot)
		{
			string name = string.IsNullOrEmpty(Config.Bots[bot].Character) ? BotRoster.Auto : Config.Bots[bot].Character;
			string hint = Sessions[bot] != null ? Sessions[bot].OccupiedHint : null;
			if (!string.IsNullOrEmpty(hint) && hint.IndexOf("taken", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return name + "  (" + hint + ")";
			}
			if (!string.IsNullOrEmpty(hint) && hint.IndexOf("locked", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return name + "  (" + hint + ")";
			}
			return name;
		}

		private string ColorLine(int bot)
		{
			int c = Math.Max(1, Config.Bots[bot].Color);
			int max = BotRoster.PaletteCountFor(Config.Bots[bot].Character);
			if (Sessions != null && Sessions[bot] != null && Sessions[bot].GameColor > max)
			{
				max = Sessions[bot].GameColor;
			}
			string text = c.ToString() + " / " + max;
			string hint = Sessions[bot] != null ? Sessions[bot].OccupiedHint : null;
			if (!string.IsNullOrEmpty(hint) && hint.IndexOf("color", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return text + "  (" + hint + ")";
			}
			return text;
		}

		private string GameLine(int bot)
		{
			BotSession s = Sessions[bot];
			if (s == null || string.IsNullOrEmpty(s.GameCharacter))
			{
				return "Game: —";
			}
			string color = s.GameColor > 0 ? s.GameColor.ToString() : "?";
			string line = "Game: on " + s.GameCharacter + ", color " + color;
			if (!string.IsNullOrEmpty(s.LiveAction))
			{
				line += " — " + s.LiveAction;
			}
			return line;
		}

		private string SlotsLine()
		{
			string p2 = Config.Bots[0].Enabled ? "bot" : "off";
			string p3 = Config.Bots[1].Enabled ? "bot" : "off";
			string p4 = Config.Bots[2].Enabled ? "bot" : "off";
			return "P1 human  P2 " + p2 + "  P3 " + p3 + "  P4 " + p4;
		}

		private void HookInputEvents()
		{
			try
			{
				if (!Singleton<InputManager>.HasInstance())
				{
					return;
				}
				InputManager input = Singleton<InputManager>.instance;
				if (input == null)
				{
					return;
				}
				if (_eventsHooked && _hookedInput == input)
				{
					return;
				}
				UnhookInputEvents();
				input.OnLocalPlayerAdded += OnLocalPlayerAdded;
				input.OnLocalPlayerRemoved += OnLocalPlayerRemoved;
				_hookedInput = input;
				_eventsHooked = true;
				BotLog.Info("Subscribed to InputManager.OnLocalPlayerAdded / OnLocalPlayerRemoved");
			}
			catch
			{
			}
		}

		private void UnhookInputEvents()
		{
			if (!_eventsHooked)
			{
				return;
			}
			try
			{
				if (_hookedInput != null)
				{
					_hookedInput.OnLocalPlayerAdded -= OnLocalPlayerAdded;
					_hookedInput.OnLocalPlayerRemoved -= OnLocalPlayerRemoved;
				}
			}
			catch
			{
			}
			_hookedInput = null;
			_eventsHooked = false;
		}

		private static void OnLocalPlayerAdded(int playerID)
		{
			BotLog.Info("OnLocalPlayerAdded playerID=" + playerID + " (P" + (playerID + 1) + ")");
		}

		private static void OnLocalPlayerRemoved(int playerID)
		{
			BotLog.Info("OnLocalPlayerRemoved playerID=" + playerID + " (P" + (playerID + 1) + ")");
		}

		public static bool IsBotActive
		{
			get
			{
				if (Instance == null || Instance.Sessions == null)
				{
					return false;
				}
				for (int i = 0; i < Instance.Sessions.Length; i++)
				{
					if (Instance.Sessions[i] != null && Instance.Sessions[i].IsEnabled)
					{
						return true;
					}
				}
				return false;
			}
		}
	}
}
