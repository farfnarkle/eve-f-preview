using EveFPreview.Configuration;
using EveFPreview.Mediator.Messages;
using EveFPreview.Services.Interop;
using EveFPreview.UI.Hotkeys;
using EveFPreview.View;
using MediatR;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Windows.Threading;

namespace EveFPreview.Services
{
	sealed class ThumbnailManager : IThumbnailManager
	{
		#region Private constants
		private const int WINDOW_POSITION_THRESHOLD_LOW = -10_000;
		private const int WINDOW_POSITION_THRESHOLD_HIGH = 31_000;
		private const int WINDOW_SIZE_THRESHOLD = 10;
		private const int DEFAULT_LOCATION_CHANGE_NOTIFICATION_DELAY = 2;
		// Just long enough to cover the synthetic-hotkey activation round-trip (see ForegroundActivator)
		// so a foreground poll can't undo it while it's still in flight. Kept short because a
		// confirmed failure now corrects immediately via ReconcileActiveClientWithRealForeground
		// instead of waiting this out.
		private const int ACTIVATION_GRACE_PERIOD_MS = 200;
		// Switch bounce from a faulty side button lands well inside this. A real
		// follow-up press is slower, so cycling stays responsive.
		private const int MOUSE_CYCLE_DOUBLE_CLICK_GUARD_MS = 100;

		private const string DEFAULT_CLIENT_TITLE = EveClient.LoginScreenTitle;
		#endregion

		#region Private fields
		private readonly IMediator _mediator;
		private readonly IProcessMonitor _processMonitor;
		private readonly IWindowManager _windowManager;
		private readonly IThumbnailConfiguration _configuration;
		private readonly DispatcherTimer _thumbnailUpdateTimer;
		private readonly IThumbnailViewFactory _thumbnailViewFactory;
		private readonly IEveLocationService _locationService;
		private readonly ICharacterIndicatorManager _characterIndicatorManager;
		private readonly ICharacterPortraitService _characterPortraitService;
		private readonly Dictionary<IntPtr, IThumbnailView> _thumbnailViews;

		private (IntPtr Handle, string Title) _activeClient;
		private IntPtr _externalApplication;
		private DateTime _activationGraceUntilUtc;

		private readonly object _locationChangeNotificationSyncRoot;
		private (IntPtr Handle, string Title, string ActiveClient, Point Location, int Delay) _enqueuedLocationChangeNotification;

		private bool _ignoreViewEvents;
		private bool _isHoverEffectActive;
		private IntPtr _lastForegroundWindowHandle;
		private IntPtr _hoverZoomThumbnailId;
		private IntPtr _focusedOverwatchThumbnailId;

		private int _hideThumbnailsDelay;

		private List<HotkeyHandler> _cycleClientHotkeyHandlers = new List<HotkeyHandler>();
		private List<HotkeyHandler> _dynamicCycleHotkeyHandlers = new List<HotkeyHandler>();
		private readonly Dictionary<Keys, long> _mouseCycleAcceptedAtMs = new Dictionary<Keys, long>();
		private List<HotkeyHandler> _minimizeAllHotkeyHandlers = new List<HotkeyHandler>();
		private List<HotkeyHandler> _toggleThumbnailsHotkeyHandlers = new List<HotkeyHandler>();
		private bool _manualHideAllThumbnails;
		private bool _clickThroughActive;
		private bool _cycleHotkeysRegistered;
		private bool _globalHotkeysSuspended;
		private IntPtr _foregroundWinEventHook;
		private User32NativeMethods.WinEventProc _foregroundWinEventDelegate;
		private IntPtr _thumbnailDragHandle;
		private readonly Dictionary<IntPtr, long> _windowAccountIds;
		// Windows whose launch character id has already been handed to the portrait service.
		private readonly HashSet<IntPtr> _launchCharacterIdBound;
		// Windows whose command line is being read off the UI thread right now.
		private readonly HashSet<IntPtr> _metadataReadsInFlight = new HashSet<IntPtr>();
		private DispatcherTimer _autoSettingsSyncDelayTimer;
		private readonly DispatcherTimer _clickThroughPollTimer;
		private readonly ThumbnailDockBar _dockBar = new ThumbnailDockBar();
		private const int AUTO_SETTINGS_SYNC_STARTUP_DELAY_MS = 2000;
		private const int CLICK_THROUGH_POLL_PERIOD_MS = 50;
		#endregion

		public Action<bool, string> AutoSettingsSyncStatusReported { get; set; }

		public ThumbnailManager(IMediator mediator, IThumbnailConfiguration configuration, IProcessMonitor processMonitor, IWindowManager windowManager, IThumbnailViewFactory factory, IEveLocationService locationService, ICharacterIndicatorManager characterIndicatorManager, ICharacterPortraitService characterPortraitService)
		{
			this._mediator = mediator;
			this._processMonitor = processMonitor;
			this._windowManager = windowManager;
			this._configuration = configuration;
			this._thumbnailViewFactory = factory;
			this._locationService = locationService;
			this._characterIndicatorManager = characterIndicatorManager;
			this._characterPortraitService = characterPortraitService;

			this._activeClient = (IntPtr.Zero, ThumbnailManager.DEFAULT_CLIENT_TITLE);

			this.EnableViewEvents();
			this._isHoverEffectActive = false;

			this._locationChangeNotificationSyncRoot = new object();
			this._enqueuedLocationChangeNotification = (IntPtr.Zero, null, null, Point.Empty, -1);

			this._thumbnailViews = new Dictionary<IntPtr, IThumbnailView>();
			this._windowAccountIds = new Dictionary<IntPtr, long>();
			this._launchCharacterIdBound = new HashSet<IntPtr>();

			//  DispatcherTimer setup
			this._thumbnailUpdateTimer = new DispatcherTimer();
			this._thumbnailUpdateTimer.Tick += ThumbnailUpdateTimerTick;
			this._thumbnailUpdateTimer.Interval = new TimeSpan(0, 0, 0, 0, configuration.ThumbnailRefreshPeriod);

			this._autoSettingsSyncDelayTimer = new DispatcherTimer();
			this._autoSettingsSyncDelayTimer.Interval = TimeSpan.FromMilliseconds(AUTO_SETTINGS_SYNC_STARTUP_DELAY_MS);
			this._autoSettingsSyncDelayTimer.Tick += this.AutoSettingsSyncDelayTimer_Tick;

			// The regular refresh period is far too slow to react to a held modifier
			this._clickThroughPollTimer = new DispatcherTimer();
			this._clickThroughPollTimer.Interval = TimeSpan.FromMilliseconds(CLICK_THROUGH_POLL_PERIOD_MS);
			this._clickThroughPollTimer.Tick += (_, _) => this.UpdateClickThroughState();

			this._hideThumbnailsDelay = this._configuration.HideThumbnailsDelay;

			this._locationService.SystemsChanged += this.LocationService_SystemsChanged;

			this._characterIndicatorManager.CellClicked = this.IndicatorCellClicked;
			this._characterIndicatorManager.CellShiftClicked = this.ThumbnailToggleCycleGroup;
		}

		/// <summary>
		/// A square in the indicator window can go slightly stale between paint and click (the
		/// client closed in between) - unlike a real thumbnail, which can't be clicked once its
		/// window is gone. Guard the lookup before handing off to the normal activation path.
		/// </summary>
		private void IndicatorCellClicked(IntPtr id)
		{
			if (this._thumbnailViews.ContainsKey(id))
			{
				this.ThumbnailActivated(id);
			}
		}

		public void ReloadHotkeys()
		{
			this.UnregisterCycleHotkeysForced();

			foreach (HotkeyHandler handler in this._cycleClientHotkeyHandlers)
			{
				handler.Dispose();
			}

			this._cycleClientHotkeyHandlers.Clear();

			foreach (HotkeyHandler handler in this._dynamicCycleHotkeyHandlers)
			{
				handler.Dispose();
			}

			this._dynamicCycleHotkeyHandlers.Clear();

			foreach (HotkeyHandler handler in this._minimizeAllHotkeyHandlers)
			{
				handler.Unregister();
				handler.Dispose();
			}

			this._minimizeAllHotkeyHandlers.Clear();

			foreach (HotkeyHandler handler in this._toggleThumbnailsHotkeyHandlers)
			{
				handler.Unregister();
				handler.Dispose();
			}

			this._toggleThumbnailsHotkeyHandlers.Clear();

			this.RegisterAllHotkeys();

			if (this._thumbnailUpdateTimer.IsEnabled)
			{
				this.UpdateCycleHotkeyRegistration();
			}

			// The click-through modifier is saved together with the hotkeys.
			this.UpdateClickThroughPolling();
		}

		private void RegisterAllHotkeys()
		{
			// Dynamic cycling doesn't switch the numbered groups off - their hotkeys keep working
			// alongside it. A group hotkey that's also a dynamic cycle hotkey is skipped, so
			// dynamic cycling gets that key (the OS would refuse a second registration anyway).
			var dynamicKeys = new HashSet<Keys>();
			if (this._configuration.DynamicCycleGroup)
			{
				List<Keys> forwardKeys = this.ToKeys(this._configuration.DynamicCycleForwardHotkeys).ToList();
				List<Keys> backwardKeys = this.ToKeys(this._configuration.DynamicCycleBackwardHotkeys).ToList();
				this.RegisterDynamicCycleHotkeys(forwardKeys, backwardKeys);

				dynamicKeys.UnionWith(forwardKeys);
				dynamicKeys.UnionWith(backwardKeys);
				dynamicKeys.Remove(Keys.None);
			}

			IEnumerable<Keys> GroupKeys(List<string> hotkeys) => this.ToKeys(hotkeys).Where(key => !dynamicKeys.Contains(key));

			this.RegisterCycleClientHotkey(GroupKeys(this._configuration.CycleGroup1ForwardHotkeys), true, () => this._configuration.CycleGroup1ClientsOrder);
			this.RegisterCycleClientHotkey(GroupKeys(this._configuration.CycleGroup1BackwardHotkeys), false, () => this._configuration.CycleGroup1ClientsOrder);

			this.RegisterCycleClientHotkey(GroupKeys(this._configuration.CycleGroup2ForwardHotkeys), true, () => this._configuration.CycleGroup2ClientsOrder);
			this.RegisterCycleClientHotkey(GroupKeys(this._configuration.CycleGroup2BackwardHotkeys), false, () => this._configuration.CycleGroup2ClientsOrder);

			this.RegisterCycleClientHotkey(GroupKeys(this._configuration.CycleGroup3ForwardHotkeys), true, () => this._configuration.CycleGroup3ClientsOrder);
			this.RegisterCycleClientHotkey(GroupKeys(this._configuration.CycleGroup3BackwardHotkeys), false, () => this._configuration.CycleGroup3ClientsOrder);

			this.RegisterCycleClientHotkey(GroupKeys(this._configuration.CycleGroup4ForwardHotkeys), true, () => this._configuration.CycleGroup4ClientsOrder);
			this.RegisterCycleClientHotkey(GroupKeys(this._configuration.CycleGroup4BackwardHotkeys), false, () => this._configuration.CycleGroup4ClientsOrder);

			this.RegisterCycleClientHotkey(GroupKeys(this._configuration.CycleGroup5ForwardHotkeys), true, () => this._configuration.CycleGroup5ClientsOrder);
			this.RegisterCycleClientHotkey(GroupKeys(this._configuration.CycleGroup5BackwardHotkeys), false, () => this._configuration.CycleGroup5ClientsOrder);

			this.RegisterMinimizeAllClientsHotkey(this._configuration.MinimizeAllClientsHotkeys?.Select(x => this._configuration.StringToKey(x)));

			this.RegisterToggleThumbnailsHotkey(this._configuration.ToggleThumbnailsHotkeys?.Select(x => this._configuration.StringToKey(x)));
		}

