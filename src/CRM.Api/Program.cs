using CRM.Infrastructure;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Crm")
    ?? throw new InvalidOperationException(
        "Database connection string is missing. Set the ConnectionStrings__Crm environment variable.");

builder.Services.AddOpenApi();
builder.Services.AddDbContext<CrmDbContext>(options =>
    options.UseSqlServer(connectionString));

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.Run();
