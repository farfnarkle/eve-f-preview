using System;
using System.Drawing;
using EveFPreview.Configuration;
using EveFPreview.Services;
using EveFPreview.UI.Hotkeys;

namespace EveFPreview.View
{
	public interface IThumbnailView : IView
	{
		IntPtr Id { get; set; }
		string Title { get; set; }

		/// <summary>Window title (or executable name for CycleApps) before any duplicate-instance suffix like " #2".</summary>
		string BaseTitle { get; set; }

		/// <summary>A non-EVE program added on the Other apps page: no portraits, and EVE-only window handling is skipped.</summary>
		bool IsExternalApp { get; set; }

		/// <summary>True when this thumbnail tracks an EVE Online client process (exefile.exe).</summary>
		bool IsEveClient { get; set; }

		bool IsActive { get; set; }
		Point ThumbnailLocation { get; set; }
		Size ThumbnailSize { get; set; }
		bool IsOverlayEnabled { get; set; }
		bool IsExcludedFromCycleGroup { get; set; }

		ZoomAnchor ClientZoomAnchor { get; set; }
		bool IsKnownHandle(IntPtr handle);

		void SetSizeLimitations(Size minimumSize, Size maximumSize);
		void SetOpacity(double opacity);
		void SetFrames(bool enable);
		void SetOverlayLabel();
		void SetCycleGroupIndicator(bool displayCycleGroup, ZoomAnchor anchor);
		void SetTopMost(bool enableTopmost);

		/// <summary>Puts an always-on-top thumbnail back above other always-on-top windows (e.g. a fullscreen EVE client).</summary>
		void ReassertTopMost();
		void SetClickThrough(bool enable);
		void SetSystemName(string systemName);
		void SetHighlight();
		void SetHighlight(bool enabled, int width);
		bool IsPreventPreviews();
		void SetPreventPreviews();
		void RefreshPortraitOverlay();
		void ZoomIn(ViewZoomAnchor anchor, int zoomFactor);
		void ZoomOut();

		void RegisterHotkey(Keys hotkey);
		void UnregisterHotkey();

		void Refresh(bool forceRefresh);

		Action<IntPtr> ThumbnailResized { get; set; }
		Action<IntPtr> ThumbnailMoved { get; set; }
		Action<IntPtr> ThumbnailFocused { get; set; }
		Action<IntPtr> ThumbnailLostFocus { get; set; }

		Action<IntPtr> ThumbnailActivated { get; set; }
		Action<IntPtr, bool> ThumbnailDeactivated { get; set; }
		Action<IntPtr> ThumbnailFocusedOverwatchToggle { get; set; }
		Action<IntPtr> ThumbnailToggleCycleGroup { get; set; }

		IWindowManager WindowManager { get; }
		void SetDefaultBorderColor();
		void ClearBorder();
	}
}