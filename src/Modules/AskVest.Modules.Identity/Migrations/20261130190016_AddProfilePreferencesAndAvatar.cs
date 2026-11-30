using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AskVest.Modules.Identity.Migrations
{
    /// <inheritdoc />
    public partial class AddProfilePreferencesAndAvatar : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_security_events_event_type",
                schema: "identity",
                table: "security_events");

            migrationBuilder.AddColumn<byte[]>(
                name: "avatar_content",
                schema: "identity",
                table: "users",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "avatar_content_type",
                schema: "identity",
                table: "users",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "base_currency",
                schema: "identity",
                table: "users",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "USD");

            migrationBuilder.AddColumn<string>(
                name: "first_name",
                schema: "identity",
                table: "users",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "hide_balance",
                schema: "identity",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "last_name",
                schema: "identity",
                table: "users",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "preferred_mode",
                schema: "identity",
                table: "users",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_security_events_event_type",
                schema: "identity",
                table: "security_events",
                sql: "event_type IN ('SignUp', 'EmailVerified', 'LoginSucceeded', 'LoginFailed', 'LoginThrottled', 'DeviceVerificationRequested', 'DeviceTrusted', 'RefreshRotated', 'RefreshReuseDetected', 'SessionRevoked', 'AllSessionsRevoked', 'PasswordChanged', 'PasswordReset', 'PinSet', 'PinChanged', 'PinReset', 'PinFailed', 'PinLocked', 'StepUpGranted', 'StepUpConsumed', 'PhoneAdded', 'PhoneVerified', 'DeletionRequested', 'DeletionCancelled', 'AccountAnonymized', 'ProfileUpdated')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_security_events_event_type",
                schema: "identity",
                table: "security_events");

            migrationBuilder.DropColumn(
                name: "avatar_content",
                schema: "identity",
                table: "users");

            migrationBuilder.DropColumn(
                name: "avatar_content_type",
                schema: "identity",
                table: "users");

            migrationBuilder.DropColumn(
                name: "base_currency",
                schema: "identity",
                table: "users");

            migrationBuilder.DropColumn(
                name: "first_name",
                schema: "identity",
                table: "users");

            migrationBuilder.DropColumn(
                name: "hide_balance",
                schema: "identity",
                table: "users");

            migrationBuilder.DropColumn(
                name: "last_name",
                schema: "identity",
                table: "users");

            migrationBuilder.DropColumn(
                name: "preferred_mode",
                schema: "identity",
                table: "users");

            migrationBuilder.AddCheckConstraint(
                name: "ck_security_events_event_type",
                schema: "identity",
                table: "security_events",
                sql: "event_type IN ('SignUp', 'EmailVerified', 'LoginSucceeded', 'LoginFailed', 'LoginThrottled', 'DeviceVerificationRequested', 'DeviceTrusted', 'RefreshRotated', 'RefreshReuseDetected', 'SessionRevoked', 'AllSessionsRevoked', 'PasswordChanged', 'PasswordReset', 'PinSet', 'PinChanged', 'PinReset', 'PinFailed', 'PinLocked', 'StepUpGranted', 'StepUpConsumed', 'PhoneAdded', 'PhoneVerified', 'DeletionRequested', 'DeletionCancelled', 'AccountAnonymized')");
        }
    }
}
