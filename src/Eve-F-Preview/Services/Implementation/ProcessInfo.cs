using System;

namespace EveFPreview.Services.Implementation
{
	sealed class ProcessInfo : IProcessInfo
	{
		public ProcessInfo(IntPtr handle, string title, bool isExternalApp = false, string baseTitle = null)
		{
			this.Handle = handle;
			this.Title = title;
			this.BaseTitle = baseTitle ?? title;
			this.IsExternalApp = isExternalApp;
		}

		public IntPtr Handle { get; }
		public string Title { get; }
		public string BaseTitle { get; }
		public bool IsExternalApp { get; }
	}
}
