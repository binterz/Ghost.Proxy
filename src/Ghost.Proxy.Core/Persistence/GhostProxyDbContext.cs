using Microsoft.EntityFrameworkCore;
using Ghost.Proxy.Core.Certificates;
using Ghost.Proxy.Core.HostRules;

namespace Ghost.Proxy.Core.Persistence;

public class GhostProxyDbContext(DbContextOptions<GhostProxyDbContext> options) : DbContext(options)
{
    public DbSet<HostRule> HostRules => Set<HostRule>();

    public DbSet<ManagedCertificate> ManagedCertificates => Set<ManagedCertificate>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<HostRule>(entity =>
        {
            entity.ToTable("HostRules");
            entity.HasKey(r => r.Id);
            entity.Property(r => r.Hostname).IsRequired();
            entity.Property(r => r.TargetAddress).IsRequired();
            entity.HasIndex(r => r.Hostname);
        });

        modelBuilder.Entity<ManagedCertificate>(entity =>
        {
            entity.ToTable("ManagedCertificates");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Hostname).IsRequired();
            entity.Property(c => c.Status);
            entity.HasIndex(c => c.Hostname);
        });
    }
}