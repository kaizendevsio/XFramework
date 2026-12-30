
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using XFramework.Spending.Core;
using XFramework.Spending.Shared;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<SpendingApp>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");
var options = builder.Configuration.GetSection("Spending").Get<SpendingOptions>() ?? new();
options.IdentityApi = new Uri(new Uri(builder.HostEnvironment.BaseAddress), options.IdentityApi).AbsoluteUri;
options.WalletsApi = new Uri(new Uri(builder.HostEnvironment.BaseAddress), options.WalletsApi).AbsoluteUri;
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped(_ => new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
builder.Services.AddScoped<ISessionStore, MemorySessionStore>();
builder.Services.AddScoped<SpendingApiClient>();
builder.Services.AddSpendingUi();
await builder.Build().RunAsync();
