/*
 * File: Program.cs
 * Purpose: Entry point and ASP.NET Core host configuration for the Stack Or Borrow Admin Blazor Server web application.
 * Structure:
 *   - Interactive Server Razor component registration and HttpClient setup targeting ServerApi:BaseUrl
 *   - Scoped AdminApiClient and AdminHubConnectionService DI registrations
 *   - HTTP middleware pipeline (exception handling, HSTS, static assets, antiforgery) and App component mapping
 */
using StackOrBorrow.Server.Admin.Components;
using StackOrBorrow.Server.Admin.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var apiBaseUrl = builder.Configuration["ServerApi:BaseUrl"] ?? "http://localhost:5000";

builder.Services.AddScoped(sp => new HttpClient
{
    BaseAddress = new Uri(apiBaseUrl)
});

builder.Services.AddScoped<AdminApiClient>();
builder.Services.AddScoped<AdminHubConnectionService>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStaticFiles();
app.MapStaticAssets();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
