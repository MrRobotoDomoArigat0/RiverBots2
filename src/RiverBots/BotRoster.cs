using System;
using Bolt;
using RCG;
using RCG.ResourceMaps;
using RCG.Rollback;
using RCG.Rollback.Components;
using Tools.BinaryRollback;
using UnityEngine;

namespace RiverBots
{
	internal static class BotRoster
	{
		public static readonly string[] Names =
		{
			"Misako", "Kyoko", "Kunio", "Riki", "Provie", "Marian", "Jimmy", "Billy"
		};

		public const string Auto = "Auto";

		public static string NameOf(PlayerCharacter character)
		{
			int i = (int)character;
			if (i >= 0 && i < Names.Length)
			{
				return Names[i];
			}
			return character.ToString();
		}

		public static bool TryParse(string text, out PlayerCharacter character, out bool auto)
		{
			character = PlayerCharacter.Misako;
			auto = false;
			if (string.IsNullOrEmpty(text) || text.Equals(Auto, StringComparison.OrdinalIgnoreCase)
			    || text.Equals("Any", StringComparison.OrdinalIgnoreCase))
			{
				auto = true;
				return true;
			}
			for (int i = 0; i < Names.Length; i++)
			{
				if (Names[i].Equals(text, StringComparison.OrdinalIgnoreCase))
				{
					character = (PlayerCharacter)i;
					return true;
				}
			}
			return false;
		}

		public static string CycleCharacter(string current, int dir)
		{
			// Auto, then the eight names, wrapping.
			if (dir == 0)
			{
				dir = 1;
			}
			int idx;
			if (string.IsNullOrEmpty(current) || current.Equals(Auto, StringComparison.OrdinalIgnoreCase))
			{
				idx = 0;
			}
			else
			{
				idx = -1;
				for (int i = 0; i < Names.Length; i++)
				{
					if (Names[i].Equals(current, StringComparison.OrdinalIgnoreCase))
					{
						idx = i + 1;
						break;
					}
				}
				if (idx < 0)
				{
					idx = 0;
				}
			}
			// idx 0 = Auto, 1..8 = names
			int count = Names.Length + 1;
			int next = ((idx + dir) % count + count) % count;
			return next == 0 ? Auto : Names[next - 1];
		}

		public static int CycleColor(int current, int dir, int paletteCount)
		{
			if (paletteCount < 1)
			{
				paletteCount = 2;
			}
			if (current < 1)
			{
				current = 1;
			}
			if (current > paletteCount)
			{
				current = paletteCount;
			}
			if (dir == 0)
			{
				return current;
			}
			int i = ((current - 1 + dir) % paletteCount + paletteCount) % paletteCount;
			return i + 1;
		}

		/// <summary>
		/// Occupied if another player (human or bot) is already sitting on this
		/// character, including unready lobby cursors. Used so Auto picks and
		/// confirms do not collide before the game marks someone ready.
		/// </summary>
		public static bool IsOccupied(SimulationIteration iter, PlayerCharacter character, int selfLocalId, out string holder)
		{
			holder = null;
			if (iter == null)
			{
				return false;
			}
			iter.GetEntities(out IRestrictedList<PlayerControllerEntity> list);
			if (list == null)
			{
				return false;
			}
			for (int i = 0; i < list.RestrictedCount; i++)
			{
				PlayerControllerEntity c = list[i];
				if (c == null || c.LocalID == selfLocalId)
				{
					continue;
				}
				IPlayerControlled pawn = c.Player(iter);
				if (pawn is LobbyEntity lobby)
				{
					if (lobby.SelectedCharacter == character)
					{
						holder = "P" + (c.LocalID + 1);
						return true;
					}
				}
				else if (pawn is PlayerEntity pe)
				{
					if (pe.PlayerCharacter == character)
					{
						holder = "P" + (c.LocalID + 1);
						return true;
					}
				}
			}
			return false;
		}

		public const int DefaultPaletteCount = 4;
		public const int MaxPaletteCount = 8;

		public static int PaletteCountFor(string characterName)
		{
			PlayerCharacter ch;
			bool auto;
			if (TryParse(characterName, out ch, out auto) && !auto)
			{
				return PaletteCount(ch);
			}
			return DefaultPaletteCount;
		}

