using CRM.Core.Enitites;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Text;

namespace CRM.Infrastructure;
public class CrmDbContext(DbContextOptions<CrmDbContext> options) : DbContext(options)
{
    public DbSet<CrmActivity> Activities => Set<CrmActivity>();
    public DbSet<CntContact> Contacts => Set<CntContact>();


    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
    modelBuilder.ApplyConfigurationsFromAssembly(typeof(CrmDbContext).Assembly);
}
