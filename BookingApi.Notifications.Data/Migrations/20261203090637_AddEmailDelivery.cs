using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingApi.Notifications.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "email_sent_at",
                schema: "notifications",
                table: "notifications",
                type: "timestamp with time zone",
                nullable: true);
            
            migrationBuilder.Sql("""
                 CREATE VIEW notifications.user_contacts AS
                 SELECT id AS user_id, email
                 FROM public.users
                 WHERE is_active;
                 """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP VIEW IF EXISTS notifications.user_contacts;");
            
            migrationBuilder.DropColumn(
                name: "email_sent_at",
                schema: "notifications",
                table: "notifications");
        }
    }
}
