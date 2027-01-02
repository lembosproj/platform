# Configuring the platform

Decisions that span more than one component are declared once, with their defaults, in
[`PlatformConfig`](../src/AppHost/Lembos.AppHost/Platform/PlatformConfig.cs) — the user-management mode, the
bootstrap administrator, the directory's cadence and deprovisioning thresholds, which integrations are on,
and the hostnames the platform is published under. The app host binds overrides from any configuration
source under `platform:`, validates the result, and hands each setting to the components that act on it.
The defaults need no external system, so a clean checkout overrides nothing; a developer's own switches go
in the app host's user secrets, for instance:

```shell
aspire secret set platform:gateway:httpsPort 9443
```

One setting often reaches several components in different forms: a GitHub sign-in entry becomes OAuth settings in
Identity and a directory reader in the Worker. `PlatformConfiguration.Build` lists every setting, the component it goes
to, and where its value comes from, so it answers *who is affected if I change that line*. `Lembos.AppHost.Tests` pins it.

A setting belongs there when a second component needs it. Anything one service reads alone stays in that
service's own `appsettings.json`, next to the code that reads it: the OAuth client registry, log
levels, task queue names.

What the platform runs and is run against — the Terraform, OpenTofu and Helm the Worker falls back to (its own
`Tools:Toolchain`), the images of its dependencies — is listed with where each version is pinned in
[Compatibility](./compatibility.md).

**Secrets are never settings.** The contract names credentials rather than holding them — enabling an
integration is what makes its secrets required, and the app host refuses to start listing any
that are missing, with the `aspire secret set` command for each. That check, and the rest of the contract's
validation, is pinned by `Lembos.AppHost.Tests`.

## The contract and the chart

