using System;
using RCG.Rollback;
using RCG.UI;
using RCG.Rollback.Components;
using RCG.UI.Screens;
using Tools.BinaryRollback;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RiverBots
{
	/// <summary>
	/// 0.34.0 debug: map level list for the F7 menu. Lists every node on the phone world map
	/// (read from the UI_Navigation prefab in resources.assets, 8 world tabs, 169 nodes) and loads
	/// the chosen one with the game's own debug TeleportEvent, the same event the game's
	/// debug teleport menu sends. TeleportEvent does not add the destination to the visited
	/// areas or visited worlds, so unvisited nodes stay hidden/grey on the map.
	/// It never unlocks anything and never writes visited lists itself.
	/// </summary>
	internal static class MapDebugTravel
	{
		internal static readonly string[] WorldNames = { "School", "Crosstown", "Uptown", "Downtown", "Flatirons", "Ocean Heights", "Technos", "Sanwakai Tower" };

		// Node object names on the world map, grouped by world tab, sorted by name.
		internal static readonly string[][] Nodes =
		{
			// World 1 School (20 map nodes)
			new string[] { "World_1_1stFloorA", "World_1_1stFloorB", "World_1_2ndFloor_PrisonCells", "World_1_2ndFloor_Solitary", "World_1_3rdFloor", "World_1_Auditorium", "World_1_BoilerRoom", "World_1_Cafeteria", "World_1_CheckpointScreening", "World_1_Detention", "World_1_Fighting101", "World_1_GymBasketball", "World_1_HiddenVent", "World_1_LockerRoom", "World_1_PrincipalsOffice", "World_1_Propaganda", "World_1_RestRoom", "World_1_Rooftop", "World_1_SecretAreaSchool", "World_1_TeachersLounge" },
			// World 2 Crosstown (30 map nodes)
			new string[] { "World_2_Alleyway", "World_2_BankExterior", "World_2_BankInterior", "World_2_BeanBallCourt", "World_2_CapitalAveBridge", "World_2_CapitalAveV2", "World_2_FlowerField", "World_2_FoodCourt", "World_2_FrontGate", "World_2_Hallway", "World_2_KyokosBalcony", "World_2_KyokosHouse", "World_2_KyokosRoom", "World_2_MallEntrance", "World_2_MallExit", "World_2_MallLobby", "World_2_MallRear", "World_2_MallSecondFloor", "World_2_MerryGoRound", "World_2_MovieTheater", "World_2_NorthRavineLane", "World_2_ParkingGarage", "World_2_RiversideRestArea", "World_2_SecretArea", "World_2_SportsStore", "World_2_StoreEntrances", "World_2_TrainingGym", "World_2_WWLeft", "World_2_WWRight", "World_2_WindingWay" },
			// World 3 Uptown (20 map nodes)
			new string[] { "World_3_AbandonedBookStore", "World_3_AlleyEntrance", "World_3_Arcade", "World_3_ArcadeDDR", "World_3_CatCafe", "World_3_Connector1", "World_3_Connector2", "World_3_Floor1", "World_3_Nightclub", "World_3_OutdoorCafe", "World_3_PawnShop", "World_3_Restroom", "World_3_RobotClub", "World_3_RobotClubEntrance", "World_3_SecretArea", "World_3_ShoppingAlley", "World_3_ShoppingEntrance", "World_3_ShoppingFashion", "World_3_ShoppingToys", "World_3_ShoppingVideoGames" },
			// World 4 Downtown (23 map nodes)
			new string[] { "World_4_AbandonedMotel", "World_4_AbobosApartment", "World_4_BackAlley", "World_4_Basketball", "World_4_CityStreets1", "World_4_CoffeeShopBar", "World_4_DLCTrainingGym", "World_4_FarmersMarket", "World_4_JunkCity", "World_4_JunkYard", "World_4_LoopingSlumsFloor1", "World_4_LoopingSlumsFloor2", "World_4_LoopingSlumsFloor3", "World_4_MadMaxStreets", "World_4_Park", "World_4_SecretArea", "World_4_Skidrow", "World_4_SubwayPlatform", "World_4_SubwayTerminal", "World_4_SubwayTunnel", "World_4_TransitStation", "World_4_Tunnel", "World_4_TunnelAlleytoMax" },
			// World 5 Flatirons (19 map nodes)
			new string[] { "World_5_AbandonedTrainyard", "World_5_AmusementPark", "World_5_BathHouse", "World_5_BlairesTreeDomainINT", "World_5_BlairesTreeEXT", "World_5_FerrisWheel", "World_5_FoggyField", "World_5_Forest", "World_5_ForestWaterfall", "World_5_Graveyard", "World_5_LionsCage", "World_5_OvergrownTemple", "World_5_OvergrownZoo", "World_5_RundownCabin", "World_5_SecretArea", "World_5_SkeletonMarket", "World_5_WitchyWoods", "World_5_WitchyWoodsENT", "World_5_WitchyWoodsEXIT" },
			// World 6 Ocean Heights (22 map nodes)
			new string[] { "World_6_Aquarium", "World_6_Beach", "World_6_BeachHomes", "World_6_BeachStorefront", "World_6_BeachVolleyball", "World_6_BuffBeach", "World_6_FishMarket", "World_6_FreewayToBeach", "World_6_Funhouse", "World_6_MermaidsTail", "World_6_ParadeStreet", "World_6_PiersBoats", "World_6_PrimosDining", "World_6_PrimosKitchen", "World_6_PrimosLobby", "World_6_PrimosStudio", "World_6_PublicPark", "World_6_Restroom", "World_6_SandCastle", "World_6_SecretAreaOceanHeights", "World_6_Shipyard", "World_6_ThemePark" },
			// World 7 Technos (19 map nodes)
			new string[] { "World_7_AirVent1", "World_7_AirVent2", "World_7_AirVent3", "World_7_Atrium", "World_7_Biosphere", "World_7_Campus", "World_7_Cubicles", "World_7_Elevator_Spaceneedle", "World_7_Gate", "World_7_InsideMainframe", "World_7_Lobby", "World_7_MechArea", "World_7_Museum", "World_7_RecRoom", "World_7_RoboticsWarehouse", "World_7_SecretArea", "World_7_SkyNeedle", "World_7_StorageCloset", "World_7_VRRoom" },
			// World 8 Sanwakai Tower (16 map nodes)
			new string[] { "World_8_Balcony", "World_8_Casino", "World_8_Floor8", "World_8_Lobby", "World_8_MagitechHub", "World_8_MagitechLobby", "World_8_RotatingSushiBar", "World_8_SabuLair", "World_8_SecretArea", "World_8_SecretElevatorLift", "World_8_TowerEntrance", "World_8_UndergroundFood", "World_8_UndergroundMagic", "World_8_UndergroundTech", "World_8_YakuzaInterrogationRoom", "World_8_YakuzaTraining" },
		};

		internal static string LastMessage = "";

		/// <summary>Same as UnityEngine.Animator.StringToHash (CRC-32 of the UTF-8 bytes), which the game uses for visited areas.</summary>
		internal static int SceneNameHash(string s)
		{
			uint crc = 0xFFFFFFFFu;
			byte[] bytes = System.Text.Encoding.UTF8.GetBytes(s);
			for (int i = 0; i < bytes.Length; i++)
			{
				crc ^= bytes[i];
				for (int k = 0; k < 8; k++)
				{
					crc = (crc & 1u) != 0u ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
				}
			}
			return unchecked((int)(crc ^ 0xFFFFFFFFu));
		}

		/// <summary>Scene actually loaded for a map node. Only Witchy Woods differs: the node is not a scene.</summary>
		internal static string SceneForNode(string node)
		{
			if (string.Equals(node, "World_5_WitchyWoods", StringComparison.Ordinal))
			{
				return "World_5_WitchyWoods1";
			}
			return node;
		}

		internal static string ShortName(string node)
		{
			if (string.IsNullOrEmpty(node))
			{
				return "";
			}
			int us = node.IndexOf('_', 6);
			string s = us > 0 && us + 1 < node.Length ? node.Substring(us + 1) : node;
			if (string.Equals(node, "World_5_WitchyWoods", StringComparison.Ordinal))
			{
				s += " (loads WitchyWoods1)";
			}
			return s;
		}

		internal static bool IsVisited(string node)
		{
			try
			{
				if (!BoltNetwork.IsRunning)
				{
					return false;
				}
				SimulationIteration iter = BoltLinker.OpenCurrentFrame();
				ServerStateEntity sse = iter != null ? ServerStateEntity.Singleton(iter) : null;
				if (sse == null || sse.VisitededAreas == null)
				{
					return false;
				}
				if (string.Equals(node, "World_5_WitchyWoods", StringComparison.Ordinal))
				{
					for (int i = 1; i < 9; i++)
					{
						if (sse.VisitededAreas.Contains(SceneNameHash("World_5_WitchyWoods" + i)))
						{
							return true;
						}
					}
				}
				return sse.VisitededAreas.Contains(SceneNameHash(node));
			}
			catch
			{
				return false;
			}
		}

		internal static bool IsHere(string node)
		{
			try
			{
				string cur = SceneManager.GetActiveScene().name;
				if (string.Equals(node, "World_5_WitchyWoods", StringComparison.Ordinal))
				{
					return cur.Contains("WitchyWoods") && !cur.EndsWith("ENT", StringComparison.Ordinal) && !cur.EndsWith("EXIT", StringComparison.Ordinal);
				}
				return string.Equals(cur, node, StringComparison.Ordinal);
			}
			catch
			{
				return false;
			}
		}

		/// <summary>Returns true if the teleport event was sent.</summary>
		internal static bool Load(string node)
		{
			try
			{
				if (!BoltNetwork.IsRunning || !BoltNetwork.IsSinglePlayer || !BoltNetwork.IsServer)
				{
					LastMessage = "Only in local single-player gameplay";
					BotLog.Warn("map_debug refused " + node + ": not local single-player");
					return false;
				}
				if (BoltLinker.Instance == null || RCGRollback.MainSimulation == null)
				{
					LastMessage = "Simulation not ready";
					return false;
				}
				if (Singleton<ScreenManager>.HasInstance())
				{
					ScreenManager sm = Singleton<ScreenManager>.instance;
					if (sm.Find<UI_Loading>() != null || sm.Find<UI_Iris>() != null)
					{
						LastMessage = "Loading screen active, try again";
						return false;
					}
					if (sm.Find<UI_Lobby>() != null || sm.Find<UI_Title>() != null || sm.Find<UI_MainMenu>() != null)
					{
						LastMessage = "Not in gameplay";
						return false;
					}
				}
				SimulationIteration iter = BoltLinker.OpenCurrentFrame();
				if (iter == null || ServerStateEntity.Singleton(iter) == null)
				{
					LastMessage = "No active simulation";
					return false;
				}
				if (iter.GetFirst<LoadingScreenEntity>() != null || iter.GetFirst<SceneChangeEntity>() != null)
				{
					LastMessage = "Room transition active, try again";
					return false;
				}
				string scene = SceneForNode(node);
				string current = SceneManager.GetActiveScene().name;
				if (string.Equals(current, scene, StringComparison.Ordinal))
				{
					LastMessage = "Already in " + scene;
					return false;
				}
				int index = BoltLinker.GetSceneIndex(scene);
				if (index < 0 || index >= SceneManager.sceneCountInBuildSettings)
				{
					LastMessage = "Scene not in build: " + scene;
					BotLog.Warn("map_debug refused " + node + ": scene " + scene + " not in build");
					return false;
				}
				bool visitedBefore = IsVisited(node);
				BoltLinker.AddEvent(new TeleportEvent { index = index });
				LastMessage = "Loading " + scene + "...";
				BotLog.Info("map_debug load node=" + node + " scene=" + scene + " buildIndex=" + index + " from=" + current + " visitedBefore=" + visitedBefore);
				return true;
			}
			catch (Exception ex)
			{
				LastMessage = "Load failed: " + ex.Message;
				BotLog.Error("map_debug load error: " + ex);
				return false;
			}
		}
	}
}
