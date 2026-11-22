using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

/// <summary>
/// Each type of credential's identity, as columns of the one credentials table. Two types share a column where they say
/// the same thing: a login, where it was issued, an app's or a tenant's id, an AWS emulator, a cluster's API server. A
/// kubeconfig, a Slack app and a signing key say nothing beyond their type, so they have no columns here.
/// </summary>
internal sealed class CredentialIdentityConfiguration :
    IEntityTypeConfiguration<HttpsTokenCredential>,
    IEntityTypeConfiguration<GitHubAppCredential>,
    IEntityTypeConfiguration<SshKeyCredential>,
    IEntityTypeConfiguration<GitLabTokenCredential>,
    IEntityTypeConfiguration<EntraAppCredential>,
    IEntityTypeConfiguration<AwsAccessKeyCredential>,
    IEntityTypeConfiguration<AwsRoleCredential>,
    IEntityTypeConfiguration<AwsAmbientCredential>,
    IEntityTypeConfiguration<KubeTokenCredential>,
    IEntityTypeConfiguration<KubeClientCertificateCredential>,
    IEntityTypeConfiguration<CloudflareApiTokenCredential>,
    IEntityTypeConfiguration<AzureServicePrincipalCredential>,
    IEntityTypeConfiguration<AzureAmbientCredential>,
    IEntityTypeConfiguration<GcpServiceAccountKeyCredential>,
    IEntityTypeConfiguration<GcpImpersonationCredential>,
    IEntityTypeConfiguration<GcpAmbientCredential>,
    IEntityTypeConfiguration<OktaTokenCredential>,
    IEntityTypeConfiguration<SmtpRelayCredential>,
    IEntityTypeConfiguration<TeamsBotCredential>,
    IEntityTypeConfiguration<SigningKeyCredential>
{
    private const int UrlLength = 2048;
    private const int IdLength = 128;

    /// <summary>The longest email address RFC 5321 allows.</summary>
    private const int ServiceAccountLength = 320;

    /// <summary>The longest domain name DNS allows.</summary>
    private const int DomainLength = 253;

    public void Configure(EntityTypeBuilder<HttpsTokenCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.Username).HasColumnName("Username").HasMaxLength(512);
            identity.Property(value => value.Url).HasColumnName("Url").HasMaxLength(UrlLength);
        });

    public void Configure(EntityTypeBuilder<GitHubAppCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.AppId).HasColumnName("AppId").HasMaxLength(IdLength);
            identity.Property(value => value.ApiUrl).HasColumnName("ApiUrl").HasMaxLength(UrlLength);
        });

    public void Configure(EntityTypeBuilder<SshKeyCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.User).HasColumnName("Username").HasMaxLength(512);
            identity.Property(value => value.Host).HasColumnName("Host").HasMaxLength(260);
            identity.Property(value => value.HostKeyFingerprint).HasColumnName("HostKeyFingerprint").HasMaxLength(IdLength);
        });

    public void Configure(EntityTypeBuilder<GitLabTokenCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
            identity.Property(value => value.Url).HasColumnName("Url").HasMaxLength(UrlLength));

    public void Configure(EntityTypeBuilder<EntraAppCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.TenantId).HasColumnName("TenantId").HasMaxLength(IdLength);
            identity.Property(value => value.ClientId).HasColumnName("ClientId").HasMaxLength(IdLength);
        });

    public void Configure(EntityTypeBuilder<AwsAccessKeyCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.AccessKeyId).HasColumnName("AccessKeyId").HasMaxLength(IdLength);
            identity.Property(value => value.Partition)
                .HasColumnName("AwsPartition").HasConversion<string>().HasMaxLength(32);
            identity.Property(value => value.EmulatorUrl).HasColumnName("EmulatorUrl").HasMaxLength(UrlLength);
        });

    // The partition is its ARN's, so it is read from the ARN rather than stored beside it.
    public void Configure(EntityTypeBuilder<AwsRoleCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.RoleArn).HasColumnName("RoleArn").HasMaxLength(UrlLength);
            identity.Property(value => value.ExternalId).HasColumnName("ExternalId").HasMaxLength(1224);
            identity.Property(value => value.EmulatorUrl).HasColumnName("EmulatorUrl").HasMaxLength(UrlLength);
        });

    public void Configure(EntityTypeBuilder<AwsAmbientCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.Partition)
                .HasColumnName("AwsPartition").HasConversion<string>().HasMaxLength(32);
            identity.Property(value => value.EmulatorUrl).HasColumnName("EmulatorUrl").HasMaxLength(UrlLength);
        });

    public void Configure(EntityTypeBuilder<KubeTokenCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.ServerUrl).HasColumnName("ServerUrl").HasMaxLength(UrlLength);
            identity.Property(value => value.CertificateAuthority).HasColumnName("CertificateAuthority");
        });

    public void Configure(EntityTypeBuilder<KubeClientCertificateCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.Certificate).HasColumnName("ClientCertificate");
            identity.Property(value => value.ServerUrl).HasColumnName("ServerUrl").HasMaxLength(UrlLength);
            identity.Property(value => value.CertificateAuthority).HasColumnName("CertificateAuthority");
        });

    public void Configure(EntityTypeBuilder<CloudflareApiTokenCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
            identity.Property(value => value.AccountId).HasColumnName("AccountId").HasMaxLength(64));

    public void Configure(EntityTypeBuilder<AzureServicePrincipalCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.TenantId).HasColumnName("TenantId").HasMaxLength(IdLength);
            identity.Property(value => value.ClientId).HasColumnName("ClientId").HasMaxLength(IdLength);
            identity.Property(value => value.EmulatorUrl).HasColumnName("EmulatorUrl").HasMaxLength(UrlLength);
        });

    public void Configure(EntityTypeBuilder<AzureAmbientCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.ClientId).HasColumnName("ClientId").HasMaxLength(IdLength);
            identity.Property(value => value.TenantId).HasColumnName("TenantId").HasMaxLength(IdLength);
        });

    public void Configure(EntityTypeBuilder<GcpServiceAccountKeyCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.ServiceAccount).HasColumnName("ServiceAccount").HasMaxLength(ServiceAccountLength);
            identity.Property(value => value.UniverseDomain).HasColumnName("UniverseDomain").HasMaxLength(DomainLength);
            identity.Property(value => value.EmulatorUrl).HasColumnName("EmulatorUrl").HasMaxLength(UrlLength);
        });

    public void Configure(EntityTypeBuilder<GcpImpersonationCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.ServiceAccount).HasColumnName("ServiceAccount").HasMaxLength(ServiceAccountLength);
            identity.Property(value => value.UniverseDomain).HasColumnName("UniverseDomain").HasMaxLength(DomainLength);
            identity.Property(value => value.EmulatorUrl).HasColumnName("EmulatorUrl").HasMaxLength(UrlLength);
        });

    public void Configure(EntityTypeBuilder<GcpAmbientCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
            identity.Property(value => value.UniverseDomain).HasColumnName("UniverseDomain").HasMaxLength(DomainLength));

    public void Configure(EntityTypeBuilder<OktaTokenCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
            identity.Property(value => value.Url).HasColumnName("Url").HasMaxLength(UrlLength));

    public void Configure(EntityTypeBuilder<SmtpRelayCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.Url).HasColumnName("Url").HasMaxLength(UrlLength);
            identity.Property(value => value.Security)
                .HasColumnName("MailSecurity").HasConversion<string>().HasMaxLength(32);
            identity.Property(value => value.Username).HasColumnName("Username").HasMaxLength(512);
        });

    public void Configure(EntityTypeBuilder<TeamsBotCredential> builder) =>
        builder.ComplexProperty(credential => credential.Identity, identity =>
        {
            identity.Property(value => value.AppId).HasColumnName("AppId").HasMaxLength(IdLength);
            identity.Property(value => value.TenantId).HasColumnName("TenantId").HasMaxLength(IdLength);
        });

    // A signing key's identity says nothing, but the key before the one in force is its own: signed with beside the new
    // one for a day after a rotation.
    public void Configure(EntityTypeBuilder<SigningKeyCredential> builder) =>
        builder.ComplexProperty(key => key.Retiring, retiring =>
        {
            retiring.Property(value => value.Until).HasColumnName("RetiringUntil");
            retiring.ComplexProperty(value => value.Secret, secret => secret.ConfigureSecret("RetiringSecret"));
        });
}

internal static class ProtectedSecretColumns
{
    /// <summary>A secret's three columns, each named after <paramref name="prefix"/>.</summary>
    public static void ConfigureSecret(this ComplexPropertyBuilder<ProtectedSecret> secret, string prefix)
    {
        secret.Property(value => value.Ciphertext).HasColumnName($"{prefix}Ciphertext").IsRequired();
        secret.Property(value => value.Purpose).HasColumnName($"{prefix}Purpose").HasMaxLength(128).IsRequired();
        secret.Property(value => value.RotatedAt).HasColumnName($"{prefix}RotatedAt").IsRequired();
    }
}
