using ErganiManager.LocalCache;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ErganiManager.LocalCache.Migrations;

[DbContext(typeof(LocalCacheDbContext))]
[Migration("20261203090000_CompanyScopedClientEventId")]
public partial class CompanyScopedClientEventId : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_PendingSubmissions_ClientEventId",
            table: "PendingSubmissions");

        migrationBuilder.CreateIndex(
            name: "IX_PendingSubmissions_CompanyId_ClientEventId",
            table: "PendingSubmissions",
            columns: new[] { "CompanyId", "ClientEventId" },
            unique: true,
            filter: "\"ClientEventId\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_PendingSubmissions_CompanyId_ClientEventId",
            table: "PendingSubmissions");

        migrationBuilder.CreateIndex(
            name: "IX_PendingSubmissions_ClientEventId",
            table: "PendingSubmissions",
            column: "ClientEventId",
            unique: true);
    }
}
