using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using XFramework.Domain.Contexts;

namespace XFramework.Domain.Migrations;

/// <summary>
/// Wallet schema only: links between an owner's ledger entries and private receipt files held by Storage.
/// No ledger, balance or Storage-schema tables change.
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261116010000_AddSpendingPhotos")]
public sealed class AddSpendingPhotos : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "Wallet"."SpendingPhotoAttachment" (
            "Id" uuid NOT NULL,
            "TenantId" uuid NOT NULL,
            "OwnerId" uuid NOT NULL,
            "EntryId" uuid NOT NULL,
            "StorageFileId" uuid NOT NULL,
            "ContentType" character varying(40) NOT NULL,
            "SizeBytes" bigint NOT NULL,
            "Width" integer NOT NULL,
            "Height" integer NOT NULL,
            "CreatedAt" timestamp with time zone NOT NULL,
            CONSTRAINT "PK_SpendingPhotoAttachment" PRIMARY KEY ("Id"),
            CONSTRAINT "FK_SpendingPhotoAttachment_WalletLedgerEntry_EntryId" FOREIGN KEY ("EntryId") REFERENCES "Wallet"."WalletLedgerEntry" ("ID") ON DELETE RESTRICT
        );
        CREATE INDEX "IX_SpendingPhotoAttachment_EntryId" ON "Wallet"."SpendingPhotoAttachment" ("EntryId");
        CREATE INDEX "IX_SpendingPhotoAttachment_TenantId_OwnerId_EntryId" ON "Wallet"."SpendingPhotoAttachment" ("TenantId", "OwnerId", "EntryId");
        CREATE UNIQUE INDEX "IX_SpendingPhotoAttachment_TenantId_StorageFileId" ON "Wallet"."SpendingPhotoAttachment" ("TenantId", "StorageFileId");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("SpendingPhotoAttachment", "Wallet");
}
