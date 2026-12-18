# WhatsApp pre-launch inbox

A local starter for reviewing Meta WhatsApp Cloud API test conversations before moving any business number. The existing WhatsApp Business number is not used or modified by this project.

## What is here

- `ui/`: Angular conversation list, message history, needs-reply filter, login, and manual reply composer. It refreshes the inbox every 15 seconds.
- `WhatsAppInbox.Api/`: .NET 10 API, cookie-protected dashboard endpoints, n8n integration endpoints, business profile storage, and Meta Cloud API send-message call.
- `WhatsAppInbox.Api/Data/InboxDbContext.cs`: PostgreSQL contacts and message records, with deduplication by Meta message ID.
- `docker-compose.yml`: local PostgreSQL, .NET API, Angular dashboard, and an optional HTTPS tunnel restricted to n8n integration paths.

## Start with Docker

1. Install and start Docker Desktop. No PostgreSQL Windows service is required.
2. Copy `.env.example` to `.env`. Replace the sample passwords and secrets with different long random values. Use letters and numbers for `POSTGRES_PASSWORD`; keep `.env` private.
3. In PowerShell, open this project folder and run `docker compose up -d --build`.
4. Open `http://localhost:4200` and sign in using `Dashboard__Password` from `.env`. The API is available at `http://localhost:5187`.
5. In DBeaver, create a PostgreSQL connection with host `localhost`, port `5432`, database `whatsapp_inbox`, user `postgres`, and the `POSTGRES_PASSWORD` value from `.env`. The API creates the tables at startup.
6. Add the Meta **test** access token, test Phone Number ID, and Graph API version to `.env` (`Meta__AccessToken`, `Meta__PhoneNumberId`, `Meta__GraphVersion`). Set the version to `v27.0`, then restart the API with `docker compose up -d --build --force-recreate api`. Do not enter or migrate your existing business number.
7. Configure the WhatsApp Trigger in n8n Cloud to receive `messages`, then use the integration tunnel below to let n8n Cloud forward events to your local API. Send a message from an allowed test recipient to the Meta test number; it should appear in the inbox.

Use `docker compose logs -f api` to inspect API startup errors and `docker compose stop` to stop the services. PostgreSQL data is stored in the `inbox_data` Docker volume and persists when containers stop.

## n8n Cloud to the local inbox

Meta sends incoming WhatsApp events to n8n Cloud. n8n then posts normalized messages to the local API through a temporary tunnel. The tunnel gateway exposes only the two integration POST endpoints; dashboard and other API routes remain private.

Start the optional Cloudflare quick tunnel:

```powershell
docker compose --profile inbox-tunnel up -d inbox-integration-gateway inbox-tunnel
docker compose logs -f inbox-tunnel
```

Copy the `https://...trycloudflare.com` address printed in the log. Configure the n8n HTTP Request node to POST the full trigger item to that address plus `/api/integrations/n8n/events`. The API extracts incoming messages and delivery statuses from the Meta event payload. The URL changes if the tunnel is recreated, so update the n8n node then. This is for testing; production needs a stable HTTPS endpoint and managed secrets.

In n8n Cloud, create a WhatsApp Trigger credential with your Meta App ID and App Secret, and select the `Messages` event. The trigger registers the webhook URL on your Meta app; ensure the app is subscribed to your WhatsApp Business Account. For manual replies from the inbox, the local API uses the test access token and test Phone Number ID from `.env`. For automatic replies in n8n, configure its WhatsApp Business Cloud credentials separately. See [n8n's WhatsApp Trigger setup](https://docs.n8n.io/integrations/builtin/trigger-nodes/n8n-nodes-base.whatsapptrigger/) and [credential guide](https://docs.n8n.io/integrations/builtin/credentials/whatsapp/).

Create a Header Auth credential in n8n for `X-Integration-Key`, using the same private value as `N8n__SharedSecret` in `.env`. In the HTTP Request node set method `POST`, authentication to that Header Auth credential, body content type to JSON, and body to `={{ $json }}`. Do not put the secret directly in a workflow expression or share it in chat.

For a custom-normalized workflow, n8n can also call `POST /api/integrations/n8n/messages` on this API with:

```json
{
  "waId": "15551234567",
  "name": "Customer name",
  "metaMessageId": "wamid.example",
  "text": "Hello",
  "direction": "inbound",
  "source": "customer",
  "status": "received"
}
```

Use the Header Auth credential on each HTTP Request node. After n8n sends an automated response through Meta, call the message endpoint again with the outbound message ID, `direction: "outbound"`, `source: "n8n"`, and the response text. This records the reply in the same thread. For each Meta delivery status, call the status endpoint with the Meta ID and status, for example `{ "metaMessageId": "wamid.example", "status": "delivered" }`.

Map the actual text message ID, sender WhatsApp ID, profile name, text body, and status from the payload produced by your n8n trigger. Ignore non-text payloads until media handling is added. Keep the Meta app on its test number and use an allowed test recipient.

## API routes

- `POST /api/auth/login`, `POST /api/auth/logout`, `GET /api/auth/session`: dashboard cookie session.
- `GET /api/conversations`, `GET /api/conversations/{contactId}/messages`: inbox data; requires a signed-in dashboard session.
- `GET/PUT /api/business-profile`: read or save the workspace's business facts; requires a signed-in dashboard session.
- `GET /api/integrations/n8n/business-profile`: returns the saved business facts to n8n; requires the `X-Integration-Key` shared secret.
- `POST /api/conversations/{contactId}/reply`: sends a text message through Meta; requires a session and configured test credentials.
- `GET/POST /api/webhooks/meta`: optional direct Meta callback verification and signed event ingestion.
- `POST /api/integrations/n8n/events`, `POST /api/integrations/n8n/messages`, `POST /api/integrations/n8n/status`: n8n server-to-server routes protected by the shared integration key.

## Business profile for AI replies

Open **Business profile** in the dashboard and enter the business type, services, confirmed prices, policies, trial/signup link, reply language, tone, and any extra instructions. The owner can also explain what the assistant should help customers do, what details it should collect, when the business is available, and what happens after an inquiry. This keeps the same setup useful for clinics, tutors, courses, repair services, and other business types without hard-coded industry branches. The API saves one profile for this local workspace in PostgreSQL. It is available to n8n at `GET /api/integrations/n8n/business-profile` using the same Header Auth credential (`X-Integration-Key`) as the other integration calls. The response contains `businessName`, `businessType`, `services`, `customerGoals`, `informationToCollect`, `availability`, `afterRequest`, `pricing`, `policies`, `trialLink`, `replyLanguage`, `tone`, and `additionalInstructions`.

To make AI replies use it, add a GET request to the profile endpoint in the reply branch of the n8n workflow and combine its JSON with the incoming message before the OpenAI node. Update the system message to treat those profile fields as the only source of business facts. The profile is workspace-wide in this single-admin starter; separate profiles per user require adding user/workspace accounts first.

## Scope and next steps

This starter handles text messages and test-number traffic. It does not move/register/deregister any number, process media, provide multi-user roles, or use a production Meta credential. The dashboard password is a single local admin password. Before hosting this for business use, add managed user accounts and rate limiting, HTTPS and secret management, database migrations/backups, monitoring, and review Meta's current messaging rules and template requirements. The database bootstrap uses `EnsureCreated` for this starter; switch to EF migrations before evolving or deploying the schema.
