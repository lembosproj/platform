using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

internal sealed class KubernetesClusterTargetConfiguration : IEntityTypeConfiguration<KubernetesClusterTarget>
{
    public void Configure(EntityTypeBuilder<KubernetesClusterTarget> builder) =>
        builder.ComplexProperty(target => target.Connection, connection =>
        {
            connection.Property(value => value.ServerUrl).HasColumnName("ServerUrl").HasMaxLength(2048);
            connection.Property(value => value.CertificateAuthority).HasColumnName("CertificateAuthority");
            // Not "Namespace", which is the target's own name's: a shared column would let one overwrite the other.
            connection.Property(value => value.Namespace).HasColumnName("ClusterNamespace").HasMaxLength(63);
            connection.ConfigureEmulatorUrl();
            connection.ComplexProperty(value => value.Eks, eks =>
            {
                eks.Property(value => value.ClusterName).HasColumnName("EksClusterName").HasMaxLength(100);
                eks.Property(value => value.Region).HasColumnName("EksRegion").HasMaxLength(64);
            });
            // Azure's own limits: a cluster name is at most 63 characters, a resource group's 90.
            connection.ComplexProperty(value => value.Aks, aks =>
            {
                aks.Property(value => value.ClusterName).HasColumnName("AksClusterName").HasMaxLength(63);
                aks.Property(value => value.ResourceGroup).HasColumnName("AksResourceGroup").HasMaxLength(90);
            });
        });
}
