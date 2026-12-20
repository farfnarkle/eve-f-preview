using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using EveFPreview.UI.Hotkeys;
using Newtonsoft.Json;

namespace EveFPreview.Configuration.Implementation
{
	sealed class ThumbnailConfiguration : IThumbnailConfiguration
	{
		private const int FocusedThumbnailMaxDimension = 16384;

		private static readonly string[] PlaceholderClientTitles = { "EVE - Example Toon 1", "EVE - Example Toon 2" };

		#region Private fields
		private bool _enablePerClientThumbnailLayouts;
		#endregion

		public ThumbnailConfiguration()
		{
			this.ConfigVersion = 1;

			this.CycleGroup1ForwardHotkeys = new List<string> { "F14", "Control+F14" };
			this.CycleGroup1BackwardHotkeys = new List<string> { "F13", "Control+F13" };
			this.CycleGroup1ClientsOrder = new Dictionary<string, int>
			{
				{ "EVE - Example DPS Toon 1", 1 },
				{ "EVE - Example DPS Toon 2", 2 },
				{ "EVE - Example DPS Toon 3", 3 }
			};

			this.CycleGroup2ForwardHotkeys = new List<string> { "F16", "Control+F16" };
			this.CycleGroup2BackwardHotkeys = new List<string> { "F15", "Control+F15" };
			this.CycleGroup2ClientsOrder = new Dictionary<string, int>
			{
				{ "EVE - Example Logi Toon 1", 1 },
				{ "EVE - Example Scout Toon 2", 2 },
				{ "EVE - Example Tackle Toon 3", 3 }
			};

			this.CycleGroup3ForwardHotkeys = new List<string> { "" };
			this.CycleGroup3BackwardHotkeys = new List<string> { "" };
			this.CycleGroup3ClientsOrder = new Dictionary<string, int>
			{
				{ "EVE - cycle group 3", 1 },
			};
			this.CycleGroup4ForwardHotkeys = new List<string> { "" };
			this.CycleGroup4BackwardHotkeys = new List<string> { "" };
			this.CycleGroup4ClientsOrder = new Dictionary<string, int>
			{
				{ "EVE - cycle group 4", 1 },
			};
			this.CycleGroup5ForwardHotkeys = new List<string> { "" };
			this.CycleGroup5BackwardHotkeys = new List<string> { "" };
			this.CycleGroup5ClientsOrder = new Dictionary<string, int>
			{
				{ "EVE - cycle group 5", 1 },
			};

			this.DynamicCycleForwardHotkeys = new List<string> { "F20" };
			this.DynamicCycleBackwardHotkeys = new List<string> { "F21" };

			this.PerClientActiveClientHighlightColor = new Dictionary<string, Color>();
			this.PerClientPreventPreviewColor = new Dictionary<string, Color>();
			this.PerClientPreventPreviews = new Dictionary<string, bool>();
			this.PerClientThumbnailSize = new Dictionary<string, Size>();
			this.PerClientZoomAnchor = new Dictionary<string, ZoomAnchor>();

			this.CycleGroupExclusions = new Dictionary<string, bool>();
			this.PerClientLayout = new Dictionary<string, Dictionary<string, Point>>();
			this.FlatLayout = new Dictionary<string, Point>();
			this.AccountThumbnailLayout = new Dictionary<string, Point>();
			this.CharacterAccountMap = new Dictionary<string, long>();
			this.ClientLayout = new Dictionary<string, ClientLayout>();
			this.ClientHotkey = new Dictionary<string, string>();
			this.MinimizeAllClientsHotkeys = new List<string> { "Control+F22" };
			this.ToggleThumbnailsHotkeys = new List<string>();
			this.ClickThroughModifierHotkeys = new List<string>();
			this.DisableThumbnail = new Dictionary<string, bool>();
			this.PriorityClients = new List<string>();
			this.ClientPortraitPaths = new Dictionary<string, string>();
			this.PortraitThumbnailsDirectory = string.Empty;

			this.ExecutablesToPreview = new List<string> { EveFPreview.Services.EveClient.ProcessName };
			this.CycleApps = new List<CycleApp>();

			this.MinimizeToTray = false;
			this.StartMinimized = false;
			this.CheckForUpdates = true;
			this.SkippedUpdateVersion = string.Empty;
			this.ThumbnailRefreshPeriod = 500;
			this.ThumbnailResizeTimeoutPeriod = 500;

			this.EnableWineCompatibilityMode = false;

			this.ThumbnailOpacity = 0.5;

			this.EnableClientLayoutTracking = false;
			this.HideActiveClientThumbnail = false;
			this.HideLoginClientThumbnail = false;
			this.MinimizeInactiveClients = false;
			this.HideCaptionOnClients = false;
			this.WindowsAnimationStyle = AnimationStyle.NoAnimation;
			this.ShowThumbnailsAlwaysOnTop = true;
			this.EnablePerClientThumbnailLayouts = false;
			this.EnableAccountBasedThumbnailPositioning = false;
			this.EnableAutoSettingsSync = false;
			this.AutoSettingsSyncSourceCharacterId = 0;
			this.AutoSettingsSyncSourceUserId = 0;
			this.AutoSettingsSyncDestinationCharacterIds = new List<long>();
			this.AutoSettingsSyncDestinationUserIds = new List<long>();
			this.AutoSettingsSyncChannelKeysToKeep = new List<string>();
			this.AutoSettingsSyncChannelKeysToKeepByDestination = new Dictionary<string, List<string>>();
			this.AutoSettingsSyncChannelKeysToStrip = new List<string>();
			this.AutoSettingsSyncProfileName = string.Empty;
			this.PreserveShipModuleStateOnSync = true;

			this.HideThumbnailsOnLostFocus = false;
			this.OnlyRegisterCycleHotkeysWhenEveFocused = true;
			this.EnableCycleMouseDoubleClickProtection = false;
			this.DynamicCycleGroup = false;
			this.PreventPreviews = false;
			this.HideThumbnailsDelay = 2; // 2 thumbnails refresh cycles (1.0 sec)

			this.ThumbnailSize = new Size(384, 216);
			this.EnableOverwatchMode = false;
			this.FocusedThumbnailSize = new Size(960, 540);
			this.FocusedThumbnailLocation = new Point(100, 100);
			this.ThumbnailMinimumSize = new Size(192, 108);
			this.ThumbnailMaximumSize = new Size(960, 540);

			this.EnableThumbnailSnap = true;

			this.ThumbnailZoomEnabled = false;
			this.ThumbnailZoomFactor = 2;
			this.ThumbnailZoomAnchor = ZoomAnchor.NW;
			this.OverlayLabelAnchor = ZoomAnchor.NW;
			this.CycleGroupIndicatorAnchor = ZoomAnchor.NW;

			this.ShowThumbnailOverlays = true;
			this.ShowThumbnailFrames = false;
			this.ShowSystemNameOnThumbnail = false;
			this.LockThumbnailLocation = false;

			this.ThumbnailSnapToGrid = true;
			this.ThumbnailSnapToGridSizeX = 100;
			this.ThumbnailSnapToGridSizeY = 50;
			this.ThumbnailSnapToEdges = false;

            this.EnableActiveClientHighlight = false;
			this.ActiveClientHighlightColor = Color.GreenYellow;
			this.PreventPreviewColor = Color.Purple;
			this.ActiveClientHighlightThickness = 3;

			this.OverlayLabelColor = Color.Orange;
			this.OverlayLabelFont = OverlayFont.CreateDefault();

			this.IconName = "";
			this.UiTheme = string.Empty;
			this.SettingsWindowSize = Size.Empty;
			this.SettingsWindowTopmost = true;
			this.MaintainThumbnailAspectRatio = false;

			this.LoginThumbnailLocation = new Point(5, 5);

			this.NewPreviewSpawnLocation = new Point(0, 0);
			this.NewPreviewAutoTile = false;

			this.EnableCharacterIndicator = false;
			this.CharacterIndicatorLocation = Point.Empty;
			this.LockCharacterIndicatorLocation = false;
			this.EnableCharacterIndicatorClickToActivate = false;
			this.CharacterIndicatorOnlyWhenEveActive = false;
			this.ReserveThumbnailStrip = false;
		}


