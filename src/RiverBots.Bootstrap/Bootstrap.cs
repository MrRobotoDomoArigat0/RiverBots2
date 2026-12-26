using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;

namespace RiverBots
{
	/// <summary>
	/// Loaded by the native winhttp proxy as soon as Mono's root domain exists.
	/// This assembly references only the BCL so it can run before Unity modules are loaded.
	///
	/// Unity's embedded Mono often leaves Assembly.Location empty for assemblies
	/// opened with mono_domain_assembly_open, so the native loader passes the
	/// RiverBots folder path into Main(string).
	/// </summary>
	public static class Bootstrap
	{
		public const string Version = "0.5b";
		private const string PluginFile = "RiverBots.dll";

		private static readonly object Gate = new object();
		private static bool s_started;
		private static bool s_pollerStarted;
		private static string s_folder;

		// Keep delegates alive so the runtime cannot collect the handlers.
		private static ResolveEventHandler s_resolve;
		private static AssemblyLoadEventHandler s_load;

		public static void Main()
		{
			Main(null);
		}

		public static void Main(string folder)
		{
			try
			{
				s_folder = ResolveFolder(folder);
				WriteSentinel();
				Log("==== Bootstrap.Main " + Version + " ====");
				Log("Thread=" + Thread.CurrentThread.ManagedThreadId
				    + " Location=" + Quote(SafeLocation())
				    + " CodeBase=" + Quote(SafeCodeBase())
				    + " FolderArg=" + Quote(folder)
				    + " Folder=" + Quote(s_folder));
				if (string.IsNullOrEmpty(s_folder) || !Directory.Exists(s_folder))
				{
					Log("ERROR: could not resolve the RiverBots folder; will still poll and retry");
				}

				s_resolve = OnResolve;
				s_load = OnAssemblyLoad;
				AppDomain.CurrentDomain.AssemblyResolve += s_resolve;
				AppDomain.CurrentDomain.AssemblyLoad += s_load;
				Log("Registered AssemblyResolve and AssemblyLoad.");

				TryStart("main");
				StartPoller();
				Log("Bootstrap.Main setup finished");
			}
			catch (Exception ex)
			{
				Log("Bootstrap.Main failed: " + ex);
			}
		}

		private static string ResolveFolder(string folder)
		{
			if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
			{
				return Path.GetFullPath(folder);
			}

			string loc = SafeLocation();
			if (!string.IsNullOrEmpty(loc))
			{
				string dir = Path.GetDirectoryName(loc);
				if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
				{
					return Path.GetFullPath(dir);
				}
			}

			string fromCodeBase = DirFromCodeBase(SafeCodeBase());
			if (!string.IsNullOrEmpty(fromCodeBase) && Directory.Exists(fromCodeBase))
			{
				return Path.GetFullPath(fromCodeBase);
			}

			try
			{
				string exe = Process.GetCurrentProcess().MainModule.FileName;
				if (!string.IsNullOrEmpty(exe))
				{
					string candidate = Path.Combine(Path.GetDirectoryName(exe), "RiverBots");
					if (Directory.Exists(candidate))
					{
						return Path.GetFullPath(candidate);
					}
				}
			}
			catch
			{
			}

			try
			{
				string baseDir = AppDomain.CurrentDomain.BaseDirectory;
				if (!string.IsNullOrEmpty(baseDir))
				{
					string c1 = Path.Combine(baseDir, "RiverBots");
					if (Directory.Exists(c1))
					{
						return Path.GetFullPath(c1);
					}
					string parent = Path.GetDirectoryName(baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
					if (!string.IsNullOrEmpty(parent))
					{
						string c2 = Path.Combine(parent, "RiverBots");
						if (Directory.Exists(c2))
						{
							return Path.GetFullPath(c2);
						}
					}
				}
			}
			catch
			{
			}

			try
			{
				string c3 = Path.Combine(Environment.CurrentDirectory, "RiverBots");
				if (Directory.Exists(c3))
				{
					return Path.GetFullPath(c3);
				}
			}
			catch
			{
			}

			return folder;
		}

		private static string SafeLocation()
		{
			try
			{
				return Assembly.GetExecutingAssembly().Location;
			}
			catch (Exception ex)
			{
				return "<Location threw: " + ex.GetType().Name + ">";
			}
		}

		private static string SafeCodeBase()
		{
			try
			{
				return Assembly.GetExecutingAssembly().CodeBase;
			}
			catch (Exception ex)
			{
				return "<CodeBase threw: " + ex.GetType().Name + ">";
			}
		}

		private static string DirFromCodeBase(string codeBase)
		{
			if (string.IsNullOrEmpty(codeBase))
			{
				return null;
			}
			try
			{
				Uri uri = new Uri(codeBase);
				if (uri.IsFile)
				{
					return Path.GetDirectoryName(uri.LocalPath);
				}
			}
			catch
			{
			}
			return null;
		}

		private static string Quote(string s)
		{
			return s == null ? "<null>" : "\"" + s + "\"";
		}

		private static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs args)
		{
			try
			{
				string name = args.LoadedAssembly.GetName().Name;
				if (name == "UnityEngine.CoreModule" || name == "UnityEngine" || name == "UnityEngine.SharedInternalsModule")
				{
					Log("AssemblyLoad: " + name);
					TryStart("assembly-load " + name);
				}
			}
			catch (Exception ex)
			{
				Log("OnAssemblyLoad failed: " + ex);
			}
		}

