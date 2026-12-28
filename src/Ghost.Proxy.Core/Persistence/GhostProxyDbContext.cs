using Microsoft.EntityFrameworkCore;
using Ghost.Proxy.Core.Certificates;
using Ghost.Proxy.Core.HostRules;
using Ghost.Proxy.Core.Settings;

namespace Ghost.Proxy.Core.Persistence;

public class GhostProxyDbContext(DbContextOptions<GhostProxyDbContext> options) : DbContext(options)
{
    public DbSet<HostRule> HostRules => Set<HostRule>();

    public DbSet<ManagedCertificate> ManagedCertificates => Set<ManagedCertificate>();

    public DbSet<CertificateEvent> CertificateEvents => Set<CertificateEvent>();

    public DbSet<AppSettings> AppSettings => Set<AppSettings>();

    public DbSet<DnsSettings> DnsSettings => Set<DnsSettings>();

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

        modelBuilder.Entity<CertificateEvent>(entity =>
        {
            entity.ToTable("CertificateEvents");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Hostname).IsRequired();
            entity.Property(e => e.Message);
            entity.Property(e => e.EventType);
            // No FK to ManagedCertificates: history must outlive the certificate row.
            entity.HasIndex(e => e.CertificateId);
            entity.HasIndex(e => e.Timestamp);
        });

        modelBuilder.Entity<AppSettings>(entity =>
        {
            entity.ToTable("AppSettings");
            entity.HasKey(s => s.Id);
        });

        modelBuilder.Entity<DnsSettings>(entity =>
        {
            entity.ToTable("DnsSettings");
            entity.HasKey(s => s.Id);
        });
    }
}