		[JsonProperty("ConfigVersion")]
		public int ConfigVersion { get; set; }

		[JsonProperty("CycleGroupExclusions")]
		public Dictionary<string, bool> CycleGroupExclusions { get; set; }

		[JsonProperty("CycleApps")]
		public List<CycleApp> CycleApps { get; set; }

		[JsonProperty("CycleGroup1ForwardHotkeys")]
		public List<string> CycleGroup1ForwardHotkeys { get; set; }

		[JsonProperty("CycleGroup1BackwardHotkeys")]
		public List<string> CycleGroup1BackwardHotkeys { get; set; }

		[JsonProperty("CycleGroup1ClientsOrder")]
		public Dictionary<string, int> CycleGroup1ClientsOrder { get; set; }

		[JsonProperty("CycleGroup2ForwardHotkeys")]
		public List<string> CycleGroup2ForwardHotkeys { get; set; }

		[JsonProperty("CycleGroup2BackwardHotkeys")]
		public List<string> CycleGroup2BackwardHotkeys { get; set; }

		[JsonProperty("CycleGroup2ClientsOrder")]
		public Dictionary<string, int> CycleGroup2ClientsOrder { get; set; }

		[JsonProperty("CycleGroup3ForwardHotkeys")]
		public List<string> CycleGroup3ForwardHotkeys { get; set; }

