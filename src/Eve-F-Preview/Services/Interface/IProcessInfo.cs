using System;

namespace EveFPreview.Services
{
	public interface IProcessInfo
	{
		IntPtr Handle { get; }
		string Title { get; }

		/// <summary>Window title (or executable name for CycleApps) before any duplicate-instance suffix like " #2".</summary>
		string BaseTitle { get; }

		/// <summary>True for a non-EVE program added on the Other apps page (BaseTitle is then its executable name).</summary>
		bool IsExternalApp { get; }

		/// <summary>True when the window belongs to an EVE Online client process (exefile.exe).</summary>
		bool IsEveClient { get; }
	}
}
