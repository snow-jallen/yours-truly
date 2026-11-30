using YoursTruly.Core.Domain;
using YoursTruly.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace YoursTruly.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Person> People => Set<Person>();
    public DbSet<ContactPoint> ContactPoints => Set<ContactPoint>();
    public DbSet<ImportRun> ImportRuns => Set<ImportRun>();
    public DbSet<PersonChange> PersonChanges => Set<PersonChange>();
    public DbSet<MessageBatch> MessageBatches => Set<MessageBatch>();
    public DbSet<MessageDelivery> MessageDeliveries => Set<MessageDelivery>();
    public DbSet<Group> Groups => Set<Group>();
    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        // SQLite has no native date type. Storing instants as UTC text keeps ORDER BY
        // and WHERE working in SQL instead of forcing everything into memory first.
        builder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Every key is a Guid set in the entity's initializer. Saying so explicitly
        // matters: left as store-generated, EF reads an already-set key as proof the
        // row exists and issues an UPDATE where an INSERT was meant, so anything
        // attached through a navigation property silently fails to save.
        b.Entity<Person>(e =>
        {
            e.Property(p => p.Id).ValueGeneratedNever();
            e.HasIndex(p => new { p.LastName, p.FirstName });
            e.HasIndex(p => p.IsActive);

            // Enums are stored by name so a future channel cannot renumber existing rows.
            e.Property(p => p.Source).HasConversion<string>().HasMaxLength(16);

            // A set of them is stored the same way, as its own names joined by commas.
            e.Property(p => p.PreferredChannels)
                .HasConversion(v => v.ToWire(), v => ChannelSet.FromWire(v))
                .HasMaxLength(64);

            e.HasMany(p => p.ContactPoints)
                .WithOne(c => c.Person!)
                .HasForeignKey(c => c.PersonId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ContactPoint>(e =>
        {
            e.Property(c => c.Id).ValueGeneratedNever();
            e.Property(c => c.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(c => c.Source).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(c => new { c.PersonId, c.Kind });

            // Drives the "changes since import" list.
            e.HasIndex(c => new { c.Source, c.CopiedBackOn, c.LastSeenInImportOn });

            // The same address should not land on a person twice.
            e.HasIndex(c => new { c.PersonId, c.Kind, c.Normalized })
                .IsUnique()
                .HasFilter("\"Normalized\" IS NOT NULL");

            e.Ignore(c => c.NeedsCopyingBack);
        });

        b.Entity<ImportRun>(e =>
        {
            e.Property(r => r.Id).ValueGeneratedNever();
            e.HasIndex(r => r.ImportedAt);
            e.HasIndex(r => r.Sha256);
            e.HasMany(r => r.Changes)
                .WithOne(c => c.ImportRun!)
                .HasForeignKey(c => c.ImportRunId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PersonChange>(e =>
        {
            e.Property(c => c.Id).ValueGeneratedNever();
            e.Property(c => c.Kind).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(c => c.PersonId);
            e.HasOne(c => c.Person)
                .WithMany()
                .HasForeignKey(c => c.PersonId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<MessageBatch>(e =>
        {
            e.Property(m => m.Id).ValueGeneratedNever();
            e.HasIndex(m => m.CreatedAt);
            e.HasIndex(m => m.FollowsBatchId);
            e.HasMany(m => m.Deliveries)
                .WithOne(d => d.MessageBatch!)
                .HasForeignKey(d => d.MessageBatchId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<MessageDelivery>(e =>
        {
            e.Property(d => d.Id).ValueGeneratedNever();
            e.Property(d => d.Channel)
                .HasConversion(v => v.ToWire(), v => Channels.FromWire(v))
                .HasMaxLength(16);
            e.Property(d => d.Status).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(d => new { d.MessageBatchId, d.Status });
            e.HasIndex(d => d.PersonId);

            // The Gmail quota on the Send screen counts e-mails sent in the last day,
            // on every load and after every send. Without this it reads every delivery
            // the list has ever made.
            e.HasIndex(d => new { d.Channel, d.Status, d.SentAt });

            e.HasOne(d => d.Person)
                .WithMany()
                .HasForeignKey(d => d.PersonId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Group>(e =>
        {
            e.Property(g => g.Id).ValueGeneratedNever();
            // Two groups called "Choir" and "choir" would be indistinguishable in a list,
            // so the column compares without case and the index refuses the second.
            e.Property(g => g.Name).HasMaxLength(GroupName.MaxLength).UseCollation("NOCASE");
            e.HasIndex(g => g.Name).IsUnique();

            e.HasMany(g => g.Members)
                .WithOne(m => m.Group!)
                .HasForeignKey(m => m.GroupId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<GroupMember>(e =>
        {
            e.HasKey(m => new { m.GroupId, m.PersonId });
            e.HasIndex(m => m.PersonId);
            e.HasOne(m => m.Person)
                .WithMany()
                .HasForeignKey(m => m.PersonId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class UtcDateTimeConverter()
    : ValueConverter<DateTimeOffset, DateTime>(
        v => v.UtcDateTime,
        v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc), TimeSpan.Zero));