		[JsonProperty("CycleGroup3BackwardHotkeys")]
		public List<string> CycleGroup3BackwardHotkeys { get; set; }

		[JsonProperty("CycleGroup3ClientsOrder")]
		public Dictionary<string, int> CycleGroup3ClientsOrder { get; set; }

		[JsonProperty("CycleGroup4ForwardHotkeys")]
		public List<string> CycleGroup4ForwardHotkeys { get; set; }

		[JsonProperty("CycleGroup4BackwardHotkeys")]
		public List<string> CycleGroup4BackwardHotkeys { get; set; }

		[JsonProperty("CycleGroup4ClientsOrder")]
		public Dictionary<string, int> CycleGroup4ClientsOrder { get; set; }

		[JsonProperty("CycleGroup5ForwardHotkeys")]
		public List<string> CycleGroup5ForwardHotkeys { get; set; }

		[JsonProperty("CycleGroup5BackwardHotkeys")]
		public List<string> CycleGroup5BackwardHotkeys { get; set; }

		[JsonProperty("CycleGroup5ClientsOrder")]
		public Dictionary<string, int> CycleGroup5ClientsOrder { get; set; }

		[JsonProperty("DynamicCycleForwardHotkeys")]
		public List<string> DynamicCycleForwardHotkeys { get; set; }

		[JsonProperty("DynamicCycleBackwardHotkeys")]
		public List<string> DynamicCycleBackwardHotkeys { get; set; }

		[JsonProperty("PerClientPreventPreviewColor")]
		public Dictionary<string, Color> PerClientPreventPreviewColor { get; set; }

		[JsonProperty("PerClientActiveClientHighlightColor")]
		public Dictionary<string, Color> PerClientActiveClientHighlightColor { get; set; }

		[JsonProperty("PerClientPreventPreviews")]
		public Dictionary<string, bool> PerClientPreventPreviews { get; set; }

		[JsonProperty("PerClientThumbnailSize")]
		public Dictionary<string, Size> PerClientThumbnailSize { get; set; }

		[JsonProperty("PerClientZoomAnchor")]
		public Dictionary<string, ZoomAnchor> PerClientZoomAnchor{ get; set; }
		public bool MinimizeToTray { get; set; }
		public bool StartMinimized { get; set; }
		public bool CheckForUpdates { get; set; }
		public string SkippedUpdateVersion { get; set; }
		public int ThumbnailRefreshPeriod { get; set; }
		public int ThumbnailResizeTimeoutPeriod { get; set; }

		[JsonProperty("WineCompatibilityMode")]
		public bool EnableWineCompatibilityMode { get; set; }

		[JsonProperty("ThumbnailsOpacity")]
		public double ThumbnailOpacity { get; set; }

		// Used to unconditionally wipe every saved per-client window position/size (ClientLayout.Clear())
		// whenever this was turned off. Nothing reads or writes ClientLayout while tracking is
		// disabled, so there was never a reason to also destroy it - turning tracking back on should
		// pick up where it left off, not force everyone to re-arrange every window from scratch.
		public bool EnableClientLayoutTracking { get; set; }

