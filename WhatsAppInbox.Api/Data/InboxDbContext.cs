using Microsoft.EntityFrameworkCore;

namespace WhatsAppInbox.Api.Data;

public sealed class InboxDbContext(DbContextOptions<InboxDbContext> options) : DbContext(options)
{
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<InboxMessage> Messages => Set<InboxMessage>();
    public DbSet<BusinessProfile> BusinessProfiles => Set<BusinessProfile>();
    public DbSet<WhatsAppConnection> WhatsAppConnections => Set<WhatsAppConnection>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Contact>().HasIndex(x => x.WaId).IsUnique();
        modelBuilder.Entity<InboxMessage>().HasIndex(x => x.MetaMessageId).IsUnique().HasFilter("\"MetaMessageId\" IS NOT NULL");
        modelBuilder.Entity<InboxMessage>().HasIndex(x => new { x.ContactId, x.CreatedAt });
        modelBuilder.Entity<InboxMessage>().Property(x => x.Direction).HasMaxLength(16);
        modelBuilder.Entity<InboxMessage>().Property(x => x.Status).HasMaxLength(32);
        modelBuilder.Entity<Contact>().Property(x => x.WaId).HasMaxLength(64);
        modelBuilder.Entity<BusinessProfile>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.BusinessName).HasMaxLength(160).HasDefaultValue("");
            entity.Property(x => x.BusinessType).HasMaxLength(200).HasDefaultValue("");
            entity.Property(x => x.Services).HasDefaultValue("");
            entity.Property(x => x.Pricing).HasDefaultValue("");
            entity.Property(x => x.Policies).HasDefaultValue("");
            entity.Property(x => x.TrialLink).HasMaxLength(1000).HasDefaultValue("");
            entity.Property(x => x.ReplyLanguage).HasMaxLength(32).HasDefaultValue("customer");
            entity.Property(x => x.Tone).HasMaxLength(80).HasDefaultValue("friendly");
            entity.Property(x => x.AdditionalInstructions).HasDefaultValue("");
            entity.Property(x => x.CustomerGoals).HasDefaultValue("");
            entity.Property(x => x.InformationToCollect).HasDefaultValue("");
            entity.Property(x => x.Availability).HasDefaultValue("");
            entity.Property(x => x.AfterRequest).HasDefaultValue("");
            entity.Property(x => x.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
        });
        modelBuilder.Entity<WhatsAppConnection>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.PhoneNumberId).IsUnique();
            entity.Property(x => x.BusinessId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.WabaId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.PhoneNumberId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.DisplayPhoneNumber).HasMaxLength(64);
            entity.Property(x => x.EncryptedAccessToken).IsRequired();
            entity.Property(x => x.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
        });
    }
}

public sealed class Contact
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string WaId { get; set; }
    public string? Name { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<InboxMessage> Messages { get; set; } = [];
}

public sealed class InboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ContactId { get; set; }
    public Contact? Contact { get; set; }
    public string? MetaMessageId { get; set; }
    public required string Direction { get; set; }
    public required string Text { get; set; }
    public string? Source { get; set; }
    public string Status { get; set; } = "received";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BusinessProfile
{
    public int Id { get; set; } = 1;
    public string BusinessName { get; set; } = "";
    public string BusinessType { get; set; } = "";
    public string Services { get; set; } = "";
    public string Pricing { get; set; } = "";
    public string Policies { get; set; } = "";
    public string TrialLink { get; set; } = "";
    public string ReplyLanguage { get; set; } = "customer";
    public string Tone { get; set; } = "friendly";
    public string AdditionalInstructions { get; set; } = "";
    public string CustomerGoals { get; set; } = "";
    public string InformationToCollect { get; set; } = "";
    public string Availability { get; set; } = "";
    public string AfterRequest { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class WhatsAppConnection
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string BusinessId { get; set; }
    public required string WabaId { get; set; }
    public required string PhoneNumberId { get; set; }
    public string? DisplayPhoneNumber { get; set; }
    public required string EncryptedAccessToken { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
