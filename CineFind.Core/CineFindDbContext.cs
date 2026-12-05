using Microsoft.EntityFrameworkCore;

namespace CineFind.Core;

public class CineFindDbContext(DbContextOptions<CineFindDbContext> options) : DbContext(options)
{
    public DbSet<Film> Films => Set<Film>();
    public DbSet<FilmChunk> FilmChunks => Set<FilmChunk>();
    public DbSet<FilmArticle> FilmArticles => Set<FilmArticle>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasPostgresExtension("vector");

        b.Entity<Film>(e =>
        {
            e.HasIndex(f => f.TmdbId).IsUnique();
            e.Property(f => f.Embedding).HasColumnType("vector(768)");
            e.HasIndex(f => f.Embedding)
                .HasMethod("hnsw")
                .HasOperators("vector_cosine_ops");
        });

        b.Entity<FilmChunk>(e =>
        {
            e.HasOne(c => c.Film).WithMany(f => f.Chunks).HasForeignKey(c => c.FilmId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(c => new { c.FilmId, c.Section, c.ChunkIndex }).IsUnique();
            e.Property(c => c.Embedding).HasColumnType("vector(768)");
            e.HasIndex(c => c.Embedding).HasMethod("hnsw").HasOperators("vector_cosine_ops");
        });

// in OnModelCreating:
        b.Entity<FilmArticle>(e =>
        {
            e.HasKey(a => a.FilmId);
            e.HasOne(a => a.Film).WithOne().HasForeignKey<FilmArticle>(a => a.FilmId).OnDelete(DeleteBehavior.Cascade);
        }); 
    }
}