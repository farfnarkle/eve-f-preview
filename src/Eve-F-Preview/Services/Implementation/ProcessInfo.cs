using System;

namespace EveFPreview.Services.Implementation
{
	sealed class ProcessInfo : IProcessInfo
	{
		public ProcessInfo(IntPtr handle, string title, bool isExternalApp = false, string baseTitle = null, bool isEveClient = false)
		{
			this.Handle = handle;
			this.Title = title;
			this.BaseTitle = baseTitle ?? title;
			this.IsExternalApp = isExternalApp;
			this.IsEveClient = isEveClient;
		}

		public IntPtr Handle { get; }
		public string Title { get; }
		public string BaseTitle { get; }
		public bool IsExternalApp { get; }
		public bool IsEveClient { get; }
	}
}
