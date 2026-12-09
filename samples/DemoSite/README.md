# Demo site

A playground for testing the library by hand, the way an application would use it.

```shell
dotnet run --project samples/DemoSite
```

Open http://localhost:5080. The tabs:

1. **Configure**: create, edit and delete endpoints (with authentication), subscriptions and triggers. Saves are checked
   with the library's `IntegrationConfigurationValidator`, as a real admin screen should do.
2. **Run**: execute a subscription with your own tokens, or publish an event (now, or through the outbox).
3. **Monitor**: outbox messages and deliveries (requeue and discard), execution logs, outcome handler calls.
4. **Test partner**: a fake API at `http://localhost:5080/partner` whose answers you can switch (OK, 503, 400, slow).
5. **Shop example**: an order form using the example configuration.

Secrets are references: `config:Demo:PartnerToken` (in `appsettings.json`) or `env:NAME`. Data is kept in `demo.db` and
the Data Protection keys in `keys/` next to this file; **Reset demo data** restores the example configuration.
