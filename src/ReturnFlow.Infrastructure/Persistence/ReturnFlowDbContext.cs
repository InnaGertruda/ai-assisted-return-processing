using Microsoft.EntityFrameworkCore;
using ReturnFlow.Domain;

namespace ReturnFlow.Infrastructure.Persistence;

public sealed class ReturnFlowDbContext(DbContextOptions<ReturnFlowDbContext> options)
    : DbContext(options)
{
    public DbSet<DemoSession> DemoSessions => Set<DemoSession>();

    public DbSet<DemoOrder> Orders => Set<DemoOrder>();

    public DbSet<OrderItem> OrderItems => Set<OrderItem>();

    public DbSet<ReturnSubmission> ReturnSubmissions => Set<ReturnSubmission>();

    public DbSet<ReturnCase> ReturnCases => Set<ReturnCase>();

    public DbSet<ReturnItem> ReturnItems => Set<ReturnItem>();

    public DbSet<AiTraceRecord> AiTraces => Set<AiTraceRecord>();

    public DbSet<AiRunIdempotencyRecord> AiRunIdempotencyRecords => Set<AiRunIdempotencyRecord>();

    public DbSet<DecisionRecord> DecisionRecords => Set<DecisionRecord>();

    public DbSet<LiveModelUsageRecord> LiveModelUsageRecords => Set<LiveModelUsageRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DemoSession>(entity =>
        {
            entity.ToTable("DemoSessions");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(64);
            entity.Property(x => x.ScenarioId).HasMaxLength(16);
            entity.Property(x => x.CreatedAt).HasConversion<long>();
            entity.Property(x => x.ExpiresAt).HasConversion<long>();
            entity.HasIndex(x => x.ExpiresAt);
        });

        modelBuilder.Entity<AiTraceRecord>(entity =>
        {
            entity.ToTable("AiExecutionTraces");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(80);
            entity.Property(x => x.DemoSessionId).HasMaxLength(64);
            entity.Property(x => x.ReceivedAt).HasConversion<long>();
            entity.Property(x => x.PayloadJson).HasMaxLength(32_000);
            entity.HasIndex(x => new { x.DemoSessionId, x.ReceivedAt });
            entity.HasOne<DemoSession>()
                .WithMany()
                .HasForeignKey(x => x.DemoSessionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AiRunIdempotencyRecord>(entity =>
        {
            entity.ToTable("AiRunIdempotencyRecords");
            entity.HasKey(x => new { x.DemoSessionId, x.SubmissionKey });
            entity.Property(x => x.DemoSessionId).HasMaxLength(64);
            entity.Property(x => x.SubmissionKey).HasMaxLength(120);
            entity.Property(x => x.PayloadHash).HasMaxLength(64);
            entity.Property(x => x.AiExecutionTraceId).HasMaxLength(80);
            entity.HasIndex(x => x.AiExecutionTraceId).IsUnique();
            entity.HasOne<DemoSession>()
                .WithMany()
                .HasForeignKey(x => x.DemoSessionId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AiTraceRecord>()
                .WithMany()
                .HasForeignKey(x => x.AiExecutionTraceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DecisionRecord>(entity =>
        {
            entity.ToTable("DecisionRecords");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(80);
            entity.Property(x => x.DemoSessionId).HasMaxLength(64);
            entity.Property(x => x.ReturnSubmissionId).HasMaxLength(80);
            entity.Property(x => x.ReturnCaseId).HasMaxLength(80);
            entity.Property(x => x.AiExecutionTraceId).HasMaxLength(80);
            entity.Property(x => x.Outcome).HasMaxLength(32);
            entity.Property(x => x.RuleReferences).HasMaxLength(512);
            entity.Property(x => x.CreatedAt).HasConversion<long>();
            entity.HasIndex(x => x.ReturnCaseId).IsUnique();
            entity.HasIndex(x => x.AiExecutionTraceId).IsUnique();
            entity.HasOne<DemoSession>()
                .WithMany()
                .HasForeignKey(x => x.DemoSessionId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ReturnSubmission>()
                .WithMany()
                .HasForeignKey(x => x.ReturnSubmissionId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ReturnCase>()
                .WithMany()
                .HasForeignKey(x => x.ReturnCaseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AiTraceRecord>()
                .WithMany()
                .HasForeignKey(x => x.AiExecutionTraceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LiveModelUsageRecord>(entity =>
        {
            entity.ToTable("LiveModelUsageRecords");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(80);
            entity.Property(x => x.DemoSessionId).HasMaxLength(64);
            entity.Property(x => x.ClientPartition).HasMaxLength(64);
            entity.Property(x => x.RequestedAt).HasConversion<long>();
            entity.HasIndex(x => x.RequestedAt);
            entity.HasIndex(x => new { x.DemoSessionId, x.RequestedAt });
            entity.HasIndex(x => new { x.ClientPartition, x.RequestedAt });
        });

        modelBuilder.Entity<DemoOrder>(entity =>
        {
            entity.ToTable("Orders");
            entity.HasKey(x => x.Id);
            entity.HasAlternateKey(x => new { x.Id, x.DemoSessionId });
            entity.Property(x => x.Id).HasMaxLength(80);
            entity.Property(x => x.DemoSessionId).HasMaxLength(64);
            entity.Property(x => x.DisplayNumber).HasMaxLength(32);
            entity.Property(x => x.ReplayScenarioId).HasMaxLength(16);
            entity.Property(x => x.ShipmentChargeMinorUnits);
            entity.Property(x => x.CurrencyCode).HasMaxLength(3);
            entity.Property(x => x.DestinationCountryCode).HasMaxLength(2);
            entity.Property(x => x.PurchaseCampaignCode).HasMaxLength(64);
            entity.HasIndex(x => x.DemoSessionId);
            entity.HasOne<DemoSession>()
                .WithMany()
                .HasForeignKey(x => x.DemoSessionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OrderItem>(entity =>
        {
            entity.ToTable(
                "OrderItems",
                table => table.HasCheckConstraint(
                    "CK_OrderItems_PurchasedQuantity_Positive",
                    "PurchasedQuantity > 0"));
            entity.HasKey(x => x.Id);
            entity.HasAlternateKey(x => new { x.Id, x.OrderId, x.DemoSessionId });
            entity.Property(x => x.Id).HasMaxLength(80);
            entity.Property(x => x.OrderId).HasMaxLength(80);
            entity.Property(x => x.DemoSessionId).HasMaxLength(64);
            entity.Property(x => x.ProductCode).HasMaxLength(32);
            entity.Property(x => x.ProductName).HasMaxLength(160);
            entity.Property(x => x.LineType).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.OriginalChargeMinorUnits);
            entity.Property(x => x.OriginalPaidUnitPriceMinorUnits);
            entity.Property(x => x.CurrencyCode).HasMaxLength(3);
            entity.HasIndex(x => new { x.DemoSessionId, x.OrderId });
            entity.HasOne<DemoOrder>()
                .WithMany()
                .HasForeignKey(x => new { x.OrderId, x.DemoSessionId })
                .HasPrincipalKey(x => new { x.Id, x.DemoSessionId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ReturnSubmission>(entity =>
        {
            entity.ToTable("ReturnSubmissions");
            entity.HasKey(x => x.Id);
            entity.HasAlternateKey(x => new { x.Id, x.OrderId, x.DemoSessionId });
            entity.Property(x => x.Id).HasMaxLength(80);
            entity.Property(x => x.OrderId).HasMaxLength(80);
            entity.Property(x => x.DemoSessionId).HasMaxLength(64);
            entity.Property(x => x.SubmissionKey).HasMaxLength(120);
            entity.Property(x => x.Message).HasMaxLength(2_000);
            entity.Property(x => x.Channel).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.ReceivedAt).HasConversion<long>();
            entity.HasIndex(x => new { x.DemoSessionId, x.SubmissionKey }).IsUnique();
            entity.HasOne<DemoOrder>()
                .WithMany()
                .HasForeignKey(x => new { x.OrderId, x.DemoSessionId })
                .HasPrincipalKey(x => new { x.Id, x.DemoSessionId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ReturnCase>(entity =>
        {
            entity.ToTable("ReturnCases");
            entity.HasKey(x => x.Id);
            entity.HasAlternateKey(x => new { x.Id, x.OrderId, x.DemoSessionId });
            entity.Property(x => x.Id).HasMaxLength(80);
            entity.Property(x => x.OrderId).HasMaxLength(80);
            entity.Property(x => x.DemoSessionId).HasMaxLength(64);
            entity.Property(x => x.ReturnSubmissionId).HasMaxLength(80);
            entity.Property(x => x.Origin).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.CreatedAt).HasConversion<long>();
            entity.Property(x => x.CurrencyCode).HasMaxLength(3);
            entity.Property(x => x.EligibleProductsSubtotalMinorUnits);
            entity.Property(x => x.ShippingRefundAdjustmentMinorUnits);
            entity.Property(x => x.TotalSimulatedRefundMinorUnits);
            entity.Property(x => x.ShippingRefundPolicyId).HasMaxLength(64);
            entity.Property(x => x.ShippingRefundPolicyVersion).HasMaxLength(32);
            entity.Property(x => x.ShippingRefundMatchedRuleId).HasMaxLength(64);
            entity.Property(x => x.ShippingRefundReasonCode).HasMaxLength(96);
            entity.HasIndex(x => x.ReturnSubmissionId).IsUnique();
            entity.HasIndex(x => new { x.OrderId, x.DemoSessionId })
                .HasDatabaseName("UX_ReturnCases_OneShippingRefundPerOrder")
                .IsUnique()
                .HasFilter("ShippingRefundAdjustmentMinorUnits > 0");
            entity.HasOne<DemoOrder>()
                .WithMany()
                .HasForeignKey(x => new { x.OrderId, x.DemoSessionId })
                .HasPrincipalKey(x => new { x.Id, x.DemoSessionId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ReturnSubmission>()
                .WithMany()
                .HasForeignKey(x => new { x.ReturnSubmissionId, x.OrderId, x.DemoSessionId })
                .HasPrincipalKey(x => new { x.Id, x.OrderId, x.DemoSessionId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ReturnItem>(entity =>
        {
            entity.ToTable(
                "ReturnItems",
                table => table.HasCheckConstraint(
                    "CK_ReturnItems_Quantity_Positive",
                    "Quantity > 0"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(80);
            entity.Property(x => x.ReturnCaseId).HasMaxLength(80);
            entity.Property(x => x.OrderId).HasMaxLength(80);
            entity.Property(x => x.OrderItemId).HasMaxLength(80);
            entity.Property(x => x.DemoSessionId).HasMaxLength(64);
            entity.Property(x => x.State).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.OriginalPaidUnitPriceMinorUnits);
            entity.Property(x => x.CurrencyCode).HasMaxLength(3);
            entity.Property(x => x.RefundableAmountMinorUnits);
            entity.HasIndex(x => new { x.DemoSessionId, x.OrderItemId });
            entity.HasOne<ReturnCase>()
                .WithMany()
                .HasForeignKey(x => new { x.ReturnCaseId, x.OrderId, x.DemoSessionId })
                .HasPrincipalKey(x => new { x.Id, x.OrderId, x.DemoSessionId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<OrderItem>()
                .WithMany()
                .HasForeignKey(x => new { x.OrderItemId, x.OrderId, x.DemoSessionId })
                .HasPrincipalKey(x => new { x.Id, x.OrderId, x.DemoSessionId })
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
