using Microsoft.EntityFrameworkCore;

namespace CineFind.Core;

public class CineFindDbContext(DbContextOptions<CineFindDbContext> options) : DbContext(options)
{
    public DbSet<Film> Films => Set<Film>();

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
    }
}