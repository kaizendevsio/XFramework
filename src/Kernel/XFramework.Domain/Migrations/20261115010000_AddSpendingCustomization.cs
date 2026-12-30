using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using XFramework.Domain.Contexts;

namespace XFramework.Domain.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261115010000_AddSpendingCustomization")]
public sealed class AddSpendingCustomization : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "Wallet"."SpendingProfile" (
            "TenantId" uuid NOT NULL,
            "OwnerId" uuid NOT NULL,
            "Version" integer NOT NULL,
            "Document" jsonb NOT NULL,
            "ModifiedAt" timestamp with time zone NOT NULL,
            CONSTRAINT "PK_SpendingProfile" PRIMARY KEY ("TenantId", "OwnerId")
        );
        CREATE TABLE "Wallet"."SpendingAnnotation" (
            "TenantId" uuid NOT NULL,
            "OwnerId" uuid NOT NULL,
            "EntryId" uuid NOT NULL,
            "Version" integer NOT NULL,
            "CategoryId" uuid,
            "LabelIds" uuid[] NOT NULL,
            "Note" character varying(200) NOT NULL,
            "EffectiveAt" timestamp with time zone NOT NULL,
            "ModifiedAt" timestamp with time zone NOT NULL,
            CONSTRAINT "PK_SpendingAnnotation" PRIMARY KEY ("TenantId", "OwnerId", "EntryId"),
            CONSTRAINT "FK_SpendingAnnotation_WalletLedgerEntry_EntryId" FOREIGN KEY ("EntryId") REFERENCES "Wallet"."WalletLedgerEntry" ("ID") ON DELETE RESTRICT
        );
        CREATE INDEX "IX_SpendingAnnotation_EntryId" ON "Wallet"."SpendingAnnotation" ("EntryId");
        CREATE INDEX "IX_SpendingAnnotation_TenantId_OwnerId_EffectiveAt" ON "Wallet"."SpendingAnnotation" ("TenantId", "OwnerId", "EffectiveAt");
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("SpendingAnnotation", "Wallet");
        migrationBuilder.DropTable("SpendingProfile", "Wallet");
    }
}
