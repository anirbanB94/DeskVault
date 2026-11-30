using DeskVault.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DeskVault.Infrastructure.Persistence.Configurations;

/// <summary>
/// Configures the database mapping for <see cref="WorkspaceEntity"/>.
/// </summary>
public sealed class WorkspaceEntityConfiguration
    : IEntityTypeConfiguration<WorkspaceEntity>
{
    /// <summary>
    /// Configures the workspace table, keys, properties and database defaults.
    /// </summary>
    /// <param name="builder">
    /// The entity type builder used to configure the workspace mapping.
    /// </param>
    public void Configure(
        EntityTypeBuilder<WorkspaceEntity> builder)
    {
        builder.ToTable("Workspaces");

        builder.HasKey(
            workspace => workspace.Id);

        builder.Property(
                workspace => workspace.Id)
            .ValueGeneratedNever();

        builder.Property(
                workspace => workspace.Name)
            .HasMaxLength(260);

        builder.Property(
                workspace => workspace.Description)
            .HasMaxLength(400);

        builder.Property(
                workspace => workspace.Type)
            .IsRequired();

        builder.Property(
            workspace => workspace.LastActiveDocumentId);

        builder.Property(
                workspace => workspace.LastUpdated)
            .IsRequired();

        builder.Property(
                workspace => workspace.Revision)
            .HasDefaultValue(0L)
            .IsRequired();
    }
}
