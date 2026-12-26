using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RiverBots
{
	/// <summary>
	/// Folder + retention for the training logs (RiverBots\logs). Everything is local files only.
	/// Files are named bots-/player-/summary-yyyyMMdd-HHmmss.*; the newest N sessions are kept.
	/// </summary>
	internal static class LogStore
	{
		private const long TotalCapBytes = 300L * 1024L * 1024L;

		/// <summary>Parse "bots-20261119-043012.jsonl" style names. Returns the session id or null.</summary>
		internal static string ParseSessionId(string name)
		{
			string prefix = null;
			if (name.StartsWith("bots-", StringComparison.Ordinal)) prefix = "bots-";
			else if (name.StartsWith("player-", StringComparison.Ordinal)) prefix = "player-";
			else if (name.StartsWith("summary-", StringComparison.Ordinal)) prefix = "summary-";
			if (prefix == null)
			{
				return null;
			}
			int dot = name.IndexOf('.', prefix.Length);
			if (dot != prefix.Length + 15)
			{
				return null;
			}
			string ext = name.Substring(dot + 1);
			if (ext != "jsonl" && ext != "csv" && ext != "json")
			{
				return null;
			}
			string id = name.Substring(prefix.Length, 15);
			for (int i = 0; i < id.Length; i++)
			{
				bool ok = i == 8 ? id[i] == '-' : (id[i] >= '0' && id[i] <= '9');
				if (!ok)
				{
					return null;
				}
			}
			return id;
		}

		public static string Dir { get; private set; }
		public static string SessionId { get; private set; }

		public static void Init(string folder, int keepSessions)
		{
			SessionId = DateTime.Now.ToString("yyyyMMdd-HHmmss");
			try
			{
				Dir = Path.Combine(folder, "logs");
				Directory.CreateDirectory(Dir);
				Rotate(Math.Max(1, keepSessions));
			}
			catch (Exception ex)
			{
				BotLog.Warn("LogStore init failed: " + ex.Message);
			}
		}

		public static string PathFor(string prefix, string ext)
		{
			return Path.Combine(Dir ?? ".", prefix + "-" + SessionId + "." + ext);
		}

		/// <summary>Delete log sessions older than the newest (keep-1) existing ones (this session is the keep-th).</summary>
		public static void Rotate(int keep)
		{
			Dictionary<string, List<FileInfo>> groups = new Dictionary<string, List<FileInfo>>();
			DirectoryInfo di = new DirectoryInfo(Dir);
			FileInfo[] files = di.GetFiles();
			for (int i = 0; i < files.Length; i++)
			{
				string id = ParseSessionId(files[i].Name);
				if (id == null)
				{
					continue;
				}
				List<FileInfo> list;
				if (!groups.TryGetValue(id, out list))
				{
					list = new List<FileInfo>();
					groups[id] = list;
				}
				list.Add(files[i]);
			}
			List<string> ids = new List<string>(groups.Keys);
			ids.Sort(StringComparer.Ordinal);
			ids.Reverse(); // newest first
			int keepOld = Math.Max(0, keep - 1);
			int removed = 0;
			for (int i = keepOld; i < ids.Count; i++)
			{
				removed += DeleteGroup(groups[ids[i]]);
			}
			// Total size safety cap: drop oldest remaining sessions until under the cap.
			long total = 0;
			for (int i = 0; i < Math.Min(keepOld, ids.Count); i++)
			{
				List<FileInfo> g = groups[ids[i]];
				for (int j = 0; j < g.Count; j++)
				{
					g[j].Refresh();
					total += g[j].Exists ? g[j].Length : 0;
				}
			}
			int idx = Math.Min(keepOld, ids.Count) - 1;
			while (total > TotalCapBytes && idx >= 0)
			{
				List<FileInfo> g = groups[ids[idx]];
				for (int j = 0; j < g.Count; j++)
				{
					g[j].Refresh();
					if (g[j].Exists)
					{
						total -= g[j].Length;
					}
				}
				removed += DeleteGroup(g);
				idx--;
			}
			if (removed > 0)
			{
				BotLog.Info("Log rotation: removed " + removed + " old log file(s); keeping the newest " + keep + " session(s).");
			}
		}

		private static int DeleteGroup(List<FileInfo> g)
		{
			int n = 0;
			for (int j = 0; j < g.Count; j++)
			{
				try
				{
					g[j].Delete();
					n++;
				}
				catch
				{
				}
			}
			return n;
		}

		public static int CountSessionFiles()
		{
			try
			{
				return new DirectoryInfo(Dir).GetFiles().Length;
			}
			catch
			{
				return 0;
			}
		}
	}

	/// <summary>
	/// Buffered line writer with a hard size cap. Opens lazily on the first line, so sessions
	/// with nothing to log leave no empty files. All failures are swallowed (logging must never
	/// break the game).
	/// </summary>
	internal sealed class CappedWriter
	{
		private readonly string _path;
		private readonly string _header;
		private readonly long _cap;
		private readonly string _capLine;
		private StreamWriter _sw;
		private long _written;
		private bool _capped;
		private bool _failed;

		public long Lines { get; private set; }
		public bool Capped { get { return _capped; } }
		public string FilePath { get { return _path; } }

		public CappedWriter(string path, long capBytes, string header, string capLine)
		{
			_path = path;
			_cap = capBytes;
			_header = header;
			_capLine = capLine;
		}

		public void Write(string line)
		{
			if (_failed || _capped || line == null)
			{
				return;
			}
			try
			{
				if (_sw == null)
				{
					FileStream fs = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
					_sw = new StreamWriter(fs, new UTF8Encoding(false));
					_sw.NewLine = "\n";
					if (!string.IsNullOrEmpty(_header))
					{
						_sw.WriteLine(_header);
						_written += _header.Length + 1;
					}
				}
				long add = line.Length + 1;
				if (_written + add > _cap)
				{
					_capped = true;
					if (!string.IsNullOrEmpty(_capLine))
					{
						_sw.WriteLine(_capLine);
					}
					_sw.Flush();
					BotLog.Warn("Log file reached its size cap and stopped growing: " + _path);
					return;
				}
				_sw.WriteLine(line);
				_written += add;
				Lines++;
			}
			catch (Exception ex)
			{
				_failed = true;
				BotLog.Warn("Log write failed (" + _path + "): " + ex.Message);
			}
		}

		public void Flush()
		{
			if (_sw == null || _failed)
			{
				return;
			}
			try
			{
				_sw.Flush();
			}
			catch
			{
				_failed = true;
			}
		}

		public void Close()
		{
			if (_sw == null)
			{
				return;
			}
			try
			{
				_sw.Flush();
				_sw.Dispose();
			}
			catch
			{
			}
			_sw = null;
		}
	}
}
