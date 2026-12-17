# Mercado Pago Point receivables: controlled Production rollout

## Scope

This release enables the existing read-only synchronization worker to populate `/Admin/PointReceivables` with `pos_payment` records. It does not enable the Point payment provider, create charges, change WMC orders, perform automatic association, or add or run a database migration.

The worker uses only `GET /v1/payments/search` against `https://api.mercadopago.com/`, follows pagination and updated-payment windows, and upserts by Mercado Pago `PaymentId`. Later syncs update status and refund amounts. API response bodies and authorization headers are not logged.

## Production activation plan

Keep these values in Production until the approved release window:

| Setting | Required value |
| --- | --- |
| `PointReceivables:SyncEnabled` | `false` by default; set to `true` only for the controlled activation |
| `Payments:MercadoPagoPointEnabled` | `false` |
| `Payments:MercadoPagoPointProductionEnabled` | `false` |
| `Payments:CardOnDeliveryEnabled` | `false` |
| `WmcPointReceivables:Enabled` | `false` |
| `MercadoPagoPointReceivables:AutoAssociationEnabled` | `false` |
| `WmcJsonOrder:AutomaticWorkerEnabled` | `false` |
| `WmcFileDrop:Enabled` | `false` |

1. Review and approve the source change and Production release through the normal protected-branch process. Do not use a migration as part of this release.
2. Before deployment, verify by the authorized read-only migration-history procedure that `20261216123342_AddMercadoPagoPointReceivables` is already applied in the target database. If it is missing, stop this rollout and schedule a separately reviewed database change.
3. Keep `PointReceivables:SyncEnabled=false` through deployment and health checks. Keep all payment, association and automatic WMC settings at the values in the table.
4. Supply `MercadoPagoPoint:AccessToken` through the approved secret provider (for example, a Key Vault reference or the deployment platform's secret store). Do not put the token in `appsettings*.json`, source control, a command line or logs. Configure `MercadoPagoPoint:BaseAddress` as `https://api.mercadopago.com/`.
5. The application validates the token's presence and official HTTPS API address at startup whenever the worker is enabled in Staging or Production. Validation errors do not include the token or configured URL.
6. After approval for the exact window, set only `PointReceivables:SyncEnabled=true`, restart or roll out the app through the approved process, and confirm startup and worker health. The worker syncs immediately and then at the configured interval (five minutes by default). It reads and writes only the receivables cache and sync checkpoint.
7. Verify record counts and a small anonymized sample, including `pos_payment` filtering, status changes, refunds, stable `PaymentId` upserts, and absence of new `Payments` rows. Confirm no payer/card data in output or logs. Keep automatic WMC association and WMC integration workers disabled.

## Rollback plan

1. First set `PointReceivables:SyncEnabled=false`. The worker is not registered when this flag is false, so subsequent application startup performs no Point search.
2. Confirm the deployed app is healthy with the worker disabled and that `Payments:MercadoPagoPointEnabled`, `Payments:MercadoPagoPointProductionEnabled`, `Payments:CardOnDeliveryEnabled`, WMC association, and WMC automatic integration remain disabled.
3. If the code release must also be reverted, restore the previously approved application artifact using the normal rollback process while preserving the disabled flag.
4. Do not drop receivables tables, delete cached payments, or roll back any migration as part of this application rollback. No migration is introduced by this change.

## Local validation boundary

Automated tests use fake HTTP handlers and temporary SQLite databases. They do not contact Mercado Pago, access Production PostgreSQL, alter Azure settings, run migrations, or publish the application.
