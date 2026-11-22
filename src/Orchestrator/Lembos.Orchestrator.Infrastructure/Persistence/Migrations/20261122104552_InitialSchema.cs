using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Lembos.Orchestrator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DataProtectionKeys",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    FriendlyName = table.Column<string>(type: "text", nullable: true),
                    Xml = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataProtectionKeys", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NotificationDeliveries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DestinationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuditEntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    NotificationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Topic = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Title = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Summary = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    OpensType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OpensId = table.Column<Guid>(type: "uuid", nullable: false),
                    OpensName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    OpensSlot = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    OpensGroupExecutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    OpensReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    OpensVersion = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Opens_WorkflowId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Scope = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    PostedIn = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    PostedAs = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Settlement = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    SettledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationDeliveries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Notifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecipientId = table.Column<Guid>(type: "uuid", nullable: false),
                    Topic = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Scope = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Title = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Summary = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    OpensType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OpensId = table.Column<Guid>(type: "uuid", nullable: false),
                    OpensName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    OpensSlot = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    OpensGroupExecutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    OpensReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    OpensVersion = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Opens_WorkflowId = table.Column<Guid>(type: "uuid", nullable: true),
                    AuditEntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    RaisedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SettledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Settlement = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Notifications", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorkflowTriggers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PartitionKey = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    WorkflowType = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    WorkflowId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    TaskQueue = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    PayloadType = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    CorrelationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LeasedUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastError = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkflowTriggers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Apis",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Lifecycle = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SoftwareSystemId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Namespace = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Links = table.Column<string>(type: "text", nullable: false),
                    Tags = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Apis", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ApiSpecVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: true),
                    ContentType = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    OwnerEntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionTag = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PublishedById = table.Column<Guid>(type: "uuid", nullable: true),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    DeprecationReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    WithdrawalReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiSpecVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ApiSpecVersions_Apis_OwnerEntityId",
                        column: x => x.OwnerEntityId,
                        principalTable: "Apis",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Artifacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ComponentRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Repository = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Digest = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Tag = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    SourceRepository = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    SourceCommit = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    SourceRef = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    BuildRef = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    SignatureRef = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    SbomRef = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    QuarantineReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Artifacts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Attempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerEntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Attempts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AuditLog",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    EntityType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EntityName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    EventName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Description = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                    CorrelationId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Payload = table.Column<string>(type: "text", nullable: true),
                    PayloadType = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditLog", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Blueprints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Namespace = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ToolType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    DeprecationReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ArchiveReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Blueprints", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BlueprintVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Tool = table.Column<string>(type: "text", nullable: false),
                    CandidateSource = table.Column<string>(type: "text", nullable: true),
                    CandidateLevel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    CandidateRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CandidateStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    CandidateMessage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CandidateCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AvailabilityStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    AvailabilityCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AvailabilityMessage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    ResolvedDigest = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    ResolvedDigestAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    OwnArtifactAvailability = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    OwnArtifactMessage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    SlotArtifactAvailability = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    SlotArtifactMessage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CheckRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CheckRequestedById = table.Column<Guid>(type: "uuid", nullable: true),
                    BlueprintType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SlotTool = table.Column<string>(type: "text", nullable: true),
                    Dimensions = table.Column<string>(type: "text", nullable: true),
                    GeneratesTargets = table.Column<string>(type: "text", nullable: true),
                    OutputFallbacks = table.Column<string>(type: "text", nullable: true),
                    RunsOn = table.Column<string>(type: "text", nullable: true),
                    OwnerEntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionTag = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PublishedById = table.Column<Guid>(type: "uuid", nullable: true),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    DeprecationReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    WithdrawalReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BlueprintVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BlueprintVersions_Blueprints_OwnerEntityId",
                        column: x => x.OwnerEntityId,
                        principalTable: "Blueprints",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "BusinessDomains",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ParentBusinessDomainId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Namespace = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Links = table.Column<string>(type: "text", nullable: false),
                    Tags = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BusinessDomains", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BusinessDomains_BusinessDomains_ParentBusinessDomainId",
                        column: x => x.ParentBusinessDomainId,
                        principalTable: "BusinessDomains",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Components",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BlueprintId = table.Column<Guid>(type: "uuid", nullable: false),
                    Lifecycle = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ParentComponentId = table.Column<Guid>(type: "uuid", nullable: true),
                    SoftwareSystemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Dependencies = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Namespace = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Links = table.Column<string>(type: "text", nullable: false),
                    Tags = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Components", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Components_Components_ParentComponentId",
                        column: x => x.ParentComponentId,
                        principalTable: "Components",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CredentialDirectoryUses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    VerificationStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    VerifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    VerificationMessage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    LastReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RosterSize = table.Column<int>(type: "integer", nullable: true),
                    CheckRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CredentialId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CredentialDirectoryUses", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CredentialIdentityChecks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    VerificationStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    VerifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    VerificationMessage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    AuthenticatedAs = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CheckRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CredentialId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CredentialIdentityChecks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Credentials",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Namespace = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IsDeclared = table.Column<bool>(type: "boolean", nullable: false),
                    Notifies = table.Column<bool>(type: "boolean", nullable: false),
                    SendsMail = table.Column<bool>(type: "boolean", nullable: false),
                    CheckRequestedById = table.Column<Guid>(type: "uuid", nullable: true),
                    SecretCiphertext = table.Column<string>(type: "text", nullable: true),
                    SecretPurpose = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    SecretRotatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AccessKeyId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    EmulatorUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    AwsPartition = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    ExternalId = table.Column<string>(type: "character varying(1224)", maxLength: 1224, nullable: true),
                    RoleArn = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    ClientId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    TenantId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    AccountId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    UniverseDomain = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    ServiceAccount = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    ApiUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    AppId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    Username = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    ClientCertificate = table.Column<string>(type: "text", nullable: true),
                    CertificateAuthority = table.Column<string>(type: "text", nullable: true),
                    ServerUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    RetiringUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RetiringSecretCiphertext = table.Column<string>(type: "text", nullable: true),
                    RetiringSecretPurpose = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    RetiringSecretRotatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    MailSecurity = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Host = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: true),
                    HostKeyFingerprint = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Credentials", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CredentialSourceAccess",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    VerificationStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    VerifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    VerificationMessage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CheckRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CredentialId = table.Column<Guid>(type: "uuid", nullable: false),
                    UrlPrefixes = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CredentialSourceAccess", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CredentialSourceAccess_Credentials_CredentialId",
                        column: x => x.CredentialId,
                        principalTable: "Credentials",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Environments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Namespace = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Stage = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ArchiveReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ArchivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReleasesFrozenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReleasesFrozenByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReleaseFreezeReason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Environments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EnvironmentVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BlueprintVersionRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    AllowsCrossTargetSlots = table.Column<bool>(type: "boolean", nullable: false),
                    DeclaredOutputs = table.Column<string>(type: "text", nullable: false),
                    InputValues = table.Column<string>(type: "text", nullable: false),
                    RequiredCapabilities = table.Column<string>(type: "text", nullable: false),
                    Slots = table.Column<string>(type: "text", nullable: false),
                    Targets = table.Column<string>(type: "text", nullable: false),
                    OwnerEntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionTag = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PublishedById = table.Column<Guid>(type: "uuid", nullable: true),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    DeprecationReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    WithdrawalReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EnvironmentVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EnvironmentVersions_Environments_OwnerEntityId",
                        column: x => x.OwnerEntityId,
                        principalTable: "Environments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExecutionTargets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Namespace = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    CredentialMethod = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    VerificationStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    VerifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    VerificationMessage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CheckRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CheckRequestedById = table.Column<Guid>(type: "uuid", nullable: true),
                    Capabilities = table.Column<string>(type: "text", nullable: false),
                    GeneratedForEnvironmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    GeneratedByRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ParentRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    GeneratedForSlotName = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: true),
                    CredentialCloud = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    CredentialId = table.Column<Guid>(type: "uuid", nullable: true),
                    StateBucketName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    StateBucketRegion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    AccountId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    EmulatorUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    AwsPartition = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    UsePathStyle = table.Column<bool>(type: "boolean", nullable: true),
                    StateLocation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    StateResourceGroup = table.Column<string>(type: "character varying(90)", maxLength: 90, nullable: true),
                    StateStorageAccount = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    StateContainer = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: true),
                    AzureCloud = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    SubscriptionId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    GcsStateLocation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    GcsStateBucketName = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: true),
                    ProjectId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    UniverseDomain = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    CertificateAuthority = table.Column<string>(type: "text", nullable: true),
                    ClusterNamespace = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: true),
                    ServerUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    EksClusterName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    EksRegion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExecutionTargets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GroupExecutions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkflowId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkflowType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    GroupKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Subject = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Interruptions = table.Column<int>(type: "integer", nullable: false),
                    EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReachedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    GroupType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    InstanceId = table.Column<Guid>(type: "uuid", nullable: true),
                    HoldsInstance = table.Column<bool>(type: "boolean", nullable: false),
                    Grace = table.Column<TimeSpan>(type: "interval", nullable: true),
                    NotBefore = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CancellationReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CancelRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AwaitsDependency = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GroupExecutions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StepExecutions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StepKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Error = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Report = table.Column<string>(type: "text", nullable: true),
                    Transcript = table.Column<string>(type: "text", nullable: true),
                    TranscriptRemovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    TranscriptRemovalPolicy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    TranscriptHead = table.Column<string>(type: "text", nullable: true),
                    TranscriptTail = table.Column<string>(type: "text", nullable: true),
                    TranscriptOmittedLines = table.Column<long>(type: "bigint", nullable: false),
                    GroupExecutionId = table.Column<Guid>(type: "uuid", nullable: false),
                    DependsOn = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StepExecutions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StepExecutions_GroupExecutions_GroupExecutionId",
                        column: x => x.GroupExecutionId,
                        principalTable: "GroupExecutions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GroupMembers",
                columns: table => new
                {
                    GroupsId = table.Column<Guid>(type: "uuid", nullable: false),
                    MembersId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GroupMembers", x => new { x.GroupsId, x.MembersId });
                });

            migrationBuilder.CreateTable(
                name: "Groups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ParentGroupId = table.Column<Guid>(type: "uuid", nullable: true),
                    Links = table.Column<string>(type: "text", nullable: false),
                    Tags = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Groups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Groups_Groups_ParentGroupId",
                        column: x => x.ParentGroupId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Principals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Discriminator = table.Column<string>(type: "character varying(21)", maxLength: 21, nullable: false),
                    HasUnboundedReach = table.Column<bool>(type: "boolean", nullable: true),
                    ReachesWholeOrganization = table.Column<bool>(type: "boolean", nullable: true),
                    RequiresDelegation = table.Column<bool>(type: "boolean", nullable: true),
                    ClientId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    OwnerGroupId = table.Column<Guid>(type: "uuid", nullable: true),
                    CredentialIssuedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ProvisionedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PublicKeys = table.Column<string>(type: "text", nullable: true),
                    ScopeGroupIds = table.Column<string>(type: "text", nullable: true),
                    Email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    PendingAccessConcurrencyToken = table.Column<long>(type: "bigint", nullable: true),
                    Links = table.Column<string>(type: "text", nullable: true),
                    Tags = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Principals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Principals_Groups_OwnerGroupId",
                        column: x => x.OwnerGroupId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Principals_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Principals_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Instances",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    EnvironmentRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Lifecycle = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    DesiredSetAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastHealthyAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Deployments = table.Column<string>(type: "text", nullable: false),
                    DesiredEnvironmentVersionRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    DesiredSignature = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    DesiredBlueprintVersionRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    DesiredInputs = table.Column<string>(type: "text", nullable: true),
                    ObservedEnvironmentVersionRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ObservedSignature = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    ObservedBlueprintVersionRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ObservedInputs = table.Column<string>(type: "text", nullable: true),
                    ObservedHealth = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    ObservedReportedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    SlotName = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: true),
                    TargetBoundAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SlotState = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    DrainingUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SlotStateReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SlotStateChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RealizationOutputs = table.Column<string>(type: "text", nullable: true),
                    Targets = table.Column<string>(type: "text", nullable: true),
                    SubjectRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    EnvironmentInstanceId = table.Column<Guid>(type: "uuid", nullable: true),
                    DesiredArtifactRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    DesiredInstanceSpecVersionRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ObservedArtifactRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    DriftFinding = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Instances", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Instances_Groups_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Instances_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Instances_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InstanceSpecs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SubjectRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ReleasesSuspendedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReleasesSuspendedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReleaseSuspensionReason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    SuspendedEnvironmentIds = table.Column<string>(type: "text", nullable: false),
                    SuspendedStages = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InstanceSpecs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InstanceSpecs_Groups_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InstanceSpecs_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InstanceSpecs_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NotificationDestinations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Address = table.Column<string>(type: "text", nullable: false),
                    IncludeSubgroups = table.Column<bool>(type: "boolean", nullable: false),
                    IsPaused = table.Column<bool>(type: "boolean", nullable: false),
                    Connection = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ConnectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CodeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CodeExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CodePostedIn = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    CodePostedAs = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Topics = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationDestinations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NotificationDestinations_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NotificationDestinations_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PlacementRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Namespace = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    WorkloadBusinessDomainRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    WorkloadSystemRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    WorkloadSubjectRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    WorkloadOwnerRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    WorkloadBlueprintType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    EnvironmentRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    EnvironmentType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    EnvironmentStage = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: false),
                    AllowedSlots = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlacementRules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PlacementRules_Groups_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlacementRules_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlacementRules_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Policies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Namespace = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Category = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ScopeEntityTypes = table.Column<string>(type: "text", nullable: false),
                    ScopeSpecificEntities = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Policies", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Policies_Groups_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Policies_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Policies_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Roles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    IsBuiltIn = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    PendingAccessConcurrencyToken = table.Column<long>(type: "bigint", nullable: true),
                    Permissions = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Roles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Roles_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Roles_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SoftwareSystems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BusinessDomainId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Namespace = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Links = table.Column<string>(type: "text", nullable: false),
                    Tags = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SoftwareSystems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SoftwareSystems_BusinessDomains_BusinessDomainId",
                        column: x => x.BusinessDomainId,
                        principalTable: "BusinessDomains",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SoftwareSystems_Groups_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SoftwareSystems_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SoftwareSystems_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SourceInterfaces",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BlueprintId = table.Column<Guid>(type: "uuid", nullable: false),
                    BlueprintVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    ReadFrom = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: true),
                    Digest = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Message = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    PublishesOutputs = table.Column<bool>(type: "boolean", nullable: false),
                    ReadRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ImportRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ImportRequestedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ImportForSource = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: true),
                    ImportsInputs = table.Column<bool>(type: "boolean", nullable: false),
                    ImportsOutputs = table.Column<bool>(type: "boolean", nullable: false),
                    Providers = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceInterfaces", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SourceInterfaces_BlueprintVersions_BlueprintVersionId",
                        column: x => x.BlueprintVersionId,
                        principalTable: "BlueprintVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SourceInterfaces_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SourceInterfaces_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StateFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Address = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    LockInfo = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    LockHolderId = table.Column<Guid>(type: "uuid", nullable: true),
                    LockedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LockId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Versions = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StateFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StateFiles_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_StateFiles_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "Webhooks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    SigningKeyId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncludeSubgroups = table.Column<bool>(type: "boolean", nullable: false),
                    IsPaused = table.Column<bool>(type: "boolean", nullable: false),
                    Connection = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ConnectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ConnectionMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LastDeliveredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EnvironmentIds = table.Column<string>(type: "text", nullable: false),
                    EventTypes = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    SubjectIds = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Webhooks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Webhooks_Credentials_SigningKeyId",
                        column: x => x.SigningKeyId,
                        principalTable: "Credentials",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Webhooks_Groups_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Webhooks_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Webhooks_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Workflows",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Subject = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    BlueprintVersionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    ImportsInputs = table.Column<bool>(type: "boolean", nullable: true),
                    ImportsOutputs = table.Column<bool>(type: "boolean", nullable: true),
                    ImportForSource = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: true),
                    ImportRequestedById = table.Column<Guid>(type: "uuid", nullable: true),
                    DraftContentHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ReachedProductionAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SpecVersionRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ArtifactRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    AbandonedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AbandonedById = table.Column<Guid>(type: "uuid", nullable: true),
                    AbandonReason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Workflows", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Workflows_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Workflows_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InstanceSpecVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BlueprintVersionRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    PlacementIntent = table.Column<string>(type: "text", nullable: true),
                    ReleaseGraph = table.Column<string>(type: "text", nullable: true),
                    RetentionDeletionProtected = table.Column<bool>(type: "boolean", nullable: true),
                    RetentionOrphanGrace = table.Column<TimeSpan>(type: "interval", nullable: true),
                    RetentionSnapshotBeforeDecommission = table.Column<bool>(type: "boolean", nullable: true),
                    OwnerEntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionTag = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PublishedById = table.Column<Guid>(type: "uuid", nullable: true),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    DeprecationReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    WithdrawalReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InstanceSpecVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InstanceSpecVersions_InstanceSpecs_OwnerEntityId",
                        column: x => x.OwnerEntityId,
                        principalTable: "InstanceSpecs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PolicyVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Enforcement = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    EvaluationPhase = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    RequiredApprovals = table.Column<int>(type: "integer", nullable: true),
                    ApproverScope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    ReleaseQueue = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    ExternalEvaluatorRef = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    Conditions = table.Column<string>(type: "text", nullable: false),
                    Rules = table.Column<string>(type: "text", nullable: false),
                    OwnerEntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionTag = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PublishedById = table.Column<Guid>(type: "uuid", nullable: true),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    DeprecationReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    WithdrawalReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PolicyVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PolicyVersions_Policies_OwnerEntityId",
                        column: x => x.OwnerEntityId,
                        principalTable: "Policies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PrincipalRoles",
                columns: table => new
                {
                    PrincipalId = table.Column<Guid>(type: "uuid", nullable: false),
                    RolesId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrincipalRoles", x => new { x.PrincipalId, x.RolesId });
                    table.ForeignKey(
                        name: "FK_PrincipalRoles_Principals_PrincipalId",
                        column: x => x.PrincipalId,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PrincipalRoles_Roles_RolesId",
                        column: x => x.RolesId,
                        principalTable: "Roles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Resources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BlueprintId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SoftwareSystemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Dependencies = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Namespace = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Links = table.Column<string>(type: "text", nullable: false),
                    Tags = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Resources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Resources_Groups_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Resources_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Resources_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Resources_SoftwareSystems_SoftwareSystemId",
                        column: x => x.SoftwareSystemId,
                        principalTable: "SoftwareSystems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SourceInterfaceInputs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Order = table.Column<int>(type: "integer", nullable: false),
                    TypeSchema = table.Column<string>(type: "text", nullable: true),
                    Required = table.Column<bool>(type: "boolean", nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    DefaultJson = table.Column<string>(type: "text", nullable: true),
                    SourceInterfaceId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceInterfaceInputs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SourceInterfaceInputs_SourceInterfaces_SourceInterfaceId",
                        column: x => x.SourceInterfaceId,
                        principalTable: "SourceInterfaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SourceInterfaceOutputs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Order = table.Column<int>(type: "integer", nullable: false),
                    TypeSchema = table.Column<string>(type: "text", nullable: true),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Sensitive = table.Column<bool>(type: "boolean", nullable: false),
                    SourceInterfaceId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceInterfaceOutputs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SourceInterfaceOutputs_SourceInterfaces_SourceInterfaceId",
                        column: x => x.SourceInterfaceId,
                        principalTable: "SourceInterfaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WebhookDeliveries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WebhookId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EventType = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    SubjectType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastStatusCode = table.Column<int>(type: "integer", nullable: true),
                    LastError = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebhookDeliveries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WebhookDeliveries_Webhooks_WebhookId",
                        column: x => x.WebhookId,
                        principalTable: "Webhooks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "StepGroups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkflowId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Key = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Label = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Order = table.Column<int>(type: "integer", nullable: false),
                    DependsOn = table.Column<string>(type: "text", nullable: false),
                    Steps = table.Column<string>(type: "text", nullable: false),
                    DestinationNodeKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    DestinationEnvironmentRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    IsProduction = table.Column<bool>(type: "boolean", nullable: true),
                    Leaves = table.Column<bool>(type: "boolean", nullable: true),
                    Exits = table.Column<bool>(type: "boolean", nullable: true),
                    DrainedSlotRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    DrainedSlotName = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: true),
                    EndsSlot = table.Column<bool>(type: "boolean", nullable: true),
                    Level = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    InstanceRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    EnvironmentRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    SlotName = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: true),
                    Tool = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    BlueprintVersionRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    EnvironmentVersionRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    SpecVersionRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ArtifactRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    RollbackTo = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Grace = table.Column<TimeSpan>(type: "interval", nullable: true),
                    SnapshotBeforeDestroy = table.Column<bool>(type: "boolean", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StepGroups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StepGroups_Workflows_WorkflowId",
                        column: x => x.WorkflowId,
                        principalTable: "Workflows",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "InstanceSpecVersionInputValues",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Derived = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LiteralJson = table.Column<string>(type: "text", nullable: true),
                    ReferenceTarget = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ReferencePath = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    ReferenceScope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    SecretKey = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    SecretVaultPath = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    SecretVaultVersion = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Template = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InstanceSpecVersionInputValues", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InstanceSpecVersionInputValues_InstanceSpecVersions_OwnerVe~",
                        column: x => x.OwnerVersionId,
                        principalTable: "InstanceSpecVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Apis_CreatedById",
                table: "Apis",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Apis_LastModifiedById",
                table: "Apis",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Apis_OwnerId",
                table: "Apis",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Apis_QualifiedName",
                table: "Apis",
                columns: new[] { "Namespace", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Apis_SoftwareSystemId",
                table: "Apis",
                column: "SoftwareSystemId");

            migrationBuilder.CreateIndex(
                name: "IX_Apis_Status",
                table: "Apis",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_ApiSpecVersions_OwnerEntityId_VersionTag",
                table: "ApiSpecVersions",
                columns: new[] { "OwnerEntityId", "VersionTag" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Artifacts_ComponentRef",
                table: "Artifacts",
                column: "ComponentRef");

            migrationBuilder.CreateIndex(
                name: "IX_Artifacts_CreatedById",
                table: "Artifacts",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Artifacts_LastModifiedById",
                table: "Artifacts",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Artifacts_OwnerId",
                table: "Artifacts",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Artifacts_Repository_Digest",
                table: "Artifacts",
                columns: new[] { "Repository", "Digest" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Artifacts_Status_PublishedAt",
                table: "Artifacts",
                columns: new[] { "Status", "PublishedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Attempts_OwnerEntityId_Sequence",
                table: "Attempts",
                columns: new[] { "OwnerEntityId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditLog_ActorId",
                table: "AuditLog",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLog_EntityId_Timestamp",
                table: "AuditLog",
                columns: new[] { "EntityId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditLog_Timestamp",
                table: "AuditLog",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_Blueprints_CreatedById",
                table: "Blueprints",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Blueprints_LastModifiedById",
                table: "Blueprints",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Blueprints_OwnerId",
                table: "Blueprints",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Blueprints_QualifiedName",
                table: "Blueprints",
                columns: new[] { "Namespace", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Blueprints_Status",
                table: "Blueprints",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Blueprints_Type",
                table: "Blueprints",
                column: "Type");

            migrationBuilder.CreateIndex(
                name: "IX_BlueprintVersions_OwnerEntityId_VersionTag",
                table: "BlueprintVersions",
                columns: new[] { "OwnerEntityId", "VersionTag" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BlueprintVersions_Status_AvailabilityCheckedAt",
                table: "BlueprintVersions",
                columns: new[] { "Status", "AvailabilityCheckedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_BusinessDomains_CreatedById",
                table: "BusinessDomains",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessDomains_LastModifiedById",
                table: "BusinessDomains",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessDomains_OwnerId",
                table: "BusinessDomains",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessDomains_ParentBusinessDomainId",
                table: "BusinessDomains",
                column: "ParentBusinessDomainId");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessDomains_QualifiedName",
                table: "BusinessDomains",
                columns: new[] { "Namespace", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BusinessDomains_Status",
                table: "BusinessDomains",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Components_BlueprintId",
                table: "Components",
                column: "BlueprintId");

            migrationBuilder.CreateIndex(
                name: "IX_Components_CreatedById",
                table: "Components",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Components_LastModifiedById",
                table: "Components",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Components_OwnerId",
                table: "Components",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Components_ParentComponentId",
                table: "Components",
                column: "ParentComponentId");

            migrationBuilder.CreateIndex(
                name: "IX_Components_QualifiedName",
                table: "Components",
                columns: new[] { "Namespace", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Components_SoftwareSystemId",
                table: "Components",
                column: "SoftwareSystemId");

            migrationBuilder.CreateIndex(
                name: "IX_Components_Status",
                table: "Components",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_CredentialDirectoryUses_CredentialId",
                table: "CredentialDirectoryUses",
                column: "CredentialId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CredentialIdentityChecks_CredentialId",
                table: "CredentialIdentityChecks",
                column: "CredentialId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Credentials_CreatedById",
                table: "Credentials",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Credentials_LastModifiedById",
                table: "Credentials",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Credentials_OwnerId",
                table: "Credentials",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Credentials_QualifiedName",
                table: "Credentials",
                columns: new[] { "Namespace", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CredentialSourceAccess_CredentialId_SourceType",
                table: "CredentialSourceAccess",
                columns: new[] { "CredentialId", "SourceType" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CredentialSourceAccess_SourceType",
                table: "CredentialSourceAccess",
                column: "SourceType");

            migrationBuilder.CreateIndex(
                name: "IX_Environments_CreatedById",
                table: "Environments",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Environments_LastModifiedById",
                table: "Environments",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Environments_OwnerId",
                table: "Environments",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Environments_QualifiedName",
                table: "Environments",
                columns: new[] { "Namespace", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Environments_Status",
                table: "Environments",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_EnvironmentVersions_BlueprintVersionRef",
                table: "EnvironmentVersions",
                column: "BlueprintVersionRef");

            migrationBuilder.CreateIndex(
                name: "IX_EnvironmentVersions_OwnerEntityId_VersionTag",
                table: "EnvironmentVersions",
                columns: new[] { "OwnerEntityId", "VersionTag" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionTargets_CreatedById",
                table: "ExecutionTargets",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionTargets_LastModifiedById",
                table: "ExecutionTargets",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionTargets_OwnerId",
                table: "ExecutionTargets",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionTargets_QualifiedName",
                table: "ExecutionTargets",
                columns: new[] { "Namespace", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionTargets_Status",
                table: "ExecutionTargets",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionTargets_Type",
                table: "ExecutionTargets",
                column: "Type");

            migrationBuilder.CreateIndex(
                name: "IX_GroupExecutions_AwaitsDependency",
                table: "GroupExecutions",
                column: "AwaitsDependency");

            migrationBuilder.CreateIndex(
                name: "IX_GroupExecutions_CreatedById",
                table: "GroupExecutions",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_GroupExecutions_InstanceLease",
                table: "GroupExecutions",
                column: "InstanceId",
                unique: true,
                filter: "\"HoldsInstance\"");

            migrationBuilder.CreateIndex(
                name: "IX_GroupExecutions_LastModifiedById",
                table: "GroupExecutions",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_GroupExecutions_WorkflowId_Attempt_GroupKey",
                table: "GroupExecutions",
                columns: new[] { "WorkflowId", "Attempt", "GroupKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GroupMembers_MembersId",
                table: "GroupMembers",
                column: "MembersId");

            migrationBuilder.CreateIndex(
                name: "IX_Groups_CreatedById",
                table: "Groups",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Groups_LastModifiedById",
                table: "Groups",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Groups_Name",
                table: "Groups",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Groups_ParentGroupId",
                table: "Groups",
                column: "ParentGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_Groups_Status",
                table: "Groups",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Instances_CreatedById",
                table: "Instances",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Instances_EnvironmentRef",
                table: "Instances",
                column: "EnvironmentRef");

            migrationBuilder.CreateIndex(
                name: "IX_Instances_Foundations_EnvironmentRef",
                table: "Instances",
                columns: new[] { "EnvironmentRef", "Type" },
                unique: true,
                filter: "\"Type\" = 'Foundation'");

            migrationBuilder.CreateIndex(
                name: "IX_Instances_LastModifiedById",
                table: "Instances",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Instances_Lifecycle_ObservedAt",
                table: "Instances",
                columns: new[] { "Lifecycle", "ObservedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Instances_OwnerId",
                table: "Instances",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Instances_Slots_EnvironmentRef_SlotName",
                table: "Instances",
                columns: new[] { "EnvironmentRef", "SlotName" },
                unique: true,
                filter: "\"Type\" = 'Slot'");

            migrationBuilder.CreateIndex(
                name: "IX_Instances_SubjectRef_EnvironmentRef_SlotName",
                table: "Instances",
                columns: new[] { "SubjectRef", "EnvironmentRef", "SlotName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Instances_Type",
                table: "Instances",
                column: "Type");

            migrationBuilder.CreateIndex(
                name: "IX_InstanceSpecs_CreatedById",
                table: "InstanceSpecs",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_InstanceSpecs_LastModifiedById",
                table: "InstanceSpecs",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_InstanceSpecs_OwnerId",
                table: "InstanceSpecs",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_InstanceSpecs_SubjectRef",
                table: "InstanceSpecs",
                column: "SubjectRef",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InstanceSpecVersionInputValues_OwnerVersionId_Name",
                table: "InstanceSpecVersionInputValues",
                columns: new[] { "OwnerVersionId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InstanceSpecVersionInputValues_ReferenceTarget",
                table: "InstanceSpecVersionInputValues",
                column: "ReferenceTarget");

            migrationBuilder.CreateIndex(
                name: "IX_InstanceSpecVersions_BlueprintVersionRef",
                table: "InstanceSpecVersions",
                column: "BlueprintVersionRef");

            migrationBuilder.CreateIndex(
                name: "IX_InstanceSpecVersions_OwnerEntityId_VersionTag",
                table: "InstanceSpecVersions",
                columns: new[] { "OwnerEntityId", "VersionTag" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDeliveries_AuditEntryId_DestinationId",
                table: "NotificationDeliveries",
                columns: new[] { "AuditEntryId", "DestinationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDeliveries_DestinationId_CreatedAt",
                table: "NotificationDeliveries",
                columns: new[] { "DestinationId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDeliveries_Scope",
                table: "NotificationDeliveries",
                column: "Scope");

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDestinations_CreatedById",
                table: "NotificationDestinations",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDestinations_LastModifiedById",
                table: "NotificationDestinations",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDestinations_OwnerType_OwnerId_Address",
                table: "NotificationDestinations",
                columns: new[] { "OwnerType", "OwnerId", "Address" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_RecipientId_RaisedAt",
                table: "Notifications",
                columns: new[] { "RecipientId", "RaisedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_RecipientId_Scope",
                table: "Notifications",
                columns: new[] { "RecipientId", "Scope" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_Scope",
                table: "Notifications",
                column: "Scope");

            migrationBuilder.CreateIndex(
                name: "IX_PlacementRules_CreatedById",
                table: "PlacementRules",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_PlacementRules_LastModifiedById",
                table: "PlacementRules",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_PlacementRules_OwnerId",
                table: "PlacementRules",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_PlacementRules_Priority",
                table: "PlacementRules",
                column: "Priority");

            migrationBuilder.CreateIndex(
                name: "IX_PlacementRules_QualifiedName",
                table: "PlacementRules",
                columns: new[] { "Namespace", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlacementRules_Status",
                table: "PlacementRules",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Policies_Category",
                table: "Policies",
                column: "Category");

            migrationBuilder.CreateIndex(
                name: "IX_Policies_CreatedById",
                table: "Policies",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Policies_LastModifiedById",
                table: "Policies",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Policies_OwnerId",
                table: "Policies",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Policies_QualifiedName",
                table: "Policies",
                columns: new[] { "Namespace", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Policies_Status",
                table: "Policies",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_PolicyVersions_OwnerEntityId_VersionTag",
                table: "PolicyVersions",
                columns: new[] { "OwnerEntityId", "VersionTag" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PolicyVersions_Status_EvaluationPhase",
                table: "PolicyVersions",
                columns: new[] { "Status", "EvaluationPhase" });

            migrationBuilder.CreateIndex(
                name: "IX_PrincipalRoles_RolesId",
                table: "PrincipalRoles",
                column: "RolesId");

            migrationBuilder.CreateIndex(
                name: "IX_Principals_ClientId",
                table: "Principals",
                column: "ClientId",
                unique: true,
                filter: "\"ClientId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Principals_CreatedById",
                table: "Principals",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Principals_Email",
                table: "Principals",
                column: "Email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Principals_LastModifiedById",
                table: "Principals",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Principals_OwnerGroupId",
                table: "Principals",
                column: "OwnerGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_Resources_BlueprintId",
                table: "Resources",
                column: "BlueprintId");

            migrationBuilder.CreateIndex(
                name: "IX_Resources_CreatedById",
                table: "Resources",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Resources_LastModifiedById",
                table: "Resources",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Resources_OwnerId",
                table: "Resources",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Resources_QualifiedName",
                table: "Resources",
                columns: new[] { "Namespace", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Resources_SoftwareSystemId",
                table: "Resources",
                column: "SoftwareSystemId");

            migrationBuilder.CreateIndex(
                name: "IX_Resources_Status",
                table: "Resources",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Roles_CreatedById",
                table: "Roles",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Roles_LastModifiedById",
                table: "Roles",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Roles_Name",
                table: "Roles",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Roles_Status",
                table: "Roles",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_SoftwareSystems_BusinessDomainId",
                table: "SoftwareSystems",
                column: "BusinessDomainId");

            migrationBuilder.CreateIndex(
                name: "IX_SoftwareSystems_CreatedById",
                table: "SoftwareSystems",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_SoftwareSystems_LastModifiedById",
                table: "SoftwareSystems",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_SoftwareSystems_OwnerId",
                table: "SoftwareSystems",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_SoftwareSystems_QualifiedName",
                table: "SoftwareSystems",
                columns: new[] { "Namespace", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SoftwareSystems_Status",
                table: "SoftwareSystems",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_SourceInterfaceInputs_SourceInterfaceId",
                table: "SourceInterfaceInputs",
                column: "SourceInterfaceId");

            migrationBuilder.CreateIndex(
                name: "IX_SourceInterfaceOutputs_SourceInterfaceId",
                table: "SourceInterfaceOutputs",
                column: "SourceInterfaceId");

            migrationBuilder.CreateIndex(
                name: "IX_SourceInterfaces_BlueprintVersionId_Level",
                table: "SourceInterfaces",
                columns: new[] { "BlueprintVersionId", "Level" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_SourceInterfaces_CreatedById",
                table: "SourceInterfaces",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_SourceInterfaces_LastModifiedById",
                table: "SourceInterfaces",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_StateFiles_Address",
                table: "StateFiles",
                column: "Address",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StateFiles_CreatedById",
                table: "StateFiles",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_StateFiles_LastModifiedById",
                table: "StateFiles",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_StepExecutions_GroupExecutionId_StepKey",
                table: "StepExecutions",
                columns: new[] { "GroupExecutionId", "StepKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StepGroups_WorkflowId_Key",
                table: "StepGroups",
                columns: new[] { "WorkflowId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WebhookDeliveries_CreatedAt",
                table: "WebhookDeliveries",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_WebhookDeliveries_EventId_WebhookId",
                table: "WebhookDeliveries",
                columns: new[] { "EventId", "WebhookId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WebhookDeliveries_WebhookId_CreatedAt",
                table: "WebhookDeliveries",
                columns: new[] { "WebhookId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Webhooks_CreatedById",
                table: "Webhooks",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Webhooks_LastModifiedById",
                table: "Webhooks",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Webhooks_OwnerId",
                table: "Webhooks",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Webhooks_SigningKeyId",
                table: "Webhooks",
                column: "SigningKeyId");

            migrationBuilder.CreateIndex(
                name: "IX_Workflows_CreatedById",
                table: "Workflows",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Workflows_LastModifiedById",
                table: "Workflows",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Workflows_Name",
                table: "Workflows",
                column: "Name",
                unique: true,
                filter: "\"Name\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Workflows_Subject_Type_CreatedAt",
                table: "Workflows",
                columns: new[] { "Subject", "Type", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowTriggers_LeasedUntil_Id",
                table: "WorkflowTriggers",
                columns: new[] { "LeasedUntil", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowTriggers_PartitionKey_Id",
                table: "WorkflowTriggers",
                columns: new[] { "PartitionKey", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowTriggers_WorkflowId",
                table: "WorkflowTriggers",
                column: "WorkflowId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Apis_Groups_OwnerId",
                table: "Apis",
                column: "OwnerId",
                principalTable: "Groups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Apis_Principals_CreatedById",
                table: "Apis",
                column: "CreatedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Apis_Principals_LastModifiedById",
                table: "Apis",
                column: "LastModifiedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Apis_SoftwareSystems_SoftwareSystemId",
                table: "Apis",
                column: "SoftwareSystemId",
                principalTable: "SoftwareSystems",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Artifacts_Groups_OwnerId",
                table: "Artifacts",
                column: "OwnerId",
                principalTable: "Groups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Artifacts_Principals_CreatedById",
                table: "Artifacts",
                column: "CreatedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Artifacts_Principals_LastModifiedById",
                table: "Artifacts",
                column: "LastModifiedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Attempts_Workflows_OwnerEntityId",
                table: "Attempts",
                column: "OwnerEntityId",
                principalTable: "Workflows",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_AuditLog_Principals_ActorId",
                table: "AuditLog",
                column: "ActorId",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Blueprints_Groups_OwnerId",
                table: "Blueprints",
                column: "OwnerId",
                principalTable: "Groups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Blueprints_Principals_CreatedById",
                table: "Blueprints",
                column: "CreatedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Blueprints_Principals_LastModifiedById",
                table: "Blueprints",
                column: "LastModifiedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_BusinessDomains_Groups_OwnerId",
                table: "BusinessDomains",
                column: "OwnerId",
                principalTable: "Groups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_BusinessDomains_Principals_CreatedById",
                table: "BusinessDomains",
                column: "CreatedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_BusinessDomains_Principals_LastModifiedById",
                table: "BusinessDomains",
                column: "LastModifiedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Components_Groups_OwnerId",
                table: "Components",
                column: "OwnerId",
                principalTable: "Groups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Components_Principals_CreatedById",
                table: "Components",
                column: "CreatedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Components_Principals_LastModifiedById",
                table: "Components",
                column: "LastModifiedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Components_SoftwareSystems_SoftwareSystemId",
                table: "Components",
                column: "SoftwareSystemId",
                principalTable: "SoftwareSystems",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CredentialDirectoryUses_Credentials_CredentialId",
                table: "CredentialDirectoryUses",
                column: "CredentialId",
                principalTable: "Credentials",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_CredentialIdentityChecks_Credentials_CredentialId",
                table: "CredentialIdentityChecks",
                column: "CredentialId",
                principalTable: "Credentials",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Credentials_Groups_OwnerId",
                table: "Credentials",
                column: "OwnerId",
                principalTable: "Groups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Credentials_Principals_CreatedById",
                table: "Credentials",
                column: "CreatedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Credentials_Principals_LastModifiedById",
                table: "Credentials",
                column: "LastModifiedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Environments_Groups_OwnerId",
                table: "Environments",
                column: "OwnerId",
                principalTable: "Groups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Environments_Principals_CreatedById",
                table: "Environments",
                column: "CreatedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Environments_Principals_LastModifiedById",
                table: "Environments",
                column: "LastModifiedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ExecutionTargets_Groups_OwnerId",
                table: "ExecutionTargets",
                column: "OwnerId",
                principalTable: "Groups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ExecutionTargets_Principals_CreatedById",
                table: "ExecutionTargets",
                column: "CreatedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ExecutionTargets_Principals_LastModifiedById",
                table: "ExecutionTargets",
                column: "LastModifiedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_GroupExecutions_Principals_CreatedById",
                table: "GroupExecutions",
                column: "CreatedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_GroupExecutions_Principals_LastModifiedById",
                table: "GroupExecutions",
                column: "LastModifiedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_GroupExecutions_Workflows_WorkflowId",
                table: "GroupExecutions",
                column: "WorkflowId",
                principalTable: "Workflows",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_GroupMembers_Groups_GroupsId",
                table: "GroupMembers",
                column: "GroupsId",
                principalTable: "Groups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_GroupMembers_Principals_MembersId",
                table: "GroupMembers",
                column: "MembersId",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Groups_Principals_CreatedById",
                table: "Groups",
                column: "CreatedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Groups_Principals_LastModifiedById",
                table: "Groups",
                column: "LastModifiedById",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Principals_Groups_OwnerGroupId",
                table: "Principals");

            migrationBuilder.DropTable(
                name: "ApiSpecVersions");

            migrationBuilder.DropTable(
                name: "Artifacts");

            migrationBuilder.DropTable(
                name: "Attempts");

            migrationBuilder.DropTable(
                name: "AuditLog");

            migrationBuilder.DropTable(
                name: "Components");

            migrationBuilder.DropTable(
                name: "CredentialDirectoryUses");

            migrationBuilder.DropTable(
                name: "CredentialIdentityChecks");

            migrationBuilder.DropTable(
                name: "CredentialSourceAccess");

            migrationBuilder.DropTable(
                name: "DataProtectionKeys");

            migrationBuilder.DropTable(
                name: "EnvironmentVersions");

            migrationBuilder.DropTable(
                name: "ExecutionTargets");

            migrationBuilder.DropTable(
                name: "GroupMembers");

            migrationBuilder.DropTable(
                name: "Instances");

            migrationBuilder.DropTable(
                name: "InstanceSpecVersionInputValues");

            migrationBuilder.DropTable(
                name: "NotificationDeliveries");

            migrationBuilder.DropTable(
                name: "NotificationDestinations");

            migrationBuilder.DropTable(
                name: "Notifications");

            migrationBuilder.DropTable(
                name: "PlacementRules");

            migrationBuilder.DropTable(
                name: "PolicyVersions");

            migrationBuilder.DropTable(
                name: "PrincipalRoles");

            migrationBuilder.DropTable(
                name: "Resources");

            migrationBuilder.DropTable(
                name: "SourceInterfaceInputs");

            migrationBuilder.DropTable(
                name: "SourceInterfaceOutputs");

            migrationBuilder.DropTable(
                name: "StateFiles");

            migrationBuilder.DropTable(
                name: "StepExecutions");

            migrationBuilder.DropTable(
                name: "StepGroups");

            migrationBuilder.DropTable(
                name: "WebhookDeliveries");

            migrationBuilder.DropTable(
                name: "WorkflowTriggers");

            migrationBuilder.DropTable(
                name: "Apis");

            migrationBuilder.DropTable(
                name: "Environments");

            migrationBuilder.DropTable(
                name: "InstanceSpecVersions");

            migrationBuilder.DropTable(
                name: "Policies");

            migrationBuilder.DropTable(
                name: "Roles");

            migrationBuilder.DropTable(
                name: "SourceInterfaces");

            migrationBuilder.DropTable(
                name: "GroupExecutions");

            migrationBuilder.DropTable(
                name: "Webhooks");

            migrationBuilder.DropTable(
                name: "SoftwareSystems");

            migrationBuilder.DropTable(
                name: "InstanceSpecs");

            migrationBuilder.DropTable(
                name: "BlueprintVersions");

            migrationBuilder.DropTable(
                name: "Workflows");

            migrationBuilder.DropTable(
                name: "Credentials");

            migrationBuilder.DropTable(
                name: "BusinessDomains");

            migrationBuilder.DropTable(
                name: "Blueprints");

            migrationBuilder.DropTable(
                name: "Groups");

            migrationBuilder.DropTable(
                name: "Principals");
        }
    }
}