		public bool HideActiveClientThumbnail { get; set; }
		public bool HideLoginClientThumbnail { get; set; }
		public bool MinimizeInactiveClients { get; set; }
		public bool HideCaptionOnClients { get; set; }
		public AnimationStyle WindowsAnimationStyle { get; set; }
		public bool ShowThumbnailsAlwaysOnTop { get; set; }

		public bool EnablePerClientThumbnailLayouts
		{
			get => this._enablePerClientThumbnailLayouts;
			set
			{
				if (!value)
				{
					this.PerClientLayout.Clear();
				}

				this._enablePerClientThumbnailLayouts = value;
			}
		}

		public bool PreventPreviews { get; set; }
		public bool HideThumbnailsOnLostFocus { get; set; }
		[JsonProperty("OnlyRegisterCycleHotkeysWhenEveFocused")]
		public bool OnlyRegisterCycleHotkeysWhenEveFocused { get; set; }
		[JsonProperty("EnableCycleMouseDoubleClickProtection")]
		public bool EnableCycleMouseDoubleClickProtection { get; set; }
		[JsonProperty("DynamicCycleGroup")]
		public bool DynamicCycleGroup { get; set; }

		[JsonProperty("EnableAccountBasedThumbnailPositioning")]
		public bool EnableAccountBasedThumbnailPositioning { get; set; }

		[JsonProperty("EnableAutoSettingsSync")]
		public bool EnableAutoSettingsSync { get; set; }

		[JsonProperty("AutoSettingsSyncSourceCharacterId")]
		public long AutoSettingsSyncSourceCharacterId { get; set; }

		[JsonProperty("AutoSettingsSyncSourceUserId")]
		public long AutoSettingsSyncSourceUserId { get; set; }

		[JsonProperty("AutoSettingsSyncDestinationCharacterIds")]
		public List<long> AutoSettingsSyncDestinationCharacterIds { get; set; }

		[JsonProperty("AutoSettingsSyncDestinationUserIds")]
		public List<long> AutoSettingsSyncDestinationUserIds { get; set; }

		[JsonProperty("AutoSettingsSyncChannelKeysToKeep")]
		public List<string> AutoSettingsSyncChannelKeysToKeep { get; set; }

		[JsonProperty("AutoSettingsSyncChannelKeysToKeepByDestination")]
		public Dictionary<string, List<string>> AutoSettingsSyncChannelKeysToKeepByDestination { get; set; }

		[JsonProperty("AutoSettingsSyncChannelKeysToStrip")]
		public List<string> AutoSettingsSyncChannelKeysToStrip { get; set; }

		[JsonProperty("AutoSettingsSyncProfileName")]
		public string AutoSettingsSyncProfileName { get; set; }

		[JsonProperty("PreserveShipModuleStateOnSync")]
		public bool PreserveShipModuleStateOnSync { get; set; }

		public int HideThumbnailsDelay { get; set; }

		public Size ThumbnailSize { get; set; }

		[JsonProperty("EnableOverwatchMode")]
		public bool EnableOverwatchMode { get; set; }

		[JsonProperty("FocusedThumbnailSize")]
		public Size FocusedThumbnailSize { get; set; }

		[JsonProperty("FocusedThumbnailLocation")]
		public Point FocusedThumbnailLocation { get; set; }

		public Size ThumbnailMaximumSize { get; set; }
		public Size ThumbnailMinimumSize { get; set; }

		public bool EnableThumbnailSnap { get; set; }

		[JsonProperty("EnableThumbnailZoom")]
		public bool ThumbnailZoomEnabled { get; set; }
		public int ThumbnailZoomFactor { get; set; }
		public ZoomAnchor ThumbnailZoomAnchor { get; set; }
		public ZoomAnchor OverlayLabelAnchor { get; set; }
		public ZoomAnchor CycleGroupIndicatorAnchor { get; set; }

		public bool ShowThumbnailOverlays { get; set; }
		public bool ShowThumbnailFrames { get; set; }
		public bool ShowSystemNameOnThumbnail { get; set; }
		public bool LockThumbnailLocation { get; set; }
		public bool ThumbnailSnapToGrid { get; set; }
		public int ThumbnailSnapToGridSizeX {  get; set; }
		public int ThumbnailSnapToGridSizeY { get; set; }
		[JsonProperty("ThumbnailSnapToEdges")]
		public bool ThumbnailSnapToEdges { get; set; }

