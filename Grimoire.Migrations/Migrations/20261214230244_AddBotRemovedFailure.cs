// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Grimoire.Migrations
{
    /// <inheritdoc />
    public partial class AddBotRemovedFailure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Mutes_LastFailure",
                schema: "Settings",
                table: "Mutes"
            );

            migrationBuilder.DropCheckConstraint(
                name: "CK_ChannelLocks_LastFailure",
                schema: "Settings",
                table: "ChannelLocks"
            );

            migrationBuilder.AddCheckConstraint(
                name: "CK_Mutes_LastFailure",
                schema: "Settings",
                table: "Mutes",
                sql: "\"LastFailure\" IN ('TargetGone', 'RoleGone', 'Refused', 'Defect', 'BotRemoved')"
            );

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChannelLocks_LastFailure",
                schema: "Settings",
                table: "ChannelLocks",
                sql: "\"LastFailure\" IN ('TargetGone', 'Refused', 'Defect', 'BotRemoved')"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Mutes_LastFailure",
                schema: "Settings",
                table: "Mutes"
            );

            migrationBuilder.DropCheckConstraint(
                name: "CK_ChannelLocks_LastFailure",
                schema: "Settings",
                table: "ChannelLocks"
            );

            migrationBuilder.AddCheckConstraint(
                name: "CK_Mutes_LastFailure",
                schema: "Settings",
                table: "Mutes",
                sql: "\"LastFailure\" IN ('TargetGone', 'RoleGone', 'Refused', 'Defect')"
            );

            migrationBuilder.AddCheckConstraint(
                name: "CK_ChannelLocks_LastFailure",
                schema: "Settings",
                table: "ChannelLocks",
                sql: "\"LastFailure\" IN ('TargetGone', 'Refused', 'Defect')"
            );
        }
    }
}
