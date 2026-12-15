using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HireFlow.Hiring.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddJobDetailColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "closed_at_utc",
                table: "jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "currency",
                table: "jobs",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "USD");

            migrationBuilder.AddColumn<string>(
                name: "department",
                table: "jobs",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "requirements",
                table: "jobs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "skills",
                table: "jobs",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<string>(
                name: "work_mode",
                table: "jobs",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "closed_at_utc",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "currency",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "department",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "requirements",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "skills",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "work_mode",
                table: "jobs");
        }
    }
}
