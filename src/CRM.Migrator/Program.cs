using CRM.Infrastructure;
using Microsoft.EntityFrameworkCore;

var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Crm");

if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine(
        "Database connection string is missing. Set the ConnectionStrings__Crm environment variable.");
    return 1;
}

var options = new DbContextOptionsBuilder<CrmDbContext>()
    .UseSqlServer(
        connectionString,
        sql => sql.MigrationsAssembly(typeof(CrmDbContext).Assembly.FullName))
    .Options;

await using var dbContext = new CrmDbContext(options);

var pendingMigrations = (await dbContext.Database.GetPendingMigrationsAsync()).ToArray();

if (pendingMigrations.Length == 0)
{
    Console.WriteLine("Database is already up to date. No migrations to apply.");
    return 0;
}

Console.WriteLine($"Applying {pendingMigrations.Length} pending migration(s):");
foreach (var migration in pendingMigrations)
{
    Console.WriteLine($" - {migration}");
}

await dbContext.Database.MigrateAsync();

Console.WriteLine("Database migrations completed successfully.");
return 0;
