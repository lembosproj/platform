# The Lembos Teams app

The package a Teams admin uploads so the installation's bot can post in channels and message people (ADR019). The
Portal builds it from these files — the `TeamsBot` credential's page offers **Download Teams app** — filling:

| Placeholder       | With                                                                           |
|-------------------|--------------------------------------------------------------------------------|
| `{{APP_ID}}`      | The bot's Entra application id: the Teams app's id and its bot's id            |
| `{{PORTAL_URL}}`  | The Portal's origin, where the developer, privacy and terms links point        |
| `{{PORTAL_HOST}}` | The Portal's host, so the cards' "Open in Lembos" links open without a warning |

`isNotificationOnly` because Lembos publishes no messaging endpoint: nothing typed to the bot would reach it.
`color.png` (192×192) and `outline.png` (32×32, white on transparent) are rendered from the Lembos mark.