		public static int PaletteCount(PlayerCharacter character)
		{
			try
			{
				CharacterDescription desc = DescriptionFor(character);
				if (desc != null && desc.m_defaultPalettes != null && desc.m_defaultPalettes.Count > 0)
				{
					return ClampPaletteCount(desc.m_defaultPalettes.Count);
				}
			}
			catch
			{
			}
			return DefaultPaletteCount;
		}

		public static int PaletteCount(LobbyEntity lobby)
		{
			try
			{
				if (lobby != null && lobby.SelectedDescription != null
				    && lobby.SelectedDescription.m_defaultPalettes != null
				    && lobby.SelectedDescription.m_defaultPalettes.Count > 0)
				{
					return ClampPaletteCount(lobby.SelectedDescription.m_defaultPalettes.Count);
				}
				if (lobby != null)
				{
					return PaletteCount(lobby.SelectedCharacter);
				}
			}
			catch
			{
			}
			return DefaultPaletteCount;
		}

		public static CharacterDescription DescriptionFor(PlayerCharacter character)
		{
			try
			{
				if (DatabaseMap.Instance == null)
				{
					return null;
				}
				CharacterDescriptionMap map = DatabaseMap.Instance.GetNow<CharacterDescriptionMap>(DatabaseType.CharacterDescriptionMap);
				if (map == null)
				{
					return null;
				}
				return map.GetNow<CharacterDescription>(PlayerCharacterRefs.DescriptionHashes[character]);
			}
			catch
			{
				return null;
			}
		}

		private static int ClampPaletteCount(int count)
		{
			if (count < 1)
			{
				return DefaultPaletteCount;
			}
			if (count > MaxPaletteCount)
			{
				return MaxPaletteCount;
			}
			return count;
		}

		public static string WhereLabel()
		{
			try
			{
				if (!BoltNetwork.IsRunning)
				{
					return "menu";
				}
				SimulationIteration iter = BoltLinker.OpenCurrentFrame();
				if (iter == null)
				{
					return "menu";
				}
				iter.GetEntities(out IRestrictedList<PlayerControllerEntity> list);
				if (list == null)
				{
					return "menu";
				}
				bool lobby = false;
				bool ingame = false;
				for (int i = 0; i < list.RestrictedCount; i++)
				{
					if (list[i] == null)
					{
						continue;
					}
					IPlayerControlled pawn = list[i].Player(iter);
					if (pawn is LobbyEntity)
					{
						lobby = true;
					}
					else if (pawn is PlayerEntity)
					{
						ingame = true;
					}
				}
				if (lobby)
				{
					return "character select";
				}
				if (ingame)
				{
					return "in game";
				}
			}
			catch
			{
			}
			return "menu";
		}

		public static bool TryGetSlotView(SimulationIteration iter, int localId, out string character, out int color1, out bool ready, out bool playing)
		{
			character = null;
			color1 = 0;
			ready = false;
			playing = false;
			if (iter == null)
			{
				return false;
			}
			iter.GetEntities(out IRestrictedList<PlayerControllerEntity> list);
			if (list == null)
			{
				return false;
			}
			for (int i = 0; i < list.RestrictedCount; i++)
			{
				PlayerControllerEntity c = list[i];
				if (c == null || c.LocalID != localId)
				{
					continue;
				}
				IPlayerControlled pawn = c.Player(iter);
				if (pawn is LobbyEntity lobby)
				{
					character = NameOf(lobby.SelectedCharacter);
					color1 = lobby.SelectedPalette + 1;
					ready = lobby.m_ready;
					return true;
				}
				if (pawn is PlayerEntity pe)
				{
					character = NameOf(pe.PlayerCharacter);
					try
					{
						color1 = pe.RenderVariation + 1;
					}
					catch
					{
						color1 = 0;
					}
					playing = true;
					ready = true;
					return true;
				}
				return false;
			}
			return false;
		}

		public static SimulationIteration TryOpenFrame()
		{
			try
			{
				if (!BoltNetwork.IsRunning)
				{
					return null;
				}
				return BoltLinker.OpenCurrentFrame();
			}
			catch
			{
				return null;
			}
		}
	}

	internal struct BotSlotConfig
	{
		public bool Enabled;
		public string Character;
		public int Color;

		public static BotSlotConfig Default()
		{
			return new BotSlotConfig { Enabled = false, Character = BotRoster.Auto, Color = 1 };
		}
	}
}