		public bool EnableActiveClientHighlight { get; set; }

		public Color ActiveClientHighlightColor { get; set; }
		public Color PreventPreviewColor { get; set; }
		public Color OverlayLabelColor { get; set; }

		[JsonProperty]
		public OverlayFont OverlayLabelFont { get; set; }
		public string IconName { get; set; }

		[JsonProperty("UiTheme")]
		public string UiTheme { get; set; }

		[JsonProperty("SettingsWindowSize")]
		public Size SettingsWindowSize { get; set; }

		[JsonProperty("SettingsWindowTopmost")]
		public bool SettingsWindowTopmost { get; set; }

		[JsonProperty("MaintainThumbnailAspectRatio")]
		public bool MaintainThumbnailAspectRatio { get; set; }

		public int ActiveClientHighlightThickness { get; set; }

		[JsonProperty("LoginThumbnailLocation")]
		public Point LoginThumbnailLocation { get; set; }

		[JsonProperty("NewPreviewSpawnLocation")]
		public Point NewPreviewSpawnLocation { get; set; }

		[JsonProperty("NewPreviewAutoTile")]
		public bool NewPreviewAutoTile { get; set; }

		[JsonProperty("EnableCharacterIndicator")]
		public bool EnableCharacterIndicator { get; set; }

		[JsonProperty("CharacterIndicatorLocation")]
		public Point CharacterIndicatorLocation { get; set; }

		[JsonProperty("LockCharacterIndicatorLocation")]
		public bool LockCharacterIndicatorLocation { get; set; }

		[JsonProperty("EnableCharacterIndicatorClickToActivate")]
		public bool EnableCharacterIndicatorClickToActivate { get; set; }

		[JsonProperty("CharacterIndicatorOnlyWhenEveActive")]
		public bool CharacterIndicatorOnlyWhenEveActive { get; set; }

		[JsonProperty("ReserveThumbnailStrip")]
		public bool ReserveThumbnailStrip { get; set; }

		[JsonProperty("PortraitThumbnailsDirectory")]
		public string PortraitThumbnailsDirectory { get; set; }

		[JsonProperty("ClientPortraitPaths")]
		public Dictionary<string, string> ClientPortraitPaths { get; set; }

		[JsonProperty]
		private Dictionary<string, Dictionary<string, Point>> PerClientLayout { get; set; }
		[JsonProperty]
		private Dictionary<string, Point> FlatLayout { get; set; }
		[JsonProperty]
		private Dictionary<string, Point> AccountThumbnailLayout { get; set; }
		[JsonProperty]
		private Dictionary<string, long> CharacterAccountMap { get; set; }
		[JsonProperty]
		private Dictionary<string, ClientLayout> ClientLayout { get; set; }
		[JsonProperty]
		private Dictionary<string, string> ClientHotkey { get; set; }
		[JsonProperty]
		public List<string> MinimizeAllClientsHotkeys { get; set; }
		[JsonProperty]
		public List<string> ToggleThumbnailsHotkeys { get; set; }
		[JsonProperty]
		public List<string> ClickThroughModifierHotkeys { get; set; }
		[JsonProperty]
		private Dictionary<string, bool> DisableThumbnail { get; set; }
		[JsonProperty]
		private List<string> PriorityClients { get; set; }
		[JsonProperty]
		private List<string> ExecutablesToPreview { get; set; }

		public Point GetThumbnailLocation(string currentClient, string activeClient, Point defaultLocation)
		{
			Point location;

			// What this code does:
			// If Per-Client layouts are enabled
			//    and client name is known
			//    and there is a separate thumbnails layout for this client
			//    and this layout contains an entry for the current client
			// then return that entry
			// otherwise try to get client layout from the flat all-clients layout
			// If there is no layout too then use the default one
			if (this.EnablePerClientThumbnailLayouts && !string.IsNullOrEmpty(activeClient))
			{
				Dictionary<string, Point> layoutSource;
				if (this.PerClientLayout.TryGetValue(activeClient, out layoutSource) && layoutSource.TryGetValue(currentClient, out location))
				{
					return location;
				}
			}

			return this.FlatLayout.TryGetValue(currentClient, out location) ? location : defaultLocation;
		}

