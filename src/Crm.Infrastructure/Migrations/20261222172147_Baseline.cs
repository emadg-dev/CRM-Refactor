using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRM.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Baseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF OBJECT_ID(N'dbo.cntContact', N'U') IS NULL
                BEGIN
                    CREATE TABLE [dbo].[cntContact]
                    (
                        [Id] BIGINT NOT NULL,
                        [TenantId] INT NOT NULL,
                        [LastActivityAt] DATETIME2 NULL,
                        CONSTRAINT [PK_cntContact] PRIMARY KEY ([Id])
                    );
                END;

                IF OBJECT_ID(N'dbo.crmActivity', N'U') IS NULL
                BEGIN
                    CREATE TABLE [dbo].[crmActivity]
                    (
                        [Id] BIGINT IDENTITY(1,1) NOT NULL,
                        [TenantId] INT NOT NULL,
                        [ContactId] BIGINT NOT NULL,
                        [Title] NVARCHAR(200) NOT NULL,
                        [CreatedAt] DATETIME2 NOT NULL
                            CONSTRAINT [DF_crmActivity_CreatedAt] DEFAULT (SYSUTCDATETIME()),
                        [WebhookSent] BIT NOT NULL,
                        [NotificationCreated] BIT NOT NULL,
                        CONSTRAINT [PK_crmActivity] PRIMARY KEY ([Id])
                    );
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Baseline represents an existing legacy schema and must never drop it.
        }
    }
}