		private static Assembly OnResolve(object sender, ResolveEventArgs args)
		{
			try
			{
				if (string.IsNullOrEmpty(s_folder))
				{
					return null;
				}
				string simple = new AssemblyName(args.Name).Name;
				if (string.IsNullOrEmpty(simple) || simple.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
				{
					return null;
				}
				string candidate = Path.GetFullPath(Path.Combine(s_folder, simple + ".dll"));
				string root = Path.GetFullPath(s_folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
				              + Path.DirectorySeparatorChar;
				if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
				{
					return null;
				}
				if (File.Exists(candidate))
				{
					Log("AssemblyResolve loading " + candidate);
					return Assembly.LoadFrom(candidate);
				}
			}
			catch (Exception ex)
			{
				Log("AssemblyResolve failed: " + ex);
			}
			return null;
		}

		private static bool UnityIsReady()
		{
			try
			{
				Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();
				for (int i = 0; i < all.Length; i++)
				{
					string name = all[i].GetName().Name;
					if (name == "UnityEngine.CoreModule" || name == "UnityEngine")
					{
						return true;
					}
				}
			}
			catch
			{
			}
			return false;
		}

		private static void LogAssemblies()
		{
			try
			{
				Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();
				Log("Loaded assembly count=" + all.Length);
				for (int i = 0; i < all.Length; i++)
				{
					string name = all[i].GetName().Name;
					if (name.IndexOf("Unity", StringComparison.OrdinalIgnoreCase) >= 0
					    || name.IndexOf("RiverBots", StringComparison.OrdinalIgnoreCase) >= 0)
					{
						Log("  assembly[" + i + "]=" + name);
					}
				}
			}
			catch (Exception ex)
			{
				Log("LogAssemblies failed: " + ex);
			}
		}

		private static void StartPoller()
		{
			if (s_pollerStarted)
			{
				return;
			}
			s_pollerStarted = true;
			Thread poller = new Thread(PollForUnity)
			{
				IsBackground = true,
				Name = "RiverBots-Bootstrap-Poll"
			};
			poller.Start();
		}

		private static void PollForUnity()
		{
			try
			{
				Log("Poller thread started, id=" + Thread.CurrentThread.ManagedThreadId);
				for (int i = 0; i < 1200 && !s_started; i++) // ~2 minutes at 100ms
				{
					if (UnityIsReady())
					{
						TryStart("poller");
						if (s_started)
						{
							return;
						}
					}
					Thread.Sleep(100);
				}
				if (!s_started)
				{
					Log("Poller gave up waiting for UnityEngine.CoreModule");
					LogAssemblies();
				}
			}
			catch (Exception ex)
			{
				Log("Poller failed: " + ex);
			}
		}

		private static void TryStart(string reason)
		{
			lock (Gate)
			{
				if (s_started)
				{
					return;
				}
				if (!UnityIsReady())
				{
					Log("Unity not ready yet (" + reason + ")");
					return;
				}
				s_started = true;
			}

			try
			{
				Log("Starting plugin (" + reason + ") on thread " + Thread.CurrentThread.ManagedThreadId);
				if (string.IsNullOrEmpty(s_folder) || !Directory.Exists(s_folder))
				{
					Log("ERROR: RiverBots folder is not usable: " + Quote(s_folder));
					lock (Gate) { s_started = false; }
					return;
				}
				string path = Path.GetFullPath(Path.Combine(s_folder, PluginFile));
				string root = Path.GetFullPath(s_folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
				              + Path.DirectorySeparatorChar;
				if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
				{
					Log("ERROR: RiverBots.dll not found in the RiverBots folder: " + path);
					lock (Gate) { s_started = false; }
					return;
				}
				Log("LoadFrom " + path);
				Assembly plugin = Assembly.LoadFrom(path);
				Type loader = plugin.GetType("RiverBots.Loader", false);
				if (loader == null)
				{
					Log("ERROR: RiverBots.Loader type not found");
					return;
				}
				MethodInfo init1 = null, init0 = null, schedule = null, main = null;
				MethodInfo[] methods = loader.GetMethods(BindingFlags.Public | BindingFlags.Static);
				for (int i = 0; i < methods.Length; i++)
				{
					MethodInfo m = methods[i];
					ParameterInfo[] ps = m.GetParameters();
					if (m.Name == "Init" && ps.Length == 1 && ps[0].ParameterType == typeof(string))
						init1 = m;
					else if (m.Name == "Init" && ps.Length == 0)
						init0 = m;
					else if (m.Name == "Schedule" && ps.Length == 0)
						schedule = m;
					else if (m.Name == "Main" && ps.Length == 0)
						main = m;
				}
				if (init1 != null)
				{
					Log("Invoking Init(string folder)");
					init1.Invoke(null, new object[] { s_folder });
					Log("Plugin Init(string) returned");
				}
				else if (init0 != null)
				{
					Log("Invoking Init()");
					init0.Invoke(null, null);
					Log("Plugin Init() returned");
				}
				else if (schedule != null)
				{
					Log("Invoking Schedule");
					schedule.Invoke(null, null);
					Log("Plugin Schedule returned");
				}
				else if (main != null)
				{
					Log("Invoking Main");
					main.Invoke(null, null);
					Log("Plugin Main returned");
				}
				else
				{
					Log("ERROR: RiverBots.Loader.Init/Schedule/Main not found");
					return;
				}
			}
			catch (Exception ex)
			{
				Log("Failed to start plugin: " + ex);
				lock (Gate) { s_started = false; }
			}
		}

		private static void WriteSentinel()
		{
			try
			{
				string dir = s_folder;
				if (string.IsNullOrEmpty(dir))
				{
					return;
				}
				string path = Path.Combine(dir, "bootstrap-ran.txt");
				string body = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") +
				              " Bootstrap.Main " + Version +
				              " folder=" + dir + Environment.NewLine;
				WriteAllShare(path, body, append: false);
			}
			catch
			{
			}
		}

		private static string ResolveLogDir()
		{
			try
			{
				if (!string.IsNullOrEmpty(s_folder))
				{
					return s_folder;
				}
			}
			catch
			{
			}
			try
			{
				string exe = Process.GetCurrentProcess().MainModule.FileName;
				return Path.Combine(Path.GetDirectoryName(exe), "RiverBots");
			}
			catch
			{
				return null;
			}
		}

		private static void Log(string message)
		{
			string line = DateTime.Now.ToString("HH:mm:ss.fff") + " [bootstrap] " + message + Environment.NewLine;
			string dir = ResolveLogDir();
			if (string.IsNullOrEmpty(dir))
			{
				return;
			}
			AppendShare(Path.Combine(dir, "RiverBots.log"), line);
		}

		private static void AppendShare(string path, string text)
		{
			try
			{
				WriteAllShare(path, text, append: true);
			}
			catch
			{
			}
		}

		private static void WriteAllShare(string path, string text, bool append)
		{
			FileMode mode = append ? FileMode.Append : FileMode.Create;
			using (FileStream fs = new FileStream(path, mode, FileAccess.Write,
				FileShare.ReadWrite | FileShare.Delete))
			using (StreamWriter sw = new StreamWriter(fs))
			{
				sw.Write(text);
				sw.Flush();
			}
		}
	}
}
