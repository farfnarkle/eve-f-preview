using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using EveFPreview.Services.Interop;
using EveFPreview.View;

namespace EveFPreview.Services
{
	/// <summary>
	/// Reserves a dynamic edge strip on the monitor where thumbnails are docked along the left or
	/// right edge, using Windows' AppBar API (SHAppBarMessage) so maximized and snapped windows
	/// (e.g. Discord) automatically fill the remaining space right up to the thumbnails.
	/// </summary>
	sealed class ThumbnailDockBar : IDisposable
	{
		private const uint ABM_NEW = 0x00000000;
		private const uint ABM_REMOVE = 0x00000001;
		private const uint ABM_QUERYPOS = 0x00000002;
		private const uint ABM_SETPOS = 0x00000003;

		private const uint ABE_LEFT = 0;
		private const uint ABE_RIGHT = 2;

		private const int ABN_POSCHANGED = 0x00000001;
		private const int WM_APPBAR_CALLBACK = 0x8000 + 0x42; // WM_APP + 0x42

		private const int WS_POPUP = unchecked((int)0x80000000);
		private const int WS_EX_TOOLWINDOW = 0x00000080;
		private const int WS_EX_NOACTIVATE = 0x08000000;

		private const int EdgeAnchorTolerancePx = 48;
		private const int ColumnGapTolerancePx = 48;
		private const int MinStripWidthPx = 40;
		private const double MaxMonitorFraction = 0.55;

		[StructLayout(LayoutKind.Sequential)]
		private struct APPBARDATA
		{
			public int cbSize;
			public IntPtr hWnd;
			public uint uCallbackMessage;
			public uint uEdge;
			public RECT rc;
			public IntPtr lParam;
		}

		[DllImport("shell32.dll", CallingConvention = CallingConvention.StdCall)]
		private static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

		private HwndSource _hwndSource;
		private bool _isRegistered;
		private bool _isApplyingPosition;
		private Rectangle _appliedMonitor;
		private uint _appliedEdge;
		private int _appliedWidth;

		public void Update(IEnumerable<IThumbnailView> views, bool enabled)
		{
			if (!enabled)
			{
				this.Clear();
				return;
			}

			if (!TryComputeStrip(views, out Rectangle monitor, out uint edge, out int width))
			{
				this.Clear();
				return;
			}

			if (this._isRegistered
				&& this._appliedMonitor == monitor
				&& this._appliedEdge == edge
				&& this._appliedWidth == width)
			{
				return;
			}

			this.EnsureRegistered();
			if (!this._isRegistered)
			{
				return;
			}

			this.ApplyPosition(monitor, edge, width);
		}

		public void Clear()
		{
			if (!this._isRegistered || this._hwndSource == null || this._hwndSource.Handle == IntPtr.Zero)
			{
				this._isRegistered = false;
				this._appliedMonitor = Rectangle.Empty;
				this._appliedWidth = 0;
				return;
			}

			var data = new APPBARDATA
			{
				cbSize = Marshal.SizeOf<APPBARDATA>(),
				hWnd = this._hwndSource.Handle
			};
			SHAppBarMessage(ABM_REMOVE, ref data);

			this._isRegistered = false;
			this._appliedMonitor = Rectangle.Empty;
			this._appliedWidth = 0;
		}

		public void Dispose()
		{
			this.Clear();

			if (this._hwndSource != null)
			{
				this._hwndSource.RemoveHook(this.WndProc);
				this._hwndSource.Dispose();
				this._hwndSource = null;
			}
		}

		private void EnsureRegistered()
		{
			if (this._hwndSource == null)
			{
				var parameters = new HwndSourceParameters("EVE-F-Preview-DockBar")
				{
					WindowStyle = WS_POPUP,
					ExtendedWindowStyle = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
					ParentWindow = IntPtr.Zero,
					PositionX = 0,
					PositionY = 0,
					Width = 0,
					Height = 0
				};

				this._hwndSource = new HwndSource(parameters);
				this._hwndSource.AddHook(this.WndProc);
			}

			if (this._isRegistered || this._hwndSource.Handle == IntPtr.Zero)
			{
				return;
			}

			var data = new APPBARDATA
			{
				cbSize = Marshal.SizeOf<APPBARDATA>(),
				hWnd = this._hwndSource.Handle,
				uCallbackMessage = WM_APPBAR_CALLBACK
			};

			if (SHAppBarMessage(ABM_NEW, ref data) != IntPtr.Zero)
			{
				this._isRegistered = true;
			}
		}

