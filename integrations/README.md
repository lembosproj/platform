# Integrations

What an installation creates in a chat service so the platform can post its notifications there (ADR019). An
administrator creates each app once from these files, and the installation declares it as a credential
(`docs/platform-configuration.md`).

| Path                  | What it is                                                                                  |
|-----------------------|---------------------------------------------------------------------------------------------|
| `slack/manifest.json` | The Lembos Slack app: pasted into Slack's **Create New App → From an app manifest**         |
| `slack/icon.png`      | Its 1024×1024 icon, uploaded under **Basic Information → Display Information → App icon**   |
| `teams/manifest.json` | The Lembos Teams app, with the placeholders the Portal fills (`teams/README.md` says which) |
| `teams/color.png`     | Its 192×192 colour icon                                                                     |
| `teams/outline.png`   | Its 32×32 outline icon, white on transparent                                                |

The Slack app is used as it is: give it the icon, install it to the workspace, and its bot token (`xoxb-`) is the
`SlackApp` credential's secret. Its bot scopes, as Lembos uses them:

| Scope               | For                                                                                     |
|---------------------|-----------------------------------------------------------------------------------------|
| `chat:write`        | Posting a notification or a code, and editing it once it is answered or spent           |
| `chat:write.public` | Posting in a public channel without the app being invited to it first                   |
| `im:write`          | Opening a person's direct messages, for their code and their notifications              |
| `users:read`        | Finding a person by their member id as they connect their own Slack                     |
| `channels:read`     | Finding a public channel by its id as a group adds it                                   |
| `groups:read`       | Finding a private channel by its id, once the app has been invited to it                |
| `users:read.email`  | Not used by Lembos today; optional, and safe to remove before creating the app          |

The Teams app is not uploaded from here. The `TeamsBot` credential's page in the Portal offers **Download Teams app**:
this manifest filled with the bot's app id and the Portal's origin, zipped with its icons, ready for the Teams admin
center.
