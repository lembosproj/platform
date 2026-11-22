using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

internal sealed class CredentialConfiguration : IEntityTypeConfiguration<Credential>
{
    public void Configure(EntityTypeBuilder<Credential> builder)
    {
        builder.ToTable("Credentials");
        builder.HasKey(credential => credential.Id);
        builder.ConfigureQualifiedName("Credentials");
        builder.ConfigureOwnershipAndAudit();

        builder.Property(credential => credential.Description).HasMaxLength(4000);
        builder.Property(credential => credential.Type).HasConversion<string>().HasMaxLength(32).IsRequired();

        // One table for every type, told apart by the type: a credential is one type for its life. Its identity is its
        // type's, mapped with the type (CredentialIdentityConfiguration), as columns shared where two types say the
        // same thing.
        builder.HasDiscriminator(credential => credential.Type)
            .HasValue<HttpsTokenCredential>(CredentialType.HttpsToken)
            .HasValue<GitHubAppCredential>(CredentialType.GitHubApp)
            .HasValue<SshKeyCredential>(CredentialType.SshKey)
            .HasValue<GitLabTokenCredential>(CredentialType.GitLabToken)
            .HasValue<EntraAppCredential>(CredentialType.EntraApp)
            .HasValue<AwsAccessKeyCredential>(CredentialType.AwsAccessKey)
            .HasValue<AwsRoleCredential>(CredentialType.AwsRole)
            .HasValue<AwsAmbientCredential>(CredentialType.AwsAmbient)
            .HasValue<KubeConfigCredential>(CredentialType.KubeConfig)
            .HasValue<KubeTokenCredential>(CredentialType.KubeToken)
            .HasValue<KubeClientCertificateCredential>(CredentialType.KubeClientCertificate)
            .HasValue<CloudflareApiTokenCredential>(CredentialType.CloudflareApiToken)
            .HasValue<AzureServicePrincipalCredential>(CredentialType.AzureServicePrincipal)
            .HasValue<AzureAmbientCredential>(CredentialType.AzureAmbient)
            .HasValue<GcpServiceAccountKeyCredential>(CredentialType.GcpServiceAccountKey)
            .HasValue<GcpImpersonationCredential>(CredentialType.GcpImpersonation)
            .HasValue<GcpAmbientCredential>(CredentialType.GcpAmbient)
            .HasValue<OktaTokenCredential>(CredentialType.OktaToken)
            .HasValue<SlackAppCredential>(CredentialType.SlackApp)
            .HasValue<SmtpRelayCredential>(CredentialType.SmtpRelay)
            .HasValue<SigningKeyCredential>(CredentialType.SigningKey)
            .HasValue<TeamsBotCredential>(CredentialType.TeamsBot);

        builder.Ignore(credential => credential.Purposes);
        builder.Ignore(credential => credential.Provider);
        builder.Ignore(credential => credential.TargetMethod);

        // Where it is declared, as whether the installation declares it and a Portal credential's secret: the origin is
        // built from those.
        builder.Ignore(credential => credential.Origin);
        builder.Property(credential => credential.IsDeclared).IsRequired();

        // Ciphertext, as an execution target's material is. Never projected into a read model; the one path that
        // decrypts is the audited issue to a machine. Absent for a credential the installation declares, whose secret
        // is never written here, and for a type that holds none.
        builder.ComplexProperty<ProtectedSecret>("StoredSecret", secret => secret.ConfigureSecret("Secret"));

        builder.HasMany(credential => credential.SourceAccess)
            .WithOne()
            .HasForeignKey(CredentialSourceAccessConfiguration.CredentialIdColumn)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder.UseFieldAccess(nameof(Credential.SourceAccess));

        builder.HasOne(credential => credential.Directory)
            .WithOne()
            .HasForeignKey<CredentialDirectoryUse>(CredentialDirectoryUseConfiguration.CredentialIdColumn)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        // Loaded with every credential: every change asks for it to be checked again, wherever the credential was loaded.
        builder.HasOne(credential => credential.IdentityCheck)
            .WithOne()
            .HasForeignKey<CredentialIdentityCheck>(CredentialIdentityCheckConfiguration.CredentialIdColumn)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(credential => credential.IdentityCheck).IsRequired().AutoInclude();
    }
}

