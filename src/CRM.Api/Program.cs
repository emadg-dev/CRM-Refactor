using CRM.Api.Features.Activities;
using CRM.Api.Features.Tenancy;
using CRM.Api.Features.Webhooks;
using CRM.Infrastructure;
using CRM.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Crm")
    ?? throw new InvalidOperationException(
        "Database connection string is missing. Set the ConnectionStrings__Crm environment variable.");

builder.Services.AddOpenApi();
builder.Services.AddDbContext<CrmDbContext>(options =>
    options.UseSqlServer(connectionString));
builder.Services.AddScoped<ActivityRegistrationService>();
builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<ITenantContext>(services =>
    services.GetRequiredService<TenantContext>());
builder.Services.AddScoped<TenantContextMiddleware>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.UseRouting();
app.UseMiddleware<TenantContextMiddleware>();

app.MapTenantEndpoints();
app.MapActivityEndpoints();
app.MapWebhookSettingsEndpoints();

app.Run();