		private IEnumerable<Keys> ToKeys(List<string> hotkeys)
		{
			return hotkeys?.Select(x => this._configuration.StringToKey(x)) ?? Enumerable.Empty<Keys>();
		}

		public IThumbnailView GetClientByPointer(IntPtr ptr)
		{
			return _thumbnailViews.FirstOrDefault(x => x.Key == ptr).Value;
		}

		public IThumbnailView GetActiveClient()
		{
			return GetClientByPointer(this._activeClient.Handle);
		}

		public void SetActive(KeyValuePair<IntPtr, IThumbnailView> newClient)
		{
			this.GetActiveClient()?.ClearBorder();
			this.SwitchActiveClient(newClient.Key, newClient.Value.Title);
			this.BeginActivationGracePeriod();

			newClient.Value.SetHighlight();
			// Highlight/overlay only — avoid tearing down the DWM live preview on every cycle.
			newClient.Value.Refresh(false);

			// The above is optimistic - it assumes the activation below actually lands. If it
			// doesn't (confirmed by checking the real foreground window, not just trusting
			// SetForegroundWindow's return value), reconcile immediately instead of leaving a wrong
			// highlight up until the next foreground poll happens to notice.
			this._windowManager.ActivateWindow(newClient.Key, this._configuration.WindowsAnimationStyle, this.OnActivationConfirmed);
		}

		private void OnActivationConfirmed(bool confirmed)
		{
			if (confirmed)
			{
				return;
			}

			this.ReconcileActiveClientWithRealForeground();
		}

		public void MinimizeAllClients()
		{
			foreach (var x in _thumbnailViews.Reverse().Where(x => !x.Value.IsExternalApp))
			{
				this._windowManager.MinimizeWindow(x.Value.Id, this._configuration.WindowsAnimationStyle, false);
			}
		}
		public void CycleNextClient(bool isForwards, Dictionary<string, int> cycleOrder)
		{
			this.SyncActiveClientFromForeground();

			// Group hotkeys cycle in the group's own order even while dynamic cycling is on - it has
			// hotkeys of its own now, rather than taking over the group ones.
			IOrderedEnumerable<KeyValuePair<string, int>> clientOrder;
			Dictionary<string, int> _cycleOrder = new Dictionary<string, int>(cycleOrder);

			if ( _cycleOrder.Count == 0 ) 
			{
				int order = 0;
				foreach( var x in _thumbnailViews.Where(x => this.IsInUnrestrictedCycle(x.Value)) )
				{
					// Several clients can share a title (every login screen is "EVE"). One entry per
					// title is enough: the login-screen branch below walks all windows with that title.
					_cycleOrder.TryAdd(x.Value.Title, order++);
				}
			}

			if (isForwards)
			{
				clientOrder = _cycleOrder.OrderBy(x => x.Value);
			}
			else
			{
				clientOrder = _cycleOrder.OrderByDescending(x => x.Value);
			}

			bool setNextClient = false;
			IThumbnailView lastClient = null;

			foreach (var t in clientOrder)
			{
				if (t.Key == _activeClient.Title && t.Key != DEFAULT_CLIENT_TITLE)
				{
					setNextClient = true;
					lastClient = _thumbnailViews.FirstOrDefault(x => x.Value.Title == t.Key).Value;
					continue;
				}

				// cycle through login screens ?
				if (t.Key == _activeClient.Title && t.Key == DEFAULT_CLIENT_TITLE)
				{
					lastClient = _thumbnailViews.FirstOrDefault(x => x.Value.Title == t.Key && x.Value.Id == _activeClient.Handle).Value;
					if (lastClient == null)
					{
						setNextClient = true;
						continue;
					}
					var possibleClients = (isForwards ? _thumbnailViews.OrderBy(x => x.Value.Id.ToInt64()) : _thumbnailViews.OrderByDescending(x => x.Value.Id.ToInt64())).Where(x => x.Value.Title == t.Key && ! x.Value.IsExcludedFromCycleGroup);
					foreach (var pc in possibleClients)
					{
						if ( pc.Value.Id.Equals(lastClient.Id) )
						{
							setNextClient = true;
							continue;
						}

						if (!setNextClient)
						{
							continue;
						}

						// this is the next client (at login screen)
						SetActive(pc);
						return;
					}

					// rolled off top of list - back to first (if any there!)
					// set next client ?
					continue;
				}

				if (!setNextClient)
				{
					continue;
				}

				if (_thumbnailViews.Any(x => x.Value.Title == t.Key && !x.Value.IsExcludedFromCycleGroup))
				{
					KeyValuePair<IntPtr, IThumbnailView> ptr = t.Key.Equals(DEFAULT_CLIENT_TITLE) ?
						(isForwards ? _thumbnailViews.OrderBy(x => x.Value.Id.ToInt64()) : _thumbnailViews.OrderByDescending(x => x.Value.Id.ToInt64())).FirstOrDefault(x => x.Value.Title == t.Key && !x.Value.IsExcludedFromCycleGroup)
						: _thumbnailViews.FirstOrDefault(x => x.Value.Title == t.Key && !x.Value.IsExcludedFromCycleGroup);
					if (ptr.Value != null)
					{
						SetActive(ptr);
						return;
					}
				}
			}

			// we didn't get a next one. just get the first one from the start.
			foreach (var t in clientOrder)
			{
				if (_thumbnailViews.Any(x => x.Value.Title == t.Key && !x.Value.IsExcludedFromCycleGroup))
				{
					KeyValuePair<IntPtr, IThumbnailView> ptr = t.Key.Equals(DEFAULT_CLIENT_TITLE) ?
						(isForwards ? _thumbnailViews.OrderBy(x => x.Value.Id.ToInt64()) : _thumbnailViews.OrderByDescending(x => x.Value.Id.ToInt64())).FirstOrDefault(x => x.Value.Title == t.Key && !x.Value.IsExcludedFromCycleGroup)
						: _thumbnailViews.FirstOrDefault(x => x.Value.Title == t.Key && !x.Value.IsExcludedFromCycleGroup);
					if (ptr.Value != null)
					{
						SetActive(ptr);
						return;
					}
				}
			}

			// unable to select anything !
			return;
		}

		/// <summary>
		/// Cycles clients in on-screen order: rows by top edge (top-to-bottom), left-to-right within a row.
		/// A row spans at most 90% of preview height below its topmost thumbnail.
		/// </summary>
		private void CycleNextClientByThumbnailPosition(bool isForwards, Dictionary<string, int> cycleOrder)
		{
			this.SyncActiveClientFromForeground();

			IEnumerable<KeyValuePair<IntPtr, IThumbnailView>> candidates = this._thumbnailViews
				.Where(x => !x.Value.IsExcludedFromCycleGroup);

			if (cycleOrder.Count > 0)
			{
				var titlesInGroup = new HashSet<string>(cycleOrder.Keys, StringComparer.OrdinalIgnoreCase);
				candidates = candidates.Where(x => titlesInGroup.Contains(x.Value.Title));
			}
			else
			{
				candidates = candidates.Where(x => this.IsInUnrestrictedCycle(x.Value));
			}

			List<KeyValuePair<IntPtr, IThumbnailView>> ordered = OrderThumbnailsForDynamicCycle(candidates.ToList());

			if (ordered.Count == 0)
			{
				return;
			}

			int activeIndex = ordered.FindIndex(x => x.Key == this._activeClient.Handle);
			if (activeIndex < 0)
			{
				activeIndex = ordered.FindIndex(x => x.Value.Title == this._activeClient.Title);
			}

			int nextIndex;
			if (activeIndex < 0)
			{
				nextIndex = 0;
			}
			else if (isForwards)
			{
				nextIndex = (activeIndex + 1) % ordered.Count;
			}
			else
			{
				nextIndex = (activeIndex - 1 + ordered.Count) % ordered.Count;
			}

			this.SetActive(ordered[nextIndex]);
		}

		/// <summary>
		/// Whether cycling that isn't limited to a group's own list - dynamic cycling, or a group
		/// hotkey with no clients assigned - steps through this window. EVE clients always do; an
		/// added app only when "Include in dynamic cycling" is on for it.
		/// </summary>
		private bool IsInUnrestrictedCycle(IThumbnailView view)
		{
			return !view.IsExternalApp
				|| (this._configuration.TryGetCycleApp(view.BaseTitle, out CycleApp app) && app.IncludeInDynamicCycle);
		}

		private static List<KeyValuePair<IntPtr, IThumbnailView>> OrderThumbnailsForDynamicCycle(
			List<KeyValuePair<IntPtr, IThumbnailView>> candidates)
		{
			return ThumbnailManager.GroupThumbnailsIntoRows(candidates)
				.OrderBy(row => row.Min(x => x.Value.ThumbnailLocation.Y))
				.SelectMany(row => row.OrderBy(x => x.Value.ThumbnailLocation.X))
				.ToList();
		}

		/// <summary>
		/// Buckets thumbnails into on-screen rows: top edges within ~90% of a thumbnail's height
		/// of each other are treated as the same row. Rows and their contents are unordered here -
		/// callers sort both. Shared by dynamic cycling and the character indicator so both agree
		/// on what "the thumbnail layout" looks like.
		/// </summary>
		private static List<List<KeyValuePair<IntPtr, IThumbnailView>>> GroupThumbnailsIntoRows(
			List<KeyValuePair<IntPtr, IThumbnailView>> candidates)
		{
			var rows = new List<List<KeyValuePair<IntPtr, IThumbnailView>>>();

			if (candidates.Count == 0)
			{
				return rows;
			}

			int maxThumbnailHeight = candidates.Max(x => x.Value.ThumbnailSize.Height);
			int rowYTolerance = Math.Max(50, (int)(maxThumbnailHeight * 0.9));

			foreach (KeyValuePair<IntPtr, IThumbnailView> item in candidates.OrderBy(x => x.Value.ThumbnailLocation.Y))
			{
				int itemY = item.Value.ThumbnailLocation.Y;
				List<KeyValuePair<IntPtr, IThumbnailView>> row = rows.FirstOrDefault(existingRow =>
				{
					int rowTopY = existingRow.Min(x => x.Value.ThumbnailLocation.Y);
					return itemY >= rowTopY && itemY - rowTopY <= rowYTolerance;
				});

				if (row == null)
				{
					row = new List<KeyValuePair<IntPtr, IThumbnailView>>();
					rows.Add(row);
				}

				row.Add(item);
			}

			return rows;
		}

