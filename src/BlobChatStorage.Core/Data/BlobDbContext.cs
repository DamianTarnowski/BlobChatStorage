using Microsoft.EntityFrameworkCore;
using BlobChatStorage.Core.Models;

namespace BlobChatStorage.Core.Data;

public class BlobDbContext : DbContext
{
    public DbSet<BlobInfo> Blobs { get; set; }
    public DbSet<UploadSession> UploadSessions { get; set; }
    public DbSet<ChunkInfo> Chunks { get; set; }
    public DbSet<ThumbnailInfo> Thumbnails { get; set; }
    public DbSet<CompressionInfo> Compressions { get; set; }

    public BlobDbContext(DbContextOptions<BlobDbContext> options) : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Konfiguracja BlobInfo
        modelBuilder.Entity<BlobInfo>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasMaxLength(50);
            entity.Property(e => e.FileName).HasMaxLength(500).IsRequired();
            entity.Property(e => e.ContentType).HasMaxLength(100);
            entity.Property(e => e.FilePath).HasMaxLength(1000).IsRequired();
            entity.Property(e => e.ChatId).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Size).IsRequired();
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.IsDeleted).HasDefaultValue(false);
            entity.Property(e => e.DeletedAt);
            entity.Property(e => e.ExpiresAt);
            entity.Property(e => e.ContentHash).HasMaxLength(64);
            entity.Property(e => e.IsPhysicalOwner).HasDefaultValue(true);
            entity.Property(e => e.IsEncrypted).HasDefaultValue(false);
            entity.Property(e => e.ModerationStatus).HasConversion<string>().HasDefaultValue(ModerationStatus.Clean);
            entity.Property(e => e.ModerationDetail).HasMaxLength(1000);
            entity.Property(e => e.IsQuarantined).HasDefaultValue(false);
            
            // Indeksy dla wydajności
            entity.HasIndex(e => e.ChatId);
            entity.HasIndex(e => e.CreatedAt);
            entity.HasIndex(e => new { e.ChatId, e.CreatedAt });
            entity.HasIndex(e => e.IsDeleted);
            entity.HasIndex(e => e.ExpiresAt);
            entity.HasIndex(e => e.ContentHash);
            entity.HasIndex(e => new { e.ContentHash, e.ContentType });
            entity.HasIndex(e => e.ModerationStatus);
            entity.HasIndex(e => e.IsQuarantined);
        });

        // Konfiguracja UploadSession
        modelBuilder.Entity<UploadSession>(entity =>
        {
            entity.HasKey(e => e.UploadId);
            entity.Property(e => e.UploadId).HasMaxLength(50);
            entity.Property(e => e.UploadToken).HasMaxLength(100);
            entity.Property(e => e.FileName).HasMaxLength(500).IsRequired();
            entity.Property(e => e.ContentType).HasMaxLength(100);
            entity.Property(e => e.ChatId).HasMaxLength(100).IsRequired();
            entity.Property(e => e.TotalSize).IsRequired();
            entity.Property(e => e.TotalChunks).IsRequired();
            entity.Property(e => e.ChunkSize).IsRequired();
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.ExpiresAt);
            entity.Property(e => e.Status).HasConversion<string>().IsRequired();
            entity.Property(e => e.FinalBlobId).HasMaxLength(50);
            entity.Property(e => e.DeviceId).HasMaxLength(100);
            entity.Property(e => e.LastChunkIndex).IsRequired();
            
            // Relacja z kawałkami
            entity.HasMany<ChunkInfo>()
                  .WithOne()
                  .HasForeignKey(c => c.UploadId)
                  .OnDelete(DeleteBehavior.Cascade);
            
            // Indeksy
            entity.HasIndex(e => e.Status);
            entity.HasIndex(e => e.CreatedAt);
            entity.HasIndex(e => e.ChatId);
            entity.HasIndex(e => e.UploadToken);
        });

        // Konfiguracja ChunkInfo
        modelBuilder.Entity<ChunkInfo>(entity =>
        {
            entity.HasKey(e => new { e.UploadId, e.ChunkNumber });
            entity.Property(e => e.UploadId).HasMaxLength(50);
            entity.Property(e => e.ChunkNumber).IsRequired();
            entity.Property(e => e.ChunkSize).IsRequired();
            entity.Property(e => e.Offset).IsRequired();
            entity.Property(e => e.ChunkPath).HasMaxLength(1000).IsRequired();
            entity.Property(e => e.Checksum).HasMaxLength(100);
            entity.Property(e => e.UploadedAt).IsRequired();
            entity.Property(e => e.IsUploaded).IsRequired();
            
            // Indeksy
            entity.HasIndex(e => e.UploadId);
            entity.HasIndex(e => e.IsUploaded);
        });

        // Konfiguracja ThumbnailInfo
        modelBuilder.Entity<ThumbnailInfo>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasMaxLength(50);
            entity.Property(e => e.BlobId).HasMaxLength(50).IsRequired();
            entity.Property(e => e.Size).HasConversion<string>().IsRequired();
            entity.Property(e => e.Width).IsRequired();
            entity.Property(e => e.Height).IsRequired();
            entity.Property(e => e.FilePath).HasMaxLength(1000).IsRequired();
            entity.Property(e => e.FileSize).IsRequired();
            entity.Property(e => e.ContentType).HasMaxLength(100);
            entity.Property(e => e.CreatedAt).IsRequired();
            
            // Relacja z BlobInfo
            entity.HasOne<BlobInfo>()
                  .WithMany()
                  .HasForeignKey(t => t.BlobId)
                  .OnDelete(DeleteBehavior.Cascade);
            
            // Indeksy
            entity.HasIndex(e => e.BlobId);
            entity.HasIndex(e => new { e.BlobId, e.Size }).IsUnique();
            entity.HasIndex(e => e.CreatedAt);
        });

        // Konfiguracja CompressionInfo
        modelBuilder.Entity<CompressionInfo>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasMaxLength(50);
            entity.Property(e => e.BlobId).HasMaxLength(50).IsRequired();
            entity.Property(e => e.OriginalFormat).HasMaxLength(20).IsRequired();
            entity.Property(e => e.CompressedFormat).HasMaxLength(20).IsRequired();
            entity.Property(e => e.CompressionType).HasConversion<string>().IsRequired();
            entity.Property(e => e.Status).HasConversion<string>().IsRequired();
            entity.Property(e => e.FilePath).HasMaxLength(1000).IsRequired();
            entity.Property(e => e.ProcessorUsed).HasMaxLength(50).IsRequired();
            entity.Property(e => e.ErrorMessage).HasMaxLength(1000);
            entity.Property(e => e.CreatedAt).IsRequired();
                entity.Property(e => e.Width);
                entity.Property(e => e.Height);
                entity.Property(e => e.BitrateKbps);
                entity.Property(e => e.VariantLabel).HasMaxLength(20);
            
            // Relacja z BlobInfo
            entity.HasOne<BlobInfo>()
                  .WithMany()
                  .HasForeignKey(c => c.BlobId)
                  .OnDelete(DeleteBehavior.Cascade);
            
            // Indeksy
            entity.HasIndex(e => e.BlobId);
            entity.HasIndex(e => e.Status);
            entity.HasIndex(e => e.CompressionType);
            entity.HasIndex(e => e.CreatedAt);
            entity.HasIndex(e => new { e.BlobId, e.CompressionType });
                entity.HasIndex(e => e.VariantLabel);
        });

        base.OnModelCreating(modelBuilder);
    }
}