		public Size GetThumbnailSize(string currentClient, string activeClient, Size defaultSize)
		{
			Size sizeOfThumbnail;
			return this.PerClientThumbnailSize.TryGetValue(currentClient, out sizeOfThumbnail) ? sizeOfThumbnail : defaultSize;
		}
		public ZoomAnchor GetZoomAnchor(string currentClient, ZoomAnchor defaultZoomAnchor)
		{
			ZoomAnchor zoomAnchor;
			return this.PerClientZoomAnchor.TryGetValue(currentClient, out zoomAnchor) ? zoomAnchor : defaultZoomAnchor;
		}

		public void SetThumbnailLocation(string currentClient, string activeClient, Point location)
		{
			Dictionary<string, Point> layoutSource;

			if (this.EnablePerClientThumbnailLayouts && !string.IsNullOrEmpty(activeClient))
			{
				if (!this.PerClientLayout.TryGetValue(activeClient, out layoutSource))
				{
					layoutSource = new Dictionary<string, Point>();
					this.PerClientLayout[activeClient] = layoutSource;
				}
			}
			else
			{
				layoutSource = this.FlatLayout;
			}

			layoutSource[currentClient] = location;
		}

		public Point GetAccountThumbnailLocation(long accountId, Point defaultLocation)
		{
			string accountKey = accountId.ToString();
			return this.AccountThumbnailLayout.TryGetValue(accountKey, out Point location) ? location : defaultLocation;
		}

		public void SetAccountThumbnailLocation(long accountId, Point location)
		{
			this.AccountThumbnailLayout[accountId.ToString()] = location;
		}

		public bool TryGetCharacterId(string windowTitle, out long characterId)
		{
			characterId = 0;

			if (this.ClientPortraitPaths == null
				|| !this.ClientPortraitPaths.TryGetValue(windowTitle, out string portraitPath)
				|| string.IsNullOrEmpty(portraitPath))
			{
				return false;
			}

			string fileName = System.IO.Path.GetFileNameWithoutExtension(portraitPath);
			return long.TryParse(fileName, out characterId) && characterId > 0;
		}

		public bool TryGetAccountIdForCharacter(long characterId, out long accountId)
		{
			accountId = 0;
			return this.CharacterAccountMap != null
				&& this.CharacterAccountMap.TryGetValue(characterId.ToString(), out accountId)
				&& accountId > 0;
		}

		public void RecordCharacterAccount(long characterId, long accountId)
		{
			if (characterId <= 0 || accountId <= 0)
			{
				return;
			}

			string characterKey = characterId.ToString();
			if (this.CharacterAccountMap.TryGetValue(characterKey, out long existingAccountId) && existingAccountId != accountId)
			{
				// Character was transferred or relogged under a different account; keep the first mapping.
				return;
			}

			this.CharacterAccountMap[characterKey] = accountId;
		}

		public void SetCharacterAccount(long characterId, long accountId)
		{
			if (characterId <= 0)
			{
				return;
			}

			string characterKey = characterId.ToString();
			if (accountId <= 0)
			{
				this.CharacterAccountMap.Remove(characterKey);
				return;
			}

			// Explicit user override (e.g. Settings Sync "Set account ID…") - unlike
			// RecordCharacterAccount, this always takes effect even if a different value is stored.
			this.CharacterAccountMap[characterKey] = accountId;
		}

		public ClientLayout GetClientLayout(string currentClient)
		{
			ClientLayout layout;
			this.ClientLayout.TryGetValue(currentClient, out layout);

			return layout;
		}

		public void SetClientLayout(string currentClient, ClientLayout layout)
		{
			this.ClientLayout[currentClient] = layout;
		}

		public Keys GetClientHotkey(string currentClient)
		{
			string hotkey;
			if (this.ClientHotkey.TryGetValue(currentClient, out hotkey))
			{
				return HotkeyFormatting.FromDisplayString(hotkey);
			}

			return Keys.None;
		}

		public void SetClientHotkey(string currentClient, Keys hotkey)
		{
			this.ClientHotkey[currentClient] = HotkeyFormatting.ToDisplayString(hotkey);
		}

		public Keys StringToKey(string hotkey)
		{
			return HotkeyFormatting.FromDisplayString(hotkey);
		}

