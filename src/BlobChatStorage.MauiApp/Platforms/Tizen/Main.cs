using System;
using Microsoft.Maui;
using Microsoft.Maui.Hosting;

namespace BlobChatStorage.MauiApp;

class Program : MauiApplication
{
	protected override global::Microsoft.Maui.Hosting.MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

	static void Main(string[] args)
	{
		var app = new Program();
		app.Run(args);
	}
}
