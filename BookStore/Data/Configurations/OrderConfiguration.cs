using BookStore.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BookStore.Data.Configurations;

public class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.Property(o => o.TotalAmount)
               .HasPrecision(18, 2);

        // Restrict deleting user if they have orders
        builder.HasOne(o => o.User)
               .WithMany(u => u.Orders)
               .HasForeignKey(o => o.UserId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.Property(o => o.IdempotencyKey)
               .IsRequired();

        builder.HasIndex(o => new { o.UserId, o.IdempotencyKey })
               .IsUnique();
    }
}
