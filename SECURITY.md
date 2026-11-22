# Security policy

Lembos holds the credentials of the cloud accounts and clusters it provisions into, and runs work against
them. A weakness in it is a weakness in every installation, so a report is handled before anything else in the
backlog.

## Reporting a vulnerability

Report it privately, through GitHub: open the **Security** tab of this repository and choose **Report a
vulnerability**. That opens a draft advisory only the maintainers can read. Do not open a public issue, a pull
request, or a discussion for it, and do not post it anywhere else until a fix is released.

A report is most useful with:

- the component — Portal, Orchestrator, Identity Server, Worker, Setup, the Helm chart, or lembos.dev;
- the release: the image tag, or the chart's `appVersion`;
- what an attacker needs to begin with — nothing, an account, a role, a cloud credential;
- the steps that reproduce it, and what they obtain;
- whether it is already known elsewhere.

You will hear back within five working days with whether the report is accepted and what happens next.

## What happens after

1. The report is confirmed, and its severity assessed with you.
2. A fix is made in private and released, usually as a patch release of the latest version.
3. A security advisory is published with the release, naming the versions affected and crediting the
   reporter unless they ask not to be named.
4. The report is made public no later than ninety days after it was received, whether or not a fix exists,
   unless both sides agree to wait.

## Supported versions

Lembos is pre-release. Only the latest release receives security fixes; a fix is never backported. The
[release notes](https://github.com/lembosproj/platform/releases) say what each release changed and what to do
before upgrading.

## Scope

This policy covers this repository and what it publishes: the five images, the CI program and its wrappers in
`src/Integrations`, the platform values contract, and the Helm chart in [lembosproj/deploy](https://github.com/lembosproj/deploy). It also covers
[lembos.dev](https://lembos.dev).

Not vulnerabilities, because they are documented decisions:

- GraphQL introspection answers any authenticated caller. The schema is public in this repository.
- The Worker's egress is open until an installation narrows it: it reaches whatever its blueprints need.
- A Maintainer or an Administrator can read what their role allows. Report a role reaching more than the
  [permission reference](./docs/domain/organization/permission-reference.md) says it may.

Reports about dependencies go to the dependency's own project; tell us as well if Lembos is affected and the
fix needs more than a version bump.