The Helm chart in [lembosproj/deploy](https://github.com/lembosproj/deploy) distributes the same settings
from the `platform` section of its `values.yaml`. What it may say there is the platform's own contract,
exported as a JSON schema:

```shell
./scripts/export-platform-schema.sh      # writes contracts/platform-values.schema.json; CI fails on a stale copy
```

The release publishes that file as a public OCI artifact beside the images,
`ghcr.io/lembosproj/platform/values-schema:<version>`. The chart copies it into its `values.schema.json`,
and its workflow compares the copy with the artifact of the release its `appVersion` names — so a setting
added to `PlatformConfig` reaches the chart's values and templates in the same change that takes the new
release, and a misspelled key fails `helm lint` rather than leaving a service on its default. Sections marked
`[AppHostOnly]` — the development gateway, and Identity's and the Orchestrator's internal listeners — are this host's
own and stay out of the contract.

## The contract's other sections

Most sections have a page section of their own below. Three need only a sentence:

- `platform:userManagement:bootstrapAdmin:email` is the first administrator. Identity seeds its account and the
  Orchestrator its principal from this one address, so they are the same person. Its password is the secret
  parameter `identity-admin-password`, generated when not given.
- `platform:directory:deprovisioning` stops a directory read that would archive too many people at once — more than
  `maxAbsolute` (5), or more than `maxRatio` (20 %) of a roster of at least `minimumRosterForRatio` (10). A truncated
  page or an expired token looks the same as everybody leaving, so such a read archives nobody, says so, and still
  provisions joiners (ADR010).
- `platform:workflowTriggers` tunes the dispatcher that starts the workflows a commit owes (ADR007): `enabled`,
  `pollInterval` (1 s), `batchSize` (32), `leaseDuration` (1 min), and the retry delay from `initialRetryDelay` (5 s)
  doubling up to `maximumRetryDelay` (5 min).

## Step transcripts

How long a workflow step's transcript is kept is the contract's `platform:transcripts:retention`: ninety days from when
its step ended, or `00:00:00` to keep every one (ADR013). It goes to two components. The Orchestrator owns the age —
it lists the steps past it and refuses to remove one that is not — and the Worker registers the hourly sweep that
asks it, only where there is an age at all. A step past the age keeps its first and last lines and says when and
under which policy the rest went.

Where transcripts are kept is the Orchestrator's own configuration, because nothing else reads or writes them:

| Setting                                                   | Means                                                                                                 |
|-----------------------------------------------------------|-------------------------------------------------------------------------------------------------------|
| `Transcripts:Store`                                       | `Disk` (the default), `S3` or `AzureBlob`                                                             |
| `Transcripts:Directory`                                   | Where `Disk` keeps them; absolute, like the Worker's tool workspace                                   |
| `Transcripts:S3:Bucket`, `Prefix`, `Region`, `ServiceUrl` | The bucket; `ServiceUrl` for a store that is not AWS's — MinIO, GCS                                   |
| `Transcripts:S3:ForcePathStyle`                           | Path-style addressing, for the stores that serve no virtual-hosted names                              |
| `Transcripts:S3:AccessKeyId`, `SecretAccessKey`           | Keys, or both empty for the pod's own workload identity                                               |
| `Transcripts:S3:RoleArn`, `ExternalId`                    | A role to assume for the bucket, from the keys or the pod's own identity                              |
| `Transcripts:AzureBlob:ServiceUrl`, `Container`, `Prefix` | The storage account's blob endpoint, and the container in it                                          |
| `Transcripts:AzureBlob:ClientId`                          | The user-assigned managed identity to sign in as; empty takes the pod's own                           |
| `Transcripts:AzureBlob:AccountKey`                        | The account's key, for an account that accepts keys or an emulator; empty uses the pod's own identity |

The app host keeps them on disk in `.lembos/transcripts`, beside the Worker's tool workspace; the Orchestrator's
image keeps them in `/var/lib/lembos/transcripts`, as the Worker's image keeps its workspace under
`/var/lib/lembos`. Outside Development the Orchestrator refuses the temporary directory, where they would go with
the container. The chart's `transcripts` dependency mounts a volume there in `simple` mode, or names a bucket or a
container in `external`.

## Audit retention

How long an audit entry is kept is the contract's `platform:audit:retention`: a year from when it was recorded, or
`00:00:00` to keep every one (ADR003). It goes to the Orchestrator, which owns the age and refuses to remove an entry
that is not past it, and to the Worker, which registers the hourly `audit-retention` sweep only where there is an age.
`platform:audit:keepPerEntity` is a floor the Orchestrator alone applies, per entity: past the age, an entry goes only
once its entity has that many newer ones, so the Audit tab of something nobody has touched for a year still says how it
came to be. Workflows (releases among them), their group executions and artifacts are left out of the floor: each is a
handful of entries of finished history, and together they write nearly all of the trail.

| Setting                        | Default        |
|--------------------------------|----------------|
| `platform:audit:retention`     | `365.00:00:00` |
| `platform:audit:keepPerEntity` | `100`          |

The sweep removes the oldest entries first, at most 200 a batch and 50 batches a run, so a large backlog is many
short deletes over several runs, never one that holds the table. Each batch leaves an entry saying how many went and
under which cutoff.

### What a trail costs

Measured on the seeded sample organisation (seven releasable subjects, two environments, three slots):

- An entry takes about 1.3 KB on disk, with its indexes. A release that reaches both environments writes about 16.
- Released once a working day each, the sample writes about 28,000 entries, or 36 MB, a year. An organisation fifty
  times the size writes about 1.8 GB.
- The floor keeps the catalogue's history, which is small: a few hundred kilobytes for the sample. The entries that
  grow with every delivery go with the age.

Keeping everything (`retention` zero) adds the year's total every year. Reads stay fast, because every list is paged
on the timestamp index, but backups and storage grow with it.

## Drift checks

How often each live component's and resource's placement is checked for drift is the contract's
`platform:drift:interval`: six hours, or `00:00:00` to turn the sweep off — a person can still ask for a check on a
placement's page (ADR005). It goes to the Orchestrator, which says which placements are due — their latest check older
than the interval — and to the Worker, which registers the hourly `drift-sweep` schedule only where there is an
interval. The sweep runs on the Worker's `drift` queue as the Drift Reconciler, so the Worker is sent that account's
key as it is sent the others'.

| Setting                   | Default    |
|---------------------------|------------|
| `platform:drift:interval` | `06:00:00` |

A check reads the cloud account or the cluster and changes nothing (ADR005). At six hours each placement costs four
checks a day. The sweep starts at most a hundred checks an hour, so a platform with more placements is checked over
several runs, and each check waits for its tool's slots as a person's does. Drift found tells the placement's owners
and raises a webhook, once for each finding.

Checks are not kept for ever, and this is not a setting: an instance keeps its latest three, each check that found new
drift, and the check behind what its page shows. An hourly `drift-check-retention` sweep removes the rest.

## Documentation

An entity's documentation is read from a folder of Markdown in its team's repository (ADR021). A folder is read up
to four limits, and a folder over any of them is not read at all: the read fails, naming the limit, and the
documentation read before stays. They go to the Orchestrator, which hands them to each read and holds a snapshot to
them again.

| Setting                                     | Default   |
|---------------------------------------------|-----------|
| `platform:documentation:maxPages`           | `500`     |
| `platform:documentation:maxPageMegabytes`   | `2`       |
| `platform:documentation:maxImageMegabytes`  | `5`       |
| `platform:documentation:maxFolderMegabytes` | `50`      |
| `platform:documentation:searchLanguage`     | `english` |

The snapshots are kept in the step transcripts' store, under `documentation/`, so they need no setting of their own.

`searchLanguage` is the Postgres text search configuration documentation is searched in: `english`, `german`,
`french` or any other Postgres has, which finds a word's other forms, or `simple`, which finds a word only as it is
written, for documentation in several languages. Changing it indexes every page again from the snapshots the store
keeps, on the Orchestrator's next start; no repository is read again.

## AI tools

People connect their AI tools to the MCP server, which reads the platform for them (ADR009). A tool on a person's own
machine needs no setting. A hosted one returns people to its maker's address after they sign in, and Identity
refuses an address nobody has added:

| Setting                     | Default |
|-----------------------------|---------|
| `platform:mcp:redirectUris` | none    |

Each entry is a whole `https` address. An address lets that service read the platform for everybody who agrees to it, so
add only the ones your organisation uses:

| Tool                     | Address                                                  |
|--------------------------|----------------------------------------------------------|
| claude.ai and its app    | `https://claude.ai/api/mcp/auth_callback`                |
| ChatGPT                  | the callback address ChatGPT shows for the connector     |
| Cursor on the web        | `https://www.cursor.com/agents/mcp/oauth/callback`       |
| VS Code's fallback       | `https://vscode.dev/redirect`                            |

The client id is `lembos-mcp`, and there is no client secret. A hosted tool also has to reach the MCP server and the
Identity Server from the internet.

## Sample data

The Northwind sample is an invented organisation that the Orchestrator seeds once, to try the platform with. It is off
unless `platform:sampleData:enabled` says otherwise; the app host turns it on for a developer's run. Turning it off
later removes nothing.

| Setting                                       | Default                       |
|-----------------------------------------------|-------------------------------|
| `platform:sampleData:enabled`                 | `false`                       |
| `platform:sampleData:cloud`                   | `aws`                         |
| `platform:sampleData:emailDomain`             | `northwind.example`           |
| `platform:sampleData:ingressDomain`           | `example.com`                 |
| `platform:sampleData:ingressPort`             | `80`                          |
| `platform:sampleData:aws:accountId`           | the emulator's                |
| `platform:sampleData:aws:roleArn`             | the pods' own identities      |
| `platform:sampleData:azure:subscriptionId`    | the emulator's                |
| `platform:sampleData:azure:location`          | `westeurope`                  |
| `platform:sampleData:azure:kubernetesVersion` | `1.31`                        |
| `platform:sampleData:azure:nodeVmSize`        | the stage's                   |
| `platform:sampleData:azure:clientId`          | the pod's own identity        |
| `platform:sampleData:azure:tenantId`          | the pod's workload identity's |

`cloud` chooses where it is built: `aws` or `azure`, one at a time. Either way it is the same: a sandbox and a
production environment with two slots, the same components, and a database and a cache from that cloud's modules.
Production and non-production are two targets, accounts on AWS and subscriptions on Azure. The app host runs only that
cloud's emulator, and none where the sample is off or built in a real subscription.

Every catalog entity and blueprint of the sample names its documentation (ADR021). The commerce entities read their
own folder under `docs/` in `lembosproj/northwind`, with diagrams, wide tables, alerts and code, and the blueprints
read its modules' and charts' READMEs; the platform area reads Lembos's own documentation. They are read from GitHub
on the first start, so a machine with no way out to `github.com` shows each Docs tab with its read failed.

Each environment publishes its services under its own name and `ingressDomain`, each slot's under a name of its own:
northwind/sandbox's `order-api` in the slot `default` is at `order-api-default.sandbox.northwind.<ingressDomain>`. The
default, `example.com`, reaches nothing, so a service the sample deploys answers only to a domain whose names reach the
environment's load balancers. With the AWS emulator, the app host sets `dev.localhost`, which a browser sends to this
machine, and `ingressPort` 4481, where it publishes the emulator's load balancers; the deploy repository's lab uses
4480. Each service's `url` output is its address, with that port: `http://order-api-default.sandbox.northwind.dev.localhost:4481`.
On AWS each environment is built in EKS Auto Mode, which gives each Ingress its own load balancer. The emulator routes
it to the Service's pods, which take addresses in the cluster's VPC.

On AWS both targets name the local AWS emulator, which only the app host runs, unless `accountId` names a real
account. A real account is reached at AWS's own endpoints, in eu-west-1, and the sample keeps no secret for it. With
`roleArn` it is reached as that role, which the Orchestrator assumes for each session: the Worker builds the
environments as it, and the Orchestrator signs their clusters' tokens as it. Without one it is reached as each pod's own
identity, IRSA on EKS: the Worker builds as its own, so the Orchestrator's own also needs access to the clusters the
Worker builds. The role needs what the landing zone makes, and its trust policy must let the Orchestrator's identity
assume it. Each target's Terraform state is kept in a bucket named after the account, `lembos-tfstate-<account>-<target>`.
Everything built there is billed.

On Azure both targets name the local Azure emulator's subscription, which only the app host runs, unless
`subscriptionId` names a real one. A real subscription is reached as a managed identity, so the sample keeps no secret.
On AKS that is the Worker's, the Terraform module's `worker_identity`, named by `clientId`: the Worker builds the
environments as it, and the Orchestrator signs in as it to exchange it for their clusters' tokens. The identity needs
Contributor and User Access Administrator on the subscription. A real subscription also needs `location`, a region with
room for the clusters, and `kubernetesVersion`, one AKS offers there (`az aks get-versions`): the defaults suit only
the emulator. Where the region does not offer the stage's VM size to the subscription, `nodeVmSize` names another. A
trial subscription built the whole sandbox in `italynorth` on `Standard_D2as_v7` and Kubernetes 1.36: two nodes, 4
vCPUs, which is a trial's quota per region. On Azure the sample stops at the sandbox: production is seeded as a draft
that nothing is placed in, since its stage needs more than a trial has. Everything built there is billed.

### Trying the sample with real people

The sample's five people are invited, and three of its groups have an address that notifications are sent to. By default
these addresses are at `northwind.example`, which is reserved and receives no mail, so nobody can accept an invitation.
To let real people sign in as the sample's people, give the installation three things.

**A domain that receives mail, with a mailbox for each sample address.** Set `emailDomain` to it. The part before the
`@` is fixed, so create these mailboxes, or aliases of one mailbox that you read (most mail hosts offer aliases; a
catch-all address also works):

| Mailbox                 | Who it is                                                      |
|-------------------------|----------------------------------------------------------------|
| `amara.okafor`          | Amara Okafor, Ordering Squad                                   |
| `jonas.lindqvist`       | Jonas Lindqvist, Ordering Squad                                |
| `diego.fernandez`       | Diego Fernandez, Checkout Squad                                |
| `mei.chen`              | Mei Chen, Checkout Squad                                       |
| `aisha.bello`           | Aisha Bello, Runtime Squad and Northwind Engineering           |
| `platform`              | the built-in Platform group's notifications                    |
| `runtime-squad`         | Runtime Squad's notifications                                  |
| `northwind-engineering` | the root group's notifications, paused until resumed           |

Do not create these people anywhere else, for example in Entra: the sample invites them itself.

**A relay that sends the mail** ([The mail relay](#the-mail-relay)). Brevo's free plan works well for a trial: it sends
up to 300 messages a day. In Brevo, authenticate your domain (it gives the DNS records to add), so the invitations
are not marked as spam. Then declare the relay with the SMTP login and an SMTP key from Brevo's **SMTP & API** page,
and send from an address at the same domain:

```shell
aspire secret set platform:sampleData:emailDomain try.example.com
aspire secret set platform:integrations:credentials:mail:type SmtpRelay
aspire secret set platform:integrations:credentials:mail:url smtp://smtp-relay.brevo.com:587
aspire secret set platform:integrations:credentials:mail:username <the SMTP login, ending in @smtp-brevo.com>
aspire secret set platform:integrations:credentials:mail:uses:mail true
aspire secret set platform:integrations:credentials:mail:uses:notifications true
aspire secret set Parameters:credential-mail-secret "$(pbpaste)"
```

On a cluster the same settings are chart values: `platform.sampleData.emailDomain`, the credential under
`platform.integrations.credentials.mail`, its key in `secrets.credentials.mail`, and the sender in `mail.fromAddress`.
A mailbox host's own SMTP is often not allowed on its free plan: Zoho refused a new mailbox's login with
`554 5.7.8 Access Restricted`, and the invitations stayed unsent.

**`platform:userManagement:mode` set to `SelfManaged`**, which is the default. A directory-sourced installation refuses
invitations.

Each person then accepts their invitation, sets a password and signs in. Four are Contributors in their squads. Aisha
Bello is a Maintainer and is also in Northwind Engineering, the root group, so she reaches every squad's things: she
approves and promotes the others' work, and the people trying the sample need not share the bootstrap administrator's
account. The bootstrap administrator is not one of the five; it keeps its own address, and it is the way in when mail
or sign-in fails.

## Webhooks

The Orchestrator writes every event a group's webhook is sent, so it is the service that says where events come from
and where their links lead: `Webhooks:PortalUrl`, the Portal's public origin, is every event's `source` and the start of
every link in one (ADR020). It is not a setting of the contract: the app host and the chart each set it from where
they publish the Portal, so it can never name a Portal the installation does not serve. Left unset, an owed event
fails, says so, and is retried until it is set. Set to something that is not an origin, the Orchestrator does not
start.

The Worker sends webhooks as the Notifier and holds no setting of its own for them: each request's key is issued by the
Orchestrator's broker as it is signed. Outside Development it refuses an endpoint whose address is loopback, private,
link-local, shared (CGNAT), unique-local or multicast, follows no redirect and uses no proxy; in Development it lets
everything through, so a receiver on the developer's own machine — `http://localhost`, or a name under `.localhost` —
can be connected. The chart lets the Worker reach HTTPS on 443 anywhere through `networkPolicy.externalHttps`, and an
endpoint on another port only through `networkPolicy.workerEgress`.

## The role a person starts with

Somebody invited, and somebody a directory provisions, starts with the built-in role the contract's
`platform:userManagement:defaultRole` names: `Viewer` by default, so a first sign-in lands on a Portal that shows
what there is to see. `Contributor` or `Maintainer` start people further in, and `None` starts them with nothing for an
administrator to grant; `Administrator` is never a default. An administrator changes it as any other role. Where
`platform:directory:roleBindings` hand roles to the directory, membership itself confers the default role beside the
bindings, so somebody bound to nothing holds it, and somebody unbound from every group falls back to it.

## A second factor for administrators

Whether an account holding the Administrator role needs an authenticator to sign in with its password is the
contract's `platform:userManagement:secondFactor:requiredForAdministrators`. It is unset by default, which
decides by environment: on everywhere except Development, so an installation from the chart has it and the app
host, the integration suite and the quickstart sign the seeded administrator in with its password alone. Set it
to `true` or `false` to decide it outright; the app host sends it to Identity only when it is set, and the chart
from its `platform` values.

With the rule on, an administrator without an authenticator who signs in with a password gets no session. They are
sent to set one up and reach nothing until they have. This also applies after they turn it off, for example to move to
a new phone. The password grant, which cannot carry a code, refuses them. Signing in through a provider linked to a locally
managed account is held for the code, or for enrolment, as a password is. A passkey sign-in satisfies the rule on
its own, and an account a directory owns is held to its provider's second factor instead (ADR006).

Two more settings are Identity's own:

| Setting                                          | Default       |
|--------------------------------------------------|---------------|
| `Identity:Login:SecondFactor:RememberBrowserFor` | `14.00:00:00` |
| `Identity:Login:SecondFactor:IssuerName`         | `Lembos`      |

Under the chart they go in `identity.env`, as `Identity__Login__SecondFactor__RememberBrowserFor` and
`Identity__Login__SecondFactor__IssuerName`.

## Rate limits

Each service budgets what it serves, in its own settings rather than the contract, because no second component
reads them; each window is also a chart value. A window is `{PermitLimit, Window}`, fixed, counted by each
replica for itself, and a caller over it is answered `429` with `Retry-After` (ADR009).

The Orchestrator's windows are per principal and apply to callers **outside the platform**: a script or the CLI
signed in as somebody, a pipeline using a team's service account, an integration. The Portal acting for a person,
its watcher and the Worker's service accounts are not limited. An AI agent acting for a person is limited, and its
requests are counted apart from that person's own. A client an operator has sized goes in
`RateLimit:ExemptClients`. A refusal is also the GraphQL error `RATE_LIMITED`, with `retryAfter` in seconds. The
Portal and Identity budget per address, on the paths a browser can loop over.

| Service      | Setting                          | Default         | Chart value                              | Counts                                                                      |
|--------------|----------------------------------|-----------------|------------------------------------------|-----------------------------------------------------------------------------|
| Orchestrator | `RateLimit:QueryCost`            | 300,000 / 1 min | `orchestrator.rateLimit.queryCost`       | A caller's summed query field cost, each query at least 100; at least 5,000 |
| Orchestrator | `RateLimit:AgentQueryCost`       | 150,000 / 1 min | `orchestrator.rateLimit.agentQueryCost`  | The same for an AI agent, for each person it acts for; at least 5,000       |
| Orchestrator | `RateLimit:Mutations`            | 120 / 1 min     | `orchestrator.rateLimit.mutations`       | A caller's changes, by root field                                           |
| Orchestrator | `RateLimit:Unauthenticated`      | 60 / 1 min      | `orchestrator.rateLimit.unauthenticated` | Requests from one address answered 401                                      |
| Orchestrator | `RateLimit:ExemptClients`        | none            | `orchestrator.rateLimit.exemptClients`   | Client ids the windows above leave out                                      |
| Portal       | `RateLimit:SignIn`               | 60 / 1 min      | `portal.rateLimit.signIn`                | `/account/*` and the OpenID Connect callbacks, per address                  |
| Portal       | `RateLimit:Hub`                  | 120 / 1 min     | `portal.rateLimit.hub`                   | Opening a circuit, per address                                              |
| Identity     | `Identity:RateLimit:Interactive` | 20 / 1 min      | `identity.rateLimit.interactive`         | Sign-in, password reset and passkey challenges, per address                 |
| Identity     | `Identity:RateLimit:Token`       | 120 / 1 min     | `identity.rateLimit.token`               | The token endpoint, per address; a refresh or exchange only if refused      |
| Identity     | `Identity:RateLimit:Client`      | 30 / 1 min      | `identity.rateLimit.client`              | One client's token requests; a refresh or exchange only if refused          |
| Identity     | `Identity:RateLimit:Refresh`     | 600 / 1 min     | `identity.rateLimit.refresh`             | One client's refreshes, and apart from them its token exchanges             |

## Connections inside the platform

Every connection between the platform's own parts is authenticated, and every one carrying a credential or a
link that works as one is encrypted. The services' share of that — their listeners, their health endpoints,
what they present to Temporal — is a service default ([ADR009](./architecture-decisions/adr009-api-surface-and-service-defaults.md)).
The rest is decided here, and each rule is a refusal: outside Development the chart will not render a
connection that breaks it, and a service will not start on one.

| Connection        | Rule                                                                                                           | Service settings                                                                                         |
|-------------------|----------------------------------------------------------------------------------------------------------------|----------------------------------------------------------------------------------------------------------|
| Service listeners | HTTPS from the chart's certificate, or a mesh named as encrypting the hop; health on a management port         | `Listeners:*`, `HealthChecks:Port`                                                                       |
| Temporal frontend | Mutual TLS with the platform's client certificate, or a Temporal Cloud API key                                 | `Temporal:ClientCertificatePem`, `ClientPrivateKeyPem`, `ServerCaCertificatePem`, `ServerName`, `ApiKey` |
| Temporal's web UI | Signs people in through Identity as the `temporal-ui` client, which only Administrators are authorized to      | `OpenIdConnect:Applications:temporal-ui:BaseUrl`, `Secret`                                               |
| PostgreSQL        | `VerifyFull` against CloudNativePG's CA when high-available, at least `Require` when external                  | the connection string's `SSL Mode`, `Root Certificate`                                                   |
| Redis             | A password in every mode; TLS to HAProxy when high-available, TLS when external                                | the connection string's `password`, `ssl=true`                                                           |
| Mail relay        | STARTTLS (or TLS on `smtps://`), and a login — an installation credential the broker issues for each message   | the `SmtpRelay` credential's `url`, `security`, `username` and secret                                    |
| MailPit           | Never published through the ingress outside a development install: every invitation and reset link lands in it | —                                                                                                        |

The simple PostgreSQL and Redis — one pod each, beside the services in their own namespace — are the exceptions,
and stay plain.

Temporal's web UI can read and stop any workflow, so Identity lets only Administrators sign in to it, and it is
registered only when it has a `BaseUrl`. Why, and why it is the one client without PKCE, is in
[ADR006](./architecture-decisions/adr006-three-layer-authorization.md). Under the app host the local Temporal requires
the platform's client certificate too, so everything reaches it the way it would in a cluster.

### What an operator supplies

The chart's setup job issues every certificate in the release — the services' listeners, Temporal's frontend and
client, HAProxy's — and the release's Secret holds the `temporal-ui` client secret beside the others. An upgrade
that adds a service issues the listeners' certificate again, because the one in the cluster does not name it. What the
job cannot issue is the outside world's:

| Mode, per dependency        | Supply                                                                                                                   |
|-----------------------------|--------------------------------------------------------------------------------------------------------------------------|
| Any                         | The relay, as an `SmtpRelay` credential marked `uses.mail`: its address, login and password                              |
| PostgreSQL external         | `sslMode` (`Require` at least) and, for `VerifyFull` against a private CA, the CA (`postgresql.external.ca`)             |
| Redis external              | `tls: true` (the default), and a private CA where one issued the server's certificate (`redis.external.ca`)              |
| Temporal external           | A client certificate the frontend verifies (`temporal.external.clientCertificate`), or an API key, and its CA if private |
| Listeners under a mesh      | `listeners.mode: mesh`, the mesh's name, and the pod labels or annotations that enrol the pods                           |
| Certificates from elsewhere | `listeners.existingSecret`, `temporal.tls.existingSecret` and `existingClientSecret` — cert-manager's, say               |

## Development secrets

Nothing to run. Before it declares anything, the app host runs the setup tool the chart's setup job runs
([`Lembos.Setup`](../src/Setup/Lembos.Setup)) against its user secrets: a value already there is kept, anything
missing is generated, nothing is removed. So the value the Identity Server registers and the value each client
authenticates with are the same string without either being committed, and every key is made by the same
rules and in the same shape as in a cluster.

That covers the client secrets, the machine accounts' key pairs, Identity's signing and encryption keys, the Data
Protection certificates, Temporal's certificates, and the PostgreSQL and Redis passwords. A value given with
`aspire secret set` or on the command line is kept rather than generated. Deleting the user secrets regenerates them,
which invalidates every token and session issued under the old keys.

The machine accounts — the Execution Agent, the Directory Synchronizer, the Drift Reconciler, the Notifier, the AI
Agent Runner and the Portal Watcher — authenticate with a key pair rather than a secret, the way a team's own service
account does. The setup tool mints a private key per account (`client-key-<client id>`), and Identity registers only
the public half (`client-public-key-<client id>`), so Identity holds no secret for them (ADR006). An account without a
key, or with a secret configured, fails validation on startup.

> [!NOTE]
> The only credentials you supply by hand are the sign-in providers' and the GitHub App's below, and they are
> optional. They cannot be generated because the providers issue them.

### Sign-in providers (optional)

Each provider people sign in through is an entry under `platform:integrations:signIn`, keyed by the name the
sign-in page shows and every linked account records. Its `type` is `GitHub`, `GitLab`, `Entra`, `Okta`,
`Keycloak`, `Auth0`, `Google` or `Generic`, and each spells its issuer from what it is given: GitLab a `url`
(gitlab.com when unset), Entra a `tenantId`, Okta and Auth0 a `url`, Keycloak a `url` and `realm`, Generic the
`issuer` itself. Identity resolves the type, so the app host and the chart only pass the entry along. For
instance, Entra:

```shell
aspire secret set platform:integrations:signIn:Entra:enabled true
aspire secret set platform:integrations:signIn:Entra:type Entra
aspire secret set platform:integrations:signIn:Entra:tenantId <directory (tenant) id>
aspire secret set Parameters:signin-entra-client-id     <the application's client id>
aspire secret set Parameters:signin-entra-client-secret <a client secret>
```

The provider calls back on `https://identity.dev.localhost:8433/connect/callback/login/<name in lower case>`.
People are linked by the `sub` claim, except on Entra, which is linked by `oid`: Entra's subject differs per
application and its directory lists people by object id.

### Installation credentials (optional)

A credential the installation owns — the organisation's GitHub App, a token for its registry — can be declared in
the configuration rather than registered in the Portal. Each is an entry under `platform:integrations:credentials`,
keyed by a lower-case name, and becomes the credential `platform/<name>` — `namespace` puts it in another: read-only
in the Portal, reconciled on every Orchestrator start, and removed when its entry goes. Its `type` is one the
contract lists — source access (`HttpsToken`, `GitHubApp`, `SshKey`), directory readers (`GitLabToken`, `OktaToken`,
`EntraApp`), AWS (`AwsAccessKey`, `AwsRole`, `AwsAmbient`), Azure (`AzureServicePrincipal`, `AzureAmbient`), Google
(`GcpServiceAccountKey`, `GcpImpersonation`, `GcpAmbient`), Cloudflare (`CloudflareApiToken`), Kubernetes
(`KubeConfig`, `KubeToken`, `KubeClientCertificate`) and notifications (`SlackApp`, `TeamsBot`, `SmtpRelay`) — with
the identity that type needs: `tenantId` and `appId` for Azure, `serviceAccount` for a Google key or impersonation,
`accountId` for Cloudflare.
`owner` names the group that owns it (Platform when unset), and `uses:sourceAccess` lists the URL prefixes it opens,
keyed by `Git` or `Oci`. An AWS credential names the partition it was issued in as `cloud` — `aws` when unset,
`aws-us-gov` or `aws-cn`; a role's is its ARN's — and a Google credential names its universe there, `googleapis.com`
when unset. `emulatorUrl` is only for an emulator such as Floci. A role, an impersonated account and an ambient
identity hold no secret; every other type's secret is a parameter of its own:

```shell
aspire secret set platform:integrations:credentials:github:type GitHubApp
aspire secret set platform:integrations:credentials:github:appId <the app's id>
aspire secret set platform:integrations:credentials:github:uses:sourceAccess:Git:0 https://github.com/acme
aspire secret set Parameters:credential-github-secret "$(cat path/to/private-key.pem)"
```

The secret reaches the Orchestrator alone, which holds it in memory and never writes it to its database; rotating it
is changing the parameter and restarting, and every declared credential is checked again as the Orchestrator starts.
A prefix a Portal credential already opens is taken from it, and its history says where the prefix went. Two declared
credentials opening one prefix, or a Portal credential already holding the declared name, stop the start (ADR018).

### The mail relay

Everything the platform mails — invitations, address confirmations, password resets, connection codes and email
notifications — leaves through one relay, declared as an installation credential of type `SmtpRelay` and marked
`uses:mail`. It says where the relay is (`url`: `smtp://host:port`, or `smtps://` for TLS from the first byte), how it
is reached (`security`: `StartTls` by default, `Tls`, or `None` for a mail catcher, never with a login), and the login
it asks for, if any, whose password is the secret. Marked `uses:notifications` too, it offers email as a notification
channel; without that it still sends account mail and codes, and notifications stay in the inbox, Slack and Teams:

```shell
aspire secret set platform:integrations:credentials:mail:type SmtpRelay
aspire secret set platform:integrations:credentials:mail:url smtp://smtp.example.org:587
aspire secret set platform:integrations:credentials:mail:username lembos
aspire secret set platform:integrations:credentials:mail:uses:mail true
aspire secret set platform:integrations:credentials:mail:uses:notifications true
aspire secret set Parameters:credential-mail-secret "$(pbpaste)"
```

The Worker holds no relay setting but who mail comes from (`Mail:FromAddress`, `Mail:FromName`): it asks the
Orchestrator's broker for the relay inside each send. The Orchestrator checks it by connecting and signing in, sending
nothing, and shows the answer on the credential's page (ADR018, ADR019). Without a declared relay the app host
declares MailPit as one, with both uses, so a developer's platform sends through the same path; the chart does the same
when `mailpit.enabled`, and refuses a release outside Development with neither.

### Slack notifications (optional)

Slack is offered beside email — a person's own direct messages, a group's channel — once the installation declares the
Slack app that posts them: an installation credential of type `SlackApp`, marked `uses:notifications`, whose secret is
the app's bot token. Create the app from the manifest kept in the repository,
[`integrations/slack/manifest.json`](../integrations/slack/manifest.json), pasted into **Create New App → From an app
manifest**; give it the `icon.png` beside it, install it to your workspace, and give the platform its `xoxb-` token.
Its bot scopes are the ones Lembos uses; [`integrations/README.md`](../integrations/README.md) says what each is for.

```shell
aspire secret set platform:integrations:credentials:slack:type SlackApp
aspire secret set platform:integrations:credentials:slack:uses:notifications true
aspire secret set Parameters:credential-slack-secret "$(pbpaste)"
```

The Orchestrator checks the token with Slack's `auth.test` and shows the answer on the credential's page. A person
connects their own Slack from Notifications → Settings with their member id (Slack profile, ⋮, Copy member ID); a group's
channel is added by its id (the channel's details, at the bottom), after inviting the app to it when it is private.
Either is looked up in Slack as it is added, and the app sends a code there that has to be entered before anything else
is posted (ADR019).

### Teams notifications (optional)

Teams is offered the same way once the installation declares the bot that posts: an installation credential of type
`TeamsBot`, marked `uses:notifications`. Lembos only calls Microsoft, never the other way round, so the bot needs no
messaging endpoint (ADR019). In your Microsoft 365 tenant:

1. Register a single-tenant app in Entra, and give it a client secret.
2. Grant it Microsoft Graph's **application** permissions `User.Read.All` and `Channel.ReadBasic.All`, with admin
   consent: the first is how a person who connects their own Teams by email is found, the second how a channel's link
   becomes the team the bot posts in.
3. Create an Azure Bot (the F0 tier is enough) as a single-tenant bot on that app id, turn on its **Microsoft Teams**
   channel, and leave its messaging endpoint blank.

Declare it with the app's id and tenant, and its client secret as the secret:

```shell
aspire secret set platform:integrations:credentials:teams:type TeamsBot
aspire secret set platform:integrations:credentials:teams:appId <the app's (client) id>
aspire secret set platform:integrations:credentials:teams:tenantId <directory (tenant) id>
aspire secret set platform:integrations:credentials:teams:uses:notifications true
aspire secret set Parameters:credential-teams-secret "$(pbpaste)"
```

The Orchestrator checks it by asking Entra for a Bot Connector token and a Graph token, and calls it reachable only when
the Graph token's roles hold `User.Read.All` and `Channel.ReadBasic.All`; the credential's page says which to grant when
they do not.
Its secret never leaves the Orchestrator: the Worker is issued a Connector token for each post.

Then the credential's page offers **Download Teams app**: the package built from
[`integrations/teams/`](../integrations/teams/README.md), filled with the bot's app id and the Portal's origin. A Teams
admin uploads it in the Teams admin center and installs it for people with an app setup policy; a team's owners add it
to the teams whose channels should be connected. A person connects their own Teams with their email, and a group's
channel is added by its **Get link to channel** link. Private channels cannot be used, because a bot cannot post in
them. The bot sends a code that has to be entered before anything else is posted.

The calls go over HTTPS on 443 to Microsoft's commercial cloud only: `login.microsoftonline.com`, `graph.microsoft.com`
and `smba.trafficmanager.net`. GCC, GCC High and DoD tenants are not supported.

### Onboarding from a directory (optional)

User onboarding reads an external directory rather than letting people register themselves. The directory is
read through a sign-in entry, named by `platform:directory:provider`, so that what it lists people by and what
their sign-in presents are the same provider's ids. `platform:directory:group` is the roster, and
`platform:directory:credential` names the installation credential it is read with — declared like any other above,
so the Worker that reads it holds no secret: it asks the Orchestrator for a token per read, narrowed to reading
members (ADR010, ADR018). For GitHub, turn on the entry above with `type` `GitHub`, make the platform
directory-sourced, and declare a GitHub App installed on your organisations with read access to members:

```shell
aspire secret set platform:userManagement:mode DirectorySourced
aspire secret set platform:integrations:signIn:GitHub:enabled true
aspire secret set platform:integrations:signIn:GitHub:type GitHub
aspire secret set Parameters:signin-github-client-id     <OAuth client id, for user login>
aspire secret set Parameters:signin-github-client-secret <OAuth client secret, for user login>
aspire secret set platform:integrations:credentials:github-app:type GitHubApp
aspire secret set platform:integrations:credentials:github-app:appId <the App's numeric id>
aspire secret set Parameters:credential-github-app-secret "$(cat path/to/private-key.pem)"
aspire secret set platform:directory:group      <organisation; comma-separated for several>
aspire secret set platform:directory:credential github-app
```

Two credentials, two jobs: the **App and its private key** read the organisation roster, while the **client id and
secret** serve the user-facing login. They belong to the same App and are easy to confuse — the client credentials
cannot read the roster.

The App's callback URL must be `https://identity.dev.localhost:8433/connect/callback/login/github`.

GitLab, Entra and Okta read one group instead: a GitLab group's full path, an Entra group's object id, an Okta group's
name. Each reads with a credential of its own type: a `GitLabToken` for GitLab (`read_api` on the group), with a `url`
for a self-managed instance (gitlab.com otherwise); an `OktaToken` for Okta (able to read the group's users), with its
organisation's `url`; and an `EntraApp` for Entra, its own app registration, granted Graph's `GroupMember.Read.All` and
`User.Read.All`, with `tenantId` and `appId` (its client id) and its client secret as the credential's secret. Keeping
it apart from the client people sign in with leaves each registration only what its job needs:

```shell
aspire secret set platform:directory:provider GitLab
aspire secret set platform:directory:group acme/engineering
aspire secret set platform:integrations:credentials:gitlab-directory:type GitLabToken
aspire secret set platform:integrations:credentials:gitlab-directory:url https://gitlab.acme.com
aspire secret set Parameters:credential-gitlab-directory-secret <a group access token with read_api>
aspire secret set platform:directory:credential gitlab-directory
```

The Worker reads the directory when it starts and then every `platform:directory:syncInterval`. The credential's page
in the Portal says how the last read went, when the roster was last read whole and how many people it listed, and its
Check reads it again; a person refused at sign-in for having no account yet is told whether the directory is being
read.

Every sign-in through the directory's provider is also asked whether the person is a member (ADR010). A member with no
account yet is provisioned there and then, and the directory is read at once for their roles; somebody who is not is
refused, account or not, even while the read is failing. Each provider answers from the person's own sign-in, and needs
it set up to:

| Provider | The sign-in answers with                                                                                         |
|----------|------------------------------------------------------------------------------------------------------------------|
| GitHub   | GitHub's membership of the organisations, asked with the person's token; the sign-in asks `read:org` for it      |
| Entra    | the `groups` claim: emit security groups from the sign-in's app registration, under Token configuration          |
| Okta     | the `groups` claim: the sign-in app's groups claim filter has to include the group, and the `groups` scope asked |
| GitLab   | the `groups` claim; it lists no group shared with the roster's, so GitLab lets members in but never refuses      |

A sign-in that cannot answer — no claim, more groups than Entra puts in a token, GitHub failing — lets an account in and
makes an arrival wait for the read, so a provider not set up for this loses nothing but the speed. Okta's scope is asked
with `platform:integrations:signIn:<name>:scopes:0 groups` where its authorization server defines one.

What a person's address and name are read from can be rewritten, per field, as an ordered list whose first
holding text wins: `platform:directory:attributes:email:0 profile.secondEmail` for the directory, and
`platform:integrations:signIn:<name>:claims:email:0 upn` for a sign-in. Each type comes with its own.

> [!WARNING]
> Membership of **any** listed organisation grants a platform account. List only organisations whose
> membership means "works here" — a public one that accepts outside contributors would hand accounts to
> strangers.