/// <summary>
/// Whether a credential's issuer still accepts it, and as whom. Kept beside the credential, as its uses are, so a
/// check's record never touches the row its owners edit.
/// </summary>
internal sealed class CredentialIdentityCheckConfiguration : IEntityTypeConfiguration<CredentialIdentityCheck>
{
    internal const string CredentialIdColumn = "CredentialId";

    public void Configure(EntityTypeBuilder<CredentialIdentityCheck> builder)
    {
        builder.ToTable("CredentialIdentityChecks");
        builder.HasKey(check => check.Id);

        builder.Property<Guid>(CredentialIdColumn);
        builder.HasIndex(CredentialIdColumn).IsUnique();

        builder.Property(check => check.VerificationStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(check => check.VerifiedAt);
        builder.Property(check => check.VerificationMessage).HasMaxLength(2000);
        builder.Property(check => check.AuthenticatedAs).HasMaxLength(512);
        builder.Property(check => check.ExpiresAt);
        builder.Property(check => check.CheckRequestedAt);
        builder.Ignore(check => check.IsCheckPending);
    }
}

/// <summary>
/// Whether a credential reads the directory, and what its last read found. Kept beside the credential, as its source
/// access is, so a sync's record never touches the row its owners edit.
/// </summary>
internal sealed class CredentialDirectoryUseConfiguration : IEntityTypeConfiguration<CredentialDirectoryUse>
{
    internal const string CredentialIdColumn = "CredentialId";

    public void Configure(EntityTypeBuilder<CredentialDirectoryUse> builder)
    {
        builder.ToTable("CredentialDirectoryUses");
        builder.HasKey(use => use.Id);

        builder.Property<Guid>(CredentialIdColumn);
        builder.HasIndex(CredentialIdColumn).IsUnique();

        builder.Property(use => use.VerificationStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(use => use.VerifiedAt);
        builder.Property(use => use.VerificationMessage).HasMaxLength(2000);
        builder.Property(use => use.LastReadAt);
        builder.Property(use => use.RosterSize);
        builder.Property(use => use.CheckRequestedAt);
        builder.Ignore(use => use.IsCheckPending);
    }
}

/// <summary>
/// The sources a credential opens, one row per type of source. A fetch is matched against this table, and a check
/// writes its answer here, so the credential's own row is left to the people editing it (ADR018).
/// </summary>
internal sealed class CredentialSourceAccessConfiguration : IEntityTypeConfiguration<CredentialSourceAccess>
{
    internal const string CredentialIdColumn = "CredentialId";

    public void Configure(EntityTypeBuilder<CredentialSourceAccess> builder)
    {
        builder.ToTable("CredentialSourceAccess");
        builder.HasKey(access => access.Id);

        builder.Property<Guid>(CredentialIdColumn);
        builder.Property(access => access.SourceType).HasConversion<string>().HasMaxLength(32).IsRequired();

        builder.Ignore(access => access.UrlPrefixes);
        builder.Ignore(access => access.Hosts);
        builder.Property<List<string>>("_urlPrefixes")
            .HasColumnName("UrlPrefixes")
            .HasConversion(new ValueObjectConverters.StringListConverter(), new ValueObjectConverters.StringListComparer())
            .IsRequired();

        // Observations, beside the content rather than in it.
        builder.Property(access => access.VerificationStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(access => access.VerifiedAt);
        builder.Property(access => access.VerificationMessage).HasMaxLength(2000);
        builder.Property(access => access.CheckRequestedAt);
        builder.Ignore(access => access.IsCheckPending);

        // One row per type of source a credential opens. One credential per prefix is the handlers' to enforce: the
        // prefixes are one converted column, which no unique index can see into.
        builder.HasIndex(CredentialIdColumn, nameof(CredentialSourceAccess.SourceType)).IsUnique();
        builder.HasIndex(access => access.SourceType);
    }
}
