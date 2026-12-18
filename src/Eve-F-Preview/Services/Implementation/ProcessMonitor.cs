using EveFPreview.Configuration;
using EveFPreview.Services.Implementation;
using EveFPreview.Services.Interop;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace EveFPreview.Services
{
	sealed class ProcessMonitor : IProcessMonitor
	{
		#region Private constants
		private const string EveOnlineClientProcessName = EveClient.ProcessName;
		#endregion

		#region Private fields
		private readonly IDictionary<IntPtr, IProcessInfo> _processCache;
		// Process id -> process name, for every process that currently has a main window.
		private readonly Dictionary<uint, string> _processNames = new Dictionary<uint, string>();
		// Process id -> start time ticks (UTC), queried once for monitored processes so
		// duplicate-title slots are assigned in deterministic launch order on startup.
		private readonly Dictionary<uint, long> _processCreationTimes = new Dictionary<uint, long>();
		// Window handle -> stable (BaseTitle, Slot) assignment where Slot >= 1.
		// Slot 1 keeps BaseTitle unchanged; Slot >= 2 formats as "{BaseTitle} #{Slot}".
		private readonly Dictionary<IntPtr, (string BaseTitle, int Slot)> _windowSlots = new Dictionary<IntPtr, (string BaseTitle, int Slot)>();
		private IProcessInfo _currentProcessInfo;
		private readonly IThumbnailConfiguration _configuration;
		#endregion

		public ProcessMonitor(IThumbnailConfiguration configuration)
		{
			this._processCache = new Dictionary<IntPtr, IProcessInfo>(512);
			this._configuration = configuration;

			// This field cannot be initialized properly in constructor
			// At the moment this code is executed the main application window is not yet initialized
			this._currentProcessInfo = new ProcessInfo(IntPtr.Zero, "");
		}

		private bool IsMonitoredProcess(string processName, out CycleApp app)
		{
			app = null;
			return this._configuration.IsExecutableToPreview(processName)
				|| this._configuration.TryGetCycleApp(processName, out app);
		}

		private IProcessInfo GetCurrentProcessInfo()
		{
			var currentProcess = Process.GetCurrentProcess();
			return new ProcessInfo(currentProcess.MainWindowHandle, currentProcess.MainWindowTitle);
		}

		public IProcessInfo GetMainProcess()
		{
			if (this._currentProcessInfo.Handle == IntPtr.Zero)
			{
				var processInfo = this.GetCurrentProcessInfo();

				// Are we initialized yet?
				if (processInfo.Title != "")
				{
					this._currentProcessInfo = processInfo;
				}
			}

			return this._currentProcessInfo;
		}

		public void GetUpdatedProcesses(out ICollection<IProcessInfo> addedProcesses, out ICollection<IProcessInfo> updatedProcesses, out ICollection<IProcessInfo> removedProcesses)
		{
			addedProcesses = new List<IProcessInfo>(16);
			updatedProcesses = new List<IProcessInfo>(16);
			removedProcesses = new List<IProcessInfo>(16);

			var liveWindows = new List<(uint ProcessId, IntPtr Handle, string BaseTitle, bool IsExternalApp, bool IsEveClient)>(16);
			var liveHandles = new HashSet<IntPtr>();

			foreach (KeyValuePair<uint, IntPtr> entry in this.FindMainWindows())
			{
				if (!this._processNames.TryGetValue(entry.Key, out string processName)
					|| !this.IsMonitoredProcess(processName, out CycleApp app))
				{
					continue;
				}

				IntPtr mainWindowHandle = entry.Value;
				// An added app goes by its executable name: its window title changes with whatever it
				// shows, and every per-client setting (position, cycle group, ...) is keyed by title.
				string baseTitle = app != null ? app.Executable : ProcessMonitor.GetWindowTitle(mainWindowHandle).Replace("—", "-");
				bool isEveClient = string.Equals(processName, EveOnlineClientProcessName, StringComparison.OrdinalIgnoreCase);
				liveWindows.Add((entry.Key, mainWindowHandle, baseTitle, app != null, isEveClient));
				liveHandles.Add(mainWindowHandle);
			}

			// Remove closed windows first so their disambiguation slots are freed before assigning
			// slots to any windows opened in the same tick.
			var closedHandles = new List<IntPtr>();
			foreach (IntPtr handle in this._processCache.Keys)
			{
				if (!liveHandles.Contains(handle))
				{
					closedHandles.Add(handle);
				}
			}

			foreach (IntPtr handle in closedHandles)
			{
				removedProcesses.Add(this._processCache[handle]);
				this._processCache.Remove(handle);
				this._windowSlots.Remove(handle);
			}

			// Release slots for any live window whose base title changed (e.g. EVE login -> character).
			var needsSlot = new List<(uint ProcessId, IntPtr Handle, string BaseTitle, bool IsExternalApp, bool IsEveClient)>();
			foreach (var window in liveWindows)
			{
				if (this._windowSlots.TryGetValue(window.Handle, out var existingSlot))
				{
					if (!ProcessMonitor.ShouldDisambiguateTitle(window.BaseTitle)
						|| !string.Equals(existingSlot.BaseTitle, window.BaseTitle, StringComparison.OrdinalIgnoreCase))
					{
						this._windowSlots.Remove(window.Handle);
					}
				}

				if (ProcessMonitor.ShouldDisambiguateTitle(window.BaseTitle)
					&& !this._windowSlots.ContainsKey(window.Handle))
				{
					needsSlot.Add(window);
				}
			}

			// Assign stable lowest-free slots in deterministic launch order so multiple instances
			// sharing a title (e.g. multiple WoW clients) never collide in layout/settings maps.
			if (needsSlot.Count > 0)
			{
				needsSlot.Sort((a, b) =>
				{
					long timeA = this._processCreationTimes.TryGetValue(a.ProcessId, out long ta) ? ta : long.MaxValue;
					long timeB = this._processCreationTimes.TryGetValue(b.ProcessId, out long tb) ? tb : long.MaxValue;
					int cmp = timeA.CompareTo(timeB);
					if (cmp != 0)
					{
						return cmp;
					}

					cmp = a.ProcessId.CompareTo(b.ProcessId);
					return cmp != 0 ? cmp : a.Handle.ToInt64().CompareTo(b.Handle.ToInt64());
				});

				foreach (var window in needsSlot)
				{
					int slot = this.AllocateSlot(window.BaseTitle);
					this._windowSlots[window.Handle] = (window.BaseTitle, slot);
				}
			}

			foreach (var window in liveWindows)
			{
				string effectiveTitle = this.FormatEffectiveTitle(window.Handle, window.BaseTitle);
				this._processCache.TryGetValue(window.Handle, out IProcessInfo cached);

				if (cached == null)
				{
					var info = new ProcessInfo(window.Handle, effectiveTitle, window.IsExternalApp, window.BaseTitle, window.IsEveClient);
					this._processCache.Add(window.Handle, info);
					addedProcesses.Add(info);
				}
				else if (cached.Title != effectiveTitle || cached.BaseTitle != window.BaseTitle)
				{
					var info = new ProcessInfo(window.Handle, effectiveTitle, window.IsExternalApp, window.BaseTitle, window.IsEveClient);
					this._processCache[window.Handle] = info;
					updatedProcesses.Add(info);
				}
			}
		}

		private static bool ShouldDisambiguateTitle(string baseTitle)
		{
			// EVE login screens intentionally keep their shared "EVE" title so login-screen
			// hiding, unmanaged placement, and login-screen cycling continue to work.
			return !string.IsNullOrEmpty(baseTitle)
				&& !string.Equals(baseTitle, EveClient.LoginScreenTitle, StringComparison.Ordinal);
		}

		private int AllocateSlot(string baseTitle)
		{
			var usedSlots = new HashSet<int>();
			foreach (var entry in this._windowSlots.Values)
			{
				if (string.Equals(entry.BaseTitle, baseTitle, StringComparison.OrdinalIgnoreCase))
				{
					usedSlots.Add(entry.Slot);
				}
			}

			int slot = 1;
			while (usedSlots.Contains(slot))
			{
				slot++;
			}

			return slot;
		}

		private string FormatEffectiveTitle(IntPtr handle, string baseTitle)
		{
			if (this._windowSlots.TryGetValue(handle, out var assigned) && assigned.Slot > 1)
			{
				return $"{baseTitle} #{assigned.Slot}";
			}

			return baseTitle;
		}

		/// <summary>
		/// Each process's main window - what Process.MainWindowHandle returns: the first window in
		/// z-order that is visible and has no owner - found in a single pass over the top-level
		/// windows. Process.GetProcesses() plus MainWindowHandle (a separate full window walk for
		/// every process asked) cost ~4.5 ms per refresh tick; this is ~0.1 ms.
		/// Also keeps _processNames current for every process found.
		/// </summary>
		private Dictionary<uint, IntPtr> FindMainWindows()
		{
			var mainWindows = new Dictionary<uint, IntPtr>(128);
			User32NativeMethods.EnumWindows((handle, _) =>
			{
				if (User32NativeMethods.IsWindowVisible(handle)
					&& User32NativeMethods.GetWindow(handle, User32NativeMethods.GW_OWNER) == IntPtr.Zero)
				{
					User32NativeMethods.GetWindowThreadProcessId(handle, out uint processId);
					mainWindows.TryAdd(processId, handle);
				}

				return true;
			}, IntPtr.Zero);

			// A process's name never changes, so it's looked up once - in one process snapshot for
			// all newcomers - and forgotten as soon as the process has no window left. Process ids
			// are only reused after a process exits, and an exiting process loses its windows.
			bool hasUnknownProcess = false;
			foreach (uint processId in mainWindows.Keys)
			{
				if (!this._processNames.ContainsKey(processId))
				{
					hasUnknownProcess = true;
					break;
				}
			}

			if (hasUnknownProcess)
			{
				foreach (Process process in Process.GetProcesses())
				{
					using (process)
					{
						uint pid = (uint)process.Id;
						if (mainWindows.ContainsKey(pid))
						{
							string name = process.ProcessName;
							this._processNames[pid] = name;

							if (!this._processCreationTimes.ContainsKey(pid) && this.IsMonitoredProcess(name, out _))
							{
								try
								{
									this._processCreationTimes[pid] = process.StartTime.ToUniversalTime().Ticks;
								}
								catch
								{
									this._processCreationTimes[pid] = long.MaxValue;
								}
							}
						}
					}
				}
			}

			if (this._processNames.Count > mainWindows.Count)
			{
				var gone = new List<uint>();
				foreach (uint processId in this._processNames.Keys)
				{
					if (!mainWindows.ContainsKey(processId))
					{
						gone.Add(processId);
					}
				}

				foreach (uint processId in gone)
				{
					this._processNames.Remove(processId);
					this._processCreationTimes.Remove(processId);
				}
			}

			return mainWindows;
		}

		private static string GetWindowTitle(IntPtr handle)
		{
			int length = User32NativeMethods.GetWindowTextLength(handle);
			if (length <= 0)
			{
				return string.Empty;
			}

			var buffer = new char[length + 1];
			int copied = User32NativeMethods.GetWindowText(handle, buffer, buffer.Length);
			return new string(buffer, 0, Math.Max(0, copied));
		}

		/// <summary>
		/// Kills every client outright. Asking a client to close first was tried, but a logged-in client
		/// answers a normal close with its own "quit?" prompt in game, so the clients stayed open until
		/// the force-close anyway - only later, and with a prompt left on screen.
		/// </summary>
		public Task CloseAllMonitoredClientsAsync()
		{
			ProcessMonitor.ForceClose(EveOnlineClientProcessName);
			return Task.CompletedTask;
		}

		internal static void ForceClose(string processName)
		{
			foreach (Process client in Process.GetProcessesByName(processName))
			{
				using (client)
				{
					try
					{
						client.Kill(entireProcessTree: true);
					}
					catch (InvalidOperationException)
					{
						// Already gone.
					}
					catch (System.ComponentModel.Win32Exception)
					{
						// Not ours to kill (e.g. running elevated).
					}
				}
			}
		}
	}
}
