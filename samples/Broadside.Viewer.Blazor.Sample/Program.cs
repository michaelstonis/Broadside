using System.Globalization;
using Broadside.Viewer.Blazor;
using Broadside.Viewer.Blazor.Sample;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

// The render worker (#357) runs this Main too: there it only serves tiles, with the engine the page opens documents with.
if (RenderWorker.IsWorker)
{
    RenderWorker.Serve(static () => Demo.Options.Engine!);
    return;
}

WebAssemblyHostBuilder builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddScoped<Demo>();
WebAssemblyHost host = builder.Build();

// ?culture=de (the View panel's language picker reloads with it, #665): the app runs in that culture, so RunAsync loads the viewer's
// translation for it (the satellite assembly Broadside.Viewer.resources.dll of that language, and no other) before the first render.
string query = new Uri(host.Services.GetRequiredService<NavigationManager>().Uri).Query;
foreach (string pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
{
    string[] parts = pair.Split('=', 2);
    if (parts.Length == 2 && parts[0] == "culture" && parts[1].Length > 0)
    {
        CultureInfo culture = CultureInfo.GetCultureInfo(Uri.UnescapeDataString(parts[1]));
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}

await host.RunAsync().ConfigureAwait(false);
