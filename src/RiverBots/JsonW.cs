using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RiverBots
{
	/// <summary>Tiny JSON writer (no dependencies). Reusable: call Reset() between objects.</summary>
	internal sealed class JsonW
	{
		private readonly StringBuilder _sb = new StringBuilder(256);
		private readonly List<bool> _has = new List<bool>();
		private readonly List<char> _close = new List<char>();

		public void Reset()
		{
			_sb.Length = 0;
			_has.Clear();
			_close.Clear();
		}

		private void Sep()
		{
			int d = _has.Count - 1;
			if (d >= 0)
			{
				if (_has[d])
				{
					_sb.Append(',');
				}
				_has[d] = true;
			}
		}

		private void Key(string k)
		{
			Sep();
			Str(k);
			_sb.Append(':');
		}

		private void Str(string s)
		{
			_sb.Append('"');
			if (s != null)
			{
				for (int i = 0; i < s.Length; i++)
				{
					char c = s[i];
					switch (c)
					{
						case '"': _sb.Append("\\\""); break;
						case '\\': _sb.Append("\\\\"); break;
						case '\n': _sb.Append("\\n"); break;
						case '\r': _sb.Append("\\r"); break;
						case '\t': _sb.Append("\\t"); break;
						default:
							if (c < 32)
							{
								_sb.Append("\\u").Append(((int)c).ToString("x4"));
							}
							else
							{
								_sb.Append(c);
							}
							break;
					}
				}
			}
			_sb.Append('"');
		}

		/// <summary>Begin an object as a root value or an array element.</summary>
		public JsonW Begin()
		{
			Sep();
			_sb.Append('{');
			_has.Add(false);
			_close.Add('}');
			return this;
		}

		public JsonW Begin(string key)
		{
			Key(key);
			_sb.Append('{');
			_has.Add(false);
			_close.Add('}');
			return this;
		}

		public JsonW BeginArr(string key)
		{
			Key(key);
			_sb.Append('[');
			_has.Add(false);
			_close.Add(']');
			return this;
		}

		public JsonW End()
		{
			int d = _close.Count - 1;
			if (d >= 0)
			{
				_sb.Append(_close[d]);
				_close.RemoveAt(d);
				_has.RemoveAt(d);
			}
			return this;
		}

		public JsonW S(string key, string v)
		{
			Key(key);
			if (v == null)
			{
				_sb.Append("null");
			}
			else
			{
				Str(v);
			}
			return this;
		}

		public JsonW I(string key, long v)
		{
			Key(key);
			_sb.Append(v.ToString(CultureInfo.InvariantCulture));
			return this;
		}

		public JsonW N(string key, double v)
		{
			Key(key);
			if (double.IsNaN(v) || double.IsInfinity(v))
			{
				_sb.Append("null");
			}
			else
			{
				_sb.Append(v.ToString("0.###", CultureInfo.InvariantCulture));
			}
			return this;
		}

		public JsonW B(string key, bool v)
		{
			Key(key);
			_sb.Append(v ? "true" : "false");
			return this;
		}

		public JsonW Raw(string key, string rawJson)
		{
			Key(key);
			_sb.Append(rawJson);
			return this;
		}

		public JsonW ArrRaw(string rawJson)
		{
			Sep();
			_sb.Append(rawJson);
			return this;
		}

		public JsonW Dict(string key, Dictionary<string, float> d)
		{
			Begin(key);
			if (d != null)
			{
				foreach (KeyValuePair<string, float> kv in d)
				{
					N(kv.Key, kv.Value);
				}
			}
			return End();
		}

		public JsonW Dict(string key, Dictionary<string, int> d)
		{
			Begin(key);
			if (d != null)
			{
				foreach (KeyValuePair<string, int> kv in d)
				{
					I(kv.Key, kv.Value);
				}
			}
			return End();
		}

		public override string ToString()
		{
			return _sb.ToString();
		}
	}
}