		private void ApplyPosition(Rectangle monitor, uint edge, int width)
		{
			if (this._isApplyingPosition || !this._isRegistered || this._hwndSource == null || this._hwndSource.Handle == IntPtr.Zero)
			{
				return;
			}

			this._isApplyingPosition = true;
			try
			{
				var data = new APPBARDATA
				{
					cbSize = Marshal.SizeOf<APPBARDATA>(),
					hWnd = this._hwndSource.Handle,
					uEdge = edge,
					rc = new RECT
					{
						Left = edge == ABE_LEFT ? monitor.Left : monitor.Right - width,
						Top = monitor.Top,
						Right = edge == ABE_LEFT ? monitor.Left + width : monitor.Right,
						Bottom = monitor.Bottom
					}
				};

				SHAppBarMessage(ABM_QUERYPOS, ref data);

				// ABM_QUERYPOS adjusts Top/Bottom (e.g. for the taskbar) and may shift Left/Right;
				// re-apply our desired strip width before committing via ABM_SETPOS.
				if (edge == ABE_LEFT)
				{
					data.rc.Right = data.rc.Left + width;
				}
				else
				{
					data.rc.Left = data.rc.Right - width;
				}

				SHAppBarMessage(ABM_SETPOS, ref data);

				this._appliedMonitor = monitor;
				this._appliedEdge = edge;
				this._appliedWidth = width;
			}
			finally
			{
				this._isApplyingPosition = false;
			}
		}

		private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
		{
			if (msg == WM_APPBAR_CALLBACK
				&& wParam.ToInt32() == ABN_POSCHANGED
				&& this._isRegistered
				&& this._appliedWidth > 0)
			{
				this.ApplyPosition(this._appliedMonitor, this._appliedEdge, this._appliedWidth);
				handled = true;
			}

			return IntPtr.Zero;
		}

		private static bool TryComputeStrip(IEnumerable<IThumbnailView> views, out Rectangle bestMonitor, out uint bestEdge, out int bestWidth)
		{
			bestMonitor = Rectangle.Empty;
			bestEdge = ABE_LEFT;
			bestWidth = 0;

			IReadOnlyList<Rectangle> monitors = DisplayMonitors.GetMonitorBounds();
			if (monitors.Count == 0)
			{
				return false;
			}

			var perMonitor = new Dictionary<int, List<Rectangle>>();
			foreach (IThumbnailView view in views)
			{
				if (!view.IsActive)
				{
					continue;
				}

				Size size = view.ThumbnailSize;
				if (size.Width <= 0 || size.Height <= 0)
				{
					continue;
				}

				var rect = new Rectangle(view.ThumbnailLocation, size);
				int centerX = rect.Left + (rect.Width / 2);
				int centerY = rect.Top + (rect.Height / 2);

				int monitorIndex = -1;
				for (int i = 0; i < monitors.Count; i++)
				{
					if (monitors[i].Contains(centerX, centerY))
					{
						monitorIndex = i;
						break;
					}
				}

				if (monitorIndex < 0)
				{
					continue;
				}

				if (!perMonitor.TryGetValue(monitorIndex, out List<Rectangle> list))
				{
					list = new List<Rectangle>();
					perMonitor[monitorIndex] = list;
				}

				list.Add(rect);
			}

			int bestCount = 0;
			foreach (KeyValuePair<int, List<Rectangle>> entry in perMonitor)
			{
				Rectangle monitor = monitors[entry.Key];
				List<Rectangle> thumbs = entry.Value;
				int maxWidth = (int)(monitor.Width * MaxMonitorFraction);

				// Check Left edge
				int leftCount = MeasureLeftStrip(monitor, thumbs, out int leftWidth);
				leftWidth = Math.Min(leftWidth, maxWidth);
				if (leftCount > 0 && leftWidth >= MinStripWidthPx && leftCount > bestCount)
				{
					bestCount = leftCount;
					bestMonitor = monitor;
					bestEdge = ABE_LEFT;
					bestWidth = leftWidth;
				}

				// Check Right edge
				int rightCount = MeasureRightStrip(monitor, thumbs, out int rightWidth);
				rightWidth = Math.Min(rightWidth, maxWidth);
				if (rightCount > 0 && rightWidth >= MinStripWidthPx && rightCount > bestCount)
				{
					bestCount = rightCount;
					bestMonitor = monitor;
					bestEdge = ABE_RIGHT;
					bestWidth = rightWidth;
				}
			}

			return bestCount > 0;
		}

		private static int MeasureLeftStrip(Rectangle monitor, List<Rectangle> thumbs, out int stripWidth)
		{
			thumbs.Sort((a, b) => a.Left.CompareTo(b.Left));

			int stripRight = monitor.Left;
			int count = 0;

			foreach (Rectangle thumb in thumbs)
			{
				int tolerance = count == 0 ? EdgeAnchorTolerancePx : ColumnGapTolerancePx;
				if (thumb.Left > stripRight + tolerance)
				{
					break;
				}

				if (thumb.Right > stripRight)
				{
					stripRight = thumb.Right;
				}

				count++;
			}

			stripWidth = Math.Max(0, stripRight - monitor.Left);
			return count;
		}

		private static int MeasureRightStrip(Rectangle monitor, List<Rectangle> thumbs, out int stripWidth)
		{
			thumbs.Sort((a, b) => b.Right.CompareTo(a.Right));

			int stripLeft = monitor.Right;
			int count = 0;

			foreach (Rectangle thumb in thumbs)
			{
				int tolerance = count == 0 ? EdgeAnchorTolerancePx : ColumnGapTolerancePx;
				if (thumb.Right < stripLeft - tolerance)
				{
					break;
				}

				if (thumb.Left < stripLeft)
				{
					stripLeft = thumb.Left;
				}

				count++;
			}

			stripWidth = Math.Max(0, monitor.Right - stripLeft);
			return count;
		}
	}
}
