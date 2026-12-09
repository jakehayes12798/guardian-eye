using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GuardianEye.Lens.Pets.Migrations;

public partial class AddAuditAttributionAndAppendOnly : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Actor",
            schema: "pets",
            table: "change_log",
            type: "character varying(300)",
            maxLength: 300,
            nullable: false,
            defaultValue: "local"
        );
        migrationBuilder.AddColumn<string>(
            name: "Origin",
            schema: "pets",
            table: "change_log",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "local"
        );
        migrationBuilder.AddColumn<string>(
            name: "RequestId",
            schema: "pets",
            table: "change_log",
            type: "character varying(100)",
            maxLength: 100,
            nullable: false,
            defaultValue: ""
        );

        migrationBuilder.Sql(
            """
            CREATE OR REPLACE FUNCTION pets.reject_change_log_mutation()
            RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'pets.change_log is append-only; % is not permitted', TG_OP;
                RETURN NULL;
            END;
            $$;

            CREATE TRIGGER change_log_no_update_or_delete
            BEFORE UPDATE OR DELETE ON pets.change_log
            FOR EACH ROW EXECUTE FUNCTION pets.reject_change_log_mutation();

            CREATE TRIGGER change_log_no_truncate
            BEFORE TRUNCATE ON pets.change_log
            FOR EACH STATEMENT EXECUTE FUNCTION pets.reject_change_log_mutation();
            """
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP TRIGGER IF EXISTS change_log_no_truncate ON pets.change_log;
            DROP TRIGGER IF EXISTS change_log_no_update_or_delete ON pets.change_log;
            DROP FUNCTION IF EXISTS pets.reject_change_log_mutation();
            """
        );
        migrationBuilder.DropColumn(name: "Actor", schema: "pets", table: "change_log");
        migrationBuilder.DropColumn(name: "Origin", schema: "pets", table: "change_log");
        migrationBuilder.DropColumn(name: "RequestId", schema: "pets", table: "change_log");
    }
}