		/// <param name="cycleOrder">
		/// Read on every press rather than once here: the Cycle groups page replaces a group's
		/// dictionary when it's edited, and a captured copy would keep cycling the old members.
		/// </param>
		public void RegisterCycleClientHotkey(IEnumerable<Keys> keys, bool isForwards, Func<Dictionary<string, int>> cycleOrder)
		{
			if (keys == null)
			{
				return;
			}

			foreach (Keys hotkey in keys)
			{
				if (hotkey == Keys.None)
				{
					continue;
				}

				var newHandler = new HotkeyHandler(this.GetGlobalHotkeyTarget(), hotkey);
				newHandler.Pressed += (object s, HandledEventArgs e) =>
				{
					if (!this.TryAcceptMouseCyclePress(hotkey))
					{
						e.Handled = true;
						return;
					}

					this.InvokeOnUiThread(() => this.CycleNextClient(isForwards, cycleOrder() ?? new Dictionary<string, int>()));
					e.Handled = true;
				};

				this._cycleClientHotkeyHandlers.Add(newHandler);
			}
		}

		private void RegisterDynamicCycleHotkeys(IEnumerable<Keys> forwardKeys, IEnumerable<Keys> backwardKeys)
		{
			this.RegisterDynamicCycleHotkey(forwardKeys, true);
			this.RegisterDynamicCycleHotkey(backwardKeys, false);
		}

		private void RegisterDynamicCycleHotkey(IEnumerable<Keys> keys, bool isForwards)
		{
			if (keys == null)
			{
				return;
			}

			var emptyCycleOrder = new Dictionary<string, int>();

			foreach (Keys hotkey in keys)
			{
				if (hotkey == Keys.None)
				{
					continue;
				}

				var newHandler = new HotkeyHandler(this.GetGlobalHotkeyTarget(), hotkey);
				newHandler.Pressed += (object s, HandledEventArgs e) =>
				{
					if (!this.TryAcceptMouseCyclePress(hotkey))
					{
						e.Handled = true;
						return;
					}

					this.InvokeOnUiThread(() => this.CycleNextClientByThumbnailPosition(isForwards, emptyCycleOrder));
					e.Handled = true;
				};

				this._dynamicCycleHotkeyHandlers.Add(newHandler);
			}
		}

		/// <summary>
		/// Faulty side buttons emit a second click a few tens of milliseconds after the first.
		/// When protection is on, only that bounce is swallowed. A later press still cycles.
		/// Keyboard cycle hotkeys are unchanged.
		/// </summary>
		private bool TryAcceptMouseCyclePress(Keys hotkey)
		{
			if (!MouseButtonHotkeyMonitor.IsExtraMouseButton(hotkey))
			{
				return true;
			}

			if (!this._configuration.EnableCycleMouseDoubleClickProtection)
			{
				return true;
			}

			Keys button = hotkey & Keys.KeyCode;
			long now = Environment.TickCount64;
			if (this._mouseCycleAcceptedAtMs.TryGetValue(button, out long acceptedAt)
				&& unchecked(now - acceptedAt) >= 0
				&& unchecked(now - acceptedAt) < ThumbnailManager.MOUSE_CYCLE_DOUBLE_CLICK_GUARD_MS)
			{
				return false;
			}

			this._mouseCycleAcceptedAtMs[button] = now;
			return true;
		}

		/// <summary>
		/// True when keyboard focus belongs to (or is under) one of our tracked EVE main windows.
		/// Cycle hotkeys are registered with the OS only while this is true so keys (e.g. backtick) reach other apps.
		/// </summary>
		private bool IsForegroundATrackedEveClientWindow()
		{
			return this.IsForegroundATrackedClientWindow(eveClientsOnly: false);
		}

		private bool IsForegroundATrackedClientWindow(bool eveClientsOnly)
		{
			IntPtr foreground = this._windowManager.GetForegroundWindowHandle();
			if (foreground == IntPtr.Zero)
			{
				return false;
			}

			// Treat EVE clients and their thumbnail/overlay windows as "in focus" for cycle hotkeys.
			if (this.IsClientWindowActive(foreground, eveClientsOnly) || this.IsMainWindowActive(foreground))
			{
				return true;
			}

			IntPtr root = User32NativeMethods.GetAncestor(foreground, User32NativeMethods.GA_ROOT);
			if (root != IntPtr.Zero && (this.IsClientWindowActive(root, eveClientsOnly) || this.IsMainWindowActive(root)))
			{
				return true;
			}

			for (IntPtr h = foreground; h != IntPtr.Zero; h = User32NativeMethods.GetParent(h))
			{
				if (this.IsClientWindowActive(h, eveClientsOnly) || this.IsMainWindowActive(h))
				{
					return true;
				}
			}

			return false;
		}

		private void UpdateCycleHotkeyRegistration()
		{
			if (this._globalHotkeysSuspended)
			{
				return;
			}

			bool shouldRegister = !this._configuration.OnlyRegisterCycleHotkeysWhenEveFocused
				|| this.IsForegroundATrackedEveClientWindow();

			if (shouldRegister)
			{
				bool allRegistered = true;
				foreach (HotkeyHandler handler in this._cycleClientHotkeyHandlers)
				{
					if (!handler.IsRegistered && !handler.Register())
					{
						allRegistered = false;
					}
				}

				foreach (HotkeyHandler handler in this._dynamicCycleHotkeyHandlers)
				{
					if (!handler.IsRegistered && !handler.Register())
					{
						allRegistered = false;
					}
				}

				this._cycleHotkeysRegistered = allRegistered;
			}
			else if (this._cycleHotkeysRegistered || this.HasRegisteredCycleHotkey())
			{
				foreach (HotkeyHandler handler in this._cycleClientHotkeyHandlers)
				{
					handler.Unregister();
				}

				foreach (HotkeyHandler handler in this._dynamicCycleHotkeyHandlers)
				{
					handler.Unregister();
				}

				this._cycleHotkeysRegistered = false;
			}
		}

		private bool HasRegisteredCycleHotkey()
		{
			return this._cycleClientHotkeyHandlers.Any(h => h.IsRegistered)
				|| this._dynamicCycleHotkeyHandlers.Any(h => h.IsRegistered);
		}

		private IntPtr GetGlobalHotkeyTarget()
		{
			IntPtr handle = this._processMonitor.GetMainProcess().Handle;
			return handle != IntPtr.Zero ? handle : IntPtr.Zero;
		}

		private void InvokeOnUiThread(Action action)
		{
			UiThread.Run(action);
		}

		public void SuspendGlobalHotkeys()
		{
			if (this._globalHotkeysSuspended)
			{
				return;
			}

			this._globalHotkeysSuspended = true;
			this.UnregisterCycleHotkeysForced();

			foreach (HotkeyHandler handler in this._minimizeAllHotkeyHandlers)
			{
				handler.Unregister();
			}

			foreach (HotkeyHandler handler in this._toggleThumbnailsHotkeyHandlers)
			{
				handler.Unregister();
			}
		}

		public void ResumeGlobalHotkeys()
		{
			if (!this._globalHotkeysSuspended)
			{
				return;
			}

			this._globalHotkeysSuspended = false;

			foreach (HotkeyHandler handler in this._minimizeAllHotkeyHandlers)
			{
				if (!handler.IsRegistered)
				{
					handler.Register();
				}
			}

			foreach (HotkeyHandler handler in this._toggleThumbnailsHotkeyHandlers)
			{
				if (!handler.IsRegistered)
				{
					handler.Register();
				}
			}

			if (this._thumbnailUpdateTimer.IsEnabled)
			{
				this.UpdateCycleHotkeyRegistration();
			}
		}

		private void UnregisterCycleHotkeysForced()
		{
			foreach (HotkeyHandler handler in this._cycleClientHotkeyHandlers)
			{
				handler.Unregister();
			}

			foreach (HotkeyHandler handler in this._dynamicCycleHotkeyHandlers)
			{
				handler.Unregister();
			}

			this._cycleHotkeysRegistered = false;
		}

		private void AttachForegroundChangeHook()
		{
			if (this._foregroundWinEventHook != IntPtr.Zero)
			{
				return;
			}

			this._foregroundWinEventDelegate = this.OnForegroundWinEvent;
			this._foregroundWinEventHook = User32NativeMethods.SetWinEventHook(
				User32NativeMethods.EVENT_SYSTEM_FOREGROUND,
				User32NativeMethods.EVENT_SYSTEM_FOREGROUND,
				IntPtr.Zero,
				this._foregroundWinEventDelegate,
				0,
				0,
				User32NativeMethods.WINEVENT_OUTOFCONTEXT);
		}

		private void DetachForegroundChangeHook()
		{
			if (this._foregroundWinEventHook == IntPtr.Zero)
			{
				return;
			}

			User32NativeMethods.UnhookWinEvent(this._foregroundWinEventHook);
			this._foregroundWinEventHook = IntPtr.Zero;
			this._foregroundWinEventDelegate = null;
		}

		private void OnForegroundWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsTimeStamp)
		{
			if (eventType != User32NativeMethods.EVENT_SYSTEM_FOREGROUND)
			{
				return;
			}

			this.UpdateCycleHotkeyRegistration();
		}

		public void RegisterMinimizeAllClientsHotkey(IEnumerable<Keys> keys)
		{
			if (keys == null)
			{
				return;
			}

			foreach (Keys hotkey in keys)
			{
				if (hotkey == Keys.None)
				{
					continue;
				}

				var newHandler = new HotkeyHandler(default(IntPtr), hotkey);
				newHandler.Pressed += (object s, HandledEventArgs e) =>
				{
					this.MinimizeAllClients();
					e.Handled = true;
				};

			newHandler.Register();
			this._minimizeAllHotkeyHandlers.Add(newHandler);
		}
	}

		public void RegisterToggleThumbnailsHotkey(IEnumerable<Keys> keys)
		{
			if (keys == null)
			{
				return;
			}

			foreach (Keys hotkey in keys)
			{
				if (hotkey == Keys.None)
				{
					continue;
				}

				var newHandler = new HotkeyHandler(default(IntPtr), hotkey);
				newHandler.Pressed += (object s, HandledEventArgs e) =>
				{
					this.ToggleThumbnailsVisibility();
					e.Handled = true;
				};

				newHandler.Register();
				this._toggleThumbnailsHotkeyHandlers.Add(newHandler);
			}
		}

		public void ToggleThumbnailsVisibility()
		{
			this._manualHideAllThumbnails = !this._manualHideAllThumbnails;
			this.RefreshThumbnails();
		}

