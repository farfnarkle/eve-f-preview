using System;
using System.Drawing;
using EveFPreview.Configuration;

namespace EveFPreview.View
{
	sealed class ThumbnailViewFactory : IThumbnailViewFactory
	{
		private readonly IApplicationController _controller;
		private readonly bool _enableWineCompatibilityMode;

		public ThumbnailViewFactory(IApplicationController controller, IThumbnailConfiguration configuration)
		{
			this._controller = controller;
			this._enableWineCompatibilityMode = configuration.EnableWineCompatibilityMode;
		}

		public IThumbnailView Create(IntPtr id, string title, Size size, bool isExternalApp = false, string baseTitle = null, bool isEveClient = false)
		{
			IThumbnailView view = this._enableWineCompatibilityMode
				? (IThumbnailView)this._controller.Create<StaticThumbnailView>()
				: (IThumbnailView)this._controller.Create<LiveThumbnailView>();

			view.Id = id;
			// Before Title: setting the title applies the portrait setting, which apps never use.
			view.IsExternalApp = isExternalApp;
			view.IsEveClient = isEveClient;
			view.BaseTitle = baseTitle ?? title;
			view.Title = title;
			view.ThumbnailSize = size;

			return view;
		}
	}
}