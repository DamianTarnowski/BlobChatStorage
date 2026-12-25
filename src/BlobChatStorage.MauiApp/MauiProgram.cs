using Microsoft.Extensions.Logging;

namespace BlobChatStorage.MauiApp;

public static class MauiProgram
{
	public static global::Microsoft.Maui.Hosting.MauiApp CreateMauiApp()
	{
		var builder = global::Microsoft.Maui.Hosting.MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
			});

        builder.Services.AddMauiBlazorWebView();
        // TODO: dodać MSAL/Identity dla MAUI (np. MSAL.NET + delegowanie tokenu do BlazorWebView)

#if DEBUG
		builder.Services.AddBlazorWebViewDeveloperTools();
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