		/// <summary>
		/// The modifier is polled 20 times a second, so only while one is actually configured
		/// (it used to poll even with none set). Turning it off also turns click-through off.
		/// </summary>
		private void UpdateClickThroughPolling()
		{
			bool configured = !string.IsNullOrWhiteSpace(HotkeyFormatting.GetPrimaryHotkey(this._configuration.ClickThroughModifierHotkeys));
			if (configured && this._thumbnailUpdateTimer.IsEnabled)
			{
				this._clickThroughPollTimer.Start();
				return;
			}

			this._clickThroughPollTimer.Stop();
			this.UpdateClickThroughState(); // no modifier configured: makes sure click-through is off
		}

		/// <summary>
		/// Polls the configured click-through modifier key (if any) and enables/disables
		/// click-through (WS_EX_TRANSPARENT) on all thumbnails while it is held down.
		/// </summary>
		private void UpdateClickThroughState()
		{
			string modifiers = HotkeyFormatting.GetPrimaryHotkey(this._configuration.ClickThroughModifierHotkeys);

			bool shouldEnable = ThumbnailManager.AreModifiersHeld(modifiers);

			if (shouldEnable == this._clickThroughActive)
			{
				return;
			}

			this._clickThroughActive = shouldEnable;

			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				entry.Value.SetClickThrough(shouldEnable);
			}
		}

		private static bool IsKeyDown(Keys key)
		{
			return User32NativeMethods.IsKeyPhysicallyDown((int)key);
		}

		// Click-through is driven by modifiers only, so it is polled instead of registered as a
		// global hotkey. Non-modifier parts of the stored value are ignored, which keeps values
		// written by the old (full hotkey) editor working.
		private static bool AreModifiersHeld(string modifiers)
		{
			if (string.IsNullOrWhiteSpace(modifiers))
			{
				return false;
			}

			bool anyModifierRequired = false;

			foreach (string part in modifiers.Split('+'))
			{
				string token = part.Trim();

				switch (token.ToUpperInvariant())
				{
					case "CTRL":
					case "CONTROL":
						if (!ThumbnailManager.IsKeyDown(Keys.ControlKey))
						{
							return false;
						}
						break;
					case "ALT":
					case "MENU":
						if (!ThumbnailManager.IsKeyDown(Keys.Menu))
						{
							return false;
						}
						break;
					case "SHIFT":
						if (!ThumbnailManager.IsKeyDown(Keys.ShiftKey))
						{
							return false;
						}
						break;
					case "WIN":
					case "WINDOWS":
						if (!ThumbnailManager.IsKeyDown(Keys.LWin) && !ThumbnailManager.IsKeyDown(Keys.RWin))
						{
							return false;
						}
						break;
					default:
						continue;
				}

				anyModifierRequired = true;
			}

			return anyModifierRequired;
		}

		public void Start()
		{
			if (this._cycleClientHotkeyHandlers.Count == 0
				&& this._dynamicCycleHotkeyHandlers.Count == 0
				&& this._minimizeAllHotkeyHandlers.Count == 0
				&& this._toggleThumbnailsHotkeyHandlers.Count == 0)
			{
				this.RegisterAllHotkeys();
			}

			this._thumbnailUpdateTimer.Interval = TimeSpan.FromMilliseconds(this._configuration.ThumbnailRefreshPeriod);
			this._thumbnailUpdateTimer.Start();
			this.UpdateClickThroughPolling();
			this.AttachForegroundChangeHook();
			this._characterIndicatorManager.Start();
			this.RefreshThumbnails();
			this.UpdateCycleHotkeyRegistration();
			this.UpdateCharacterIndicator();

			if (this._configuration.EnableAutoSettingsSync)
			{
				// Short delay so startup settles, then sync once (EVE must not be running).
				this._autoSettingsSyncDelayTimer.Stop();
				this._autoSettingsSyncDelayTimer.Interval = TimeSpan.FromMilliseconds(AUTO_SETTINGS_SYNC_STARTUP_DELAY_MS);
				this._autoSettingsSyncDelayTimer.Start();
			}
		}

		public void Stop()
		{
			this._autoSettingsSyncDelayTimer.Stop();
			this._thumbnailUpdateTimer.Stop();
			this._clickThroughPollTimer.Stop();
			this.UnregisterCycleHotkeysForced();
			this.DetachForegroundChangeHook();
			this._characterIndicatorManager.Stop();
			this._dockBar.Dispose();
		}

		private void ThumbnailUpdateTimerTick(object sender, EventArgs e)
		{
			// The timer is created before the config is loaded, and a profile switch can change the
			// period too - so pick up the configured value here rather than only at construction.
			TimeSpan refreshPeriod = TimeSpan.FromMilliseconds(this._configuration.ThumbnailRefreshPeriod);
			if (this._thumbnailUpdateTimer.Interval != refreshPeriod)
			{
				this._thumbnailUpdateTimer.Interval = refreshPeriod;
			}

			this.UpdateThumbnailsList();
			this.RefreshThumbnails();
			this.UpdateCycleHotkeyRegistration();
			this.UpdateCharacterIndicator();
		}

		/// <summary>
		/// Pushes the current thumbnail layout to the character indicator window, grouped into
		/// rows the same way dynamic cycling groups them, so its grid visually matches the
		/// on-screen thumbnail arrangement. Cheap no-op (besides hiding the window) while the
		/// indicator is disabled - see CharacterIndicatorManager.
		/// </summary>
		private void UpdateCharacterIndicator()
		{
			// Unlike dynamic cycling, the indicator keeps cycle-excluded clients in the grid - a
			// square is the only way to toggle exclusion back off, so hiding it here would strand
			// it (shift-click mirrors the same gesture on the real thumbnail). Clients whose
			// thumbnail is switched off on the Clients page are still shown, as ordinary squares.
			List<KeyValuePair<IntPtr, IThumbnailView>> candidates = this._thumbnailViews.ToList();

			List<List<KeyValuePair<IntPtr, IThumbnailView>>> rows = ThumbnailManager.GroupThumbnailsIntoRows(candidates);

			List<IReadOnlyList<CharacterIndicatorCell>> indicatorRows = rows
				.OrderBy(row => row.Min(x => x.Value.ThumbnailLocation.Y))
				.Select(row => (IReadOnlyList<CharacterIndicatorCell>)row
					.OrderBy(x => x.Value.ThumbnailLocation.X)
					.Select(x => new CharacterIndicatorCell(
						x.Key,
						x.Value.Title,
						x.Key == this._activeClient.Handle,
						x.Value.IsExcludedFromCycleGroup))
					.ToList())
				.ToList();

			this._characterIndicatorManager.UpdateLayout(
				indicatorRows,
				this.IsForegroundATrackedClientWindow(eveClientsOnly: this._configuration.CharacterIndicatorOnlyWhenEveActive));
		}

		private async void AutoSettingsSyncDelayTimer_Tick(object sender, EventArgs e)
		{
			this._autoSettingsSyncDelayTimer.Stop();

			EveSettingsSyncReport report;
			string skipReason;
			try
			{
				// Settings checks (and pruning missing destinations) on the UI thread, which owns the
				// settings; the file parsing and copying on a background thread so the UI doesn't freeze.
				EveAutoSettingsSyncRunner.AutoSyncPlan plan = EveAutoSettingsSyncRunner.TryPrepare(this._configuration, out skipReason);
				await this._mediator.Send(new SaveConfiguration()); // pruning may have changed the settings

				report = plan == null
					? null
					: await System.Threading.Tasks.Task.Run(() => EveAutoSettingsSyncRunner.Execute(plan, "startup", out skipReason));
			}
			catch (Exception ex)
			{
				report = null;
				skipReason = ex.Message;
			}

			if (report == null)
			{
				if (!string.IsNullOrEmpty(skipReason))
				{
					EveAutoSettingsSyncRunner.AppendLog("startup", null, skipReason);
					this.AutoSettingsSyncStatusReported?.Invoke(false, "Auto sync failed: " + skipReason);
				}
				return;
			}

			if (report.FilesSynced <= 0)
			{
				string detail = report.Warnings.Count > 0
					? report.Warnings[0]
					: "No files synced.";
				this.AutoSettingsSyncStatusReported?.Invoke(false, "Auto sync failed: " + detail);
				return;
			}

			this.AutoSettingsSyncStatusReported?.Invoke(
				true,
				$"Auto sync OK — {report.FilesSynced} file(s) synced.");
		}

		private async void UpdateThumbnailsList()
		{
			this._processMonitor.GetUpdatedProcesses(out ICollection<IProcessInfo> addedProcesses, out ICollection<IProcessInfo> updatedProcesses, out ICollection<IProcessInfo> removedProcesses);

			List<string> viewsAdded = new List<string>();
			List<string> viewsRemoved = new List<string>();

			foreach (IProcessInfo process in addedProcesses)
			{
				Size initialSize = this._configuration.PerClientThumbnailSize.TryGetValue(process.Title, out Size perClientSize)
					? perClientSize
					: this._configuration.ThumbnailSize;

				IThumbnailView view = this._thumbnailViewFactory.Create(process.Handle, process.Title, initialSize, process.IsExternalApp, process.BaseTitle, process.IsEveClient);
				view.IsOverlayEnabled = this._configuration.ShowThumbnailOverlays;
				view.IsExcludedFromCycleGroup = this._configuration.CycleGroupExclusions.TryGetValue(process.Title, out bool isExcluded) && isExcluded;
				// Title (and its indicator draw) was already set by the factory before we knew the restored exclusion state above.
				view.SetCycleGroupIndicator(view.IsExcludedFromCycleGroup, this._configuration.CycleGroupIndicatorAnchor);
				view.SetFrames(this._configuration.ShowThumbnailFrames);
				// Max/Min size limitations should be set AFTER the frames are disabled
				// Otherwise thumbnail window will be unnecessary resized
				view.SetSizeLimitations(this._configuration.ThumbnailMinimumSize, this._configuration.ThumbnailMaximumSize);
				view.SetTopMost(this._configuration.ShowThumbnailsAlwaysOnTop);
				view.SetClickThrough(this._clickThroughActive);

				view.ThumbnailLocation = this.IsManageableThumbnail(view)
											? this.ResolveThumbnailLocation(view, this._activeClient.Title, this.GetSpawnLocation(this._configuration.NewPreviewSpawnLocation))
											: this.GetSpawnLocation(this._configuration.LoginThumbnailLocation);

				if (!process.IsExternalApp)
				{
					this.UpdateClientMetadata(process.Handle, process.Title);
				}

				this._thumbnailViews.Add(view.Id, view);

				view.ThumbnailResized = this.ThumbnailViewResized;
				view.ThumbnailMoved = this.ThumbnailViewMoved;
				view.ThumbnailFocused = this.ThumbnailViewFocused;
				view.ThumbnailLostFocus = this.ThumbnailViewLostFocus;
				view.ThumbnailActivated = this.ThumbnailActivated;
				view.ThumbnailDeactivated = this.ThumbnailDeactivated;
				view.ThumbnailFocusedOverwatchToggle = this._configuration.EnableOverwatchMode
					? this.ThumbnailToggleFocusedOverwatch
					: null;

				view.ThumbnailToggleCycleGroup = this.ThumbnailToggleCycleGroup;

				view.RegisterHotkey(this._configuration.GetClientHotkey(view.Title));

				this.ApplyClientLayout(view);
				this.ApplyCaptionBar(view);

				if (view.Title != ThumbnailManager.DEFAULT_CLIENT_TITLE)
				{
					viewsAdded.Add(view.Title);
				}
			}

			foreach (IProcessInfo process in updatedProcesses)
			{
				this._thumbnailViews.TryGetValue(process.Handle, out IThumbnailView view);

				if (view == null)
				{
					// Something went terribly wrong
					continue;
				}

				if (process.Title != view.Title || process.BaseTitle != view.BaseTitle) // update thumbnail title
				{
					bool wasLoginClient = view.Title == ThumbnailManager.DEFAULT_CLIENT_TITLE;

					viewsRemoved.Add(view.Title);
					view.BaseTitle = process.BaseTitle;
					view.Title = process.Title;
					viewsAdded.Add(view.Title);

					view.RegisterHotkey(this._configuration.GetClientHotkey(process.Title));

					// A client that just left the login screen was placed as a login thumbnail.
					// Re-resolve its position so a character without a saved layout lands on the
					// configured spawn anchor instead of staying on the login spot forever.
					if (wasLoginClient && this.IsManageableThumbnail(view))
					{
						view.ThumbnailLocation = this.ResolveThumbnailLocation(view, this._activeClient.Title, this.GetSpawnLocation(this._configuration.NewPreviewSpawnLocation));
					}

					this.ApplyClientLayout(view);
					this.ApplyCaptionBar(view);
				}

				if (!process.IsExternalApp)
				{
					this.UpdateClientMetadata(process.Handle, process.Title);
				}
			}

			foreach (IProcessInfo process in removedProcesses)
			{
				this._windowAccountIds.Remove(process.Handle);
				this._launchCharacterIdBound.Remove(process.Handle);
				EveClientMetadataReader.Forget(process.Handle);

				IThumbnailView view = this._thumbnailViews[process.Handle];

				this._thumbnailViews.Remove(view.Id);
				if (view.Title != ThumbnailManager.DEFAULT_CLIENT_TITLE)
				{
					viewsRemoved.Add(view.Title);
				}

				view.UnregisterHotkey();

				view.ThumbnailResized = null;
				view.ThumbnailMoved = null;
				view.ThumbnailFocused = null;
				view.ThumbnailLostFocus = null;
				view.ThumbnailActivated = null;
				view.ThumbnailDeactivated = null;
				view.ThumbnailFocusedOverwatchToggle = null;
				view.ThumbnailToggleCycleGroup = null;

				if (process.Handle == this._focusedOverwatchThumbnailId)
				{
					this._focusedOverwatchThumbnailId = IntPtr.Zero;
				}

				view.Close();
			}

			if ((viewsAdded.Count > 0) || (viewsRemoved.Count > 0))
			{
				await this._mediator.Publish(new ThumbnailListUpdated(viewsAdded, viewsRemoved));
			}
		}

		private void RefreshThumbnails()
		{
			IntPtr foregroundWindowHandle = this._windowManager.GetForegroundWindowHandle();

			// The foreground window can be NULL in certain circumstances, such as when a window is losing activation.
			// It is safer to just skip this refresh round than to do something while the system state is undefined
			if (foregroundWindowHandle == IntPtr.Zero)
			{
				return;
			}

			// Check if the foreground window handle is one of the known handles for client windows or their thumbnails
			bool isClientWindow = this.IsClientWindowActive(foregroundWindowHandle);
			bool isMainWindowActive = this.IsMainWindowActive(foregroundWindowHandle);

			// A fullscreen EVE client makes itself always-on-top when it's activated, which puts it above
			// the thumbnails (also always-on-top). Put them back on top whenever a client comes to the
			// front. EVE-O did this as a side effect of WinForms re-applying TopMost on every refresh.
			if (foregroundWindowHandle != this._lastForegroundWindowHandle)
			{
				this._lastForegroundWindowHandle = foregroundWindowHandle;
				if (isClientWindow && !this._isHoverEffectActive)
				{
					foreach (IThumbnailView view in this._thumbnailViews.Values)
					{
						view.ReassertTopMost();
					}
				}
			}

			string foregroundWindowTitle = null;

			if (foregroundWindowHandle == this._activeClient.Handle)
			{
				foregroundWindowTitle = this._activeClient.Title;
			}
			else if (this._thumbnailViews.TryGetValue(foregroundWindowHandle, out IThumbnailView foregroundView))
			{
				// This code will work only on Alt+Tab switch between clients
				foregroundWindowTitle = foregroundView.Title;
			}
			else if (!isClientWindow)
			{
				this._externalApplication = foregroundWindowHandle;
			}

			// No need to minimize EVE clients when switching out to non-EVE window (like thumbnail)
			// Skip foreground-driven active-client updates briefly after a hotkey/click activation.
			// Otherwise a failed or delayed SetForegroundWindow makes the next refresh snap back
			// to the previous client (highlight/UI flips forward then immediately back).
			if (!string.IsNullOrEmpty(foregroundWindowTitle) && !this.IsWithinActivationGracePeriod())
			{
				this.SwitchActiveClient(foregroundWindowHandle, foregroundWindowTitle);
			}

			bool hideAllThumbnails = this._configuration.HideThumbnailsOnLostFocus && !(isClientWindow || isMainWindowActive);

			// Wait for some time before hiding all previews
			if (hideAllThumbnails)
			{
				this._hideThumbnailsDelay--;
				if (this._hideThumbnailsDelay > 0)
				{
					hideAllThumbnails = false; // Postpone the 'hide all' operation
				}
				else
				{
					this._hideThumbnailsDelay = 0; // Stop the counter
				}
			}
			else
			{
				this._hideThumbnailsDelay = this._configuration.HideThumbnailsDelay; // Reset the counter
			}

			// Manual toggle (hotkey) hides all thumbnails immediately, bypassing the focus-loss delay above.
			hideAllThumbnails = hideAllThumbnails || this._manualHideAllThumbnails;

			// Periodic DWM unregister/re-register was expensive and unnecessary; only refresh lightly.
			const bool forceRefresh = false;

			this.DisableViewEvents();

			if (this._configuration.ShowSystemNameOnThumbnail)
			{
				// Reads the chat logs in the background; SystemsChanged brings any news straight back.
				this._locationService.RequestRefresh(this._thumbnailViews.Values
					.Where(view => !view.IsExternalApp && view.Title != DEFAULT_CLIENT_TITLE)
					.Select(view => (view.Title, this._configuration.TryGetCharacterId(view.Title, out long characterId) ? characterId : 0L))
					.ToList());
			}

			// Snap thumbnail
			// No need to update Thumbnails while one of them is highlighted
			if ((!this._isHoverEffectActive) && this.TryDequeueLocationChange(out var locationChange))
			{
				if (this._thumbnailViews.TryGetValue(locationChange.Handle, out var view))
				{
					this.RaiseThumbnailLocationUpdatedNotification(view.Title);
				}
				else
				{
					this.RaiseThumbnailLocationUpdatedNotification(locationChange.Title);
				}
			}

			// Hide, show, resize and move - update ZoomAnchor setting
			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				IThumbnailView view = entry.Value;
				// update ZoomAnchor regardless
				view.ClientZoomAnchor = this._configuration.GetZoomAnchor(view.Title, this._configuration.ThumbnailZoomAnchor);

				this.UpdateSystemName(view);


				if (hideAllThumbnails || this._configuration.IsThumbnailDisabled(view.Title))
				{
					if (view.IsActive)
					{
						view.Hide();
					}
					continue;
				}

				if (this._configuration.HideActiveClientThumbnail && (view.Id == this._activeClient.Handle) && view.Id != this._focusedOverwatchThumbnailId)
				{
					if (view.IsActive)
					{
						view.Hide();
					}
					continue;
				}

				if (this._configuration.HideLoginClientThumbnail && (view.Title == DEFAULT_CLIENT_TITLE ))
				{
					if (view.IsActive)
					{
						view.Hide();
					}
					continue;
				}

				// No need to update Thumbnails while one of them is highlighted
				if (!this._isHoverEffectActive)
				{
					bool isFocusedOverwatch = this._focusedOverwatchThumbnailId != IntPtr.Zero && view.Id == this._focusedOverwatchThumbnailId;

					// Do not even move thumbnails with default caption
					if (this.IsManageableThumbnail(view) && !isFocusedOverwatch)
					{
						string layoutActiveClient = this.GetLayoutActiveClientForThumbnail(view);
						view.SetSizeLimitations(this._configuration.ThumbnailMinimumSize, this._configuration.ThumbnailMaximumSize);
						if (view.Id != this._thumbnailDragHandle)
						{
							Point location = this.ResolveThumbnailLocation(view, layoutActiveClient);
							if (view.ThumbnailLocation != location)
							{
								view.ThumbnailLocation = location;
							}
						}

						Size size = this._configuration.GetThumbnailSize(view.Title, layoutActiveClient, view.ThumbnailSize);
						if (view.ThumbnailSize != size)
						{
							view.ThumbnailSize = size;
						}
					}
					else if (isFocusedOverwatch)
					{
						Size overwatchMaximumClient = ThumbnailManager.MaximumClientSizeForFocusedOverwatch(
							this._configuration.ThumbnailMaximumSize,
							this._configuration.FocusedThumbnailSize);
						view.SetSizeLimitations(this._configuration.ThumbnailMinimumSize, overwatchMaximumClient);
						if (view.ThumbnailLocation != this._configuration.FocusedThumbnailLocation)
						{
							view.ThumbnailLocation = this._configuration.FocusedThumbnailLocation;
						}

						if (view.ThumbnailSize != this._configuration.FocusedThumbnailSize)
						{
							view.ThumbnailSize = this._configuration.FocusedThumbnailSize;
						}
					}

					view.SetOpacity(this._configuration.ThumbnailOpacity);

					if (this._focusedOverwatchThumbnailId != IntPtr.Zero)
					{
						view.SetTopMost(view.Id == this._focusedOverwatchThumbnailId);
					}
					else
					{
						view.SetTopMost(this._configuration.ShowThumbnailsAlwaysOnTop);
					}
				}

				if (view.IsOverlayEnabled != this._configuration.ShowThumbnailOverlays)
				{
					view.IsOverlayEnabled = this._configuration.ShowThumbnailOverlays;
				}

				view.SetHighlight(
					this._configuration.EnableActiveClientHighlight && (view.Id == this._activeClient.Handle), 
					this._configuration.ActiveClientHighlightThickness);

				if (!view.IsActive)
				{
					view.Show();
				}
				else
				{
					view.Refresh(forceRefresh);
				}
			}

			this.EnableViewEvents();
			this.UpdateThumbnailDockBar();
		}

		private void UpdateThumbnailDockBar()
		{
			if (this._thumbnailDragHandle != IntPtr.Zero || this._isHoverEffectActive)
			{
				return;
			}

			this._dockBar.Update(this._thumbnailViews.Values, this._configuration.ReserveThumbnailStrip);
		}

		private void UpdateSystemName(IThumbnailView view)
		{
			if (this._configuration.ShowSystemNameOnThumbnail
				&& view.IsEveClient
				&& view.Title != DEFAULT_CLIENT_TITLE)
			{
				this._configuration.TryGetCharacterId(view.Title, out long characterId);
				if (this._locationService.TryGetSystem(view.Title, characterId, out string systemName))
				{
					view.SetSystemName(systemName);
				}
				else
				{
					view.SetSystemName(null);
				}
			}
			else
			{
				view.SetSystemName(null);
			}
		}

		/// <summary>The chat log reader found a client in a new system: show it now rather than on the next tick.</summary>
		private void LocationService_SystemsChanged()
		{
			UiThread.Run(() =>
			{
				foreach (IThumbnailView view in this._thumbnailViews.Values)
				{
					this.UpdateSystemName(view);
				}
			});
		}

		public void UpdateThumbnailsSize()
		{
			this.SetThumbnailsSize(this._configuration.ThumbnailSize);
		}
		public void UpdateOverlayLabels()
		{
			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				entry.Value.SetOverlayLabel();
			}
		}

		public void UpdateCycleGroupIndicator()
		{
			this.SetCycleGroupIndicator(this._configuration.CycleGroupIndicatorAnchor);
		}

		private void SetCycleGroupIndicator(ZoomAnchor anchor)
		{
			this.DisableViewEvents();

			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				entry.Value.SetCycleGroupIndicator(entry.Value.IsExcludedFromCycleGroup, anchor);
				entry.Value.Refresh(false);
			}

			this.EnableViewEvents();
		}

		private void SetThumbnailsSize(Size size)
		{
			this.DisableViewEvents();

			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				if (this._focusedOverwatchThumbnailId != IntPtr.Zero && entry.Key == this._focusedOverwatchThumbnailId)
				{
					continue;
				}

				entry.Value.ThumbnailSize = size;
				entry.Value.Refresh(false);
			}

			this.EnableViewEvents();
		}

		public void UpdateThumbnailFrames()
		{
			this.DisableViewEvents();

			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				entry.Value.SetFrames(this._configuration.ShowThumbnailFrames);
				ApplyCaptionBar(entry.Value);
				entry.Value.SetPreventPreviews();
			}

			this.EnableViewEvents();
		}

		public void RefreshPortraitOverlays()
		{
			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				entry.Value.RefreshPortraitOverlay();
			}
		}

		private void EnableViewEvents()
		{
			this._ignoreViewEvents = false;
		}

		private void DisableViewEvents()
		{
			this._ignoreViewEvents = true;
		}

		private void SwitchActiveClient(IntPtr foregroundClientHandle, string foregroundClientTitle)
		{
			// Check if any actions are needed
			if (this._activeClient.Handle == foregroundClientHandle)
			{
				return;
			}

			// Minimize the currently active client if needed
			bool activeIsApp = this._thumbnailViews.TryGetValue(this._activeClient.Handle, out IThumbnailView activeView) && activeView.IsExternalApp;
			if (this._configuration.MinimizeInactiveClients && !activeIsApp && !this._configuration.IsPriorityClient(this._activeClient.Title))
			{
				this._windowManager.MinimizeWindow(this._activeClient.Handle, this._configuration.WindowsAnimationStyle, false);
				this._windowManager.ActivateWindow(foregroundClientHandle, this._configuration.WindowsAnimationStyle);
			}

			this._activeClient = (foregroundClientHandle, foregroundClientTitle);

			// Every path that changes the active client funnels through here (hotkey cycling,
			// thumbnail clicks, foreground reconciliation) - update the indicator right now
			// instead of waiting for the next timer tick, so it tracks the real window swap
			// instantly instead of visibly lagging behind it.
			this.UpdateCharacterIndicator();
		}

		private void BeginActivationGracePeriod()
		{
			this._activationGraceUntilUtc = DateTime.UtcNow.AddMilliseconds(ThumbnailManager.ACTIVATION_GRACE_PERIOD_MS);
		}

		private bool IsWithinActivationGracePeriod()
		{
			return DateTime.UtcNow < this._activationGraceUntilUtc;
		}

		/// <summary>
		/// Align _activeClient with the OS foreground window before computing the next cycle target.
		/// Prevents cycling from a stale "logical" active client after a failed focus switch. Skipped
		/// during the activation grace period so a foreground poll can't undo an activation that's
		/// still in flight - use ReconcileActiveClientWithRealForeground to correct immediately once
		/// an activation is confirmed to have actually failed.
		/// </summary>
		private void SyncActiveClientFromForeground()
		{
			if (this.IsWithinActivationGracePeriod())
			{
				return;
			}

			this.ReconcileActiveClientWithRealForeground();
		}

		/// <summary>
		/// Unconditionally matches _activeClient (and therefore the highlight) to whatever Windows
		/// actually reports as the foreground window right now, ignoring the activation grace period.
		/// </summary>
		private void ReconcileActiveClientWithRealForeground()
		{
			IntPtr foregroundWindowHandle = this._windowManager.GetForegroundWindowHandle();
			if (foregroundWindowHandle == IntPtr.Zero)
			{
				return;
			}

			if (foregroundWindowHandle == this._activeClient.Handle)
			{
				return;
			}

			if (this._thumbnailViews.TryGetValue(foregroundWindowHandle, out IThumbnailView foregroundView))
			{
				this.SwitchActiveClient(foregroundWindowHandle, foregroundView.Title);
				this.RefreshThumbnails();
				return;
			}

			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				if (entry.Value.IsKnownHandle(foregroundWindowHandle))
				{
					this.SwitchActiveClient(entry.Key, entry.Value.Title);
					this.RefreshThumbnails();
					return;
				}
			}
		}

		private void ThumbnailViewFocused(IntPtr id)
		{
			if (this._focusedOverwatchThumbnailId != IntPtr.Zero)
			{
				return;
			}

			if (this._isHoverEffectActive)
			{
				return;
			}

			this._isHoverEffectActive = true;
			this._hoverZoomThumbnailId = id;

			IThumbnailView view = this._thumbnailViews[id];

			view.SetTopMost(true);
			view.SetOpacity(1.0);

			if (this._configuration.ThumbnailZoomEnabled && !view.IsPreventPreviews())
			{
				this.ThumbnailZoomIn(view);
			}
		}

		private void ThumbnailViewLostFocus(IntPtr id)
		{
			if (!this._isHoverEffectActive)
			{
				return;
			}

			IThumbnailView view = this._thumbnailViews[id];

			if (this._configuration.ThumbnailZoomEnabled)
			{
				this.ThumbnailZoomOut(view);
			}

			view.SetOpacity(this._configuration.ThumbnailOpacity);

			this._isHoverEffectActive = false;
			this._hoverZoomThumbnailId = IntPtr.Zero;
		}

		public void ApplyOverwatchSettings()
		{
			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				entry.Value.ThumbnailFocusedOverwatchToggle = this._configuration.EnableOverwatchMode
					? this.ThumbnailToggleFocusedOverwatch
					: null;
			}

			if (this._configuration.EnableOverwatchMode)
			{
				return;
			}

			if (this._focusedOverwatchThumbnailId == IntPtr.Zero)
			{
				return;
			}

			this._focusedOverwatchThumbnailId = IntPtr.Zero;
			this.RefreshThumbnails();
		}

		private void ThumbnailToggleFocusedOverwatch(IntPtr id)
		{
			if (!this._configuration.EnableOverwatchMode)
			{
				return;
			}

			if (!this._thumbnailViews.TryGetValue(id, out IThumbnailView view))
			{
				return;
			}

			if (!this.IsManageableThumbnail(view))
			{
				return;
			}

			if (this._isHoverEffectActive && this._hoverZoomThumbnailId != IntPtr.Zero)
			{
				this.ThumbnailViewLostFocus(this._hoverZoomThumbnailId);
			}

			if (this._focusedOverwatchThumbnailId == id)
			{
				this._focusedOverwatchThumbnailId = IntPtr.Zero;
			}
			else
			{
				this._focusedOverwatchThumbnailId = id;
			}

			this.RefreshThumbnails();
		}

		private void ThumbnailActivated(IntPtr id)
		{
			IThumbnailView view = this._thumbnailViews[id];

			// ForegroundActivator.Activate just enqueues a request and fires a synthetic key press -
			// it doesn't block, so there's no need to hop to a background thread for it (that hop
			// was also a source of ordering races when a click landed near a hotkey-driven cycle).
			this.SwitchActiveClient(view.Id, view.Title);
			this.BeginActivationGracePeriod();
			this.UpdateClientLayouts();
			this.RefreshThumbnails();

			this._windowManager.ActivateWindow(view.Id, this._configuration.WindowsAnimationStyle, this.OnActivationConfirmed);
		}

		private void ThumbnailDeactivated(IntPtr id, bool switchOut)
		{
			if (switchOut)
			{
				this._windowManager.ActivateWindow(this._externalApplication, this._configuration.WindowsAnimationStyle);
			}
			else
			{
				if (!this._thumbnailViews.TryGetValue(id, out IThumbnailView view))
				{
					return;
				}

				this._windowManager.MinimizeWindow(view.Id, this._configuration.WindowsAnimationStyle, true);
				this.RefreshThumbnails();
			}
		}

		private async void ThumbnailToggleCycleGroup(IntPtr id)
		{
			var view = GetClientByPointer(id);
			if ( view != null )
			{
				view.IsExcludedFromCycleGroup = !view.IsExcludedFromCycleGroup;
				view.SetCycleGroupIndicator(view.IsExcludedFromCycleGroup, _configuration.CycleGroupIndicatorAnchor);

				if (view.Title != ThumbnailManager.DEFAULT_CLIENT_TITLE)
				{
					this._configuration.CycleGroupExclusions[view.Title] = view.IsExcludedFromCycleGroup;
					await this._mediator.Send(new SaveConfiguration());
				}
			}
			this.RefreshThumbnails();
		}


		private async void ThumbnailViewResized(IntPtr id)
		{
			if (this._ignoreViewEvents)
			{
				return;
			}

			IThumbnailView view = this._thumbnailViews[id];

			if (this._focusedOverwatchThumbnailId != IntPtr.Zero)
			{
				view.Refresh(false);
				return;
			}

			this.SetThumbnailsSize(view.ThumbnailSize);

			view.Refresh(false);

			await this._mediator.Publish(new ThumbnailActiveSizeUpdated(view.ThumbnailSize));
		}

		public void SnapThumbnail(IntPtr thumbnailId)
		{
			if (!this.IsThumbnailEdgeSnapEnabled() || !this._thumbnailViews.TryGetValue(thumbnailId, out IThumbnailView view))
			{
				return;
			}

			this.DisableViewEvents();
			this.SnapThumbnailView(view);
			this.EnableViewEvents();
		}

		public void NotifyThumbnailDragStarted(IntPtr thumbnailId)
		{
			this._thumbnailDragHandle = thumbnailId;
		}

		public void NotifyThumbnailDragEnded(IntPtr thumbnailId)
		{
			if (this._thumbnailDragHandle == thumbnailId)
			{
				this._thumbnailDragHandle = IntPtr.Zero;
				this.UpdateThumbnailDockBar();
			}
		}

		private string GetLayoutActiveClientForThumbnail(IThumbnailView view)
		{
			if (!string.IsNullOrEmpty(this._activeClient.Title) && this._activeClient.Title != ThumbnailManager.DEFAULT_CLIENT_TITLE)
			{
				return this._activeClient.Title;
			}

			return view.Title;
		}

		private void ThumbnailViewMoved(IntPtr id)
		{
			if (this._ignoreViewEvents)
			{
				return;
			}

			if (this._focusedOverwatchThumbnailId == id)
			{
				this._thumbnailViews[id].Refresh(false);
				return;
			}

			IThumbnailView view = this._thumbnailViews[id];
			this.ApplyAccountGroupedLocation(view);
			view.Refresh(false);
			this.EnqueueLocationChange(view);
		}

		private bool TryGetClientForWindow(IntPtr windowHandle, out IntPtr clientHandle, out string clientTitle)
		{
			clientHandle = IntPtr.Zero;
			clientTitle = null;

			if (windowHandle == IntPtr.Zero)
			{
				return false;
			}

			if (this._thumbnailViews.TryGetValue(windowHandle, out IThumbnailView directView))
			{
				clientHandle = windowHandle;
				clientTitle = directView.Title;
				return true;
			}

			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				if (!entry.Value.IsKnownHandle(windowHandle))
				{
					continue;
				}

				clientHandle = entry.Key;
				clientTitle = entry.Value.Title;
				return true;
			}

			return false;
		}

		// Checks whether currently active window belongs to a tracked client or its thumbnail
		private bool IsClientWindowActive(IntPtr windowHandle, bool eveClientsOnly = false)
		{
			if (windowHandle == IntPtr.Zero)
			{
				return false;
			}

			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				IThumbnailView view = entry.Value;

				if (eveClientsOnly && !view.IsEveClient)
				{
					continue;
				}

				if (view.IsKnownHandle(windowHandle))
				{
					return true;
				}
			}

			return false;
		}

		// Check whether the currently active window belongs to EVE-F-Preview itself
		private bool IsMainWindowActive(IntPtr windowHandle)
		{
			return (this._processMonitor.GetMainProcess().Handle == windowHandle);
		}

		private void ThumbnailZoomIn(IThumbnailView view)
		{
			this.DisableViewEvents();

			view.ZoomIn(ViewZoomAnchorConverter.Convert(view.ClientZoomAnchor), this._configuration.ThumbnailZoomFactor);
			view.Refresh(false);

			this.EnableViewEvents();
		}

		private void ThumbnailZoomOut(IThumbnailView view)
		{
			this.DisableViewEvents();

			view.ZoomOut();
			view.Refresh(false);

			this.EnableViewEvents();
		}

		private bool IsThumbnailEdgeSnapEnabled()
		{
			return this._configuration.ThumbnailSnapToEdges || this._configuration.EnableThumbnailSnap;
		}

		private void SnapThumbnailView(IThumbnailView view)
		{
			if (!this.IsThumbnailEdgeSnapEnabled())
			{
				return;
			}

			int x = view.ThumbnailLocation.X;
			int y = view.ThumbnailLocation.Y;
			int width = view.ThumbnailSize.Width;
			int height = view.ThumbnailSize.Height;
			int right = x + width;
			int bottom = y + height;

			int thresholdX = Math.Max(24, width / 8);
			int thresholdY = Math.Max(24, height / 8);

			int deltaX = 0;
			int deltaY = 0;
			int bestDistanceX = thresholdX + 1;
			int bestDistanceY = thresholdY + 1;

			Rectangle virtualScreen = DisplayMonitors.VirtualScreen;
			this.ConsiderSnapDelta(virtualScreen.Left - x, ref deltaX, ref bestDistanceX, thresholdX);
			this.ConsiderSnapDelta(virtualScreen.Right - right, ref deltaX, ref bestDistanceX, thresholdX);
			this.ConsiderSnapDelta(virtualScreen.Top - y, ref deltaY, ref bestDistanceY, thresholdY);
			this.ConsiderSnapDelta(virtualScreen.Bottom - bottom, ref deltaY, ref bestDistanceY, thresholdY);

			foreach (Rectangle bounds in DisplayMonitors.GetMonitorBounds())
			{
				this.ConsiderSnapDelta(bounds.Left - x, ref deltaX, ref bestDistanceX, thresholdX);
				this.ConsiderSnapDelta(bounds.Right - right, ref deltaX, ref bestDistanceX, thresholdX);
				this.ConsiderSnapDelta(bounds.Top - y, ref deltaY, ref bestDistanceY, thresholdY);
				this.ConsiderSnapDelta(bounds.Bottom - bottom, ref deltaY, ref bestDistanceY, thresholdY);
			}

			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				IThumbnailView other = entry.Value;
				if (other.Id == view.Id)
				{
					continue;
				}

				int otherX = other.ThumbnailLocation.X;
				int otherY = other.ThumbnailLocation.Y;
				int otherRight = otherX + other.ThumbnailSize.Width;
				int otherBottom = otherY + other.ThumbnailSize.Height;

				this.ConsiderSnapDelta(otherX - x, ref deltaX, ref bestDistanceX, thresholdX);
				this.ConsiderSnapDelta(otherRight - x, ref deltaX, ref bestDistanceX, thresholdX);
				this.ConsiderSnapDelta(otherX - right, ref deltaX, ref bestDistanceX, thresholdX);
				this.ConsiderSnapDelta(otherRight - right, ref deltaX, ref bestDistanceX, thresholdX);

				this.ConsiderSnapDelta(otherY - y, ref deltaY, ref bestDistanceY, thresholdY);
				this.ConsiderSnapDelta(otherBottom - y, ref deltaY, ref bestDistanceY, thresholdY);
				this.ConsiderSnapDelta(otherY - bottom, ref deltaY, ref bestDistanceY, thresholdY);
				this.ConsiderSnapDelta(otherBottom - bottom, ref deltaY, ref bestDistanceY, thresholdY);
			}

			if (deltaX == 0 && deltaY == 0)
			{
				return;
			}

			view.ThumbnailLocation = new Point(x + deltaX, y + deltaY);
			this.ApplyAccountGroupedLocation(view);
			this.PersistThumbnailLocation(view);
			this.RaiseThumbnailLocationUpdatedNotification(view.Title);
		}

		private void ConsiderSnapDelta(int delta, ref int chosenDelta, ref int bestDistance, int threshold)
		{
			int distance = Math.Abs(delta);
			if (distance <= threshold && distance < bestDistance)
			{
				bestDistance = distance;
				chosenDelta = delta;
			}
		}
		private bool SetWindowStyle(IThumbnailView view, UInt32 styleToChange, bool remove)
		{
			IntPtr handle = view.Id;
			uint style = User32NativeMethods.GetWindowLong(handle, InteropConstants.GWL_STYLE);
			if (((style & styleToChange) == styleToChange) && remove == true)
			{
				style = style & ~styleToChange;
				User32NativeMethods.SetWindowLong(handle, InteropConstants.GWL_STYLE, style);
				return true;
			}
			if (((style & styleToChange) != styleToChange) && remove == false)
			{
				style = style | styleToChange;
				User32NativeMethods.SetWindowLong(handle, InteropConstants.GWL_STYLE, style);
				return true;
			}
			return false;
		}
		private void ApplyCaptionBar(IThumbnailView view)
		{
			// Window styling and layout tracking are EVE client features - other programs' windows are left alone.
			if (view.Title == ThumbnailManager.DEFAULT_CLIENT_TITLE || view.IsExternalApp) return;

			bool enable = this._configuration.HideCaptionOnClients;

			// "Hide caption bar" is a one-way opt-in: hide it when asked, but never force it back on
			// when the setting is off. It used to do both - unchecked actively ADDED WS_CAPTION /
			// WS_THICKFRAME to any window missing them, on every refresh, fighting EVE's own window
			// mode. A client running EVE's borderless "Fixed Window" mode deliberately has neither
			// style; forcing them back on shrinks its client area out from under a renderer already
			// sized for the borderless rect - "hide caption bar unchecked" should mean "leave EVE's
			// own window styling alone", not "force a caption onto it".
			if (!enable)
			{
				return;
			}

			IntPtr handle = view.Id;
			bool changed = false;
			changed = changed | SetWindowStyle(view, InteropConstants.WS_CAPTION, true);
			changed = changed | SetWindowStyle(view, InteropConstants.WS_THICKFRAME, true);

			if (changed)
			{
				// SetWindowLong alone doesn't take effect for frame-affecting styles like these -
				// without a SWP_FRAMECHANGED nudge, Windows keeps using the window's old non-client
				// metrics, so the OS-reported client area no longer matches what EVE's own renderer
				// thinks it's drawing into. That mismatch is exactly what looked like "stuck zoomed
				// in": EVE keeps its existing swap chain sized for the pre-toggle client rect, and
				// nothing but a full re-init (resolution change, fullscreen toggle, or a fresh launch
				// with the caption never touched) makes it recompute.
				WindowNativeMethods.SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0,
					WindowNativeMethods.SWP_NOMOVE | WindowNativeMethods.SWP_NOSIZE | WindowNativeMethods.SWP_NOZORDER
					| WindowNativeMethods.SWP_NOACTIVATE | WindowNativeMethods.SWP_FRAMECHANGED);
			}
		}
		private void ApplyClientLayout(IThumbnailView view)
		{
			IntPtr clientHandle = view.Id;
			string clientTitle = view.Title;

			if (!this._configuration.EnableClientLayoutTracking || view.IsExternalApp)
			{
				return;
			}

			// No need to apply layout for not yet logged-in clients
			if (clientTitle == ThumbnailManager.DEFAULT_CLIENT_TITLE)
			{
				return;
			}

			ClientLayout clientLayout = this._configuration.GetClientLayout(clientTitle);

			if (clientLayout == null)
			{
				return;
			}

			if (clientLayout.IsMaximized)
			{
				this._windowManager.MaximizeWindow(clientHandle);
			}
			else
			{
				this._windowManager.MoveWindow(clientHandle, clientLayout.X, clientLayout.Y, clientLayout.Width, clientLayout.Height);
			}
		}

		private void UpdateClientLayouts()
		{
			if (!this._configuration.EnableClientLayoutTracking)
			{
				return;
			}

			bool changed = false;

			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				IThumbnailView view = entry.Value;

				// No need to save layout for not yet logged-in clients (or for other programs)
				if (view.Title == ThumbnailManager.DEFAULT_CLIENT_TITLE || view.IsExternalApp)
				{
					continue;
				}

				(int Left, int Top, int Right, int Bottom) position = this._windowManager.GetWindowPosition(view.Id);
				int width = Math.Abs(position.Right - position.Left);
				int height = Math.Abs(position.Bottom - position.Top);

				var isMaximized = this._windowManager.IsWindowMaximized(view.Id);

				if (!(isMaximized || this.IsValidWindowPosition(position.Left, position.Top, width, height)))
				{
					continue;
				}

				ClientLayout previous = this._configuration.GetClientLayout(view.Title);
				if (previous != null
					&& previous.X == position.Left && previous.Y == position.Top
					&& previous.Width == width && previous.Height == height
					&& previous.IsMaximized == isMaximized)
				{
					continue;
				}

				this._configuration.SetClientLayout(view.Title, new ClientLayout(position.Left, position.Top, width, height, isMaximized));
				changed = true;
			}

			if (changed)
			{
				this._mediator.Send(new SaveConfiguration());
			}
		}

		private void EnqueueLocationChange(IThumbnailView view)
		{
			string activeClientTitle = this.GetLayoutActiveClientForThumbnail(view);
			this.PersistThumbnailLocation(view);

			lock (this._locationChangeNotificationSyncRoot)
			{
				if (this._enqueuedLocationChangeNotification.Handle == IntPtr.Zero)
				{
					this._enqueuedLocationChangeNotification = (view.Id, view.Title, activeClientTitle, view.ThumbnailLocation, ThumbnailManager.DEFAULT_LOCATION_CHANGE_NOTIFICATION_DELAY);
					return;
				}

				// Reset the delay and exit
				if ((this._enqueuedLocationChangeNotification.Handle == view.Id) &&
					(this._enqueuedLocationChangeNotification.ActiveClient == activeClientTitle))
				{
					this._enqueuedLocationChangeNotification.Delay = ThumbnailManager.DEFAULT_LOCATION_CHANGE_NOTIFICATION_DELAY;
					return;
				}

				this.RaiseThumbnailLocationUpdatedNotification(this._enqueuedLocationChangeNotification.Title);
				this._enqueuedLocationChangeNotification = (view.Id, view.Title, activeClientTitle, view.ThumbnailLocation, ThumbnailManager.DEFAULT_LOCATION_CHANGE_NOTIFICATION_DELAY);
			}
		}

		private bool TryDequeueLocationChange(out (IntPtr Handle, string Title, string ActiveClient, Point Location) change)
		{
			lock (this._locationChangeNotificationSyncRoot)
			{
				change = (IntPtr.Zero, null, null, Point.Empty);

				if (this._enqueuedLocationChangeNotification.Handle == IntPtr.Zero)
				{
					return false;
				}

				this._enqueuedLocationChangeNotification.Delay--;

				if (this._enqueuedLocationChangeNotification.Delay > 0)
				{
					return false;
				}

				change = (this._enqueuedLocationChangeNotification.Handle, this._enqueuedLocationChangeNotification.Title, this._enqueuedLocationChangeNotification.ActiveClient, this._enqueuedLocationChangeNotification.Location);
				this._enqueuedLocationChangeNotification = (IntPtr.Zero, null, null, Point.Empty, -1);

				return true;
			}
		}

		private async void RaiseThumbnailLocationUpdatedNotification(string title)
		{
			if (string.IsNullOrEmpty(title) || (title == ThumbnailManager.DEFAULT_CLIENT_TITLE))
			{
				return;
			}

			await this._mediator.Send(new SaveConfiguration());
		}

		// Thumbnail views cap their size to MaximumSize (as WinForms forms did); they are created with ThumbnailMaximumSize, so overwatch must raise the cap before applying FocusedThumbnailSize.
		private static Size MaximumClientSizeForFocusedOverwatch(Size thumbnailMaximumClient, Size focusedClientSize)
		{
			return new Size(
				Math.Max(thumbnailMaximumClient.Width, focusedClientSize.Width),
				Math.Max(thumbnailMaximumClient.Height, focusedClientSize.Height));
		}

		// We shouldn't manage some thumbnails (like thumbnail of the EVE client sitting on the login screen)
		private bool IsManageableThumbnail(IThumbnailView view)
		{
			return view.Title != ThumbnailManager.DEFAULT_CLIENT_TITLE;
		}

		// Quick sanity check that the window is not minimized
		private bool IsValidWindowPosition(int left, int top, int width, int height)
		{
			return (left > ThumbnailManager.WINDOW_POSITION_THRESHOLD_LOW) && (left < ThumbnailManager.WINDOW_POSITION_THRESHOLD_HIGH)
					&& (top > ThumbnailManager.WINDOW_POSITION_THRESHOLD_LOW) && (top < ThumbnailManager.WINDOW_POSITION_THRESHOLD_HIGH)
					&& (width > ThumbnailManager.WINDOW_SIZE_THRESHOLD) && (height > ThumbnailManager.WINDOW_SIZE_THRESHOLD);
		}

		private Point ResolveThumbnailLocation(IThumbnailView view, string activeClient)
		{
			return this.ResolveThumbnailLocation(view, activeClient, view.ThumbnailLocation);
		}

		private Point ResolveThumbnailLocation(IThumbnailView view, string activeClient, Point defaultLocation)
		{
			Point fallback = this._configuration.GetThumbnailLocation(view.Title, activeClient, defaultLocation);

			if (!this._configuration.EnableAccountBasedThumbnailPositioning
				|| !this.TryResolveAccountId(view, out long accountId))
			{
				return fallback;
			}

			return this._configuration.GetAccountThumbnailLocation(accountId, fallback);
		}

		// Computes where a brand-new (never-before-seen) thumbnail should spawn when no
		// saved layout entry exists for it yet. Optionally tiles subsequent spawns so they
		// don't all stack on top of each other.
		private Point GetSpawnLocation(Point spawnLocation)
		{
			if (!this._configuration.NewPreviewAutoTile)
			{
				return spawnLocation;
			}

			int existingCount = this._thumbnailViews.Count;

			int tileWidth = this._configuration.ThumbnailSize.Width + 4;
			int tileHeight = this._configuration.ThumbnailSize.Height + 4;

			Rectangle workingArea = DisplayMonitors.GetWorkingArea(spawnLocation);
			int availableWidth = Math.Max(tileWidth, workingArea.Right - spawnLocation.X);
			int columns = Math.Max(1, availableWidth / tileWidth);

			int row = existingCount / columns;
			int column = existingCount % columns;

			return new Point(spawnLocation.X + (column * tileWidth), spawnLocation.Y + (row * tileHeight));
		}

		private void PersistThumbnailLocation(IThumbnailView view)
		{
			if (this._configuration.EnableAccountBasedThumbnailPositioning
				&& this.TryResolveAccountId(view, out long accountId))
			{
				this._configuration.SetAccountThumbnailLocation(accountId, view.ThumbnailLocation);
				return;
			}

			this._configuration.SetThumbnailLocation(
				view.Title,
				this.GetLayoutActiveClientForThumbnail(view),
				view.ThumbnailLocation);
		}

		private void ApplyAccountGroupedLocation(IThumbnailView movedView)
		{
			if (!this._configuration.EnableAccountBasedThumbnailPositioning
				|| !this.TryResolveAccountId(movedView, out long accountId))
			{
				return;
			}

			Point location = movedView.ThumbnailLocation;
			this.DisableViewEvents();

			foreach (KeyValuePair<IntPtr, IThumbnailView> entry in this._thumbnailViews)
			{
				IThumbnailView other = entry.Value;
				if (other.Id == movedView.Id
					|| !this.TryResolveAccountId(other, out long otherAccountId)
					|| otherAccountId != accountId)
				{
					continue;
				}

				other.ThumbnailLocation = location;
			}

			this.EnableViewEvents();
		}

		/// <summary>
		/// Reads the account / character ids off the client's command line. The first read for a
		/// window is a WMI query (tens of milliseconds), so it runs off the UI thread - it used to
		/// stall the UI each time a client started - and the result is applied back on it. Later
		/// calls (title changes) hit the reader's cache and apply at once.
		/// </summary>
		private async void UpdateClientMetadata(IntPtr handle, string title)
		{
			if (EveClientMetadataReader.IsCached(handle))
			{
				if (EveClientMetadataReader.TryReadMetadata(handle, out long cachedAccountId, out long cachedCharacterId))
				{
					this.ApplyClientMetadata(handle, title, cachedAccountId, cachedCharacterId);
				}

				return;
			}

			if (!this._metadataReadsInFlight.Add(handle))
			{
				return; // Already being read; it's applied with the window's title as of then.
			}

			(bool Success, long AccountId, long CharacterId) result;
			try
			{
				result = await System.Threading.Tasks.Task.Run(() =>
				{
					bool success = EveClientMetadataReader.TryReadMetadata(handle, out long accountId, out long characterId);
					return (success, accountId, characterId);
				});
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine(ex);
				return;
			}
			finally
			{
				this._metadataReadsInFlight.Remove(handle);
			}

			// The window may have closed, or changed title (e.g. left the login screen), meanwhile.
			if (result.Success && this._thumbnailViews.TryGetValue(handle, out IThumbnailView view))
			{
				this.ApplyClientMetadata(handle, view.Title, result.AccountId, result.CharacterId);
			}
		}

		private void ApplyClientMetadata(IntPtr handle, string title, long accountId, long characterId)
		{
			// The command line names the character the client was launched into and never changes, so
			// it can only describe the first character this window shows: after a log-off to character
			// selection it may be someone else. The portrait service still checks the id against the
			// name with ESI, since this app may also have started after the character was switched.
			if (characterId > 0
				&& title != ThumbnailManager.DEFAULT_CLIENT_TITLE
				&& this._launchCharacterIdBound.Add(handle))
			{
				this._characterPortraitService.SetLaunchCharacterId(title, characterId);
			}

			if (accountId > 0)
			{
				this._windowAccountIds[handle] = accountId;
			}

			if (accountId > 0 && characterId > 0
				&& !this._configuration.TryGetAccountIdForCharacter(characterId, out _))
			{
				// Newly learned (an existing mapping is never replaced) - keep it.
				this._configuration.RecordCharacterAccount(characterId, accountId);
				this._mediator.Send(new SaveConfiguration());
			}
		}

		private bool TryResolveAccountId(IThumbnailView view, out long accountId)
		{
			accountId = 0;

			if (this._windowAccountIds.TryGetValue(view.Id, out accountId) && accountId > 0)
			{
				return true;
			}

			if (this._configuration.TryGetCharacterId(view.Title, out long characterId)
				&& this._configuration.TryGetAccountIdForCharacter(characterId, out accountId))
			{
				return true;
			}

			return false;
		}
	}
}