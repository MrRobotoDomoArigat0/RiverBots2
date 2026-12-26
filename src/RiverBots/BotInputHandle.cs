using System.Collections.Generic;
using RCG.UI;

namespace RiverBots
{
	/// <summary>
	/// Virtual pad that implements the game's unused IHandleInput hook.
	/// Does not wrap a Rewired Player or physical controller.
	/// </summary>
	public class BotInputHandle : IHandleInput
	{
		public const int DefaultControllerId = 9001;
		public const int DefaultPlayerId = 1; // P2

		private readonly List<PlayerInput> _press = new List<PlayerInput>();
		private readonly List<PlayerInput> _holds = new List<PlayerInput>();
		private readonly List<PlayerInput> _doublePress = new List<PlayerInput>();
		private readonly List<PlayerInput> _doubleHolds = new List<PlayerInput>();
		private readonly object _gate = new object();

		public int PlayerID { get; set; }
		public int ControllerID { get; set; }
		public bool Active { get; set; }

		/// <summary>When false, InputManager will not auto-activate this handle.</summary>
		public bool WantActive { get; set; }

		public BotInputHandle(int playerId, int controllerId)
		{
			PlayerID = playerId;
			ControllerID = controllerId;
			Active = false;
			WantActive = false;
		}

		public bool CheckActivate()
		{
			return WantActive;
		}

		public void QueuePress(PlayerInput input)
		{
			lock (_gate)
			{
				if (!_press.Contains(input))
				{
					_press.Add(input);
				}
			}
		}

		public void SetHold(PlayerInput input, bool down)
		{
			lock (_gate)
			{
				if (down)
				{
					if (!_holds.Contains(input))
					{
						_holds.Add(input);
					}
				}
				else
				{
					_holds.Remove(input);
				}
			}
		}

		public void QueueDoublePress(PlayerInput input)
		{
			lock (_gate)
			{
				if (!_doublePress.Contains(input))
				{
					_doublePress.Add(input);
				}
				if (!_doubleHolds.Contains(input))
				{
					_doubleHolds.Add(input);
				}
			}
		}

		public void SetDoubleHold(PlayerInput input, bool down)
		{
			lock (_gate)
			{
				if (down)
				{
					if (!_doubleHolds.Contains(input))
					{
						_doubleHolds.Add(input);
					}
				}
				else
				{
					_doubleHolds.Remove(input);
				}
			}
		}

		public void ClearHolds()
		{
			lock (_gate)
			{
				_holds.Clear();
				_doubleHolds.Clear();
			}
		}

		public void UpdateInput(int category, InputManager manager)
		{
			if (manager == null)
			{
				return;
			}

			PlayerInput[] presses;
			PlayerInput[] holds;
			PlayerInput[] doubles;
			PlayerInput[] doubleHolds;
			lock (_gate)
			{
				presses = _press.ToArray();
				_press.Clear();
				holds = _holds.ToArray();
				doubles = _doublePress.ToArray();
				_doublePress.Clear();
				doubleHolds = _doubleHolds.ToArray();
			}

			for (int i = 0; i < presses.Length; i++)
			{
				manager.ButtonDown(PlayerID, presses[i]);
			}
			for (int i = 0; i < holds.Length; i++)
			{
				manager.ButtonHold(PlayerID, holds[i]);
			}
			for (int i = 0; i < doubles.Length; i++)
			{
				manager.DoublePress(PlayerID, doubles[i]);
			}
			for (int i = 0; i < doubleHolds.Length; i++)
			{
				manager.DoublePressHold(PlayerID, doubleHolds[i]);
			}
		}
	}
}
