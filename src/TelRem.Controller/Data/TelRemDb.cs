using Microsoft.EntityFrameworkCore;
using TelRem.Shared;

namespace TelRem.Controller.Data;

public sealed class TelRemDb(DbContextOptions<TelRemDb> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<SipAccount> SipAccounts => Set<SipAccount>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<Setting> Settings => Set<Setting>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.HasIndex(u => u.Username).IsUnique();
            e.Property(u => u.Username).HasMaxLength(64);
            e.Property(u => u.DisplayName).HasMaxLength(128);
        });

        b.Entity<Contact>(e =>
        {
            e.Property(c => c.Name).HasMaxLength(128);
            e.Property(c => c.Number).HasMaxLength(64);
        });

        b.Entity<Setting>(e =>
        {
            e.HasKey(s => s.Key);
            e.Property(s => s.Key).HasMaxLength(64);
        });

        b.Entity<SipAccount>(e =>
        {
            e.HasOne(a => a.User).WithMany(u => u.SipAccounts).HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(a => a.Transport).HasConversion<string>();
            e.Property(a => a.Srtp).HasConversion<string>();
        });
    }
}

public sealed class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Username { get; set; }
    public required string DisplayName { get; set; }
    public string? Email { get; set; }
    public string PasswordHash { get; set; } = "";
    public bool IsAdmin { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<SipAccount> SipAccounts { get; set; } = [];

    public UserDto ToDto() => new(Id, Username, DisplayName, Email, IsAdmin, IsEnabled);
}

public sealed class SipAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }

    public required string Label { get; set; }
    public required string DisplayName { get; set; }
    public required string Username { get; set; }
    public required string AuthUsername { get; set; }
    /// <summary>Mit ASP.NET Data Protection verschlüsseltes SIP-Passwort (muss für das Provisioning entschlüsselbar sein).</summary>
    public string ProtectedPassword { get; set; } = "";
    public required string Domain { get; set; }
    public string? Proxy { get; set; }
    public SipTransport Transport { get; set; } = SipTransport.Udp;
    public SrtpMode Srtp { get; set; } = SrtpMode.Optional;

    public SipAccountDto ToDto() => new(Id, UserId, Label, DisplayName, Username, AuthUsername, Domain, Proxy, Transport, Srtp);
}

/// <summary>Gemeinsamer Kontakt im zentralen Telefonbuch.</summary>
public sealed class Contact
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required string Number { get; set; }

    public ContactDto ToDto() => new(Id, Name, Number);
}

/// <summary>Einstellung als JSON unter einem Schlüssel (z. B. "provisioning").</summary>
public sealed class Setting
{
    public required string Key { get; set; }
    public required string Value { get; set; }
}
