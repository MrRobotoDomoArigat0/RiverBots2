using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace RiverBots
{
	// P1 side of the telemetry: CSV rows and aggregates (see PlayerRecorder for the input side).
	internal static partial class Telemetry
	{
		internal const string PlayerHeader = "t,stage,kind,name,cls,val,hp,sp,gnd,x,y,z,face,state,anim,dirs,n_en,en,en_dist,en_dx,en_dz,en_state,en_hp,en_atk,note";

		internal static string P1Dirs = "";

		internal static float P1MaxSpecial
		{
			get { return _parts[0].MaxSpecial; }
		}

		private static void Csv(StringBuilder sb, string s)
		{
			if (string.IsNullOrEmpty(s))
			{
				return;
			}
			bool q = s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0;
			if (!q)
			{
				sb.Append(s);
				return;
			}
			sb.Append('"').Append(s.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ")).Append('"');
		}

		private static void CsvNum(StringBuilder sb, double v, string fmt)
		{
			if (double.IsNaN(v) || double.IsInfinity(v))
			{
				return;
			}
			sb.Append(v.ToString(fmt, CultureInfo.InvariantCulture));
		}

		/// <summary>Write one P1 row with the current context (position, health, nearest enemy).</summary>
		internal static void PRow(string kind, string name, string cls, double val, string note)
		{
			if (!PlayerActive || _playerW == null)
			{
				return;
			}
			Part p = _parts[0];
			StringBuilder sb = _csv;
			sb.Length = 0;
			CsvNum(sb, Now, "0.00"); sb.Append(',');
			Csv(sb, _sceneShort); sb.Append(',');
			Csv(sb, kind); sb.Append(',');
			Csv(sb, name); sb.Append(',');
			Csv(sb, cls); sb.Append(',');
			if (val != 0) CsvNum(sb, val, "0.###"); sb.Append(',');
			bool have = p.Pawn != null;
			if (have)
			{
				CsvNum(sb, Pct(p.Hp, p.Max), "0.00"); sb.Append(',');
				CsvNum(sb, Pct(p.Special, p.MaxSpecial), "0.00"); sb.Append(',');
				sb.Append(p.Pawn.IsGrounded ? '1' : '0').Append(',');
				CsvNum(sb, p.X, "0.00"); sb.Append(',');
				CsvNum(sb, p.Y, "0.00"); sb.Append(',');
				CsvNum(sb, p.Z, "0.00"); sb.Append(',');
				sb.Append(p.Pawn.FacingLeft ? "-1" : "1").Append(',');
				Csv(sb, p.State); sb.Append(',');
				Csv(sb, p.Anim); sb.Append(',');
				Csv(sb, P1Dirs); sb.Append(',');
			}
			else
			{
				sb.Append(",,,,,,,,,,");
			}
			if (have && _cHas)
			{
				sb.Append(_cN).Append(',');
				Csv(sb, _cCls); sb.Append(',');
				CsvNum(sb, _cDist, "0.00"); sb.Append(',');
				CsvNum(sb, _cDx, "0.00"); sb.Append(',');
				CsvNum(sb, _cDz, "0.00"); sb.Append(',');
				Csv(sb, _cState); sb.Append(',');
				CsvNum(sb, _cHp, "0.00"); sb.Append(',');
				sb.Append(_cAtk ? '1' : '0').Append(',');
			}
			else
			{
				sb.Append(have ? "0" : "").Append(",,,,,,,,");
			}
			Csv(sb, note);
			if (kind != "session" && kind != "cfg" && kind != "stage")
			{
				_plStage.Rows++;
			}
			_playerW.Write(sb.ToString());
		}

		internal static void P1Count(string group, string name)
		{
			if (group == "press")
			{
				StatUtil.Bump(_plStage.Presses, name, 1);
			}
			else
			{
				StatUtil.Bump(_plStage.Actions, name, 1);
				if (name == "block")
				{
					_plStage.BlocksTotal++;
					if (_cHas && _cAtk)
					{
						_plStage.BlocksVsAttacker++;
					}
				}
			}
		}

		internal static void AddP1StateTime(string state, float dt)
		{
			StatUtil.Bump(_plStage.StateSec, string.IsNullOrEmpty(state) ? "?" : state, dt);
		}

		internal static void P1HoldSample(int bit, float dur)
		{
			if (bit == (int)RCG.UI.PlayerInput.A)
			{
				PlayerCounters.AddSample(_plStage.JumpHold, dur);
			}
			else if (bit == (int)RCG.UI.PlayerInput.RBumper)
			{
				PlayerCounters.AddSample(_plStage.BlockHold, dur);
			}
		}

		/// <summary>Where was the nearest enemy when you started an attack-type action?</summary>
		internal static void P1ActionContext(string cls)
		{
			if (!_cHas)
			{
				return;
			}
			if (cls == "attack" || cls == "jump_attack" || cls == "grab" || cls == "special" || cls == "throw")
			{
				PlayerCounters.AddSample(_plStage.AtkDist, _cDist);
				PlayerCounters.AddSample(_plStage.AtkFront, _cDx);
				PlayerCounters.AddSample(_plStage.AtkLane, Mathf.Abs(_cDz));
			}
		}

		internal static void RecordCombo(int len, string seq, float dur)
		{
			if (!PlayerActive)
			{
				return;
			}
			_plStage.Combos++;
			_plStage.ComboLenSum += len;
			if (len > _plStage.ComboMax)
			{
				_plStage.ComboMax = len;
			}
			StatUtil.Bump(_plStage.ComboLens, len.ToString(CultureInfo.InvariantCulture), 1);
			if (_plStage.ComboSeqs.Count < 200 || _plStage.ComboSeqs.ContainsKey(seq))
			{
				StatUtil.Bump(_plStage.ComboSeqs, seq, 1);
			}
			PRow("combo", seq, "", len, "dur=" + dur.ToString("0.00", CultureInfo.InvariantCulture));
		}

		/// <summary>Low-rate P1 context row (1 Hz) while enemies are around, so spacing can be analysed.</summary>
		internal static void P1Snapshot(float now, string dirs)
		{
			if (now < _nextPlayerSnap)
			{
				return;
			}
			_nextPlayerSnap = now + 1f;
			if (_enemyAlive <= 0)
			{
				return;
			}
			PRow("snap", "", "", 0, "");
		}
	}
}
