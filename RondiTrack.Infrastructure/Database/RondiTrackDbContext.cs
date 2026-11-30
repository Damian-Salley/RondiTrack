using Microsoft.EntityFrameworkCore;
using RondiTrack.Models;

namespace RondiTrack.Data;

public class RondiTrackDbContext : DbContext
{
    public RondiTrackDbContext(DbContextOptions<RondiTrackDbContext> options)
        : base(options)
    {
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<Stokvel> Stokvels => Set<Stokvel>();
    public DbSet<StokvelMember> StokvelMembers => Set<StokvelMember>();
    public DbSet<ContributionCycle> ContributionCycles => Set<ContributionCycle>();
    public DbSet<Contribution> Contributions => Set<Contribution>();
    public DbSet<ContributionReceipt> ContributionReceipts => Set<ContributionReceipt>();

    // Stores the outstanding contribution amounts for each member and cycle.
    public DbSet<CycleArrears> CycleArrears => Set<CycleArrears>();
    public DbSet<Payout> Payouts => Set<Payout>();

    // Stores refresh tokens for authenticated users.
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<JoinInvite> JoinInvites => Set<JoinInvite>();
    public DbSet<PaymentProof> PaymentProofs => Set<PaymentProof>();
    public DbSet<CycleCloseReceipt> CycleCloseReceipts => Set<CycleCloseReceipt>();

    public DbSet<DeviceInstallation> DeviceInstallations => Set<DeviceInstallation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {

        modelBuilder.Entity<DeviceInstallation>(device =>
        {
            device.HasKey(x => x.InstallationId);
            device.Property(x => x.InstallationId).HasMaxLength(22);
            device.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
        });

        modelBuilder.Entity<ContributionReceipt>().HasKey(receipt => receipt.Key);
        modelBuilder.Entity<ContributionReceipt>().HasIndex(receipt => receipt.ExpiresAtUtc);
        modelBuilder.Entity<Stokvel>().Property(stokvel => stokvel.Version)
            .IsConcurrencyToken();

        modelBuilder.Entity<JoinInvite>().HasKey(x => x.Code);
        modelBuilder.Entity<JoinInvite>().HasOne<Stokvel>().WithMany().HasForeignKey(x => x.StokvelId);
        modelBuilder.Entity<PaymentProof>().HasKey(x => new { x.StokvelId, x.UserId, x.Cycle });
        modelBuilder.Entity<PaymentProof>().HasOne<Contribution>().WithMany()
            .HasForeignKey(x => new { x.StokvelId, x.UserId, x.Cycle });
        modelBuilder.Entity<CycleCloseReceipt>().HasKey(x => x.CycleId);
        modelBuilder.Entity<CycleCloseReceipt>().HasOne<ContributionCycle>().WithMany().HasForeignKey(x => x.CycleId);

        modelBuilder.Entity<User>()
            .HasIndex(user => user.NormalizedEmail)
            .IsUnique();

        modelBuilder.Entity<User>()
            .Property(user => user.NormalizedEmail)
            .IsRequired();

        modelBuilder.Entity<User>()
            .Property(user => user.PasswordHash)
            .HasMaxLength(1000);

        modelBuilder.Entity<StokvelMember>()
            .HasKey(member => new { member.StokvelId, member.UserId });

        modelBuilder.Entity<StokvelMember>()
            .HasOne(member => member.Stokvel)
            .WithMany(stokvel => stokvel.Members)
            .HasForeignKey(member => member.StokvelId);

        modelBuilder.Entity<StokvelMember>()
            .HasOne(member => member.User)
            .WithMany()
            .HasForeignKey(member => member.UserId);

        modelBuilder.Entity<Contribution>().HasKey(contribution => new
        {
            contribution.StokvelId,
            contribution.UserId,
            contribution.Cycle
        });

        // Configure the contribution's payment status and timestamp.
        // The existing composite primary key remains unchanged.
        modelBuilder.Entity<Contribution>(entity =>
        {
            // Every contribution must have a payment status.
            entity.Property(contribution => contribution.Status)
                .HasMaxLength(20)
                .IsRequired();

            // Payment timestamps are stored in UTC.
            // Pending contributions may not have a payment timestamp.
            entity.Property(contribution => contribution.PaidAtUtc)
                .HasColumnType("timestamp with time zone");

            // Restrict statuses to the values supported by the application.
            entity.ToTable(table =>
                table.HasCheckConstraint(
                    "CK_Contributions_Status",
                    "\"Status\" IN ('Pending', 'Paid', 'Confirmed')"));
        });

        modelBuilder.Entity<Contribution>()
            .HasOne(contribution => contribution.Member)
            .WithMany()
            .HasForeignKey(contribution => new
            {
                contribution.StokvelId,
                contribution.UserId
            });

        modelBuilder.Entity<ContributionCycle>()
        .HasOne(cycle => cycle.Stokvel)
        .WithMany(stokvel => stokvel.ContributionCycles)
        .HasForeignKey(cycle => cycle.StokvelId);

        modelBuilder.Entity<Contribution>().HasOne<User>().WithMany().HasForeignKey(contribution => contribution.UserId);

        modelBuilder.Entity<Contribution>().HasOne<Stokvel>().WithMany().HasForeignKey(contribution => contribution.StokvelId);

        modelBuilder.Entity<Contribution>()                        // For a Contribution
            .HasOne<ContributionCycle>()                           // it relates to one ContributionCycle
            .WithMany()                                            // a ContributionCycle can have many Contributions
            .HasForeignKey(contribution => contribution.Cycle);    // Cycle is the foreign key

        modelBuilder.Entity<Payout>()
            .HasOne<Stokvel>()
            .WithMany()
            .HasForeignKey(payout => payout.StokvelId);

        modelBuilder.Entity<Payout>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(payout => payout.UserId);

        modelBuilder.Entity<Payout>()
            .HasOne<ContributionCycle>()
            .WithMany()
            .HasForeignKey(payout => payout.ContributionCycleId);

        // Ensure each refresh-token hash is unique.
        modelBuilder.Entity<RefreshToken>()
            .HasIndex(token => token.TokenHash)
            .IsUnique();

        // Link each refresh token to its user.
        modelBuilder.Entity<RefreshToken>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(token => token.UserId);

        // Require a token hash.
        modelBuilder.Entity<RefreshToken>()
            .Property(token => token.TokenHash)
            .IsRequired();


        // Configure how member arrears are stored in the database.
        modelBuilder.Entity<CycleArrears>(entity =>
        {
            // Every arrears record has its own primary key.
            entity.HasKey(a => a.Id);

            // Prevent duplicate arrears records for the same member and cycle.
            entity.HasIndex(a => new
            {
                a.ContributionCycleId,
                a.UserId
            }).IsUnique();

            // Every arrears record must contain an amount in cents.
            entity.Property(a => a.AmountCents)
                .IsRequired();

            // Link each arrears record to its contribution cycle.
            entity.HasOne<ContributionCycle>()
                .WithMany()
                .HasForeignKey(a => a.ContributionCycleId)
                .OnDelete(DeleteBehavior.Cascade);

            // Link each arrears record to the member who owes the money.
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(a => a.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }



}