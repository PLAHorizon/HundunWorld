using Horizon.Model.GameModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Horizon.Entities
{
    public sealed class MountRosterEntityConfiguration : IEntityTypeConfiguration<MountRosterEntity>
    {
        public void Configure(EntityTypeBuilder<MountRosterEntity> builder)
        {
            builder.HasIndex(x => x.OwnerCharacterId).IsUnique().HasFilter(null);
        }
    }
}