		public bool IsPriorityClient(string currentClient)
		{
			return this.PriorityClients.Contains(currentClient);
		}
		public bool IsExecutableToPreview(string processName)
		{
			return this.ExecutablesToPreview.Any(s => s.Equals(processName, StringComparison.OrdinalIgnoreCase));
		}

		public bool TryGetCycleApp(string processName, out CycleApp app)
		{
			app = this.CycleApps.FirstOrDefault(x => string.Equals(x.Executable, processName, StringComparison.OrdinalIgnoreCase));
			return app != null;
		}

		public bool IsThumbnailDisabled(string currentClient)
		{
			return this.DisableThumbnail.TryGetValue(currentClient, out bool isDisabled) && isDisabled;
		}

		public void ToggleThumbnail(string currentClient, bool isDisabled)
		{
			this.DisableThumbnail[currentClient] = isDisabled;
		}

		/// <summary>
		/// Applies restrictions to different parameters of the config
		/// </summary>
		public void ApplyRestrictions()
		{
			// ConfigVersion 1 used MinimizeToTray for both tray behavior and startup minimize.
			// Version 2 splits those; migrate so existing tray users still start minimized.
			if (this.ConfigVersion < 2)
			{
				this.StartMinimized = this.MinimizeToTray;
				this.ConfigVersion = 2;
			}

			this.ThumbnailRefreshPeriod = ThumbnailConfiguration.ApplyRestrictions(this.ThumbnailRefreshPeriod, 300, 1000);
			this.ThumbnailResizeTimeoutPeriod = ThumbnailConfiguration.ApplyRestrictions(this.ThumbnailResizeTimeoutPeriod, 200, 5000);
			this.ThumbnailSize = new Size(ThumbnailConfiguration.ApplyRestrictions(this.ThumbnailSize.Width, this.ThumbnailMinimumSize.Width, this.ThumbnailMaximumSize.Width),
				ThumbnailConfiguration.ApplyRestrictions(this.ThumbnailSize.Height, this.ThumbnailMinimumSize.Height, this.ThumbnailMaximumSize.Height));
			this.FocusedThumbnailSize = new Size(ThumbnailConfiguration.ApplyRestrictions(this.FocusedThumbnailSize.Width, this.ThumbnailMinimumSize.Width, FocusedThumbnailMaxDimension),
				ThumbnailConfiguration.ApplyRestrictions(this.FocusedThumbnailSize.Height, this.ThumbnailMinimumSize.Height, FocusedThumbnailMaxDimension));
			this.ThumbnailOpacity = ThumbnailConfiguration.ApplyRestrictions((int)(this.ThumbnailOpacity * 100.00), 20, 100) / 100.00;
			this.ThumbnailZoomFactor = ThumbnailConfiguration.ApplyRestrictions(this.ThumbnailZoomFactor, 2, 10);
			this.ActiveClientHighlightThickness = ThumbnailConfiguration.ApplyRestrictions(this.ActiveClientHighlightThickness, 1, 6);

			this.AutoSettingsSyncDestinationCharacterIds ??= new List<long>();
			this.AutoSettingsSyncDestinationUserIds ??= new List<long>();
			this.AutoSettingsSyncChannelKeysToKeep ??= new List<string>();
			this.AutoSettingsSyncChannelKeysToStrip ??= new List<string>();
			this.AutoSettingsSyncProfileName ??= string.Empty;
			this.UiTheme ??= string.Empty;
			this.CycleGroupExclusions ??= new Dictionary<string, bool>();
			this.AutoSettingsSyncChannelKeysToKeepByDestination ??= new Dictionary<string, List<string>>();

			// A hand-edited or imported file can say "null" for a collection; the rest of the app
			// assumes they always exist, so fall back to the default value instead.
			var defaults = new Lazy<ThumbnailConfiguration>(() => new ThumbnailConfiguration());
			this.CycleGroup1ForwardHotkeys ??= defaults.Value.CycleGroup1ForwardHotkeys;
			this.CycleGroup1BackwardHotkeys ??= defaults.Value.CycleGroup1BackwardHotkeys;
			this.CycleGroup1ClientsOrder ??= defaults.Value.CycleGroup1ClientsOrder;
			this.CycleGroup2ForwardHotkeys ??= defaults.Value.CycleGroup2ForwardHotkeys;
			this.CycleGroup2BackwardHotkeys ??= defaults.Value.CycleGroup2BackwardHotkeys;
			this.CycleGroup2ClientsOrder ??= defaults.Value.CycleGroup2ClientsOrder;
			this.CycleGroup3ForwardHotkeys ??= defaults.Value.CycleGroup3ForwardHotkeys;
			this.CycleGroup3BackwardHotkeys ??= defaults.Value.CycleGroup3BackwardHotkeys;
			this.CycleGroup3ClientsOrder ??= defaults.Value.CycleGroup3ClientsOrder;
			this.CycleGroup4ForwardHotkeys ??= defaults.Value.CycleGroup4ForwardHotkeys;
			this.CycleGroup4BackwardHotkeys ??= defaults.Value.CycleGroup4BackwardHotkeys;
			this.CycleGroup4ClientsOrder ??= defaults.Value.CycleGroup4ClientsOrder;
			this.CycleGroup5ForwardHotkeys ??= defaults.Value.CycleGroup5ForwardHotkeys;
			this.CycleGroup5BackwardHotkeys ??= defaults.Value.CycleGroup5BackwardHotkeys;
			this.CycleGroup5ClientsOrder ??= defaults.Value.CycleGroup5ClientsOrder;
			this.DynamicCycleForwardHotkeys ??= defaults.Value.DynamicCycleForwardHotkeys;
			this.DynamicCycleBackwardHotkeys ??= defaults.Value.DynamicCycleBackwardHotkeys;
			this.PerClientPreventPreviewColor ??= defaults.Value.PerClientPreventPreviewColor;
			this.PerClientActiveClientHighlightColor ??= defaults.Value.PerClientActiveClientHighlightColor;
			this.PerClientPreventPreviews ??= defaults.Value.PerClientPreventPreviews;
			this.PerClientThumbnailSize ??= defaults.Value.PerClientThumbnailSize;
			this.PerClientZoomAnchor ??= defaults.Value.PerClientZoomAnchor;
			this.ClientPortraitPaths ??= defaults.Value.ClientPortraitPaths;
			this.PerClientLayout ??= defaults.Value.PerClientLayout;
			this.FlatLayout ??= defaults.Value.FlatLayout;
			this.AccountThumbnailLayout ??= defaults.Value.AccountThumbnailLayout;
			this.CharacterAccountMap ??= defaults.Value.CharacterAccountMap;
			this.ClientLayout ??= defaults.Value.ClientLayout;
			this.ClientHotkey ??= defaults.Value.ClientHotkey;
			this.MinimizeAllClientsHotkeys ??= defaults.Value.MinimizeAllClientsHotkeys;
			this.ToggleThumbnailsHotkeys ??= defaults.Value.ToggleThumbnailsHotkeys;
			this.ClickThroughModifierHotkeys ??= defaults.Value.ClickThroughModifierHotkeys;
			this.DisableThumbnail ??= defaults.Value.DisableThumbnail;
			this.PriorityClients ??= defaults.Value.PriorityClients;
			this.ExecutablesToPreview ??= defaults.Value.ExecutablesToPreview;
			this.CycleApps ??= defaults.Value.CycleApps;

			// EVE-O's stock config came with per-client settings for two made-up characters, and they
			// were saved into every config since. Nothing can ever match them, and the portrait
			// download looked them up on ESI at every start (and failed).
			foreach (string placeholder in ThumbnailConfiguration.PlaceholderClientTitles)
			{
				this.PerClientActiveClientHighlightColor.Remove(placeholder);
				this.PerClientPreventPreviewColor.Remove(placeholder);
				this.PerClientPreventPreviews.Remove(placeholder);
				this.PerClientThumbnailSize.Remove(placeholder);
				this.PerClientZoomAnchor.Remove(placeholder);
			}
			this.CycleApps.RemoveAll(x => x == null || string.IsNullOrWhiteSpace(x.Executable));
		}

		private static int ApplyRestrictions(int value, int minimum, int maximum)
		{
			if (value <= minimum)
			{
				return minimum;
			}

			if (value >= maximum)
			{
				return maximum;
			}

			return value;
		}
	}
}