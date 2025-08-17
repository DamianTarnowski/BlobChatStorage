using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlobChatStorage.Api.Migrations.BlobDb
{
    /// <inheritdoc />
    public partial class InitStorage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Blobs",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    FileName = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FilePath = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    ChatId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IsPhysicalOwner = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    IsEncrypted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    ModerationStatus = table.Column<string>(type: "text", nullable: false, defaultValue: "Clean"),
                    ModerationDetail = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    IsQuarantined = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Blobs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UploadSessions",
                columns: table => new
                {
                    UploadId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    UploadToken = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    FileName = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TotalSize = table.Column<long>(type: "bigint", nullable: false),
                    TotalChunks = table.Column<int>(type: "integer", nullable: false),
                    ChunkSize = table.Column<long>(type: "bigint", nullable: false),
                    ChatId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    FinalBlobId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DeviceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    LastChunkIndex = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UploadSessions", x => x.UploadId);
                });

            migrationBuilder.CreateTable(
                name: "Compressions",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BlobId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    OriginalFormat = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CompressedFormat = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OriginalSize = table.Column<long>(type: "bigint", nullable: false),
                    CompressedSize = table.Column<long>(type: "bigint", nullable: false),
                    CompressionType = table.Column<string>(type: "text", nullable: false),
                    Quality = table.Column<int>(type: "integer", nullable: false),
                    FilePath = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    ErrorMessage = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ProcessingTime = table.Column<TimeSpan>(type: "interval", nullable: false),
                    ProcessorUsed = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Width = table.Column<int>(type: "integer", nullable: true),
                    Height = table.Column<int>(type: "integer", nullable: true),
                    BitrateKbps = table.Column<int>(type: "integer", nullable: true),
                    VariantLabel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Compressions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Compressions_Blobs_BlobId",
                        column: x => x.BlobId,
                        principalTable: "Blobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Thumbnails",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BlobId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Size = table.Column<string>(type: "text", nullable: false),
                    Width = table.Column<int>(type: "integer", nullable: false),
                    Height = table.Column<int>(type: "integer", nullable: false),
                    FilePath = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    FileSize = table.Column<long>(type: "bigint", nullable: false),
                    ContentType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Thumbnails", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Thumbnails_Blobs_BlobId",
                        column: x => x.BlobId,
                        principalTable: "Blobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Chunks",
                columns: table => new
                {
                    UploadId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ChunkNumber = table.Column<int>(type: "integer", nullable: false),
                    ChunkSize = table.Column<long>(type: "bigint", nullable: false),
                    Offset = table.Column<long>(type: "bigint", nullable: false),
                    ChunkPath = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Checksum = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    UploadedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsUploaded = table.Column<bool>(type: "boolean", nullable: false),
                    UploadSessionUploadId = table.Column<string>(type: "character varying(50)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Chunks", x => new { x.UploadId, x.ChunkNumber });
                    table.ForeignKey(
                        name: "FK_Chunks_UploadSessions_UploadId",
                        column: x => x.UploadId,
                        principalTable: "UploadSessions",
                        principalColumn: "UploadId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Chunks_UploadSessions_UploadSessionUploadId",
                        column: x => x.UploadSessionUploadId,
                        principalTable: "UploadSessions",
                        principalColumn: "UploadId");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Blobs_ChatId",
                table: "Blobs",
                column: "ChatId");

            migrationBuilder.CreateIndex(
                name: "IX_Blobs_ChatId_CreatedAt",
                table: "Blobs",
                columns: new[] { "ChatId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Blobs_ContentHash",
                table: "Blobs",
                column: "ContentHash");

            migrationBuilder.CreateIndex(
                name: "IX_Blobs_ContentHash_ContentType",
                table: "Blobs",
                columns: new[] { "ContentHash", "ContentType" });

            migrationBuilder.CreateIndex(
                name: "IX_Blobs_CreatedAt",
                table: "Blobs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_Blobs_ExpiresAt",
                table: "Blobs",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_Blobs_IsDeleted",
                table: "Blobs",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_Blobs_IsQuarantined",
                table: "Blobs",
                column: "IsQuarantined");

            migrationBuilder.CreateIndex(
                name: "IX_Blobs_ModerationStatus",
                table: "Blobs",
                column: "ModerationStatus");

            migrationBuilder.CreateIndex(
                name: "IX_Chunks_IsUploaded",
                table: "Chunks",
                column: "IsUploaded");

            migrationBuilder.CreateIndex(
                name: "IX_Chunks_UploadId",
                table: "Chunks",
                column: "UploadId");

            migrationBuilder.CreateIndex(
                name: "IX_Chunks_UploadSessionUploadId",
                table: "Chunks",
                column: "UploadSessionUploadId");

            migrationBuilder.CreateIndex(
                name: "IX_Compressions_BlobId",
                table: "Compressions",
                column: "BlobId");

            migrationBuilder.CreateIndex(
                name: "IX_Compressions_BlobId_CompressionType",
                table: "Compressions",
                columns: new[] { "BlobId", "CompressionType" });

            migrationBuilder.CreateIndex(
                name: "IX_Compressions_CompressionType",
                table: "Compressions",
                column: "CompressionType");

            migrationBuilder.CreateIndex(
                name: "IX_Compressions_CreatedAt",
                table: "Compressions",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_Compressions_Status",
                table: "Compressions",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Compressions_VariantLabel",
                table: "Compressions",
                column: "VariantLabel");

            migrationBuilder.CreateIndex(
                name: "IX_Thumbnails_BlobId",
                table: "Thumbnails",
                column: "BlobId");

            migrationBuilder.CreateIndex(
                name: "IX_Thumbnails_BlobId_Size",
                table: "Thumbnails",
                columns: new[] { "BlobId", "Size" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Thumbnails_CreatedAt",
                table: "Thumbnails",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_UploadSessions_ChatId",
                table: "UploadSessions",
                column: "ChatId");

            migrationBuilder.CreateIndex(
                name: "IX_UploadSessions_CreatedAt",
                table: "UploadSessions",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_UploadSessions_Status",
                table: "UploadSessions",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_UploadSessions_UploadToken",
                table: "UploadSessions",
                column: "UploadToken");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Chunks");

            migrationBuilder.DropTable(
                name: "Compressions");

            migrationBuilder.DropTable(
                name: "Thumbnails");

            migrationBuilder.DropTable(
                name: "UploadSessions");

            migrationBuilder.DropTable(
                name: "Blobs");
        }
    }
}
