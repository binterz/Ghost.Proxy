using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Ghost.Proxy.Core.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "AppSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    RenewalThresholdDays = table.Column<int>(type: "int", nullable: true),
                    ReconcileIntervalMinutes = table.Column<int>(type: "int", nullable: true),
                    AcmeServer = table.Column<int>(type: "int", nullable: true),
                    AcmeDirectoryUrl = table.Column<string>(type: "longtext", nullable: true),
                    AcmeContactEmail = table.Column<string>(type: "longtext", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppSettings", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "DnsSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    Provider = table.Column<int>(type: "int", nullable: false),
                    TechnitiumServerUrl = table.Column<string>(type: "longtext", nullable: true),
                    TechnitiumToken = table.Column<string>(type: "longtext", nullable: true),
                    TechnitiumUser = table.Column<string>(type: "longtext", nullable: true),
                    TechnitiumPassword = table.Column<string>(type: "longtext", nullable: true),
                    CloudflareToken = table.Column<string>(type: "longtext", nullable: true),
                    CloudflareZoneId = table.Column<string>(type: "longtext", nullable: true),
                    Zone = table.Column<string>(type: "longtext", nullable: true),
                    TtlSeconds = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DnsSettings", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "HostRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    Hostname = table.Column<string>(type: "varchar(255)", nullable: false),
                    PathPrefix = table.Column<string>(type: "longtext", nullable: true),
                    TargetAddress = table.Column<string>(type: "longtext", nullable: false),
                    Enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetime", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HostRules", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ManagedCertificates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    Hostname = table.Column<string>(type: "varchar(255)", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    IssuedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    SerialNumber = table.Column<string>(type: "longtext", nullable: true),
                    LastError = table.Column<string>(type: "longtext", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManagedCertificates", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_HostRules_Hostname",
                table: "HostRules",
                column: "Hostname");

            migrationBuilder.CreateIndex(
                name: "IX_ManagedCertificates_Hostname",
                table: "ManagedCertificates",
                column: "Hostname");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppSettings");

            migrationBuilder.DropTable(
                name: "DnsSettings");

            migrationBuilder.DropTable(
                name: "HostRules");

            migrationBuilder.DropTable(
                name: "ManagedCertificates");
        }
    }
}
